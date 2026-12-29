using ParkingGent.Api.Services.Alerts;

namespace ParkingGent.Api.Endpoints;

public sealed record ClientErrorReport(string? Message, string? Stack = null, string? Page = null);

/// <summary>Fouten uit de browser. Anoniem, dus streng begrensd en als onbevestigd gemeld.</summary>
public static class ClientErrorApi
{
    public const string RateLimitPolicy = "client-errors";

    public static void MapClientErrorApi(this WebApplication app)
    {
        app.MapPost("/api/client-errors", Report).RequireRateLimiting(RateLimitPolicy);
    }

    private static IResult Report(ClientErrorReport report, ILoggerFactory loggers)
    {
        if (string.IsNullOrWhiteSpace(report.Message)) return Results.BadRequest();

        loggers.CreateLogger(TelegramAlertSink.ClientSource).LogError(
            "Fout in de browser (onbevestigde melding) op {Page}: {ClientMessage}\n{ClientStack}",
            Clean(report.Page?.Split('?', '#')[0], 200), Clean(report.Message, 500), Clean(report.Stack, 2000, keepLines: true));
        return Results.Accepted();
    }

    // Geen klikbare links en geen nagemaakte logregels vanuit een vreemde.
    private static string Clean(string? text, int max, bool keepLines = false)
    {
        text ??= "";
        if (text.Length > max) text = text[..max];
        text = new string([.. text.Select(c => char.IsControl(c) && !(keepLines && c == '\n') ? ' ' : c)]);
        return text.Replace("://", "[://]", StringComparison.Ordinal);
    }
}
