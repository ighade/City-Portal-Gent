using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services.Chatbot;

namespace ParkingGent.Api.Services.Rag;

/// <summary>
/// Houdt de plaatsen bij die de assistent kan opzoeken: straten, pleinen, bezienswaardigheden en zalen uit
/// OpenStreetMap, plus de plaatsen van onze evenementen (met coördinaten die we zelf opzoeken). Elke plaats krijgt een
/// vector zodat <see cref="LocationSearch"/> ook een andere spelling vindt.
/// </summary>
public sealed class LocationIndexer(
    AppDbContext db, HttpClient http, Hotspots hotspots, Embedder embedder,
    IOptions<RagOptions> options, ILogger<LocationIndexer> log)
{
    // Dezelfde grenzen als GENT_BOUNDS in de website (zuid, west, noord, oost).
    private const string Bounds = "50.96,3.55,51.15,3.9";
    private const int EmbedBatch = 32;

    private static readonly string[] VenueAmenities = ["theatre", "arts_centre", "nightclub", "cinema", "events_venue", "concert_hall", "bar", "pub", "community_centre"];

    private static string Query() => $$"""
        [out:json][timeout:180];
        (
          way["highway"~"^(residential|living_street|pedestrian|primary|secondary|tertiary|unclassified|trunk)$"]["name"]({{Bounds}});
          nwr["place"="square"]["name"]({{Bounds}});
          nwr["historic"]["name"]({{Bounds}});
          nwr["tourism"~"^(attraction|museum|gallery|viewpoint)$"]["name"]({{Bounds}});
          nwr["amenity"~"^(theatre|arts_centre|nightclub|cinema|events_venue|concert_hall|place_of_worship|library|community_centre|marketplace|townhall|university|college|bar|pub)$"]["name"]({{Bounds}});
          nwr["leisure"~"^(park|stadium|sports_centre|garden)$"]["name"]({{Bounds}});
          nwr["railway"="station"]["name"]({{Bounds}});
          nwr["building"~"^(church|cathedral|chapel)$"]["name"]({{Bounds}});
        );
        out center tags;
        """;

    /// <summary>Haalt OpenStreetMap op als dat nog niet is gedaan of te lang geleden is. Geeft het aantal bijgewerkte plaatsen terug.</summary>
    public async Task<int> ImportOsmIfDueAsync(CancellationToken ct)
    {
        var last = await db.Locations.Where(l => l.Source == "osm").MaxAsync(l => (DateTime?)l.UpdatedAtUtc, ct);
        if (last is { } at && DateTime.UtcNow - at < TimeSpan.FromDays(Math.Max(1, options.Value.OsmRefreshDays))) return 0;
        return await ImportOsmAsync(ct);
    }

    public async Task<int> ImportOsmAsync(CancellationToken ct)
    {
        using var content = new StringContent("data=" + Uri.EscapeDataString(Query()), Encoding.UTF8, "application/x-www-form-urlencoded");
        using var res = await http.PostAsync(options.Value.OverpassUrl, content, ct);
        if (!res.IsSuccessStatusCode)
        {
            log.LogWarning("Overpass gaf {Status}; de plaatsen uit OpenStreetMap worden later opnieuw opgehaald.", (int)res.StatusCode);
            return 0;
        }

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("elements", out var elements)) return 0;

        var started = DateTime.UtcNow;
        var parsed = new Dictionary<string, PlaceLocation>();
        foreach (var e in elements.EnumerateArray())
        {
            if (!e.TryGetProperty("tags", out var tags) || Tag(tags, "name") is not { } name) continue;
            var (lat, lon) = Center(e);
            if (lat is null || lon is null) continue;

            var isStreet = Tag(tags, "highway") is not null;
            var key = LocationSearch.Key(name);
            if (key.Length < 2) continue;
            // Een straat bestaat uit veel stukjes met dezelfde naam: één plaats per naam, het eerste stukje.
            var sourceId = isStreet ? "street/" + Hash(key) : $"{Tag(e, "type")}/{e.GetProperty("id").GetInt64()}";
            if (parsed.ContainsKey(sourceId)) continue;

            var aliases = string.Join(", ", new[] { "alt_name", "old_name", "short_name", "official_name", "name:nl", "name:fr", "name:en" }
                .Select(k => Tag(tags, k)).Where(a => a is not null && !string.Equals(a, name, StringComparison.OrdinalIgnoreCase)).Distinct());
            parsed[sourceId] = New("osm", sourceId, name, KindOf(tags, isStreet), aliases, lat.Value, lon.Value, started);
        }
        if (parsed.Count == 0) return 0;

        var existing = await db.Locations.Where(l => l.Source == "osm").ToDictionaryAsync(l => l.SourceId, ct);
        foreach (var (sourceId, fresh) in parsed)
        {
            if (existing.TryGetValue(sourceId, out var row)) Apply(row, fresh);
            else db.Locations.Add(fresh);
        }
        // Wat niet meer in OpenStreetMap staat, is weg of hernoemd.
        db.Locations.RemoveRange(existing.Values.Where(r => !parsed.ContainsKey(r.SourceId)));
        await db.SaveChangesAsync(ct);
        log.LogInformation("{Count} plaatsen uit OpenStreetMap bijgewerkt.", parsed.Count);
        return parsed.Count;
    }

    /// <summary>
    /// Zet de plaatsen van evenementen in de lijst. Plaatsen zonder coördinaten worden eerst opgezocht
    /// (beperkt per ronde); een plaats die niet gevonden wordt, komt er pas bij zodra dat later wel lukt.
    /// </summary>
    public async Task<int> SyncEventPlacesAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = DateTime.UtcNow;
        var needGeocode = await db.EventPlaces.AsNoTracking()
            .Where(p => p.Latitude == null && p.Events.Any(e => !e.IsPast && !e.IsOnline))
            .OrderBy(p => p.GeocodedAtUtc != null).ThenBy(p => p.Id)
            .Select(p => p.Id).Take(Math.Max(0, o.MaxGeocodesPerRound)).ToListAsync(ct);
        if (needGeocode.Count > 0) await hotspots.GeocodePlacesAsync(needGeocode, o.MaxGeocodesPerRound, ct);

        var places = await db.EventPlaces.AsNoTracking().Where(p => p.Latitude != null && p.Longitude != null).ToListAsync(ct);
        var existing = await db.Locations.Where(l => l.Source == "event-place").ToDictionaryAsync(l => l.SourceId, ct);
        var changed = 0;
        foreach (var p in places)
        {
            // "De Vooruit, Sint-Pietersnieuwstraat 23, Ghent": de naam voorop, de rest als alias.
            var parts = p.Name.Split(',', 2, StringSplitOptions.TrimEntries);
            var fresh = New("event-place", p.Id, parts[0], "venue", parts.Length > 1 ? parts[1] : null, p.Latitude!.Value, p.Longitude!.Value, now);
            if (existing.TryGetValue(p.Id, out var row))
            {
                if (Apply(row, fresh)) changed++;
            }
            else
            {
                db.Locations.Add(fresh);
                changed++;
            }
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>Hoeveel plaatsen van komende evenementen nog nooit zijn opgezocht; zolang dat er zijn, volgt snel een nieuwe ronde.</summary>
    public Task<int> GeocodeBacklogAsync(CancellationToken ct) =>
        db.EventPlaces.CountAsync(p => p.Latitude == null && p.GeocodedAtUtc == null && p.Events.Any(e => !e.IsPast && !e.IsOnline), ct);

    /// <summary>Geeft plaatsen zonder vector er een, per pakket. Stopt zodra het model niet bereikbaar is.</summary>
    public async Task<int> EmbedMissingAsync(CancellationToken ct)
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var batch = await db.Locations.Where(l => l.Embedding == null).OrderBy(l => l.Id).Take(EmbedBatch).ToListAsync(ct);
            if (batch.Count == 0) break;

            var vectors = await embedder.TryEmbedManyAsync(batch.Select(EmbedText).ToList(), ct);
            if (vectors is null) break;
            for (var i = 0; i < batch.Count; i++) batch[i].Embedding = vectors[i];
            await db.SaveChangesAsync(ct);
            total += batch.Count;
        }
        if (total > 0) log.LogInformation("{Count} plaatsen kregen een vector.", total);
        return total;
    }

    public static string EmbedText(PlaceLocation l) => l.Name;

    private static PlaceLocation New(string source, string sourceId, string name, string kind, string? aliases, double lat, double lon, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        Source = source,
        SourceId = sourceId,
        Name = Truncate(name, 300),
        Kind = kind,
        Aliases = string.IsNullOrWhiteSpace(aliases) ? null : Truncate(aliases, 1000),
        SearchKey = Truncate(LocationSearch.Key(name + " " + aliases), 1400),
        Latitude = lat,
        Longitude = lon,
        UpdatedAtUtc = now,
    };

    /// <summary>Werkt een rij bij; een andere naam of alias maakt de vector ongeldig. Geeft terug of er iets veranderde.</summary>
    private static bool Apply(PlaceLocation row, PlaceLocation fresh)
    {
        var textChanged = row.Name != fresh.Name || row.Aliases != fresh.Aliases;
        var changed = textChanged || row.Kind != fresh.Kind || Math.Abs(row.Latitude - fresh.Latitude) > 1e-6 || Math.Abs(row.Longitude - fresh.Longitude) > 1e-6;
        row.Name = fresh.Name;
        row.Kind = fresh.Kind;
        row.Aliases = fresh.Aliases;
        row.SearchKey = fresh.SearchKey;
        row.Latitude = fresh.Latitude;
        row.Longitude = fresh.Longitude;
        row.UpdatedAtUtc = fresh.UpdatedAtUtc;
        if (textChanged) row.Embedding = null;
        return changed;
    }

    private static string KindOf(JsonElement tags, bool isStreet)
    {
        if (isStreet) return "street";
        if (Tag(tags, "place") == "square") return "square";
        return Tag(tags, "amenity") is { } a && VenueAmenities.Contains(a) ? "venue" : "landmark";
    }

    private static (double? Lat, double? Lon) Center(JsonElement e)
    {
        if (e.TryGetProperty("lat", out var lat) && e.TryGetProperty("lon", out var lon)) return (lat.GetDouble(), lon.GetDouble());
        if (e.TryGetProperty("center", out var c) && c.TryGetProperty("lat", out var clat) && c.TryGetProperty("lon", out var clon))
            return (clat.GetDouble(), clon.GetDouble());
        return (null, null);
    }

    private static string? Tag(JsonElement tags, string key) =>
        tags.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static string Hash(string key) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>Achtergrondtaak: plaatsen importeren, plaatsen van evenementen bijhouden en vectoren aanvullen.</summary>
public sealed class LocationIndexService(IServiceScopeFactory scopes, IOptions<RagOptions> options, ILogger<LocationIndexService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        var idle = TimeSpan.FromMinutes(Math.Clamp(options.Value.IntervalMinutes, 1, 240));

        // Even wachten: de migratie is dan klaar en Ollama heeft het model kunnen laden.
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = idle;
            try
            {
                using var scope = scopes.CreateScope();
                var indexer = scope.ServiceProvider.GetRequiredService<LocationIndexer>();
                await indexer.ImportOsmIfDueAsync(stoppingToken);
                await indexer.SyncEventPlacesAsync(stoppingToken);
                await indexer.EmbedMissingAsync(stoppingToken);
                // Nominatim laat maar één aanvraag per seconde toe; zolang er plaatsen te zoeken zijn, gaan we gewoon door.
                if (await indexer.GeocodeBacklogAsync(stoppingToken) > 0) delay = TimeSpan.FromSeconds(15);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or DbUpdateException or TaskCanceledException)
            {
                log.LogWarning(ex, "De plaatsenronde liep vast; de volgende volgt over {Minuten} minuten.", idle.TotalMinutes);
            }

            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
