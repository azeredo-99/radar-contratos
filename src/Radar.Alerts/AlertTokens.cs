using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Radar.Alerts;

public sealed class AlertOptions
{
    /// <summary>Where the web app is served: links in emails point there.</summary>
    public Uri PublicUrl { get; set; } = new("http://localhost:5173");

    /// <summary>Where the API is served, for the one-click unsubscribe link (RFC 8058).</summary>
    public Uri ApiUrl { get; set; } = new("http://localhost:5080");

    public string FromAddress { get; set; } = "alertas@localhost";

    public string FromName { get; set; } = "Radar de Contratos Públicos";

    /// <summary>The key that signs cancel links. At least 32 characters; keep it out of the repository.</summary>
    public string SigningKey { get; set; } = "";

    public string SmtpHost { get; set; } = "localhost";

    public int SmtpPort { get; set; } = 1025;

    /// <summary>StartTls, SslOnConnect or None (only for a local test server).</summary>
    public string SmtpSecurity { get; set; } = "StartTls";

    public string? SmtpUser { get; set; }

    public string? SmtpPassword { get; set; }

    /// <summary>The most contracts listed in one email; the rest are counted and linked.</summary>
    public int MaxContractsPerEmail { get; set; } = 30;

    public int MaxAlertsPerAddress { get; set; } = 20;

    public TimeSpan ConfirmationLifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>A new confirmation email for the same alert is sent at most this often.</summary>
    public TimeSpan ConfirmationResendAfter { get; set; } = TimeSpan.FromMinutes(15);

    public void Validate()
    {
        if (SigningKey.Length < 32)
        {
            throw new InvalidOperationException("Set Alerts:SigningKey to a random value of at least 32 characters.");
        }
    }
}

/// <summary>The two secrets of an alert: a random confirmation token and a signed cancel token.</summary>
public sealed class AlertTokens(AlertOptions options)
{
    public static (string Token, byte[] Hash) NewConfirmation()
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (token, Hash(token));
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>«id.signature»: anyone holding it can see and cancel that one alert, and nothing else.</summary>
    public string Manage(long alertId) =>
        $"{alertId.ToString(CultureInfo.InvariantCulture)}.{Sign(alertId)}";

    public long? ReadManage(string? token)
    {
        if (token is null || token.Split('.') is not [var idText, var signature]
            || !long.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(id));
        var given = Encoding.ASCII.GetBytes(signature);
        return CryptographicOperations.FixedTimeEquals(expected, given) ? id : null;
    }

    private string Sign(long alertId) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.SigningKey), Encoding.UTF8.GetBytes($"manage:{alertId}")));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
