using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.Test.Infrastructure;

// Stands in for the monolith's IdentityServer: signs RS256 tokens and publishes the matching JWKS.
public sealed class TestTokenIssuer : IDisposable
{
    public const string Audience = "booking-modular-monolith";
    private const string KeyId = "gateway-test-key";

    private readonly RSA _rsa = RSA.Create(2048);

    public TestTokenIssuer(string issuer)
    {
        Issuer = issuer;
        var publicKey = new RsaSecurityKey(_rsa.ExportParameters(false)) { KeyId = KeyId };
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        JwksJson = JsonSerializer.Serialize(
            new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "RSA",
                        use = "sig",
                        alg = SecurityAlgorithms.RsaSha256,
                        kid = KeyId,
                        n = jwk.N,
                        e = jwk.E,
                    },
                },
            }
        );
    }

    public string Issuer { get; }

    public string JwksJson { get; }

    public string CreateToken(string subject = "test-user", string[]? scopes = null, string? issuer = null)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(_rsa) { KeyId = KeyId },
                SecurityAlgorithms.RsaSha256
            ),
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["scope"] = scopes ?? [Audience] },
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public void Dispose() => _rsa.Dispose();
}
