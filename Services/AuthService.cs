using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using StepScripts.Data;

namespace StepScripts.Services;

public sealed class AuthService
{
    public const string CookieName = "stepscripts_admin";
    private readonly Database _db;
    private readonly ConcurrentDictionary<string, (int Failures, DateTime WindowStart)> _rateLimits = new();

    public AuthService(Database db)
    {
        _db = db;
    }

    public string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return $"v1${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 3 || parts[0] != "v1") return false;
        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    public bool IsRateLimited(string ip)
    {
        if (_rateLimits.TryGetValue(ip, out var entry))
        {
            if (DateTime.UtcNow - entry.WindowStart > TimeSpan.FromMinutes(10))
            {
                _rateLimits.TryRemove(ip, out _);
                return false;
            }
            return entry.Failures >= 8;
        }
        return false;
    }

    public void RecordLoginFailure(string ip)
    {
        _rateLimits.AddOrUpdate(
            ip,
            _ => (1, DateTime.UtcNow),
            (_, prev) => DateTime.UtcNow - prev.WindowStart > TimeSpan.FromMinutes(10)
                ? (1, DateTime.UtcNow)
                : (prev.Failures + 1, prev.WindowStart));
    }

    public void ClearLoginFailures(string ip) => _rateLimits.TryRemove(ip, out _);

    public async Task<(string CookieValue, string CsrfToken)> CreateSessionAsync(string username, CancellationToken ct = default)
    {
        var secret = await _db.GetCookieSecretAsync(ct);
        var expires = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var payload = $"{username}|{expires}|{csrf}";
        var payloadB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
        var sig = ComputeHmac(payloadB64, secret);
        return ($"{payloadB64}.{sig}", csrf);
    }

    public async Task<(bool IsAuthenticated, string Username, string CsrfToken)> ValidateRequestAsync(HttpContext ctx, CancellationToken ct = default)
    {
        if (!ctx.Request.Cookies.TryGetValue(CookieName, out var token) || string.IsNullOrWhiteSpace(token))
            return (false, string.Empty, string.Empty);

        var dotIdx = token.IndexOf('.');
        if (dotIdx <= 0) return (false, string.Empty, string.Empty);

        var payloadB64 = token[..dotIdx];
        var sigB64 = token[(dotIdx + 1)..];

        var secret = await _db.GetCookieSecretAsync(ct);
        var expectedSig = ComputeHmac(payloadB64, secret);

        var sigBytes = Encoding.UTF8.GetBytes(sigB64);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSig);
        if (sigBytes.Length != expectedBytes.Length || !CryptographicOperations.FixedTimeEquals(sigBytes, expectedBytes))
            return (false, string.Empty, string.Empty);

        try
        {
            var payload = Encoding.UTF8.GetString(Convert.FromBase64String(payloadB64));
            var parts = payload.Split('|');
            if (parts.Length != 3) return (false, string.Empty, string.Empty);
            if (!long.TryParse(parts[1], out var exp) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp)
                return (false, string.Empty, string.Empty);
            return (true, parts[0], parts[2]);
        }
        catch
        {
            return (false, string.Empty, string.Empty);
        }
    }

    public void SetAuthCookie(HttpContext ctx, string cookieValue)
    {
        ctx.Response.Cookies.Append(CookieName, cookieValue, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = ctx.Request.IsHttps,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });
    }

    public void ClearAuthCookie(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }

    private static string ComputeHmac(string data, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
        return Convert.ToBase64String(hash);
    }
}

