using System.Buffers.Text;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace LiveScreenTranslator.Cloud;

internal sealed partial class ChatGptAuth
{
    private sealed class Login(string client, string code, string redirect, string verifier, string nonce)
    {
        internal readonly string ClientId = client, Code = code, Redirect = redirect, Verifier = verifier, Nonce = nonce;
    }

    private static string RandomText() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private async Task<Login> AuthorizeAsync(string hostId, Account? account, CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        listener.Start();
        string redirect = $"http://{listener.LocalEndpoint}/auth/callback";
        string state = RandomText(), nonce = RandomText(), verifier = RandomText();
        var query = new Dictionary<string, string>
        {
            ["client_id"] = account?.ClientId ?? Registration, ["ext_agent_host_id"] = hostId,
            ["response_type"] = "code", ["resource"] = Resource, ["redirect_uri"] = redirect,
            ["scope"] = $"openid profile email offline_access resource.invoke {Permission}",
            ["state"] = state, ["nonce"] = nonce, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        if (account == null) query["agent_name_hint"] = "LiveScreenTranslator";
        else if (!account.HasGrant) query["prompt"] = "consent";
        string parameters = string.Join("&", query.Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value)));
        token.ThrowIfCancellationRequested();
        _openBrowser(new Uri(Issuer + "/api/accounts/authorize?" + parameters));

        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            string? request;
            try
            {
                request = await ReadQueryAsync(connection.GetStream(), listener.LocalEndpoint.ToString()!,
                    deadline.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                continue;
            }

            // Не завершаем попытку из-за посторонних запросов браузера к localhost.
            if (request == null) continue;
            var args = HttpUtility.ParseQueryString(request);
            if (args["state"] != state) continue;
            string? client = args["client_id"] ?? account?.ClientId;
            string? code = args["code"];
            bool valid = args["error"] == null && (args["iss"] == null || args["iss"] == Issuer)
                && client is { Length: > 0 } && client != Registration && !client.Contains(',')
                && (account == null || account.ClientId == client) && !string.IsNullOrEmpty(code)
                && args.GetValues("code")?.Length == 1;
            await ReplyAsync(connection.GetStream(), deadline.Token).ConfigureAwait(false);
            if (!valid)
                throw args["error"] == "access_denied"
                    ? LoginError("Доступ к ChatGPT не предоставлен. Перевод останется на ПК.") : LoginError();
            return new(client!, code!, redirect, verifier, nonce);
        }
    }

    // Короткоживущий listener на случайном порту IPv4 loopback, без регистрации URL в HTTP.sys.
    private static async Task<string?> ReadQueryAsync(NetworkStream stream, string host, CancellationToken token)
    {
        byte[] buffer = new byte[16384];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            int end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
            string[] first = lines[0].Split(' ');
            const string path = "/auth/callback?";
            if (first is not ["GET", _, "HTTP/1.1" or "HTTP/1.0"] ||
                !first[1].StartsWith(path, StringComparison.Ordinal) ||
                !lines.Contains("Host: " + host, StringComparer.OrdinalIgnoreCase)) return null;
            return first[1][path.Length..];
        }
        return null;
    }

    private static async Task ReplyAsync(NetworkStream stream, CancellationToken token)
    {
        const string page = "HTTP/1.1 200 OK\r\nConnection: close\r\nCache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n" +
            "Вернитесь в LiveScreenTranslator, чтобы проверить результат входа. Эту вкладку можно закрыть.";
        try { await stream.WriteAsync(Encoding.UTF8.GetBytes(page), token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }

    // Проверяем только ID token. Access token остаётся непрозрачным для приложения.
    private async Task<(string Subject, string Label)> ValidateIdentityAsync(string jwt, string client,
        string nonce, CancellationToken token)
    {
        string[] pieces = jwt.Split('.');
        if (pieces.Length != 3) throw LoginError();
        using var header = JsonDocument.Parse(Base64Url.DecodeFromChars(pieces[0]), Strict);
        if (Required(header.RootElement, "alg") != "RS256" || header.RootElement.TryGetProperty("crit", out _))
            throw LoginError();
        string keyId = Required(header.RootElement, "kid");
        // Источник ключей задан OpenID discovery OpenAI, адреса из заголовка JWT не используем.
        byte[] bytes = await _http.GetByteArrayAsync(Issuer + "/.well-known/jwks.json", token).ConfigureAwait(false);
        using var jwks = JsonDocument.Parse(bytes, Strict);
        var key = jwks.RootElement.GetProperty("keys").EnumerateArray().Single(k => Optional(k, "kid") == keyId);
        if (Required(key, "kty") != "RSA" || Optional(key, "use") is not (null or "sig")
            || Optional(key, "alg") is not (null or "RS256")) throw LoginError();
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = Base64Url.DecodeFromChars(Required(key, "n")),
            Exponent = Base64Url.DecodeFromChars(Required(key, "e"))
        });
        if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(pieces[0] + "." + pieces[1]),
            Base64Url.DecodeFromChars(pieces[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw LoginError();

        using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(pieces[1]), Strict);
        var claims = payload.RootElement;
        var audience = claims.GetProperty("aud");
        bool matches = audience.ValueKind == JsonValueKind.Array
            ? audience.GetArrayLength() == 1 && audience[0].GetString() == client
            : audience.GetString() == client;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!matches || Required(claims, "iss") != Issuer || Required(claims, "nonce") != nonce
            || Optional(claims, "azp") is { } party && party != client
            || claims.GetProperty("exp").GetInt64() <= now
            || claims.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now)
            throw LoginError();
        return (Required(claims, "sub"), Optional(claims, "email") ?? "ChatGPT");
    }
}
