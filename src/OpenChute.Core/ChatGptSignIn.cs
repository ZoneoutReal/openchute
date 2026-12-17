using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace OpenChute.Core;

public sealed record ChatGptSession(
    string ClientId, string Subject, string Email, string AccessToken, string RefreshToken,
    string IdToken, string Scopes, DateTimeOffset ExpiresAt)
{
    public bool CanUsePlan => Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Contains("chatgpt.tokens.use.direct", StringComparer.Ordinal);
}

public sealed class ChatGptSignIn(HttpClient client, string hostId)
{
    private const string Issuer = "https://auth.openai.com";
    private const string AuthorizeUrl = Issuer + "/api/accounts/authorize";
    private const string TokenUrl = Issuer + "/api/accounts/oauth/token";
    private const string Resource = "https://api.openai.com/v1";
    private const string CallbackPath = "/auth/callback";
    private readonly ConfigurationManager<OpenIdConnectConfiguration> configuration = new(
        Issuer + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(),
        new HttpDocumentRetriever(client));

    public async Task<ChatGptSession> SignInAsync(Action<Uri> openBrowser, ChatGptSession? previous, CancellationToken token)
    {
        var state = RandomValue();
        var nonce = RandomValue();
        var verifier = RandomValue();
        var callback = new TaskCompletionSource<(string Code, string ClientId)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestLineSize = 8192;
        });

        await using var app = builder.Build();
        app.MapGet(CallbackPath, (HttpContext context) =>
        {
            var query = context.Request.Query;
            if (!StateMatches(state, query["state"].ToString()))
                return Results.BadRequest("This callback does not belong to the current OpenChute sign-in.");

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (query.ContainsKey("error"))
            {
                callback.TrySetException(new ProviderException("ChatGPT sign-in was declined or canceled."));
                return Results.Text("Sign-in was canceled. You can return to OpenChute.");
            }

            string code = query["code"].ToString();
            string returnedClient = query["client_id"].ToString();
            string clientId = previous?.ClientId ?? returnedClient;
            if (code.Length is < 1 or > 4096 || !ValidClientId(clientId) ||
                (returnedClient.Length > 0 && returnedClient != clientId))
                return Results.BadRequest("The authorization callback was incomplete.");

            if (!callback.TrySetResult((code, clientId)))
                return Results.BadRequest("This sign-in callback was already handled.");

            return Results.Text("Browser sign-in is complete. Return to OpenChute to finish connecting.");
        });

        await app.StartAsync(token);
        string redirect = app.Urls.Single() + CallbackPath;
        // Early preview installations saved the UUID without its URI prefix.
        string authorizationHostId = Guid.TryParseExact(hostId, "D", out var legacyHost) ? $"urn:uuid:{legacyHost:D}" : hostId;
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = previous?.ClientId ?? "dynamic_agent_client",
            ["ext_agent_host_id"] = authorizationHostId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirect,
            ["scope"] = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
            ["resource"] = Resource,
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        if (previous is null)
            parameters["agent_name_hint"] = "OpenChute";

        openBrowser(new Uri(QueryHelpers.AddQueryString(AuthorizeUrl, parameters)));
        var authorization = await callback.Task.WaitAsync(token);

        using var result = await ExchangeAsync(new()
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = authorization.ClientId,
            ["code"] = authorization.Code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect,
            ["resource"] = Resource
        }, token);
        string idToken = Required(result.RootElement, "id_token");
        var identity = await ValidateIdentityAsync(idToken, authorization.ClientId, nonce, token);
        if (previous is not null && identity.Subject != previous.Subject)
            throw new ProviderException("This sign-in returned a different ChatGPT account.");

        return ReadSession(result.RootElement, authorization.ClientId, identity.Subject, identity.Email, idToken);
    }

    public async Task<ChatGptSession> RefreshAsync(ChatGptSession previous, CancellationToken token)
    {
        using var result = await ExchangeAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = previous.ClientId,
            ["refresh_token"] = previous.RefreshToken, ["resource"] = Resource
        }, token);
        var json = result.RootElement;
        string idToken = previous.IdToken;
        string email = previous.Email;
        if (json.TryGetProperty("id_token", out var idTokenValue) && idTokenValue.GetString() is { Length: > 0 } nextId)
        {
            var identity = await ValidateIdentityAsync(nextId, previous.ClientId, null, token);
            if (identity.Subject != previous.Subject)
                throw new ProviderException("The refreshed connection returned a different ChatGPT account.");
            idToken = nextId;
            email = identity.Email;
        }

        return ReadSession(json, previous.ClientId, previous.Subject, email, idToken, previous);
    }

    public async Task<bool> RevokeAsync(ChatGptSession profile, CancellationToken token)
    {
        var config = await configuration.GetConfigurationAsync(token);
        string? endpoint = config.RevocationEndpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host != "auth.openai.com")
            return false;

        using var payload = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = profile.RefreshToken,
            ["token_type_hint"] = "refresh_token",
            ["client_id"] = profile.ClientId
        });
        using var response = await client.PostAsync(uri, payload, token);
        return response.IsSuccessStatusCode;
    }

    private async Task<JsonDocument> ExchangeAsync(Dictionary<string, string> values, CancellationToken token)
    {
        using var payload = new FormUrlEncodedContent(values);
        using var response = await client.PostAsync(TokenUrl, payload, token);
        if (!response.IsSuccessStatusCode)
        {
            // Provider error bodies can contain request data. Keep the user-facing error generic.
            throw new ProviderException(response.StatusCode == HttpStatusCode.BadRequest
                ? "This ChatGPT authorization expired or was revoked. Sign in again."
                : "ChatGPT sign-in is temporarily unavailable. Try again.", response.StatusCode);
        }
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
    }

    private async Task<(string Subject, string Email)> ValidateIdentityAsync(
        string idToken, string clientId, string? nonce, CancellationToken token)
    {
        var config = await configuration.GetConfigurationAsync(token);
        var handler = new JsonWebTokenHandler();
        var validated = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = clientId,
            IssuerSigningKeys = config.SigningKeys,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true
        });
        if (!validated.IsValid || validated.SecurityToken is not JsonWebToken identity ||
            string.IsNullOrWhiteSpace(identity.Subject) ||
            (nonce is not null && (!identity.TryGetPayloadValue<string>("nonce", out var claim) || !StateMatches(nonce, claim))))
            throw new ProviderException("OpenChute could not verify the ChatGPT sign-in.");

        return (identity.Subject, identity.TryGetPayloadValue<string>("email", out var email) ? email : "");
    }

    private static ChatGptSession ReadSession(JsonElement json, string clientId, string subject, string email,
        string idToken, ChatGptSession? previous = null)
    {
        string scopes = json.TryGetProperty("scope", out var scope) ? scope.GetString() ?? "" : previous?.Scopes ?? "";
        string refresh = json.TryGetProperty("refresh_token", out var refreshValue)
            ? refreshValue.GetString() ?? "" : previous?.RefreshToken ?? "";
        int seconds = json.GetProperty("expires_in").GetInt32();
        if (seconds <= 0)
            throw new ProviderException("ChatGPT returned an expired credential.");
        return new(clientId, subject, email, Required(json, "access_token"), refresh, idToken, scopes,
            DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string Required(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } text
            ? text : throw new ProviderException("ChatGPT returned an incomplete credential.");

    internal static bool StateMatches(string expected, string? received) => received is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(received));

    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    private static bool ValidClientId(string value) => value.Length is > 0 and <= 256 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
}
