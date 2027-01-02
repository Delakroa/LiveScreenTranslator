using System.Buffers.Text;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using LiveScreenTranslator.Cloud;
using LiveScreenTranslator.Reader;

namespace ReaderTests;

internal static class ChatGptAuthChecks
{
    internal static async Task RunAsync()
    {
        string file = Path.Combine(Path.GetTempPath(), $"lst-{Guid.NewGuid():N}.dat");
        using var key = RSA.Create(2048);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            var first = new FakeLogin(key);
            using (var auth = new ChatGptAuth(file, first, first.Open))
            {
                Require(!auth.IsSignedIn && auth.ActiveIndex == -1 && auth.Accounts.Length == 0);
                await auth.SignInAsync(-1, token);
                await first.Callback;
                Require(auth.IsSignedIn && auth.ActiveIndex == 0 && auth.Accounts.Single().Contains("alex@example.org"));
                CheckWindowPicker(auth);
                Require(first.Query["client_id"] == "dynamic_agent_client");
                Require(first.Query["agent_name_hint"] == "LiveScreenTranslator");
                Require(first.Query["ext_agent_host_id"]!.StartsWith("urn:uuid:"));
                Require(first.Query["scope"]!.Split(' ').Contains("chatgpt.tokens.use.direct"));

                // Два запроса одновременно используют одно обновление токена.
                var requests = await Task.WhenAll(auth.AccessTokenAsync(token), auth.AccessTokenAsync(token));
                Require(first.Refreshes == 1 && requests.All(t => t == "new-access"));
                Require(await auth.SignOutAsync() && !auth.IsSignedIn && first.Revoked == "new-refresh");
                await ExpectLoginFailure(() => auth.AccessTokenAsync(token));
            }

            await CheckRefreshAsync(file, key, token);

            var again = new FakeLogin(key);
            using var next = new ChatGptAuth(file, again, again.Open);
            Require(!next.IsSignedIn && next.Accounts.Length == 1);
            foreach (string failure in new[] { "declined", "other-client", "wrong-nonce", "signature",
                "issuer", "audience", "expired", "subject", "no-grant" })
            {
                again.Failure = failure;
                await ExpectLoginFailure(() => next.SignInAsync(0, token));
                await again.Callback;
                Require(!next.IsSignedIn && next.Accounts.Length == 1);
                if (failure is "declined" or "other-client") Require(again.Exchanges == 0);
            }

            again.Failure = "";
            await next.SignInAsync(0, token);
            await again.Callback;
            Require(again.Query["client_id"] == "test-client" && again.Query["agent_name_hint"] == null);
            Require(again.Query["ext_agent_host_id"] == first.Query["ext_agent_host_id"]);
            Require(again.Query["state"] != first.Query["state"] && again.Query["nonce"] != first.Query["nonce"]);
            Require(again.Query["prompt"] == "consent");
            again.Failure = "invalid_grant";
            await ExpectLoginFailure(() => next.AccessTokenAsync(token));
            Require(!next.IsSignedIn && next.Accounts.Length == 1);

            again.Failure = "";
            await next.SignInAsync(0, token);
            await again.Callback;
            again.Failure = "offline";
            try { await next.AccessTokenAsync(token); throw new InvalidOperationException("Ожидался сетевой сбой."); }
            catch (CloudException ex) when (ex.Kind == CloudFailure.Offline) { }
            Require(next.IsSignedIn);
            again.Failure = "";
            Require(await next.AccessTokenAsync(token) == "new-access");
            again.Failure = "reject-revoke";
            Require(!await next.SignOutAsync() && !next.IsSignedIn && again.Revoked == "new-refresh");

            again.Failure = "state";
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task login = next.SignInAsync(0, cancel.Token);
            try { await again.Callback; }
            catch (HttpRequestException) { /* игнорируем закрытый сокет для постороннего state */ }
            Require(!login.IsCompleted);
            await cancel.CancelAsync();
            try { await login; throw new InvalidOperationException("Вход не отменён."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Require(!next.IsSignedIn);
        }
        finally { File.Delete(file); }
    }

    private static async Task CheckRefreshAsync(string file, RSA key, CancellationToken token)
    {
        var api = new FakeLogin(key);
        using var auth = new ChatGptAuth(file, api, api.Open);
        async Task Login()
        {
            await auth.SignInAsync(0, token);
            await api.Callback;
        }

        await Login();
        api.Failure = "no-rotation";
        Require(await auth.AccessTokenAsync(token) == "short-access" && auth.IsSignedIn);
        // Следующее обновление должно использовать тот же refresh_token. Выход во время
        // запроса дожидается ответа для отзыва, но не возвращает доступ старому сеансу.
        api.RefreshGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = auth.AccessTokenAsync(token);
        var logout = auth.SignOutAsync();
        Require(!auth.IsSignedIn && !logout.IsCompleted);
        api.RefreshGate.SetResult();
        await ExpectLoginFailure(() => pending);
        Require(await logout && api.Refreshes == 2 && api.Revoked == "fixture-refresh" && !auth.IsSignedIn);
        api.RefreshGate = null;

        await Login();
        Require(await auth.AccessTokenAsync(token) == "short-access");
        api.Failure = "";
        Require(await auth.AccessTokenAsync(token) == "new-access");
        Require(await auth.SignOutAsync() && api.Revoked == "new-refresh");

        foreach (string failure in new[] { "null-refresh", "empty-refresh", "blank-refresh", "invalid-refresh" })
        {
            await Login();
            api.Failure = failure;
            await ExpectLoginFailure(() => auth.AccessTokenAsync(token));
            Require(!auth.IsSignedIn);
        }
    }

    private static void CheckWindowPicker(ChatGptAuth auth)
    {
        // Панель не показываем. Пример и перевод окна не запускаются.
        using var client = new ChatGptClient(_ => throw new InvalidOperationException("Unexpected API call"));
        var target = new System.Windows.Window { Title = "Synthetic game" };
        var hwnd = new System.Windows.Interop.WindowInteropHelper(target).EnsureHandle();
        var game = Source.Window(hwnd, target.Title);
        var monitor = game with { IsMonitor = true };
        var dialog = new ChatGptWindow(auth, client, monitor, null, 8000);
        try
        {
            Require(dialog.WaitMs == 8000 && dialog.Targets.SelectedItem == null &&
                dialog.Targets.Items.Cast<Source>().All(s => !s.IsMonitor));
            dialog.Models.ItemsSource = new[] { new CloudModel("test", "Test") };
            dialog.Models.SelectedIndex = 0;
            Require(dialog.Test.IsEnabled && !dialog.Allow.IsEnabled);
            dialog.Deadline.SelectedIndex = 0;
            Require(dialog.WaitMs == 1000);
            dialog.Deadline.SelectedIndex = 1;
            dialog.Targets.ItemsSource = new[] { game };
            Require(dialog.WaitMs == 3000 && dialog.Targets.SelectedItem == null);
            dialog.Targets.SelectedItem = game;
            Require(dialog.Allow.IsEnabled && dialog.ApprovedWindow == null && dialog.Approved == null);
            target.Title = "Different title";
            dialog.Allow.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!dialog.Allow.IsEnabled && dialog.ApprovedWindow == null && dialog.Approved == null);
            Console.WriteLine("OK signed-in window picker, timeouts, monitor exclusion, title change and consent");
        }
        finally { dialog.Close(); target.Close(); }
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Нарушена проверка входа ChatGPT.");
    }

