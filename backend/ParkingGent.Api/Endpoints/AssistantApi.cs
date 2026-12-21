using ParkingGent.Api.Services;
using ParkingGent.Api.Services.Chatbot;

namespace ParkingGent.Api.Endpoints;

public sealed record AssistantRequest(List<AssistantMessage>? Messages, string? ParkingSlug = null);

/// <summary>
/// De chatbot. Openbaar zoals de rest van het lezen: de assistent kan niets wijzigen. Omdat elke vraag
/// een model laat rekenen, hangt er een strakkere begrenzing aan dan aan de gewone eindpunten.
/// </summary>
public static class AssistantApi
{
    public const string RateLimitPolicy = "assistant";

    private const int MaxMessages = 20;
    private const int MaxMessageChars = 2000;

    public static void MapAssistantApi(this WebApplication app)
    {
        app.MapPost("/api/assistant/chat", Chat).RequireRateLimiting(RateLimitPolicy);
    }

    private static async Task<IResult> Chat(Assistant assistant, AssistantRequest request, CancellationToken ct)
    {
        // Alleen gebruiker en assistent komen van het scherm; een "system"-bericht van buiten zou de regels kunnen herschrijven.
        var history = (request.Messages ?? [])
            .Where(m => m.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(m.Content))
            .TakeLast(MaxMessages)
            .Select(m => new AssistantMessage(m.Role, m.Content.Length > MaxMessageChars ? m.Content[..MaxMessageChars] : m.Content))
            .ToList();
        if (history.Count == 0 || history[^1].Role != "user")
            return Results.BadRequest(new { error = "Stuur een vraag mee." });

        try
        {
            var slug = request.ParkingSlug;
            if (slug is not null && (slug.Length is 0 or > 100 || slug.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
                return Results.BadRequest(new { error = "Ongeldige parking." });
            return Results.Ok(await assistant.ReplyAsync(history, slug, ct));
        }
        catch (OllamaUnavailableException)
        {
            return Results.Json(
                new { error = "De assistent is nu niet beschikbaar. Probeer het later opnieuw." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
