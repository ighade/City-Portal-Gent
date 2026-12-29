using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace ParkingGent.Api.Services.Mailing;

/// <summary>SMTP-instellingen. Zonder <see cref="Host"/> worden er geen mails verstuurd.</summary>
public sealed class MailOptions
{
    public const string SectionName = "Mail";

    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "no-reply@parking.gent";
    public string FromName { get; set; } = "City Portal Gent";

    /// <summary>De pagina in de app waar iemand een nieuw wachtwoord kiest; het token komt als <c>?token=</c> erachter.</summary>
    public string ResetUrl { get; set; } = "http://localhost:5173/reset-password";

    /// <summary>Origins (uit <c>Cors:AllowedOrigins</c>) waarvan de herstellink mag wijzen naar de site waar het verzoek vandaan kwam.</summary>
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>
    /// De herstellink volgt de site waar de aanvraag vandaan kwam (Origin-header), maar alleen als die
    /// op de toegestane lijst staat. Anders zou een aanvaller via een eigen Origin de link naar zijn
    /// site kunnen laten wijzen. Onbekend of niet toegestaan: val terug op <see cref="ResetUrl"/>.
    /// </summary>
    public string BuildResetLink(string? origin, string token)
    {
        var baseUrl = ResetUrl;
        if (Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Scheme is "http" or "https"
            && Uri.TryCreate(ResetUrl, UriKind.Absolute, out var configured))
        {
            var normalized = o.GetLeftPart(UriPartial.Authority);
            var allowed = AllowedOrigins.Append(configured.GetLeftPart(UriPartial.Authority))
                .Any(a => string.Equals(a.TrimEnd('/'), normalized, StringComparison.OrdinalIgnoreCase));
            if (allowed) baseUrl = normalized + configured.AbsolutePath;
        }
        return $"{baseUrl}{(baseUrl.Contains('?') ? '&' : '?')}token={token}";
    }
}

public interface IMailSender
{
    Task SendAsync(string to, string subject, string htmlBody, string textBody, CancellationToken ct, string? unsubscribeUrl = null);
}

public sealed class SmtpMailSender(IOptions<MailOptions> options, ILogger<SmtpMailSender> log) : IMailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, string textBody, CancellationToken ct, string? unsubscribeUrl = null)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Host))
        {
            log.LogWarning("Mail:Host is niet ingesteld; mail '{Subject}' is niet verstuurd.", subject);
            return;
        }

        using var message = new MailMessage { From = new MailAddress(o.From, o.FromName), Subject = subject };
        message.To.Add(to);
        if (unsubscribeUrl is not null)
        {
            // Zo tonen mailclients zelf een uitschrijfknop.
            message.Headers.Add("List-Unsubscribe", $"<{unsubscribeUrl}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(textBody, null, "text/plain"));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));

        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl, Timeout = 15_000 };
        if (!string.IsNullOrEmpty(o.User)) client.Credentials = new NetworkCredential(o.User, o.Password);

        try
        {
            await client.SendMailAsync(message, ct);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException)
        {
            log.LogError(ex, "Mail '{Subject}' versturen mislukt.", subject);
        }
    }
}
