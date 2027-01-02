using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LiveScreenTranslator.Cloud;

// Регистрации переживают перезапуск, сеанс с доступом к тарифу — только в памяти этого процесса.
internal sealed partial class ChatGptAuth : IDisposable
{
    private const string Issuer = "https://auth.openai.com";
    private const string Resource = "https://api.openai.com/v1";
    private const string Permission = "chatgpt.tokens.use.direct";
    private const string Registration = "dynamic_agent_client";
    private const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    private sealed record Account(string ClientId, string Subject, string Label, bool HasGrant);
    private sealed record Host(string Id, Account[] Accounts);
    private sealed class Session(string client, string access, string? refresh, DateTimeOffset expires)
    {
        internal readonly string Client = client;
        internal readonly string Access = access;
        internal readonly string? Refresh = refresh;
        internal readonly DateTimeOffset Expires = expires;
    }

    private readonly object _gate = new();
    private readonly HttpClient _http;
    private readonly string _file;
    private readonly Action<Uri> _openBrowser;
    private Host? _host;
    private CancellationTokenSource? _pending;
    private Session? _session;
    private Task<Session>? _renewal;
    private bool _disposed;

    internal ChatGptAuth() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiveScreenTranslator", "chatgpt-registrations.dat"),
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
        uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose())
    { }

    internal ChatGptAuth(string file, HttpMessageHandler handler, Action<Uri> openBrowser)
    {
        _http = new(handler) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 256 * 1024 };
        _openBrowser = openBrowser;
        _file = file;
        try
        {
            if (File.Exists(file))
            {
                byte[] json = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
                _host = JsonSerializer.Deserialize<Host>(json);
            }
            else _host = new($"urn:uuid:{Guid.NewGuid():D}", []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // Отсутствие доступа к профилю не должно мешать автономному режиму.
        }
    }

    internal string[] Accounts
    {
        get { lock (_gate) return _host?.Accounts.Select((a, i) => $"{i + 1}. {a.Label}").ToArray() ?? []; }
    }

    internal int ActiveIndex
    {
        get { lock (_gate) return _session is null ? -1 : Array.FindIndex(_host!.Accounts, a => a.ClientId == _session.Client); }
    }

    internal bool IsSignedIn { get { lock (_gate) return _session != null; } }
    internal bool FirstPlanUse { get; private set; }

    private void Save(Host host)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        string temporary = _file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(host), null, DataProtectionScope.CurrentUser));
            File.Move(temporary, _file, overwrite: true);
            _host = host;
        }
        finally { File.Delete(temporary); }
    }

    internal async Task SignInAsync(int accountIndex, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = attempt.Token;
        try
        {
            Host host;
            lock (_gate)
            {
                if (_disposed || _pending != null || _session != null)
                    throw new CloudException(CloudFailure.Busy, "Завершите предыдущий вход в ChatGPT.");
                host = _host ?? throw LoginError("Не удалось прочитать регистрации ChatGPT в профиле Windows.");
                _pending = attempt;
                // Сохраняем идентификатор установки до самого первого открытия браузера.
                if (!File.Exists(_file)) Save(host);
            }

            var account = accountIndex == -1 ? null : host.Accounts[accountIndex];
            var login = await AuthorizeAsync(host.Id, account, ct).ConfigureAwait(false);
            using var response = await ExchangeAsync(new()
            {
                ["grant_type"] = "authorization_code", ["client_id"] = login.ClientId,
                ["code"] = login.Code, ["redirect_uri"] = login.Redirect, ["code_verifier"] = login.Verifier
            }, ct).ConfigureAwait(false);
            var data = response.RootElement;
            var identity = await ValidateIdentityAsync(Required(data, "id_token"), login.ClientId,
                login.Nonce, ct).ConfigureAwait(false);
            var existing = host.Accounts.FirstOrDefault(a => a.ClientId == login.ClientId);
            if (existing != null && identity.Subject != existing.Subject) throw LoginError();

            bool allowed = HasGrant(data);
            var updated = new Account(login.ClientId, identity.Subject, identity.Label, allowed);
            var accounts = existing == null ? [.. host.Accounts, updated] :
                host.Accounts.Select(a => a == existing ? updated : a).ToArray();
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (_pending != attempt) throw new OperationCanceledException();
                Save(host with { Accounts = accounts });
                if (!allowed) throw NoGrant();
                _session = Tokens(data, login.ClientId);
                FirstPlanUse = existing?.HasGrant != true;
            }
        }
        catch (CloudException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested || ct.IsCancellationRequested && _pending != attempt)
        { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { throw LoginError("Время входа в ChatGPT истекло. Попробуйте ещё раз."); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw Offline(); }
        catch (Exception) { throw LoginError(); }
        finally
        {
            lock (_gate) if (_pending == attempt) _pending = null;
        }
    }

    internal async Task<string> AccessTokenAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task<Session> refresh;
        lock (_gate)
        {
            var current = _session ?? throw LoginError("Сначала войдите в ChatGPT.");
            if (current.Expires > DateTimeOffset.UtcNow.AddSeconds(60)) return current.Access;
            // Запросы перевода могут отменяться по смене кадра. Обновление вращаемого токена
            // заканчиваем один раз на весь сеанс, независимо от срока жизни отдельной реплики.
            if (_renewal is not { IsCompleted: false }) _renewal = RefreshAsync(current);
            refresh = _renewal;
        }
        var fresh = await refresh.WaitAsync(token).ConfigureAwait(false);
        lock (_gate) return _session == fresh ? fresh.Access : throw LoginError();
    }

    private async Task<Session> RefreshAsync(Session current)
    {
        try
        {
            if (current.Refresh == null) throw LoginError("Сеанс истёк. Войдите в ChatGPT снова.");
            using var response = await ExchangeAsync(new()
            {
                ["grant_type"] = "refresh_token", ["client_id"] = current.Client, ["refresh_token"] = current.Refresh
            }, CancellationToken.None).ConfigureAwait(false);
            var data = response.RootElement;
            if (data.TryGetProperty("scope", out _) && !HasGrant(data)) throw NoGrant();
            var fresh = Tokens(data, current.Client, current.Refresh);
            lock (_gate) if (_session == current) _session = fresh;
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw Offline(); }
        catch (Exception ex)
        {
            var error = ex as CloudException ?? LoginError();
            lock (_gate) if (_session == current && error.Kind == CloudFailure.SignIn) _session = null;
            throw error;
        }
    }

    private async Task<JsonDocument> ExchangeAsync(Dictionary<string, string> form, CancellationToken token)
    {
        form["resource"] = Resource;
        using var body = new FormUrlEncodedContent(form);
        using var result = await _http.PostAsync(TokenEndpoint, body, token).ConfigureAwait(false);
        if (result.StatusCode == HttpStatusCode.Forbidden)
            throw new CloudException(CloudFailure.Region, "Доступ к ChatGPT ограничен для этого аккаунта или региона.");
        if ((int)result.StatusCode >= 500 || result.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout)
            throw Offline();
        if (result.StatusCode != HttpStatusCode.OK) throw LoginError("Войдите в ChatGPT заново.");
        return JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), Strict);
    }

    private static Session Tokens(JsonElement data, string client, string? previousRefresh = null)
    {
        if (!string.Equals(Required(data, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw LoginError();
        int seconds = data.GetProperty("expires_in").GetInt32();
        if (seconds <= 0) throw LoginError();
        // Только отсутствие поля при обновлении означает, что прежний токен остаётся в силе.
        string? refresh = previousRefresh;
        if (data.TryGetProperty("refresh_token", out var replacement))
        {
            if (replacement.ValueKind != JsonValueKind.String) throw LoginError();
            refresh = replacement.GetString();
            if (string.IsNullOrWhiteSpace(refresh)) throw LoginError();
        }
        return new(client, Required(data, "access_token"), refresh, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Optional(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) ? value.GetString() : null;
    private static string Required(JsonElement json, string key) =>
        Optional(json, key) is { Length: > 0 } value ? value : throw LoginError();
    private static bool HasGrant(JsonElement data) => Optional(data, "scope")?.Split(' ').Contains(Permission) == true;
    private static CloudException LoginError(string message = "Не удалось подтвердить вход в ChatGPT.") =>
        new(CloudFailure.SignIn, message);
    private static CloudException NoGrant() => LoginError("Вход выполнен без доступа к тарифу. Войдите снова и разрешите его использование.");
    private static CloudException Offline() => new(CloudFailure.Offline, "Связь с ChatGPT временно недоступна.");

    internal Task<bool> SignOutAsync()
    {
        lock (_gate)
        {
            var old = _session;
            var renewal = _renewal;
            _session = null;
            _renewal = null;
            _pending?.Cancel();
            _pending = null;
            return RevokeAsync(old, renewal);
        }
    }

    private async Task<bool> RevokeAsync(Session? old, Task<Session>? renewal)
    {
        if (old == null) return true;
        if (renewal != null)
        {
            try { old = await renewal.ConfigureAwait(false); }
            catch (Exception) { /* Попробуем отозвать последний известный токен. */ }
        }
        if (old.Refresh == null) return true;
        for (int i = 0; i < 2; i++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = old.Client, ["token"] = old.Refresh, ["token_type_hint"] = "refresh_token"
                });
                using var response = await _http.PostAsync(Issuer + "/api/accounts/oauth/revoke",
                    form, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK) return true;
                if ((int)response.StatusCode < 500) return false;
            }
            catch (Exception) { }
            if (i == 0) await Task.Delay(350).ConfigureAwait(false);
        }
        return false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending?.Cancel();
            _pending = null;
            _session = null;
            _renewal = null;
        }
        _http.Dispose();
    }
}
