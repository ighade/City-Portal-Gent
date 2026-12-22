using System.Net;

namespace ParkingGent.Api.Services;

/// <summary>
/// De mails dragen de kleuren van de site (tokens.css): indigo accent, lichtgrijze achtergrond,
/// witte kaart met een dunne lijn. Mailclients negeren stylesheets, dus alles staat inline in tabellen.
/// </summary>
public static class MailTemplates
{
    public static (string Subject, string Html, string Text) PasswordReset(string username, string link, TimeSpan lifetime)
    {
        var hours = (int)lifetime.TotalHours;
        var validity = hours == 1 ? "1 uur" : $"{hours} uur";
        var name = WebUtility.HtmlEncode(username);
        var href = WebUtility.HtmlEncode(link);

        var body = $"""
            <h1 style="margin:0 0 12px;font-size:22px;line-height:1.3;color:#101828;">Nieuw wachtwoord kiezen</h1>
            <p style="margin:0 0 12px;font-size:15px;line-height:1.6;color:#475467;">Hallo {name},</p>
            <p style="margin:0 0 24px;font-size:15px;line-height:1.6;color:#475467;">Je vroeg een nieuw wachtwoord aan voor je City Portal Gent-account. Klik op de knop om er een te kiezen. De link is {validity} geldig en werkt maar één keer.</p>
            <table role="presentation" cellpadding="0" cellspacing="0" style="margin:0 0 24px;"><tr><td style="border-radius:8px;background:#4f46e5;">
              <a href="{href}" style="display:inline-block;padding:12px 24px;font-size:15px;font-weight:600;color:#ffffff;text-decoration:none;border-radius:8px;">Wachtwoord kiezen</a>
            </td></tr></table>
            <p style="margin:0 0 8px;font-size:13px;line-height:1.5;color:#667085;">Werkt de knop niet? Kopieer dan deze link in je browser:</p>
            <p style="margin:0 0 24px;font-size:13px;line-height:1.5;word-break:break-all;"><a href="{href}" style="color:#4338ca;">{href}</a></p>
            <p style="margin:0;padding-top:16px;border-top:1px solid #e4e7ec;font-size:13px;line-height:1.5;color:#667085;">Heb je dit niet aangevraagd? Dan hoef je niets te doen. Je wachtwoord blijft zoals het was.</p>
            """;

        var html = $"""
            <!DOCTYPE html>
            <html lang="nl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Wachtwoord herstellen</title></head>
            <body style="margin:0;padding:0;background:#f7f8fa;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f7f8fa;"><tr><td align="center" style="padding:32px 16px;">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;font-family:-apple-system,'Segoe UI',Inter,Roboto,Helvetica,Arial,sans-serif;">
                <tr><td style="padding:0 4px 16px;font-size:18px;font-weight:700;color:#4f46e5;">City Portal Gent</td></tr>
                <tr><td style="height:4px;line-height:4px;font-size:0;background:#4f46e5;background-image:linear-gradient(120deg,#4f46e5 0%,#2a78d6 55%,#1baf7a 100%);border-radius:12px 12px 0 0;">&nbsp;</td></tr>
                <tr><td style="padding:32px;background:#ffffff;border:1px solid #e4e7ec;border-top:0;border-radius:0 0 12px 12px;">
                  {body}
                </td></tr>
                <tr><td style="padding:16px 4px;font-size:12px;line-height:1.5;color:#667085;text-align:center;">Je krijgt deze mail omdat dit adres bij een City Portal Gent-account hoort.</td></tr>
              </table>
            </td></tr></table>
            </body></html>
            """;

        var text = $"Hallo {username},\n\nJe vroeg een nieuw wachtwoord aan voor je City Portal Gent-account. Kies het via deze link ({validity} geldig, één keer te gebruiken):\n{link}\n\nHeb je dit niet aangevraagd? Dan hoef je niets te doen.";
        return ("Wachtwoord herstellen", html, text);
    }
}
