using Microsoft.EntityFrameworkCore;
using ParkingGent.Api.Data;

namespace ParkingGent.Api.Endpoints;

/// <summary>
/// Uitschrijven vanuit de mail, zonder aanmelden: het token in de link is het bewijs. GET toont alleen een knop,
/// omdat mailscanners elke link openen; pas de POST schrijft uit (ook de knop van de mailclient zelf, RFC 8058).
/// </summary>
public static class MailApi
{
    public static void MapMailApi(this WebApplication app)
    {
        app.MapGet("/api/mail/unsubscribe", (string? token) => Page(
            "Uitschrijven", "Wil je geen evenemententips meer per mail?",
            $"""<form method="post" action="?token={Uri.EscapeDataString(token ?? "")}"><button style="padding:12px 24px;border:0;border-radius:8px;background:#4f46e5;color:#fff;font-size:15px;cursor:pointer;">Uitschrijven</button></form>"""));

        app.MapPost("/api/mail/unsubscribe", async (AppDbContext db, string? token, CancellationToken ct) =>
        {
            var found = !string.IsNullOrEmpty(token) && await db.FriendUsers.Where(u => u.UnsubscribeToken == token)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.MailEventTips, false), ct) > 0;
            return found
                ? Page("Uitgeschreven", "Je krijgt geen evenemententips meer. Je kunt ze weer aanzetten bij Vrienden, onder Instellingen.")
                : Page("Link niet geldig", "We vonden geen inschrijving bij deze link. Zet de tips uit bij Vrienden, onder Instellingen.", status: StatusCodes.Status404NotFound);
        });
    }

    private static IResult Page(string title, string message, string extra = "", int status = StatusCodes.Status200OK) =>
        Results.Content($"""
            <!DOCTYPE html>
            <html lang="nl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="referrer" content="no-referrer"><title>{title}</title></head>
            <body style="margin:0;padding:48px 16px;background:#f7f8fa;color:#101828;text-align:center;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;">
            <h1 style="font-size:22px;">{title}</h1><p style="color:#475467;">{message}</p>{extra}
            </body></html>
            """, "text/html; charset=utf-8", statusCode: status);
}
