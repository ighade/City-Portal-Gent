using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OutputCaching;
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
public sealed class EventTagger(AppDbContext db, OllamaClient ollama, IOptions<OllamaOptions> ollamaOptions, IOptions<EventTaggingOptions> options, IOutputCacheStore cache, ILogger<EventTagger> log)
{
    private const int MaxDescriptionChars = 1500;

    private static JsonObject TagEnum() => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(EventTags.Ai.Keys.Select(k => (JsonNode)k).ToArray()),
    };

    // Ronde 1 en 2: elke tag komt met een letterlijk citaat uit de tekst.
    private static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["tags"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = EventTags.MaxAiTags,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["tag"] = TagEnum(),
                        ["evidence"] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray("tag", "evidence"),
                },
            },
        },
        ["required"] = new JsonArray("tags"),
    };

    // Ronde 3: per gevonden tag een oordeel.
    private static readonly JsonObject VerifySchema = new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["verdicts"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["tag"] = TagEnum(),
                        ["valid"] = new JsonObject { ["type"] = "boolean" },
                    },
                    ["required"] = new JsonArray("tag", "valid"),
                },
            },
        },
        ["required"] = new JsonArray("verdicts"),
    };

    private static readonly string TagList = string.Join("\n", EventTags.Ai.Select(t => $"- {t.Key}: {t.Value}"));

    private static readonly string SystemPrompt =
        "You tag events in Ghent, Belgium for a city portal. Read the event and choose the tags the text clearly supports, at most "
        + EventTags.MaxAiTags + ". Never guess: if the text does not say or clearly imply it, leave the tag out. "
        + "For every tag give `evidence`: a short quote (at most 12 words) copied word for word from the event text. "
        + "No exact quote means no tag. "
        + "The text may be Dutch, French or English. If nothing fits, return an empty list.\nTags:\n" + TagList;

    private static readonly string VerifyPrompt =
        "You check the tags of an event in Ghent, Belgium. For every candidate tag, answer valid=true only if the event text "
        + "clearly supports the tag's definition; answer valid=false if the text does not say it, contradicts it, or you are unsure. "
        + "The text may be Dutch, French or English. Answer for every candidate tag.\nTags:\n" + TagList;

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
                // Een nieuwe beschrijving start opnieuw: de eerdere rondes kenden die tekst niet.
                if (e.Description is not null && !e.TagsUsedDescription) e.TagPasses = 0;

                var current = e.Tags.Where(EventTags.Ai.ContainsKey).ToList();
                var next = e.TagPasses switch
                {
                    0 => await AskModelAsync(e, null, ct),
                    < EventTags.TagPassCount - 1 => current.Union(await AskModelAsync(e, current, ct)).Take(EventTags.MaxAiTags).ToList(),
                    _ => await VerifyAsync(e, current, ct),
                };

                e.Tags = [.. e.Tags.Where(t => !EventTags.Ai.ContainsKey(t)), .. next];
                e.TagPasses++;
                e.TagsGeneratedAtUtc = DateTime.UtcNow;
                e.TagsUsedDescription = e.Description is not null;
                await db.SaveChangesAsync(ct);
                tagged++;
            }
            catch (LlmUnavailableException ex)
            {
                log.LogWarning(ex, "Het lokale model kon evenement {EventId} niet taggen; volgende ronde opnieuw.", e.Id);
                if (tagged > 0) await cache.EvictByTagAsync("events", ct);
                return (tagged, false);
            }
        }
        // De lijst met evenementen staat in de cache; zonder dit tonen kaarten tot 30 minuten oude tags.
        if (tagged > 0) await cache.EvictByTagAsync("events", ct);
        return (tagged, events.Any(NeedsAi));
    }

    /// <summary>Nog geen drie rondes gehad, of getagd zonder beschrijving terwijl die er nu wel is.</summary>
    private static bool NeedsAi(EventEntity e) =>
        e.TagPasses < EventTags.TagPassCount || (e.Description is not null && !e.TagsUsedDescription);

    private async Task ApplyRuleTagsAsync(List<EventEntity> events, CancellationToken ct)
    {
        // Een naam die bij meer dan één evenement voorkomt, is een terugkerend evenement (ook als het andere deel voorbij is).
        var recurring = (await db.Events.AsNoTracking()
                .Where(e => e.PlaceId != null)
                .GroupBy(e => new { Name = e.Name.Trim().ToLower(), e.PlaceId }).Where(g => g.Count() > 1)
                .Select(g => new { g.Key.Name, g.Key.PlaceId })
                .ToListAsync(ct))
            .Select(g => EventTags.RecurringKey(g.Name, g.PlaceId)!).ToHashSet();
        // Alleen parkings met een echte capaciteit, en haltes met meerdere lijnen of een tram.
        var parkings = (await db.Parkings.AsNoTracking().Where(p => p.Capacity >= EventTags.MinParkingCapacity)
                .Select(p => new { p.Latitude, p.Longitude }).ToListAsync(ct))
            .Select(p => (p.Latitude, p.Longitude)).ToList();
        var stops = (await db.TransitStops.AsNoTracking()
                .Where(s => s.Routes.Count >= EventTags.MinStopRoutes || s.Routes.Any(r => r.Route.Mode == "tram"))
                .Select(s => new { s.Latitude, s.Longitude }).ToListAsync(ct))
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
        if (!changed) return;
        await db.SaveChangesAsync(ct);
        await cache.EvictByTagAsync("events", ct);
    }

    private static string EventText(EventEntity e)
    {
        var description = e.Description is { Length: > MaxDescriptionChars } d ? d[..MaxDescriptionChars] + "…" : e.Description;
        return $"Title: {e.Name}\nType: {e.Kind}\nPlace: {e.Place?.Name}\nPrice: {e.TicketPriceLabel}\nDescription: {description}";
    }

    /// <summary>Ronde 1 en 2: zoekt tags met citaat. <paramref name="chosen"/> zijn de tags die er al zijn (ronde 2).</summary>
    private async Task<IReadOnlyList<string>> AskModelAsync(EventEntity e, IReadOnlyList<string>? chosen, CancellationToken ct)
    {
        var eventText = EventText(e);
        var text = eventText;
        if (chosen is not null)
            text += $"\n\nAlready chosen: {(chosen.Count == 0 ? "(none)" : string.Join(", ", chosen))}\n"
                + "Add only tags that are missing and clearly supported by a quote. Do not repeat the chosen ones.";

        var content = await ChatAsync(SystemPrompt, text, Schema, ct);
        try
        {
            var tags = JsonNode.Parse(content)?["tags"] as JsonArray;
            return EventTags.CleanAi(
                tags?.Select(t => (Str((t as JsonObject)?["tag"]), Str((t as JsonObject)?["evidence"]))) ?? [],
                eventText);
        }
        catch (System.Text.Json.JsonException)
        {
            // Het schema maakt dit zeldzaam; liever geen tags dan eindeloos opnieuw proberen.
            log.LogWarning("Het lokale model gaf geen bruikbare tags voor evenement {EventId}.", e.Id);
            return [];
        }
    }

    /// <summary>Ronde 3: het model beoordeelt elke gevonden tag; alleen wat het geldig noemt blijft.</summary>
    private async Task<IReadOnlyList<string>> VerifyAsync(EventEntity e, IReadOnlyList<string> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return [];

        var eventText = EventText(e);
        var text = eventText + "\n\nCandidate tags:\n" + string.Join("\n", candidates.Select(t => $"- {t}: {EventTags.Ai[t]}"));
        var content = await ChatAsync(VerifyPrompt, text, VerifySchema, ct);
        try
        {
            var verdicts = JsonNode.Parse(content)?["verdicts"] as JsonArray;
            var valid = (verdicts ?? [])
                .Select(v => (Tag: Str((v as JsonObject)?["tag"]), Valid: (v as JsonObject)?["valid"] is JsonValue b && b.TryGetValue<bool>(out var ok) && ok))
                .Where(v => v.Valid && v.Tag is not null && candidates.Contains(v.Tag))
                .Select(v => v.Tag!);
            // Een tag die het model niet noemt, is niet bevestigd.
            return EventTags.KeepCorroborated(valid, eventText);
        }
        catch (System.Text.Json.JsonException)
        {
            // Zonder bruikbaar oordeel blijven de tags staan; ze hebben al citaat en trefwoord doorstaan.
            log.LogWarning("Het lokale model gaf geen bruikbaar oordeel voor evenement {EventId}.", e.Id);
            return candidates;
        }
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private async Task<string> ChatAsync(string system, string user, JsonObject schema, CancellationToken ct)
    {
        var messages = new JsonNode[]
        {
            new JsonObject { ["role"] = "system", ["content"] = system },
            new JsonObject { ["role"] = "user", ["content"] = user },
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(ollamaOptions.Value.TimeoutSeconds));
        try
        {
            var reply = await ollama.ChatAsync(messages, schema, timeout.Token);
            return reply["content"]?.GetValue<string>() ?? "";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException("Het lokale model deed er te lang over.");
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
                if (tagged > 0 && !more) log.LogInformation("Alle evenementen zijn {Rondes} keer getagd.", EventTags.TagPassCount);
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