    private static async Task ExpectLoginFailure(Func<Task> action)
    {
        try { await action(); }
        catch (CloudException ex) when (ex.Kind == CloudFailure.SignIn) { return; }
        throw new InvalidOperationException("Ожидался отказ во входе.");
    }

    // Данные регистрации вымышленные. Реальная сеть задействована только на 127.0.0.1.
    private sealed class FakeLogin(RSA key) : HttpMessageHandler
    {
        internal NameValueCollection Query = new();
        internal string Failure = "";
        internal int Exchanges, Refreshes;
        internal string? Revoked;
        internal TaskCompletionSource? RefreshGate;
        internal Task Callback = Task.CompletedTask;
        private readonly HttpClient _browser = new(new HttpClientHandler
            { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

        internal void Open(Uri uri)
        {
            Require(uri.GetLeftPart(UriPartial.Path) == "https://auth.openai.com/api/accounts/authorize");
            Query = HttpUtility.ParseQueryString(uri.Query);
            var redirect = new Uri(Query["redirect_uri"]!);
            Require(redirect.Host == "127.0.0.1" && redirect.AbsolutePath == "/auth/callback");
            var state = Failure == "state" ? "unrelated" : Query["state"];
            string fields = Failure switch
            {
                "declined" => "error=access_denied",
                "other-client" => "code=test-code&client_id=unrelated",
                _ when Query["client_id"] == "dynamic_agent_client" => "code=test-code&client_id=test-client",
                _ => "code=test-code"
            };
            Callback = _browser.GetStringAsync($"{redirect}?{fields}&state={state}");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.GetLeftPart(UriPartial.Authority) == "https://auth.openai.com");
            if (request.RequestUri.AbsolutePath == "/.well-known/jwks.json")
            {
                var rsa = key.ExportParameters(false);
                var publicKey = new { kid = "fixture", kty = "RSA",
                    n = Base64Url.EncodeToString(rsa.Modulus!), e = Base64Url.EncodeToString(rsa.Exponent!) };
                return Json(new { keys = new[] { publicKey } });
            }
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            Require(form["client_id"] == "test-client" && form["client_secret"] == null);
            if (request.RequestUri.AbsolutePath == "/api/accounts/oauth/revoke")
            {
                Revoked = form["token"];
                return new(Failure == "reject-revoke" ? HttpStatusCode.BadRequest : HttpStatusCode.OK);
            }
            Require(request.RequestUri.AbsolutePath == "/api/accounts/oauth/token");
            Require(form["resource"] == "https://api.openai.com/v1");
            if (form["grant_type"] == "refresh_token")
            {
                Refreshes++;
                Require(form["refresh_token"] == "fixture-refresh" && form["scope"] == null);
                if (RefreshGate != null) await RefreshGate.Task.WaitAsync(token);
                await Task.Delay(20, token);
                if (Failure == "offline") return new(HttpStatusCode.ServiceUnavailable);
                if (Failure == "invalid_grant") return new(HttpStatusCode.BadRequest);
                if (Failure == "no-rotation")
                    return Json(new { access_token = "short-access", token_type = "Bearer", expires_in = 30 });
                object? replacement = Failure switch
                {
                    "null-refresh" => null,
                    "empty-refresh" => "",
                    "blank-refresh" => "  ",
                    "invalid-refresh" => 42,
                    _ => "new-refresh"
                };
                return Json(new { access_token = "new-access", token_type = "Bearer",
                    expires_in = 3600, refresh_token = replacement });
            }
            Exchanges++;
            Require(form["code"] == "test-code" && form["redirect_uri"] == Query["redirect_uri"]);
            Require(Query["code_challenge_method"] == "S256" && Query["code_challenge"] ==
                Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
            return Json(new { id_token = IdentityToken(), access_token = "fixture-access", token_type = "Bearer",
                expires_in = 30, refresh_token = "fixture-refresh",
                scope = Failure == "no-grant" ? "openid" : Query["scope"] });
        }

        private string IdentityToken()
        {
            static string Encode(object item) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(item));
            var header = Encode(new { alg = "RS256", kid = "fixture" });
            var claims = Encode(new
            {
                sub = Failure == "subject" ? "other" : "test-account", email = "alex@example.org",
                nonce = Failure == "wrong-nonce" ? "other" : Query["nonce"],
                aud = Failure == "audience" ? "other" : "test-client",
                iss = Failure == "issuer" ? "https://example.org" : "https://auth.openai.com",
                exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (Failure == "expired" ? -30 : 300)
            });
            string body = header + "." + claims;
            byte[] signature = key.SignData(Encoding.ASCII.GetBytes(body), HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            if (Failure == "signature") signature[0] ^= 1;
            return body + "." + Base64Url.EncodeToString(signature);
        }

        private static HttpResponseMessage Json(object value) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

        protected override void Dispose(bool disposing)
        {
            if (disposing) _browser.Dispose();
            base.Dispose(disposing);
        }
    }
}
