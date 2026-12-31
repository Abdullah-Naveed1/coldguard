using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ColdGuard.Application;
using ColdGuard.Application.Abstractions;
using ColdGuard.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ColdGuard.Infrastructure;

public sealed class SystemClock(TimeProvider time) : IClock
{
    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;
}

/// <summary>
/// PBKDF2 (HMAC-SHA512, 100 000 iterations, random salt) via ASP.NET Core Identity's hasher,
/// which ships with the framework, so we do not invent our own password storage.
/// </summary>
public sealed class IdentityPasswordHasher : IPasswordHasher
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object Dummy = new();

    public string Hash(string password) => Hasher.HashPassword(Dummy, password);

    public bool Verify(string hash, string password)
    {
        try { return Hasher.VerifyHashedPassword(Dummy, hash, password) != PasswordVerificationResult.Failed; }
        catch (FormatException) { return false; }
    }
}

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "coldguard";
    public string Audience { get; set; } = "coldguard-api";
    /// <summary>At least 32 bytes. Never commit a real one: use user-secrets or an environment variable.</summary>
    public string SigningKey { get; set; } = "";
    public int LifetimeMinutes { get; set; } = 60;

    public static class Claims
    {
        public const string Region = "region";
    }
}

public sealed class JwtTokenService(IOptions<JwtOptions> options, IClock clock) : ITokenService
{
    public (string Token, DateTime ExpiresAtUtc) Issue(User user)
    {
        var o = options.Value;
        var now = clock.UtcNow;
        var expires = now.AddMinutes(o.LifetimeMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimTypes.Role, user.Role.ToString())
        };
        if (user.RegionId is { } region) claims.Add(new Claim(JwtOptions.Claims.Region, region.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(o.SigningKey));
        var token = new JwtSecurityToken(o.Issuer, o.Audience, claims, now, expires, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

/// <summary>
/// POSTs an alert event, signed so the receiver can verify it came from us:
/// X-ColdGuard-Signature: sha256=HMAC(secret, "{timestamp}.{body}"). The timestamp in the signature
/// lets receivers reject replays older than a few minutes.
/// </summary>
public sealed class HttpWebhookSender(HttpClient http, IClock clock) : IWebhookSender
{
    public async Task<WebhookSendResult> SendAsync(WebhookSubscription subscription, string eventId, string jsonBody, CancellationToken ct)
    {
        var timestamp = new DateTimeOffset(clock.UtcNow).ToUnixTimeSeconds().ToString();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(subscription.Secret));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{jsonBody}"))).ToLowerInvariant();

        using var request = new HttpRequestMessage(HttpMethod.Post, subscription.Url)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-ColdGuard-Event-Id", eventId);
        request.Headers.Add("X-ColdGuard-Timestamp", timestamp);
        request.Headers.Add("X-ColdGuard-Signature", $"sha256={signature}");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ColdGuard-Webhooks", "1.0"));

        try
        {
            using var response = await http.SendAsync(request, ct);
            return response.IsSuccessStatusCode
                ? new WebhookSendResult(true, (int)response.StatusCode, null)
                : new WebhookSendResult(false, (int)response.StatusCode, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new WebhookSendResult(false, null, ex.Message);
        }
    }
}
