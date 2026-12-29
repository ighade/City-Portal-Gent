using System.Globalization;
using System.Net;
using System.Text;

namespace ParkingGent.Api.Services.Mailing;

/// <summary>
/// De mails dragen de kleuren van de site (tokens.css): indigo accent, lichtgrijze achtergrond,
/// witte kaart met een dunne lijn. Mailclients negeren stylesheets, dus alles staat inline in tabellen.
/// </summary>
public static class MailTemplates
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-BE");
    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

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

        var html = Layout("Wachtwoord herstellen", body, "Je krijgt deze mail omdat dit adres bij een City Portal Gent-account hoort.");

        var text = $"Hallo {username},\n\nJe vroeg een nieuw wachtwoord aan voor je City Portal Gent-account. Kies het via deze link ({validity} geldig, één keer te gebruiken):\n{link}\n\nHeb je dit niet aangevraagd? Dan hoef je niets te doen.";
        return ("Wachtwoord herstellen", html, text);
    }

    public static (string Subject, string Html, string Text) EventTips(
        string username, IReadOnlyList<RankedEvent> events, bool personal, string site, string unsubscribeUrl)
    {
        var title = personal ? "Ik denk dat je deze evenementen leuk vindt" : "Misschien vind je deze evenementen leuk";
        var intro = personal
            ? "Op basis van wat je interessant vond, staan de beste matches bovenaan."
            : "Dit is nu populair. Klik bij een evenement op \"Geïnteresseerd\", dan stem ik de volgende mail op je smaak af.";

        var cards = new StringBuilder();
        var lines = new StringBuilder();
        foreach (var (e, matches) in events)
        {
            var url = $"{site}/events/{Uri.EscapeDataString(e.Id)}";
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.StartsAtUtc!.Value, DateTimeKind.Utc), Brussels);
            var when = local.ToString("dddd d MMMM 'om' HH:mm", Dutch);
            var where = e.Place is { } place ? $" · {place.Name}" : "";
            var why = matches.Count > 0 ? "Omdat je van " + string.Join(", ", matches.Select(t => t.Replace('-', ' '))) + " houdt" : "";

            cards.Append($"""
                <div style="padding:16px 0;border-top:1px solid #e4e7ec;">
                  <a href="{WebUtility.HtmlEncode(url)}" style="font-size:16px;font-weight:600;color:#4338ca;text-decoration:none;">{WebUtility.HtmlEncode(e.Name)}</a>
                  <p style="margin:4px 0 0;font-size:14px;line-height:1.5;color:#475467;">{WebUtility.HtmlEncode(when + where)}</p>
                  <p style="margin:4px 0 0;font-size:13px;line-height:1.5;color:#1baf7a;">{WebUtility.HtmlEncode(why)}</p>
                </div>
                """);
            lines.Append($"\n- {e.Name}\n  {when}{where}\n{(why.Length > 0 ? $"  {why}\n" : "")}  {url}\n");
        }

        var body = $"""
            <h1 style="margin:0 0 12px;font-size:22px;line-height:1.3;color:#101828;">{title}</h1>
            <p style="margin:0 0 12px;font-size:15px;line-height:1.6;color:#475467;">Hallo {WebUtility.HtmlEncode(username)},</p>
            <p style="margin:0 0 16px;font-size:15px;line-height:1.6;color:#475467;">{WebUtility.HtmlEncode(intro)}</p>
            {cards}
            """;
        var footer = $"""Je krijgt deze mail elke dinsdag omdat je evenemententips aanzette. <a href="{WebUtility.HtmlEncode(unsubscribeUrl)}" style="color:#4338ca;">Uitschrijven</a>""";
        var text = $"{title}\n\nHallo {username},\n\n{intro}\n{lines}\nUitschrijven: {unsubscribeUrl}";
        return (title, Layout(title, body, footer), text);
    }

    private static string Layout(string title, string body, string footer) => $"""
            <!DOCTYPE html>
            <html lang="nl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{title}</title></head>
            <body style="margin:0;padding:0;background:#f7f8fa;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f7f8fa;"><tr><td align="center" style="padding:32px 16px;">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;font-family:-apple-system,'Segoe UI',Inter,Roboto,Helvetica,Arial,sans-serif;">
                <tr><td style="padding:0 4px 16px;font-size:18px;font-weight:700;color:#4f46e5;">City Portal Gent</td></tr>
                <tr><td style="height:4px;line-height:4px;font-size:0;background:#4f46e5;background-image:linear-gradient(120deg,#4f46e5 0%,#2a78d6 55%,#1baf7a 100%);border-radius:12px 12px 0 0;">&nbsp;</td></tr>
                <tr><td style="padding:32px;background:#ffffff;border:1px solid #e4e7ec;border-top:0;border-radius:0 0 12px 12px;">
                  {body}
                </td></tr>
                <tr><td style="padding:16px 4px;font-size:12px;line-height:1.5;color:#667085;text-align:center;">{footer}</td></tr>
              </table>
            </td></tr></table>
            </body></html>
            """;
}
