using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class ChatGptSignInTests
{
    private const string HostUuid = "788a4cc1-0da3-4f5e-b295-c4657033deb5";
    private const string HostId = "urn:uuid:" + HostUuid;

    [Theory]
    [InlineData(true, HostId)]
    [InlineData(true, HostUuid)]
    [InlineData(false, HostId)]
    public async Task DynamicRegistrationValidatesTheCallbackIdentityAndGrantedScopes(bool grant, string storedHostId)
    {
        using var key = RSA.Create(2048);
        using var provider = new FakeIdentityProvider(key, grant);
        using var http = new HttpClient(provider);
        using var browser = new HttpClient();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var signIn = new ChatGptSignIn(http, storedHostId);
        var authorization = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ChatGptSession> exchange = signIn.SignInAsync(uri => authorization.SetResult(uri), null, deadline.Token);
        var address = await authorization.Task.WaitAsync(deadline.Token);
        var query = QueryHelpers.ParseQuery(address.Query);
        provider.Nonce = query["nonce"].ToString();
        provider.Challenge = query["code_challenge"].ToString();

        Assert.Equal("auth.openai.com", address.Host);
        Assert.Equal("dynamic_agent_client", query["client_id"].ToString());
        Assert.Equal(HostId, query["ext_agent_host_id"].ToString());
        Assert.Equal("OpenChute", query["agent_name_hint"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.Equal("https://api.openai.com/v1", query["resource"].ToString());
        var redirect = new Uri(query["redirect_uri"].ToString());
        Assert.Equal("127.0.0.1", redirect.Host);
        Assert.Equal("/auth/callback", redirect.AbsolutePath);

        using var invalid = await browser.GetAsync(QueryHelpers.AddQueryString(redirect.AbsoluteUri,
            new Dictionary<string, string?> { ["state"] = "unrelated", ["code"] = "invalid-code" }), deadline.Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(0, provider.Exchanges);

        using var valid = await browser.GetAsync(QueryHelpers.AddQueryString(redirect.AbsoluteUri,
            new Dictionary<string, string?>
            {
                ["state"] = query["state"].ToString(), ["code"] = "unit-test-code", ["client_id"] = "app_unit"
            }), deadline.Token);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var session = await exchange;
        Assert.Equal("app_unit", session.ClientId);
        Assert.Equal("test-subject", session.Subject);
        Assert.Equal(grant, session.CanUsePlan);
        Assert.Equal("initial-refresh", session.RefreshToken);
        Assert.Equal(1, provider.Exchanges);

        var refreshed = await signIn.RefreshAsync(session, deadline.Token);
        Assert.Equal("rotated-refresh", refreshed.RefreshToken);
        Assert.Equal("renewed-access", refreshed.AccessToken);
        Assert.Equal(grant, refreshed.CanUsePlan);
        Assert.True(await signIn.RevokeAsync(refreshed, deadline.Token));
        Assert.Equal(1, provider.Revocations);
    }

    private sealed class FakeIdentityProvider(RSA key, bool grant) : HttpMessageHandler
    {
        public string Nonce { get; set; } = "";
        public string Challenge { get; set; } = "";
        public int Exchanges { get; private set; }
        public int Revocations { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            const string issuer = "https://auth.openai.com";
            Assert.Equal("auth.openai.com", request.RequestUri!.Host);
            switch (request.RequestUri.AbsolutePath)
            {
                case "/.well-known/openid-configuration":
                    return Json(new { issuer, jwks_uri = issuer + "/jwks", revocation_endpoint = issuer + "/revoke" });
                case "/jwks":
                    var parameters = key.ExportParameters(false);
                    return Json(new
                    {
                        keys = new[] { new { kty = "RSA", kid = "test", alg = "RS256", use = "sig",
                            n = WebEncoders.Base64UrlEncode(parameters.Modulus!),
                            e = WebEncoders.Base64UrlEncode(parameters.Exponent!) } }
                    });
                case "/revoke":
                    string revocation = await request.Content!.ReadAsStringAsync(cancellationToken);
                    Assert.Contains("rotated-refresh", revocation);
                    Revocations++;
                    return new(HttpStatusCode.OK);
                case "/api/accounts/oauth/token":
                    var form = QueryHelpers.ParseQuery("?" + await request.Content!.ReadAsStringAsync(cancellationToken));
                    Assert.False(form.ContainsKey("client_secret"));
                    Assert.Equal("app_unit", form["client_id"].ToString());
                    if (form["grant_type"] == "refresh_token")
                    {
                        Assert.Equal("initial-refresh", form["refresh_token"].ToString());
                        return Json(new { access_token = "renewed-access", refresh_token = "rotated-refresh", expires_in = 3600 });
                    }

                    Exchanges++;
                    Assert.Equal("unit-test-code", form["code"].ToString());
                    Assert.Equal(Challenge, WebEncoders.Base64UrlEncode(SHA256.HashData(
                        Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))));
                    string jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                    {
                        Issuer = issuer, Audience = "app_unit", Expires = DateTime.UtcNow.AddHours(1),
                        Claims = new Dictionary<string, object>
                        {
                            ["sub"] = "test-subject", ["nonce"] = Nonce, ["email"] = "fixture@example.invalid"
                        },
                        SigningCredentials = new SigningCredentials(new RsaSecurityKey(key) { KeyId = "test" },
                            SecurityAlgorithms.RsaSha256)
                    });
                    return Json(new
                    {
                        id_token = jwt, access_token = "initial-access", refresh_token = "initial-refresh", expires_in = 3600,
                        scope = grant ? "openid resource.invoke chatgpt.tokens.use.direct" : "openid"
                    });
                default:
                    throw new InvalidOperationException("Unexpected test request.");
            }
        }

        private static HttpResponseMessage Json(object content) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json")
        };
    }
}
