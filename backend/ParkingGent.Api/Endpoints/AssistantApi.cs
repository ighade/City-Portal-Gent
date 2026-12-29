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

    public static void MapAssistantApi(this WebApplication app)
    {
        app.MapPost("/api/assistant/chat", Chat).RequireRateLimiting(RateLimitPolicy);
    }

    private static async Task<IResult> Chat(Assistant assistant, AssistantRequest request, ILogger<Assistant> log, CancellationToken ct)
    {
        // Alleen gebruiker en assistent komen van het scherm; een "system"-bericht van buiten zou de regels kunnen herschrijven.
        var input = InputFilter.Check(request.Messages);
        if (input.Verdict == InputVerdict.Invalid)
            return Results.BadRequest(new { error = "Stuur een vraag mee." });
        if (input.Verdict == InputVerdict.Blocked)
        {
            log.LogWarning("Assistent-invoer geblokkeerd: {Reason}.", input.Reason);
            return Results.Ok(new AssistantReply(InputFilter.RefusalText, [], []));
        }

        try
        {
            var slug = request.ParkingSlug;
            if (slug is not null && (slug.Length is 0 or > 100 || slug.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
                return Results.BadRequest(new { error = "Ongeldige parking." });
            return Results.Ok(await assistant.ReplyAsync(input.Messages, slug, ct));
        }
        catch (LlmUnavailableException ex)
        {
            log.LogWarning(ex, "De assistent is niet beschikbaar.");
            return Results.Json(
                new { error = "De assistent is nu niet beschikbaar. Probeer het later opnieuw." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
