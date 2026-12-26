using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Radar.Alerts;

public interface IAlertMailer
{
    Task SendAsync(AlertMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Sends through any SMTP server, so the email service can be chosen (or changed) in configuration.
/// In development the server is Mailpit, from docker-compose.yml, which keeps every email and sends none.
/// </summary>
public sealed class SmtpAlertMailer(AlertOptions options) : IAlertMailer
{
    public async Task SendAsync(AlertMessage message, CancellationToken cancellationToken)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(options.FromName, options.FromAddress));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        if (message.OneClickUnsubscribe is { } unsubscribe)
        {
            // RFC 8058: mail apps show an unsubscribe button that cancels the alert in one step.
            mime.Headers.Add("List-Unsubscribe", $"<{unsubscribe.AbsoluteUri}>");
            mime.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }

        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();

        using var client = new SmtpClient();
        var security = Enum.Parse<SecureSocketOptions>(options.SmtpSecurity, ignoreCase: true);
        await client.ConnectAsync(options.SmtpHost, options.SmtpPort, security, cancellationToken);
        if (!string.IsNullOrEmpty(options.SmtpUser))
        {
            await client.AuthenticateAsync(options.SmtpUser, options.SmtpPassword ?? "", cancellationToken);
        }

        await client.SendAsync(new SendRequest(mime), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }

    /// <summary>A check on the address's form only; whether it exists is shown by the confirmation.</summary>
    public static string? Normalise(string? email)
    {
        var trimmed = email?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 254 || trimmed.Any(char.IsWhiteSpace)
            || !MailboxAddress.TryParse(trimmed, out var address) || !string.IsNullOrEmpty(address.Name)
            || address.Address != trimmed || address.Address.IndexOf('@') is <= 0 || address.Domain is null || !address.Domain.Contains('.'))
        {
            return null;
        }

        // The domain is not case-sensitive; the part before @ may be, so it is kept as typed.
        return $"{address.LocalPart}@{address.Domain.ToLowerInvariant()}";
    }
}
