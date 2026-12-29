using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services.Chatbot;
using ParkingGent.Api.Services.Rag;
using Pgvector.EntityFrameworkCore;

namespace ParkingGent.Api.Services.Events;

public sealed class EventTaggingOptions
{
    public const string SectionName = "EventTagging";

    public bool Enabled { get; set; } = true;

    /// <summary>Hoeveel evenementen het taalmodel per ronde krijgt; een CPU-only model doet er een paar seconden over.</summary>
    public int BatchSize { get; set; } = 25;
}

/// <summary>
/// Geeft evenementen tags. Het lokale taalmodel leest titel, soort, plaats, prijs en beschrijving en kiest uit
/// <see cref="EventTags.Ai"/>; wat uit onze eigen gegevens volgt (<see cref="EventTags.Rule"/>) rekenen we zelf uit.
/// Dat laatste kost niets en wordt elke ronde herberekend, want een plaats krijgt pas later coördinaten.
/// </summary>
public sealed class EventTagger(
    AppDbContext db, OllamaClient ollama, IOptions<OllamaOptions> ollamaOptions, IOptions<EventTaggingOptions> options,
    EventTagVocabulary vocabulary, Embedder embedder, EventEmbeddings eventEmbeddings, IOptions<RagOptions> rag,
    IOutputCacheStore cache, ILogger<EventTagger> log)
{
    private const int MaxDescriptionChars = 1500;

    private static JsonObject TagEnum(IEnumerable<string> tags) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(tags.Select(k => (JsonNode)k).ToArray()),
    };

    // Ronde 1 en 2: elke tag komt met een letterlijk citaat uit de tekst. Daarnaast mag het model een paar eigen tags voorstellen.
    private static JsonObject Schema(IEnumerable<string> tags) => new()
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
                        ["tag"] = TagEnum(tags),
                        ["evidence"] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray("tag", "evidence"),
                },
            },
            ["proposed"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = 2,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["tag"] = new JsonObject { ["type"] = "string", ["maxLength"] = 30 },
                        ["evidence"] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray("tag", "evidence"),
                },
            },
        },
        ["required"] = new JsonArray("tags"),
    };

    // Ronde 3: per gevonden tag een oordeel.
    private static JsonObject VerifySchema(IEnumerable<string> tags) => new()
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
                        ["tag"] = TagEnum(tags),
                        ["valid"] = new JsonObject { ["type"] = "boolean" },
                    },
                    ["required"] = new JsonArray("tag", "valid"),
                },
            },
        },
        ["required"] = new JsonArray("verdicts"),
    };

    private static string TagList(IReadOnlyDictionary<string, string> tags) =>
        string.Join("\n", tags.Select(t => $"- {t.Key}: {t.Value}"));

    private static string SystemPrompt(IReadOnlyDictionary<string, string> tags) =>
        "You tag events in Ghent, Belgium for a city portal. Read the event and choose the tags the text clearly supports, at most "
        + EventTags.MaxAiTags + ". Never guess: if the text does not say or clearly imply it, leave the tag out. "
        + "For every tag give `evidence`: a short quote (at most 12 words) copied word for word from the event text. "
        + "No exact quote means no tag. "
        + "For a music event also choose its genre (for example techno, hip-hop, r-and-b, afro) when the text names it. "
        + "If an important genre, hobby or topic of the event is missing from the list, you may add at most 2 short new tags in `proposed` "
        + "(English, lowercase, 1 to 3 words, with a quote); always prefer a listed tag when one fits. "
        + "The text may be Dutch, French or English. If nothing fits, return empty lists.\nTags:\n" + TagList(tags);

    private static string VerifyPrompt(IReadOnlyDictionary<string, string> tags) =>
        "You check the tags of an event in Ghent, Belgium. For every candidate tag, answer valid=true only if the event text "
        + "clearly supports the tag's definition; answer valid=false if the text does not say it, contradicts it, or you are unsure. "
        + "The text may be Dutch, French or English. Answer for every candidate tag.\nTags:\n" + TagList(tags);

    /// <summary>Eén ronde. Geeft terug hoeveel evenementen het taalmodel taggde en of er nog werk is.</summary>
    public async Task<(int Tagged, bool MoreToDo)> RunOnceAsync(CancellationToken ct)
    {
        var result = await TagAsync(ct);
        // Vectoren horen bij de tags (die staan in de tekst); ook als het chatmodel weg was kunnen ze bijgewerkt worden.
        await eventEmbeddings.EmbedStaleAsync(ct);
        return result;
    }

    private async Task<(int Tagged, bool MoreToDo)> TagAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = DateTime.UtcNow;
        var events = await db.Events.Include(e => e.Place)
            .Where(e => !e.IsPast && (e.StartsAtUtc == null || e.StartsAtUtc > now.AddDays(-1)))
            .OrderBy(e => e.StartsAtUtc == null).ThenBy(e => e.StartsAtUtc)
            .ToListAsync(ct);
        if (events.Count == 0) return (0, false);

        await ApplyRuleTagsAsync(events, ct);
        await vocabulary.EnsureSeedsAsync(ct);

        var embeddingsReady = !await db.EventTagDefinitions.AnyAsync(d => d.Embedding == null, ct)
            && await embedder.TryEmbedAsync("event", ct) is not null;
        var todo = events.Where(e => NeedsAi(e, embeddingsReady)).ToList();
        var tagged = 0;
        foreach (var e in todo.Take(Math.Max(1, o.BatchSize)))
        {
            try
            {
                // Een nieuwe beschrijving start opnieuw: de eerdere rondes kenden die tekst niet.
                if ((e.Description is not null && !e.TagsUsedDescription)
                    || (e.TagPasses > 0 && !e.TagsUsedEmbedding && embeddingsReady))
                    e.TagPasses = 0;

                var current = e.Tags.Where(t => !EventTags.Rule.Contains(t)).ToList();
                IReadOnlyList<string> next;
                if (e.TagPasses < EventTags.TagPassCount - 1)
                {
                    var first = e.TagPasses == 0;
                    var (found, usedEmbedding) = await AskModelAsync(e, first ? null : current, ct);
                    next = first ? found : current.Union(found).Take(EventTags.MaxAiTags).ToList();
                    e.TagsUsedEmbedding = first ? embeddingsReady && usedEmbedding : e.TagsUsedEmbedding && embeddingsReady && usedEmbedding;
                }
                else
                    next = await VerifyAsync(e, current, ct);

                e.Tags = [.. e.Tags.Where(EventTags.Rule.Contains), .. next];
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
        return (tagged, events.Any(e => NeedsAi(e, embeddingsReady)));
    }

    /// <summary>Onvolledige rondes, een nieuwe beschrijving of tags die nog zonder vectoren zijn gemaakt.</summary>
    private static bool NeedsAi(EventEntity e, bool embeddingsReady) =>
        e.TagPasses < EventTags.TagPassCount || (e.Description is not null && !e.TagsUsedDescription)
        || (embeddingsReady && !e.TagsUsedEmbedding);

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

    /// <summary>
    /// Ronde 1 en 2: zoekt tags met citaat. <paramref name="chosen"/> zijn de tags die er al zijn (ronde 2). Het model krijgt de algemene tags
    /// plus de genres en onderwerpen die bij de tekst passen, en een paar gelijkende evenementen met hun tags als voorbeeld.
    /// </summary>
    private async Task<(IReadOnlyList<string> Tags, bool UsedEmbedding)> AskModelAsync(EventEntity e, IReadOnlyList<string>? chosen, CancellationToken ct)
    {
        var eventText = EventText(e);
        var vector = await embedder.TryEmbedAsync(eventText, ct);
        var candidates = await vocabulary.CandidatesAsync(vector, chosen ?? [], ct);

        var text = eventText;
        if (vector is not null && await SimilarExamplesAsync(e, vector, ct) is { Length: > 0 } examples)
            text += "\n\nSimilar events that already have tags (for reference only; the event text above decides):\n" + examples;
        if (chosen is not null)
            text += $"\n\nAlready chosen: {(chosen.Count == 0 ? "(none)" : string.Join(", ", chosen))}\n"
                + "Add only tags that are missing and clearly supported by a quote. Do not repeat the chosen ones.";

        var content = await ChatAsync(SystemPrompt(candidates), text, Schema(candidates.Keys), ct);
        try
        {
            var root = JsonNode.Parse(content);
            var tags = EventTags.CleanAi(
                (root?["tags"] as JsonArray)?.Select(t => (Str((t as JsonObject)?["tag"]), Str((t as JsonObject)?["evidence"]))) ?? [],
                eventText, await vocabulary.ProposedTagsAsync(ct));

            // Eigen voorstellen van het model: samenvoegen met een bestaande tag of als nieuwe bewaren.
            var proposals = (root?["proposed"] as JsonArray)?.Select(t => (Str((t as JsonObject)?["tag"]), Str((t as JsonObject)?["evidence"]))).ToList() ?? [];
            if (proposals.Count > 0)
            {
                var fromProposals = await vocabulary.ResolveProposalsAsync(proposals, eventText, ct);
                if (fromProposals.Count > 0)
                    tags = EventTags.AddImplied(tags
                        .Union(EventTags.KeepCorroborated(fromProposals, eventText, await vocabulary.ProposedTagsAsync(ct)))
                        .Take(EventTags.MaxAiTags).ToList());
            }
            return (tags, vector is not null);
        }
        catch (System.Text.Json.JsonException)
        {
            // Het schema maakt dit zeldzaam; liever geen tags dan eindeloos opnieuw proberen.
            log.LogWarning("Het lokale model gaf geen bruikbare tags voor evenement {EventId}.", e.Id);
            return ([], vector is not null);
        }
    }

    private async Task<string> SimilarExamplesAsync(EventEntity e, Pgvector.Vector vector, CancellationToken ct)
    {
        var o = rag.Value;
        if (o.SimilarExamples <= 0) return "";
        var rows = await db.Events.AsNoTracking()
            .Where(x => x.Id != e.Id && x.Embedding != null && x.TagPasses >= EventTags.TagPassCount)
            .Select(x => new { x.Name, x.Tags, Distance = x.Embedding!.CosineDistance(vector) })
            .OrderBy(x => x.Distance).Take(o.SimilarExamples)
            .ToListAsync(ct);
        return string.Join("\n", rows
            .Where(r => r.Distance <= o.MaxSimilarDistance)
            .Select(r => $"- {(r.Name.Length <= 100 ? r.Name : r.Name[..100])}: {string.Join(", ", r.Tags.Where(t => !EventTags.Rule.Contains(t)))}"));
    }

    /// <summary>Ronde 3: het model beoordeelt elke gevonden tag; alleen wat het geldig noemt blijft.</summary>
    private async Task<IReadOnlyList<string>> VerifyAsync(EventEntity e, IReadOnlyList<string> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return [];

        var eventText = EventText(e);
        var described = await vocabulary.DescribeAsync(candidates, ct);
        var text = eventText + "\n\nCandidate tags:\n" + string.Join("\n", candidates.Select(t => $"- {t}: {described[t]}"));
        var content = await ChatAsync(VerifyPrompt(described), text, VerifySchema(candidates), ct);
        var proposed = await vocabulary.ProposedTagsAsync(ct);
        try
        {
            var verdicts = JsonNode.Parse(content)?["verdicts"] as JsonArray;
            var valid = (verdicts ?? [])
                .Select(v => (Tag: Str((v as JsonObject)?["tag"]), Valid: (v as JsonObject)?["valid"] is JsonValue b && b.TryGetValue<bool>(out var ok) && ok))
                .Where(v => v.Valid && v.Tag is not null && candidates.Contains(v.Tag))
                .Select(v => v.Tag!);
            // Een tag die het model niet noemt, is niet bevestigd.
            return EventTags.AddImplied(EventTags.KeepCorroborated(valid, eventText, proposed));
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
    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    public static DateTimeOffset NextRunUtc(DateTimeOffset now)
    {
        var date = TimeZoneInfo.ConvertTime(now, Brussels).Date;
        while (true)
        {
            var local = date.AddHours(2);
            while (Brussels.IsInvalidTime(local))
                local = local.AddMinutes(1);

            var offset = Brussels.IsAmbiguousTime(local)
                ? Brussels.GetAmbiguousTimeOffsets(local).Max()
                : Brussels.GetUtcOffset(local);
            var next = new DateTimeOffset(local, offset).ToUniversalTime();
            if (next >= now) return next;
            date = date.AddDays(1);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                var next = NextRunUtc(now);
                log.LogInformation("De volgende tagronde start om {NextRunUtc} UTC.", next);
                await Task.Delay(next - now, stoppingToken);

                bool more;
                do
                {
                    using var scope = scopes.CreateScope();
                    var (tagged, pending) = await scope.ServiceProvider.GetRequiredService<EventTagger>().RunOnceAsync(stoppingToken);
                    if (tagged > 0) log.LogInformation("{Count} evenement(en) van tags voorzien.", tagged);
                    if (tagged > 0 && !pending) log.LogInformation("Alle evenementen zijn {Rondes} keer getagd.", EventTags.TagPassCount);
                    more = pending;
                    if (more) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                } while (more);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "De tagronde liep vast; de volgende begint om 02:00 Brusselse tijd.");
            }
        }
    }
}
