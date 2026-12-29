using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace ParkingGent.Api.Services.Rag;

/// <summary>Een gevraagde tag, vertaald naar de tags die erbij horen: een eigen alias, een patroon uit het vocabulaire of de dichtstbijzijnde betekenis.</summary>
public sealed record ResolvedTag(string Requested, IReadOnlyList<string> Tags, string Via);

/// <summary>
/// Het vocabulaire van tags in de database, met een vector per tag. Dit doet drie dingen: de tagger de tags geven die bij een
/// evenement passen (in plaats van de hele lijst), een door het model voorgestelde tag samenvoegen met een bestaande die hetzelfde
/// betekent, en een gezochte tag ("hardstyle", "r&amp;b") vertalen naar tags die evenementen echt hebben.
/// </summary>
public sealed partial class EventTagVocabulary(AppDbContext db, Embedder embedder, IOptions<RagOptions> options, ILogger<EventTagVocabulary> log)
{
    private const int MaxTagChars = 30;
    private const int MaxProposalsPerEvent = 2;
    private static readonly HashSet<string> TooGeneric =
        ["event", "events", "evenement", "evenementen", "gent", "ghent", "party", "fun", "other", "overig", "various", "diverse", "night", "avond", "feest", "show", "open", "new", "nieuw", "info", "tickets", "ticket"];

    public static string EmbedText(string tag, string description) => $"{tag.Replace('-', ' ')}: {description}";

    /// <summary>Zet de vaste tags (algemeen, genres, onderwerpen) in de database, geeft nieuwe een vector en ruimt ongebruikte voorstellen op.</summary>
    public async Task EnsureSeedsAsync(CancellationToken ct)
    {
        var seeds = EventTags.Ai.Select(a => (Tag: a.Key, Group: "general", Description: a.Value))
            .Concat(EventTagSeeds.All.Select(s => (s.Tag, s.Group, s.Description)))
            .ToList();
        var defs = await db.EventTagDefinitions.ToDictionaryAsync(d => d.Tag, ct);
        var now = DateTime.UtcNow;
        var changed = false;

        foreach (var (tag, group, description) in seeds)
        {
            if (!defs.TryGetValue(tag, out var def))
            {
                db.EventTagDefinitions.Add(new EventTagDefinition { Tag = tag, Group = group, Description = description, CreatedAtUtc = now });
                changed = true;
            }
            else if (def.Description != description || def.Group != group || def.IsProposed)
            {
                def.Description = description;
                def.Group = group;
                def.IsProposed = false;
                def.Embedding = null;
                changed = true;
            }
        }

        // Een voorstel dat nergens meer gebruikt wordt, is weg.
        var used = (await db.Events.AsNoTracking().Select(e => e.Tags).ToListAsync(ct)).SelectMany(t => t).GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        foreach (var def in defs.Values)
        {
            var count = used.GetValueOrDefault(def.Tag);
            if (def.UseCount != count) { def.UseCount = count; changed = true; }
            if (def.IsProposed && count == 0 && now - def.CreatedAtUtc > TimeSpan.FromDays(1))
            {
                db.EventTagDefinitions.Remove(def);
                changed = true;
            }
        }
        if (changed) await db.SaveChangesAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            var batch = await db.EventTagDefinitions.Where(d => d.Embedding == null).OrderBy(d => d.Tag).Take(32).ToListAsync(ct);
            if (batch.Count == 0) break;
            var vectors = await embedder.TryEmbedManyAsync(batch.Select(d => EmbedText(d.Tag, d.Description)).ToList(), ct);
            if (vectors is null) break;
            for (var i = 0; i < batch.Count; i++) batch[i].Embedding = vectors[i];
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// De tags die het model voor één evenement krijgt: alle algemene tags (die gelden overal) plus de genres, onderwerpen en
    /// voorgestelde tags die er het dichtst bij liggen. Zonder vector (model weg) krijgt het de vaste lijst, zoals vroeger.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> CandidatesAsync(Vector? eventVector, IEnumerable<string> alsoInclude, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(EventTags.Ai);
        if (eventVector is null)
        {
            foreach (var (tag, description) in EventTags.Specific) result[tag] = description;
            return result;
        }

        var near = await db.EventTagDefinitions.AsNoTracking()
            .Where(d => d.Group != "general" && d.Embedding != null)
            .OrderBy(d => d.Embedding!.CosineDistance(eventVector))
            .Take(Math.Max(1, options.Value.TagCandidates))
            .Select(d => new { d.Tag, d.Description })
            .ToListAsync(ct);
        foreach (var d in near) result[d.Tag] = d.Description;

        // Wat al gekozen is blijft in de lijst, ook als het niet meer tot de dichtstbijzijnde hoort (ronde 2 en 3).
        var missing = alsoInclude.Where(t => !result.ContainsKey(t)).ToList();
        if (missing.Count > 0)
            foreach (var d in await db.EventTagDefinitions.AsNoTracking().Where(d => missing.Contains(d.Tag)).Select(d => new { d.Tag, d.Description }).ToListAsync(ct))
                result[d.Tag] = d.Description;
        return result;
    }

