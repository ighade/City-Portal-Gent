using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services.Chatbot;

namespace ParkingGent.Api.Services;

public sealed class EventTaggingOptions
{
    public const string SectionName = "EventTagging";

    public bool Enabled { get; set; } = true;

    /// <summary>Hoe lang er tussen twee rondes zit als er niets meer te doen is of het model niet bereikbaar is.</summary>
    public int IntervalMinutes { get; set; } = 10;

    /// <summary>Hoeveel evenementen het taalmodel per ronde krijgt; een CPU-only model doet er een paar seconden over.</summary>
    public int BatchSize { get; set; } = 25;
}

/// <summary>
/// Geeft evenementen tags. Het lokale taalmodel leest titel, soort, plaats, prijs en beschrijving en kiest uit
/// <see cref="EventTags.Ai"/>; wat uit onze eigen gegevens volgt (<see cref="EventTags.Rule"/>) rekenen we zelf uit.
/// Dat laatste kost niets en wordt elke ronde herberekend, want een plaats krijgt pas later coördinaten.
/// </summary>
public sealed class EventTagger(AppDbContext db, OllamaClient ollama, IOptions<OllamaOptions> ollamaOptions, IOptions<EventTaggingOptions> options, ILogger<EventTagger> log)
{
    private const int MaxDescriptionChars = 1500;

    private static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["tags"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = EventTags.MaxAiTags,
                ["uniqueItems"] = true,
                ["items"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(EventTags.Ai.Keys.Select(k => (JsonNode)k).ToArray()),
                },
            },
        },
        ["required"] = new JsonArray("tags"),
    };

    private static readonly string SystemPrompt =
        "You tag events in Ghent, Belgium for a city portal. Read the event and choose the tags the text clearly supports, at most "
        + EventTags.MaxAiTags + ". Never guess: if the text does not say or clearly imply it, leave the tag out. "
        + "The text may be Dutch, French or English. If nothing fits, return an empty list.\nTags:\n"
        + string.Join("\n", EventTags.Ai.Select(t => $"- {t.Key}: {t.Value}"));

    /// <summary>Eén ronde. Geeft terug hoeveel evenementen het taalmodel taggde en of er nog werk is.</summary>
    public async Task<(int Tagged, bool MoreToDo)> RunOnceAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = DateTime.UtcNow;
        var events = await db.Events.Include(e => e.Place)
            .Where(e => !e.IsPast && (e.StartsAtUtc == null || e.StartsAtUtc > now.AddDays(-1)))
            .OrderBy(e => e.StartsAtUtc == null).ThenBy(e => e.StartsAtUtc)
            .ToListAsync(ct);
        if (events.Count == 0) return (0, false);

        await ApplyRuleTagsAsync(events, ct);

        var todo = events.Where(NeedsAi).ToList();
        var tagged = 0;
        foreach (var e in todo.Take(Math.Max(1, o.BatchSize)))
        {
            try
            {
                var ai = await AskModelAsync(e, ct);
                e.Tags = [.. e.Tags.Where(t => !EventTags.Ai.ContainsKey(t)), .. ai];
                e.TagsGeneratedAtUtc = DateTime.UtcNow;
                e.TagsUsedDescription = e.Description is not null;
                await db.SaveChangesAsync(ct);
                tagged++;
            }
            catch (LlmUnavailableException ex)
            {
                log.LogWarning(ex, "Het lokale model kon evenement {EventId} niet taggen; volgende ronde opnieuw.", e.Id);
                return (tagged, false);
            }
        }
        return (tagged, todo.Count > tagged);
    }

    /// <summary>Nog niet getagd, of getagd zonder beschrijving terwijl die er nu wel is.</summary>
    private static bool NeedsAi(EventEntity e) =>
        e.TagsGeneratedAtUtc is null || (e.Description is not null && !e.TagsUsedDescription);

    private async Task ApplyRuleTagsAsync(List<EventEntity> events, CancellationToken ct)
    {
        // Een naam die bij meer dan één evenement voorkomt, is een terugkerend evenement (ook als het andere deel voorbij is).
        var recurring = (await db.Events.AsNoTracking()
                .GroupBy(e => e.Name.Trim().ToLower()).Where(g => g.Count() > 1).Select(g => g.Key)
                .ToListAsync(ct)).ToHashSet();
        var parkings = (await db.Parkings.AsNoTracking().Select(p => new { p.Latitude, p.Longitude }).ToListAsync(ct))
            .Select(p => (p.Latitude, p.Longitude)).ToList();
        var stops = (await db.TransitStops.AsNoTracking().Select(s => new { s.Latitude, s.Longitude }).ToListAsync(ct))
            .Select(s => (s.Latitude, s.Longitude)).ToList();

        var changed = false;
        foreach (var e in events)
        {
            var rule = EventTags.RuleTags(e, recurring, parkings, stops);
            var tags = e.Tags.Where(t => !EventTags.Rule.Contains(t)).Concat(rule).ToArray();
            if (tags.Length == e.Tags.Length && tags.All(e.Tags.Contains)) continue;
            e.Tags = tags;
            changed = true;
        }
        if (changed) await db.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<string>> AskModelAsync(EventEntity e, CancellationToken ct)
    {
        var description = e.Description is { Length: > MaxDescriptionChars } d ? d[..MaxDescriptionChars] + "…" : e.Description;
        var text = $"Title: {e.Name}\nType: {e.Kind}\nPlace: {e.Place?.Name}\nPrice: {e.TicketPriceLabel}\nDescription: {description}";
        var messages = new JsonNode[]
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = text },
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(ollamaOptions.Value.TimeoutSeconds));
        JsonObject reply;
        try
        {
            reply = await ollama.ChatAsync(messages, Schema, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException("Het lokale model deed er te lang over.");
        }

        try
        {
            var tags = JsonNode.Parse(reply["content"]?.GetValue<string>() ?? "")?["tags"] as JsonArray;
            return EventTags.CleanAi(tags?.Select(t => t is JsonValue v && v.TryGetValue<string>(out var s) ? s : null) ?? []);
        }
        catch (System.Text.Json.JsonException)
        {
            // Het schema maakt dit zeldzaam; liever geen tags dan eindeloos opnieuw proberen.
            log.LogWarning("Het lokale model gaf geen bruikbare tags voor evenement {EventId}.", e.Id);
            return [];
        }
    }
}

public sealed class EventTaggingService(IServiceScopeFactory scopes, IOptions<EventTaggingOptions> options, ILogger<EventTaggingService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        var idle = TimeSpan.FromMinutes(Math.Clamp(options.Value.IntervalMinutes, 1, 120));

        // Even wachten: de migratie is dan klaar en Ollama heeft het model kunnen laden.
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            var moreToDo = false;
            try
            {
                using var scope = scopes.CreateScope();
                var (tagged, more) = await scope.ServiceProvider.GetRequiredService<EventTagger>().RunOnceAsync(stoppingToken);
                if (tagged > 0) log.LogInformation("{Count} evenement(en) van tags voorzien.", tagged);
                moreToDo = more;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "De tagronde liep vast; de volgende volgt over {Minuten} minuten.", idle.TotalMinutes);
            }

            try { await Task.Delay(moreToDo ? TimeSpan.FromSeconds(5) : idle, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