    /// <summary>De betekenis van tags, voor het oordeel van het model in ronde 3.</summary>
    public async Task<IReadOnlyDictionary<string, string>> DescribeAsync(IReadOnlyCollection<string> tags, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var d in await db.EventTagDefinitions.AsNoTracking().Where(d => tags.Contains(d.Tag)).Select(d => new { d.Tag, d.Description }).ToListAsync(ct))
            result[d.Tag] = d.Description;
        foreach (var t in tags.Where(t => !result.ContainsKey(t)))
            result[t] = EventTags.Ai.GetValueOrDefault(t) ?? EventTags.Specific.GetValueOrDefault(t) ?? t;
        return result;
    }

    /// <summary>De voorgestelde tags die al bestaan; de tagger accepteert die zonder patroon, met citaat als bewijs.</summary>
    public async Task<IReadOnlyCollection<string>> ProposedTagsAsync(CancellationToken ct) =>
        await db.EventTagDefinitions.AsNoTracking().Where(d => d.IsProposed).Select(d => d.Tag).ToListAsync(ct);

    public static string? Slug(string? text)
    {
        var slug = SlugChars().Replace((text ?? "").Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-'), "");
        slug = MultiDash().Replace(slug, "-").Trim('-');
        return slug.Length is >= 3 and <= MaxTagChars ? slug : null;
    }

    /// <summary>
    /// Verwerkt de tags die het model zelf voorstelt. Een voorstel telt alleen als het citaat een woord van de tag bevat; daarna
    /// wordt het samengevoegd met de bestaande tag die hetzelfde betekent, of als nieuwe tag bewaard. Geeft de tags terug die
    /// het evenement krijgt. Zonder vector kan niet worden samengevoegd, en dan blijven voorstellen liggen.
    /// </summary>
    public async Task<IReadOnlyList<string>> ResolveProposalsAsync(
        IEnumerable<(string? Tag, string? Evidence)> proposals, string eventText, CancellationToken ct)
    {
        var accepted = new List<string>();
        var squashed = Regex.Replace(eventText.ToLowerInvariant(), @"\s+", " ");
        foreach (var (rawTag, evidence) in proposals.Take(MaxProposalsPerEvent))
        {
            var slug = Slug(rawTag);
            var quote = Regex.Replace((evidence ?? "").Trim().TrimEnd('.', '…').ToLowerInvariant(), @"\s+", " ");
            if (slug is null || TooGeneric.Contains(slug) || EventTags.Rule.Contains(slug)) continue;
            if (quote.Length < 3 || !squashed.Contains(quote, StringComparison.Ordinal)) continue;
            // Het citaat moet iets van de tag zelf bevatten: "techno-brunch" zonder "techno" of "brunch" in het citaat is verzonnen.
            var stems = slug.Split('-').Where(w => w.Length >= 3).Select(w => w[..Math.Min(4, w.Length)]).ToArray();
            if (stems.Length == 0 || !stems.Any(quote.Contains)) continue;

            if (await db.EventTagDefinitions.AnyAsync(d => d.Tag == slug, ct)) { accepted.Add(slug); continue; }

            // Een naam die al als alias in het vocabulaire staat ("hardtekno", "rnb", "pokémon cards") heeft de vector niet nodig.
            if (EventTags.SeedsMatching(slug.Replace('-', ' ')) is { Count: > 0 } aliases)
            {
                accepted.AddRange(aliases);
                continue;
            }

            var vector = await embedder.TryEmbedAsync(slug.Replace('-', ' '), ct);
            if (vector is null) continue;
            var nearest = await NearestAsync(vector, 1, ct);
            if (nearest.Count > 0 && nearest[0].Distance <= options.Value.MaxTagDistance)
            {
                log.LogInformation("Voorgestelde tag {Tag} hoort bij bestaande tag {Existing}.", slug, nearest[0].Tag);
                accepted.Add(nearest[0].Tag);
                continue;
            }

            var description = "proposed from event text: " + (quote.Length <= 150 ? quote : quote[..150]);
            db.EventTagDefinitions.Add(new EventTagDefinition
            {
                Tag = slug, Group = EventTagSeeds.Topic, Description = description, IsProposed = true, CreatedAtUtc = DateTime.UtcNow,
                Embedding = (await embedder.TryEmbedAsync(EmbedText(slug, description), ct)) ?? vector,
            });
            await db.SaveChangesAsync(ct);
            log.LogInformation("Nieuwe tag {Tag} voorgesteld.", slug);
            accepted.Add(slug);
        }
        return accepted.Distinct().ToList();
    }

    private sealed record Near(string Tag, double Distance);

    private async Task<List<Near>> NearestAsync(Vector vector, int count, CancellationToken ct) =>
        (await db.EventTagDefinitions.AsNoTracking().Where(d => d.Embedding != null)
            .Select(d => new { d.Tag, Distance = d.Embedding!.CosineDistance(vector) })
            .OrderBy(x => x.Distance).Take(count).ToListAsync(ct))
        .Select(x => new Near(x.Tag, x.Distance)).ToList();

    /// <summary>
    /// Vertaalt een gevraagde tag naar tags die evenementen kunnen hebben: een exacte tag, een patroon uit het vocabulaire
    /// ("hip hop", "r&amp;b", "pokémon") of de dichtstbijzijnde betekenis. Leeg als er niets past.
    /// </summary>
    public async Task<ResolvedTag> ResolveRequestedAsync(string requested, CancellationToken ct)
    {
        var key = Key(requested);
        if (key.Length == 0) return new ResolvedTag(requested, [], "none");

        var known = await db.EventTagDefinitions.AsNoTracking().Select(d => d.Tag).ToListAsync(ct);
        var all = known.Concat(EventTags.Listed).Distinct().ToList();
        if (all.FirstOrDefault(t => Key(t) == key) is { } exact) return new ResolvedTag(requested, [exact], "exact");

        var byPattern = EventTags.SeedsMatching(requested);
        if (byPattern.Count > 0) return new ResolvedTag(requested, byPattern, "alias");

        var vector = await embedder.TryEmbedAsync(requested, ct);
        if (vector is not null)
        {
            var nearest = await NearestAsync(vector, 1, ct);
            if (nearest.Count > 0 && nearest[0].Distance <= options.Value.MaxTagDistance)
                return new ResolvedTag(requested, [nearest[0].Tag], "similar");
        }
        return new ResolvedTag(requested, [], "none");
    }

    private static string Key(string text) => new(text.Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => char.IsLetterOrDigit(c)).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex("[^a-z0-9-]")]
    private static partial Regex SlugChars();

    [GeneratedRegex("-{2,}")]
    private static partial Regex MultiDash();
}
