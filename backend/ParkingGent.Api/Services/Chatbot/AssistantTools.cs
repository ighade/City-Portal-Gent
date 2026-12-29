using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Endpoints;
using ParkingGent.Api.Services.Rag;
using Pgvector.EntityFrameworkCore;

namespace ParkingGent.Api.Services.Chatbot;

public sealed record AssistantPlace(double Lat, double Lon, string Label);

/// <summary>
/// Wat het scherm voor de assistent moet doen. <c>navigate</c> opent een pagina; <c>route</c> opent de
/// routepagina en zet daar in één keer start, bestemming, vervoermiddel en kaartlagen. Velden die leeg
/// zijn blijven ongemoeid.
/// </summary>
public sealed record AssistantAction(
    string Type,
    string? Path = null,
    AssistantPlace? Start = null,
    AssistantPlace? End = null,
    string? Mode = null,
    bool? EzPark = null,
    bool? Lez = null,
    bool? Charging = null,
    bool? RentalBikes = null,
    bool? Works = null,
    int? DepartInMinutes = null);

/// <summary>
/// Een kaartje onder het antwoord, rechtstreeks uit de functieresultaten van de server en niet uit de tekst van het
/// model: de gegevens kunnen dus niet verzonnen zijn. <c>Type</c> is <c>events</c> of <c>parkings</c>.
/// </summary>
public sealed record AssistantCard(
    string Type,
    string Title,
    IReadOnlyList<AssistantEventItem>? Events = null,
    IReadOnlyList<AssistantParkingItem>? Parkings = null);

public sealed record AssistantEventItem(
    string Id, string Name, DateTime? StartsAtUtc, string? When, string? Place, string? Price, bool HappeningNow, string[] Tags);

/// <param name="FreeSpaces">Leeg zonder verse live meting.</param>
public sealed record AssistantParkingItem(
    string Slug, string Name, string? Address, int Capacity, int? FreeSpaces, int? OccupancyPercent, bool? Open, bool Stale,
    int? DistanceMeters = null);

/// <summary>
/// De functies die het taalmodel mag aanroepen. Alles wat gegevens leest gebeurt hier op de server;
/// alles wat het scherm moet doen wordt als <see cref="AssistantAction"/> teruggegeven. Er is bewust
/// geen enkele functie die iets wijzigt: tekst van buiten (evenementbeschrijvingen) komt in het model
/// terecht, en een model dat is meegesleept mag hooguit een pagina openen.
/// </summary>
public sealed class AssistantTools(
    AppDbContext db,
    Hotspots hotspots,
    RoutePlanner routes,
    EzParkPlanner ezPark,
    TransitService transit,
    CityRates cityRates,
    Trends trends,
    StreetParkingZones streetParking,
    GentOpenData gent,
    EventDescriptions descriptions,
    LocationSearch locations,
    EventTagVocabulary tagVocabulary,
    Embedder embedder,
    IOptions<RagOptions> rag,
    IHttpClientFactory httpFactory,
    ILogger<AssistantTools> log)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly string[] Weekdays = ["zondag", "maandag", "dinsdag", "woensdag", "donderdag", "vrijdag", "zaterdag"];
    private static readonly string[] Months =
        ["januari", "februari", "maart", "april", "mei", "juni", "juli", "augustus", "september", "oktober", "november", "december"];

    public static readonly JsonArray Definitions = BuildDefinitions();

    public static string DutchDate(DateTime local) =>
        $"{Weekdays[(int)local.DayOfWeek]} {local.Day} {Months[local.Month - 1]} {local.Year}";

    public async Task<string> ExecuteAsync(string name, JsonObject args, List<AssistantAction> actions, List<AssistantCard> cards, CancellationToken ct)
    {
        object result;
        try
        {
            result = name switch
            {
                "list_parkings" => await ListParkings(args, cards, ct),
                "get_parking" => await GetParking(args, cards, ct),
                "get_parking_trend" => await GetParkingTrend(args, ct),
                "get_street_parking" => await GetStreetParking(args, ct),
                "get_roadworks" => await GetRoadworks(args, ct),
                "get_stats" => await GetStats(ct),
                "search_events" => await SearchEvents(args, cards, ct),
                "get_event" => await GetEvent(args, actions, ct),
                "get_hotspots" => await GetHotspots(args, ct),
                "plan_route" => await PlanRoute(args, actions, ct),
                "open_page" => await OpenPage(args, actions, ct),
                "set_map_options" => SetMapOptions(args, actions),
                "get_about_info" => AboutInfo.Get(Text(args, "topic"), actions),
                _ => new { error = $"Onbekende functie '{name}'." },
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "De assistent-functie {Tool} mislukte.", name);
            result = new { error = "Dat lukte niet; probeer het later opnieuw." };
        }
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    // ---------- parkings ----------

    private async Task<object> ListParkings(JsonObject args, List<AssistantCard> cards, CancellationToken ct)
    {
        var kind = Filter(args, "kind");
        var onlyWithSpace = Flag(args, "only_with_space") == true;
        var query = Filter(args, "query");
        LocationHit? origin = null;
        var radius = Math.Clamp(Int(args, "radius_m") ?? 600, 100, 3000);
        if (Filter(args, "near") is { } nearText)
        {
            origin = (await locations.FindAsync(nearText, 1, ct)).FirstOrDefault();
            if (origin is null)
            {
                SetCard(cards, "parkings", "Parkings", null, null);
                return new
                {
                    count = 0,
                    note = $"De plaats '{nearText}' staat niet in de lijst van bekende plaatsen. Vraag naar een straat, plein of zaal in Gent, of zoek zonder 'near'.",
                };
            }
        }

        // Kleine modellen sturen ook varianten als "least_busy_now" of "meeste_vrij".
        var sortText = Text(args, "sort")?.ToLowerInvariant() ?? "";
        var sort = sortText.Contains("busy") || sortText.Contains("druk") ? "least_busy"
            : sortText.Contains("free") || sortText.Contains("vrij") ? "most_free"
            : sortText.Contains("name") || sortText.Contains("naam") ? "name"
            : origin is null ? "name" : "nearest";
        var now = DateTime.UtcNow;
        double DistanceTo(ParkingDto p) => Hotspots.DistanceMeters(origin!.Lat, origin.Lon, p.Lat, p.Lon);
        int? DistanceFor(ParkingDto p) => origin is null ? null : (int)Math.Round(DistanceTo(p));

        var rows = (await db.Parkings.Include(p => p.Status).AsNoTracking().Where(p => p.IsPublic).ToListAsync(ct))
            .Select(p => p.ToDto(now))
            // Fietsenstallingen alleen als erom gevraagd wordt: "welke parking" gaat over auto's.
            .Where(p => kind is null ? p.Kind != "bicycle" : p.Kind == kind)
            .Where(p => query is null || Normalize(p.Name).Contains(Normalize(query)))
            .Where(p => !onlyWithSpace || p.Status is { Available: > 0 })
            .Where(p => origin is null || DistanceTo(p) <= radius)
            .ToList();

        // Een taalmodel rekent slecht met lijsten; het minst drukke en het ruimste zijn daarom vooraf bepaald.
        // Alleen open parkings met een verse, geloofwaardige meting komen daarvoor in aanmerking.
        var ranked = rows.Where(p => p.Status is { IsOpen: true, IsStale: false, Occupancy: not null }).ToList();
        var leastBusy = ranked.OrderBy(p => p.Status!.Occupancy).ThenByDescending(p => p.Status!.Available).FirstOrDefault();
        var mostFree = ranked.OrderByDescending(p => p.Status!.Available).FirstOrDefault();

        IEnumerable<ParkingDto> ordered = sort switch
        {
            "least_busy" => rows.OrderBy(p => p.Status?.Occupancy ?? short.MaxValue),
            "most_free" => rows.OrderByDescending(p => p.Status?.Available ?? -1),
            "nearest" => rows.OrderBy(DistanceTo).ThenBy(p => p.Name),
            _ => rows.OrderBy(p => p.Kind).ThenBy(p => p.Name),
        };

        SetCard(cards, "parkings", sort switch
        {
            "least_busy" => "Minst drukke parkings",
            "most_free" => "Parkings met de meeste plaats",
            "nearest" => $"Parkings bij {origin!.Name}",
            _ => "Parkings",
        }, (origin is null ? ordered.OrderBy(p => ranked.Contains(p) ? 0 : 1) : ordered)
            .Take(CardItems).Select(p => CardParking(p, DistanceFor(p))).ToList(), null);

        return new
        {
            count = rows.Count,
            near = origin is null ? null : new { matched = origin.Name, kind = origin.Kind, radius_m = radius },
            least_busy_now = leastBusy is null ? null : Summary(leastBusy, DistanceFor(leastBusy)),
            most_free_spaces_now = mostFree is null ? null : Summary(mostFree, DistanceFor(mostFree)),
            parkings = ordered.Take(40).Select(p => Summary(p, DistanceFor(p))),
            note = rows.Count == 0 && origin is not null
                ? $"Geen parkings binnen {radius} m van {origin.Name} voor deze criteria; probeer een ruimere straal."
                : "Een parking zonder free_spaces heeft geen live meting; dan is alleen de capaciteit bekend. 'Minst druk' is de laagste bezettingsgraad.",
            distance_note = origin is null ? null : "Afstanden zijn in vogelvlucht, niet via de weg.",
        };
    }

    private async Task<object> GetParking(JsonObject args, List<AssistantCard> cards, CancellationToken ct)
    {
        var parking = await FindParking(Text(args, "parking"), ct);
        if (parking is null) return new { error = "Die parking kennen we niet. Gebruik list_parkings om de namen te zien." };

        var dto = parking.ToDto(DateTime.UtcNow);
        SetCard(cards, "parkings", "Parking", [CardParking(dto)], null);
        var local = StreetParkingZones.LocalTime(DateTime.UtcNow);
        var city = cityRates.For(dto.Slug, local);
        decimal? hourly = city?.Periods.FirstOrDefault(p => p.Key == city.ActiveKey)?.HourlyEur;
        return new
        {
            parking = Summary(dto),
            url = dto.Url,
            operator_name = dto.Operator,
            opening_hours = dto.OpeningHours,
            free_to_park = dto.IsFree,
            hourly_rate_eur_now = hourly,
            city_rate = city,
            manual_rate = dto.ManualRate,
            temporarily_closed = dto.Status?.TemporarilyClosed,
            measured_at_utc = dto.Status?.MeasuredAtUtc,
            has_live_data = dto.HasLiveData,
            public_access = dto.IsPublic,
            rate_note = city is null && dto.ManualRate is null && dto.IsFree != true
                ? "Voor deze parking zijn geen tarieven beschikbaar; dit betekent niet dat parkeren gratis is."
                : null,
        };
    }

    private async Task<object> GetParkingTrend(JsonObject args, CancellationToken ct)
    {
        var parking = await FindParking(Text(args, "parking"), ct);
        if (parking is null) return new { error = "Die parking kennen we niet. Gebruik list_parkings om de namen te zien." };

        var weekday = Int(args, "weekday");
        var hour = Int(args, "hour");
        if ((Text(args, "weekday") is not null && weekday is not (>= 0 and <= 6)) ||
            (Text(args, "hour") is not null && hour is not (>= 0 and <= 23)))
            return new { error = "Weekdag moet 0 tot 6 zijn (maandag is 0) en uur 0 tot 23." };

        var trend = await trends.ForParkingAsync(parking.Slug, 60, ct);
        if (trend is null) return new { error = "De parkeertrend is niet beschikbaar." };
        var cells = trend.Cells
            .Where(c => (weekday is null || c.Weekday == weekday) && (hour is null || c.Hour == hour))
            .ToArray();
        static object Cell(TrendCellDto c) => new
            {
                weekday = Weekdays[(c.Weekday + 1) % 7],
                hour = c.Hour,
                average_occupancy_percent = c.Occupancy,
                samples = c.Samples,
            };
        return new
        {
            parking = parking.Name,
            days = trend.Days,
            quietest_periods = cells.OrderBy(c => c.Occupancy).ThenBy(c => c.Weekday).ThenBy(c => c.Hour).Take(5).Select(Cell),
            busiest_periods = cells.OrderByDescending(c => c.Occupancy).ThenBy(c => c.Weekday).ThenBy(c => c.Hour).Take(5).Select(Cell),
            note = cells.Length == 0
                ? "Onvoldoende historische metingen voor deze periode."
                : "Historische gemiddelden, geen voorspelling of actuele bezetting. Alleen uren met minstens drie metingen.",
        };
    }

    private async Task<object> GetStreetParking(JsonObject args, CancellationToken ct)
    {
        var address = Text(args, "address");
        if (address is null) return new { error = "Geef een adres of plaats in Gent op." };
        var place = await ResolveAsync(address, ct);
        if (place is null) return new { error = "De plaats werd niet gevonden. Vraag om een duidelijker adres." };

        var zone = await streetParking.FindAsync(place.Lat, place.Lon, StreetParkingZones.LocalTime(DateTime.UtcNow), ct);
        return zone is null
            ? new { address = place.Label, error = "Geen tariefzone beschikbaar voor deze plaats; dit betekent niet dat parkeren gratis is." }
            : (object)new
            {
                address = place.Label,
                street_parking = zone,
                note = "De indicatie of parkeren nu betalend is houdt geen rekening met feestdagen. Verkeersborden hebben voorrang.",
            };
    }

    private async Task<object> GetRoadworks(JsonObject args, CancellationToken ct)
    {
        var address = Text(args, "location");
        if (address is null) return new { error = "Geef een adres, plaats of parking in Gent op." };
        var place = await ResolveAsync(address, ct);
        if (place is null) return new { error = "De plaats werd niet gevonden. Vraag om een duidelijker adres." };
        var works = await gent.GetNearbyRoadworksAsync(place.Lat, place.Lon, ct);
        static string? Short(string? text) => text is { Length: > 200 } ? text[..200] + "…" : text;
        return new
        {
            location = place.Label,
            radius_meters = 500,
            total_zones = works.Total,
            works = works.Works.Select(w => new
            {
                description = Short(w.Description),
                consequences = Short(w.Consequences),
                owner = Short(w.Owner),
                w.Start,
                w.End,
                url = Short(w.Url),
            }),
            note = "Lopende hinderzones binnen 500 meter; maximaal de acht dichtstbijzijnde. Een hinderzone is niet noodzakelijk een afzonderlijke werf of een blokkade van de parking. Ontbrekende informatie is onbekend.",
        };
    }

    private async Task<object> GetStats(CancellationToken ct)
    {
        var result = await Endpoints.Api.Stats(db, ct);
        return result is IValueHttpResult { Value: { } value } ? value : new { error = "Geen statistieken beschikbaar." };
    }

    private const int CardItems = 6;

    /// <summary>Een nieuw resultaat van hetzelfde soort vervangt het vorige; geen resultaat haalt het kaartje weg.</summary>
    private static void SetCard(List<AssistantCard> cards, string type, string title,
        IReadOnlyList<AssistantParkingItem>? parkings, IReadOnlyList<AssistantEventItem>? events)
    {
        cards.RemoveAll(c => c.Type == type);
        if ((parkings?.Count ?? events?.Count ?? 0) > 0) cards.Add(new AssistantCard(type, title, events, parkings));
    }

    private static AssistantParkingItem CardParking(ParkingDto p, int? distanceMeters = null)
    {
        var live = p.Status is { IsStale: false };
        return new AssistantParkingItem(
            p.Slug, p.Name, p.Address, p.Capacity,
            live ? p.Status!.Available : null, live ? p.Status!.Occupancy : null,
            p.Status?.IsOpen, p.Status?.IsStale ?? false, distanceMeters);
    }

    private static AssistantEventItem CardEvent(EventDto e) => new(
        e.Id, e.Name, e.StartsAtUtc,
        e.StartsAtUtc is { } s ? $"{DutchDate(StreetParkingZones.LocalTime(s))} om {StreetParkingZones.LocalTime(s):HH:mm}" : e.DayTimeLabel,
        e.Place, e.TicketPriceLabel, e.IsHappeningNow, e.Tags);

    private static object Summary(ParkingDto p, int? distanceMeters = null) => new
    {
        slug = p.Slug,
        name = p.Name,
        type = p.Kind,
        address = p.Address,
        capacity = p.Capacity,
        free_spaces = p.Status?.Available,
        occupancy_percent = p.Status?.Occupancy,
        open = p.Status?.IsOpen,
        measurement_is_stale = p.Status?.IsStale,
        in_low_emission_zone = p.InLowEmissionZone,
        distance_m = distanceMeters,
    };

    private async Task<Parking?> FindParking(string? text, CancellationToken ct)
    {
        if (text is null) return null;
        var parkingPath = false;
        if (Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        {
            text = url.AbsolutePath;
            if (!text.StartsWith("/parking/", StringComparison.OrdinalIgnoreCase)) return null;
        }
        if (text.StartsWith("/parking/", StringComparison.OrdinalIgnoreCase))
        {
            var path = text.Split('?', '#')[0].TrimEnd('/');
            var slug = Uri.UnescapeDataString(path["/parking/".Length..]);
            if (slug.Length == 0 || slug.Contains('/')) return null;
            text = slug;
            parkingPath = true;
        }
        var all = await db.Parkings.Include(p => p.Status).Include(p => p.ManualRate).AsNoTracking().ToListAsync(ct);
        if (parkingPath) return all.FirstOrDefault(p => p.Slug.Equals(text, StringComparison.OrdinalIgnoreCase));
        var wanted = Normalize(text);
        return all.FirstOrDefault(p => p.Slug == text || Normalize(p.Name) == wanted)
            ?? all.Where(p => wanted.Length >= 3 && (Normalize(p.Name).Contains(wanted) || wanted.Contains(Normalize(p.Name))))
                  .OrderBy(p => p.Name.Length).FirstOrDefault();
    }

    // ---------- evenementen ----------

    private async Task<object> SearchEvents(JsonObject args, List<AssistantCard> cards, CancellationToken ct)
    {
        var words = (Filter(args, "query") is { } q ? Normalize(q, keepSpaces: true) : "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var place = Filter(args, "place") is { } pl ? Normalize(pl) : null;
        var kind = Filter(args, "kind") is { } k ? Normalize(k) : null;
        // Gevraagde tags vertalen we naar tags die evenementen echt hebben ("hip hop" naar hip-hop, "kaartspelen" naar card-games).
        // Wat nergens bij past, zoeken we op betekenis.
        var requestedTags = (Text(args, "tags") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var resolvedTags = new List<ResolvedTag>();
        foreach (var t in requestedTags) resolvedTags.Add(await tagVocabulary.ResolveRequestedAsync(t, ct));
        var requiredTags = resolvedTags.Where(r => r.Tags.Count > 0).Select(r => r.Tags).ToList();
        var semanticText = string.Join(' ', new[] { Filter(args, "query") }.Concat(resolvedTags.Where(r => r.Tags.Count == 0).Select(r => r.Requested)).Where(t => !string.IsNullOrWhiteSpace(t)));
        var fromDate = Date(args, "from_date");
        var toDate = Date(args, "to_date");
        var includePast = Flag(args, "include_past") == true;
        var popular = string.Equals(Text(args, "sort"), "popular", StringComparison.OrdinalIgnoreCase);
        var limit = Math.Clamp(Int(args, "limit") ?? 8, 1, 15);
        var now = DateTime.UtcNow;

        // "Bij Sint-Jacobs": de plaats wordt opgezocht in de lijst van straten, bezienswaardigheden en zalen.
        LocationHit? origin = null;
        var radius = Math.Clamp(Int(args, "radius_m") ?? 600, 100, 3000);
        if (Filter(args, "near") is { } nearText)
        {
            origin = (await locations.FindAsync(nearText, 1, ct)).FirstOrDefault();
            if (origin is null)
                return new
                {
                    total_matches = 0,
                    note = $"De plaats '{nearText}' staat niet in de lijst van bekende plaatsen. Vraag naar een straat, plein of zaal in Gent, of zoek zonder 'near'.",
                };
        }

        // Zoeken op betekenis: evenementen waarvan naam, soort, tags en beschrijving dicht bij de vraag liggen.
        Dictionary<string, double>? similar = null;
        if (semanticText.Length > 0 && await embedder.TryEmbedAsync(semanticText, ct) is { } queryVector)
        {
            var maxDistance = rag.Value.MaxEventDistance;
            similar = (await db.Events.AsNoTracking().Where(e => e.Embedding != null)
                    .Select(e => new { e.Id, Distance = e.Embedding!.CosineDistance(queryVector) })
                    .OrderBy(x => x.Distance).Take(100).ToListAsync(ct))
                .Where(x => x.Distance <= maxDistance).ToDictionary(x => x.Id, x => x.Distance);
        }
        var matchedByMeaning = 0;

        int? DistanceTo(EventEntity e) =>
            origin is not null && e.Place is { Latitude: { } la, Longitude: { } lo }
                ? (int)Math.Round(Hotspots.DistanceMeters(origin.Lat, origin.Lon, la, lo))
                : null;

        var rows = (await db.Events.Include(e => e.Place).AsNoTracking().ToListAsync(ct))
            .Select(e => (Entity: e, Dto: ToDto(e).Normalize(now)))
            .Where(x => includePast || !x.Dto.IsPast)
            .Where(x => !x.Dto.IsOnline)
            .Where(x =>
            {
                var local = x.Dto.StartsAtUtc is { } s ? StreetParkingZones.LocalTime(s).Date : (DateTime?)null;
                if (fromDate is not null && (local is null || local < fromDate.Value.ToDateTime(TimeOnly.MinValue))) return false;
                if (toDate is not null && (local is null || local > toDate.Value.ToDateTime(TimeOnly.MinValue))) return false;
                if (place is not null && !Normalize(x.Dto.Place ?? "").Contains(place)) return false;
                if (kind is not null && !Normalize(x.Dto.Kind ?? "").Contains(kind)) return false;
                if (!requiredTags.All(any => any.Any(x.Dto.Tags.Contains))) return false;
                if (semanticText.Length == 0) return true;
                var haystack = Normalize($"{x.Dto.Name} {x.Dto.Place} {x.Dto.Kind} {x.Dto.SocialSummary}", keepSpaces: true);
                if (words.Length > 0 && words.All(haystack.Contains)) return true;
                if (similar is null || !similar.ContainsKey(x.Dto.Id)) return false;
                matchedByMeaning++;
                return true;
            })
            .ToList();

        // Zonder coördinaten van de plaats weten we niet hoe ver het is; die evenementen tellen we apart.
        var withoutLocation = 0;
        if (origin is not null)
        {
            withoutLocation = rows.Count(x => x.Entity.Place is not null && DistanceTo(x.Entity) is null);
            rows = rows.Where(x => DistanceTo(x.Entity) is { } d && d <= radius).ToList();
        }

        var ordered = popular
            ? rows.OrderByDescending(x => (x.Dto.InterestedCount ?? 0) + (x.Dto.GoingCount ?? 0))
            : origin is not null
                ? rows.OrderBy(x => x.Dto.StartsAtUtc is null).ThenBy(x => x.Dto.StartsAtUtc).ThenBy(x => DistanceTo(x.Entity))
                : rows.OrderBy(x => x.Dto.StartsAtUtc is null).ThenBy(x => x.Dto.StartsAtUtc);

        SetCard(cards, "events", "Evenementen", null, ordered.Take(CardItems).Select(x => CardEvent(x.Dto)).ToList());

        return new
        {
            total_matches = rows.Count,
            note = rows.Count == 0
                ? origin is null
                    ? "Geen evenementen gevonden voor deze criteria; probeer eventueel een ruimere periode."
                    : $"Geen evenementen binnen {radius} m van {origin.Name} voor deze criteria; probeer een ruimere periode of straal."
                : null,
            near = origin is null ? null : new { matched = origin.Name, kind = origin.Kind, radius_m = radius, events_without_known_location = withoutLocation },
            tags_understood = resolvedTags.Count == 0 ? null : resolvedTags.Select(r => new { asked = r.Requested, tags = r.Tags, via = r.Via }),
            matched_by_meaning = matchedByMeaning == 0 ? (int?)null : matchedByMeaning,
            shown = Math.Min(limit, rows.Count),
            events = ordered.Take(limit).Select(x => Summary(x.Dto, DistanceTo(x.Entity))),
        };
    }

    private async Task<object> GetEvent(JsonObject args, List<AssistantAction> actions, CancellationToken ct)
    {
        var wanted = Text(args, "event");
        if (wanted is null) return new { error = "Geef de id of de naam van het evenement." };

        var all = await db.Events.Include(e => e.Place).ToListAsync(ct);
        var normalized = Normalize(wanted);
        var e = all.FirstOrDefault(x => x.Id == wanted)
            ?? all.Where(x => Normalize(x.Name) == normalized).FirstOrDefault()
            ?? all.Where(x => normalized.Length >= 3 && Normalize(x.Name).Contains(normalized))
                  .OrderBy(x => x.IsPast).ThenBy(x => x.StartsAtUtc).FirstOrDefault();
        if (e is null) return new { error = "Dat evenement kennen we niet. Gebruik search_events om het te zoeken." };

        if (e.DescriptionFetchedAtUtc is null)
        {
            var text = await descriptions.FetchAsync(e.Id, ct);
            if (text is not null)
            {
                e.Description = text.Length == 0 ? null : text;
                e.DescriptionFetchedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }

        // Wie naar één evenement vraagt, komt op de pagina van dat evenement terecht.
        actions.Add(new AssistantAction("navigate", $"/events/{Uri.EscapeDataString(e.Id)}"));

        var description = e.Description is { Length: > 1200 } d ? d[..1200] + "…" : e.Description;
        return new { page_opened = true, details = Summary(ToDto(e).Normalize(DateTime.UtcNow)), description, social_summary = e.SocialSummary, went = e.WentCount };
    }

    private static EventDto ToDto(EventEntity e) => new(
        e.Id, e.Url, e.Name, e.CoverImageUrl, e.CoverAccessibilityCaption, e.IsOnline, e.IsPast,
        e.IsHappeningNow, e.StartsAtUtc, e.DayTimeLabel, e.Place?.Name,
        e.Kind, e.SocialSummary, e.InterestedCount, e.GoingCount, e.WentCount, e.TicketPriceLabel, e.Tags);

    private static object Summary(EventDto e, int? distanceMeters = null)
    {
        string? when = null;
        if (e.StartsAtUtc is { } s)
        {
            var local = StreetParkingZones.LocalTime(s);
            when = $"{DutchDate(local)} om {local:HH:mm}";
        }
        return new
        {
            id = e.Id,
            name = e.Name,
            starts = when ?? e.DayTimeLabel,
            starts_date = e.StartsAtUtc is { } d ? StreetParkingZones.LocalTime(d).ToString("yyyy-MM-dd") : null,
            happening_now = e.IsHappeningNow,
            place = e.Place,
            kind = e.Kind,
            tags = e.Tags,
            price = e.TicketPriceLabel,
            interested = e.InterestedCount,
            going = e.GoingCount,
            distance_m = distanceMeters,
            url = e.Url,
        };
    }

    private async Task<object> GetHotspots(JsonObject args, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var today = Hotspots.DayOf(now);
        var day = Date(args, "date") ?? today;
        if (day < today.AddDays(-1) || day > today.AddDays(90))
            return new { error = "Hotspots bestaan van gisteren tot negentig dagen vooruit." };

        var result = await hotspots.ForDayAsync(day, now, ct);
        return new
        {
            date = result.Date,
            complete = result.Complete,
            hotspots = result.Hotspots.Take(8).Select(h => new
            {
                name = h.Name,
                interest = h.Interest,
                busiest_of_the_day = h.Kind == Hotspots.KindTop,
                events = h.Events.Take(3).Select(e => new { e.Id, e.Name, e.Interest }),
            }),
            note = result.Complete ? null : "Nog niet alle plaatsen zijn opgezocht; de lijst kan aangevuld worden.",
        };
    }

    // ---------- routes ----------

    private async Task<object> PlanRoute(JsonObject args, List<AssistantAction> actions, CancellationToken ct)
    {
        var ez = Flag(args, "ez_park") == true;
        var mode = ez ? "car" : Text(args, "mode")?.ToLowerInvariant() ?? "foot";
        if (mode is not ("foot" or "bike" or "car" or "transit")) return new { error = "Vervoermiddel moet foot, bike, car of transit zijn." };

        var end = await ResolveAsync(Text(args, "to"), ct);
        if (end is null) return new { error = "De bestemming werd niet gevonden. Vraag de gebruiker om een duidelijker adres of plaats." };
        var start = Text(args, "from") is { } f ? await ResolveAsync(f, ct) : null;
        if (Text(args, "from") is not null && start is null) return new { error = "Het vertrekpunt werd niet gevonden." };

        var depart = Math.Clamp(Int(args, "depart_in_minutes") ?? 0, 0, 720);
        var lez = Flag(args, "avoid_lez") ?? (ez ? true : null);
        if (mode != "car") lez = null;

        // Eén actie met alle opties: het scherm zet ze en berekent en tekent de route zelf.
        actions.Add(new AssistantAction("route", "/route", Start: start, End: end, Mode: mode, EzPark: ez,
            Lez: lez, Charging: mode == "car" ? Flag(args, "show_charging_stations") : null,
            RentalBikes: mode == "bike" ? Flag(args, "show_rental_bikes") : null,
            Works: Flag(args, "show_roadworks"), DepartInMinutes: depart > 0 ? depart : null));

        if (start is null)
            return new { opened = true, destination = end.Label, note = "De routepagina is geopend met de bestemming ingevuld. De browser probeert de locatie van de gebruiker als start te gebruiken; als dat niet lukt moet de gebruiker een startpunt kiezen. De route en duur zijn nog niet berekend." };

        if (ez) return await EzParkSummary(start, end, depart, lez ?? true, ct);

        if (mode == "transit")
        {
            var r = await transit.PlanAsync(start.Lat, start.Lon, end.Lat, end.Lon, ct, DateTime.Now.AddMinutes(depart));
            return r is null
                ? new { opened = true, error = "Er is geen OV-route gevonden." }
                : (object)new
                {
                    opened = true, mode, from = start.Label, to = end.Label,
                    minutes = Math.Round(r.DurationMinutes), departs = r.DepartureAt.ToString("HH:mm"), arrives = r.ArrivalAt.ToString("HH:mm"),
                    legs = r.Legs.Select(l => $"{l.DepartureAt:HH:mm} {(l.Line is null ? l.Mode : $"{l.Mode} {l.Line}")}: {l.From} → {l.To}"),
                };
        }

        var apiMode = mode switch { "car" => "car", "bike" => "cycling-regular", _ => "foot-walking" };
        var route = await routes.PlanAsync(start.Lat, start.Lon, end.Lat, end.Lon, apiMode, mode == "car" && lez == true, ct);
        return route is null
            ? new { opened = true, error = "De route kon niet berekend worden." }
            : new
            {
                opened = true, mode, from = start.Label, to = end.Label,
                km = Math.Round(route.DistanceKm, 1), minutes = Math.Round(route.DurationMinutes),
                summary = route.RouteSummary, lez_warning = route.LezWarning,
            };
    }

    private async Task<object> EzParkSummary(AssistantPlace start, AssistantPlace end, int depart, bool avoidLez, CancellationToken ct)
    {
        var result = await ezPark.PlanAsync(new EzParkRequest(start.Lat, start.Lon, end.Lat, end.Lon, depart, avoidLez), ct);
        if (result is null || result.Options.Length == 0)
            return new { opened = true, error = "EZ Park vond geen parking.", warning = result?.Warning };

        return new
        {
            opened = true,
            from = start.Label,
            to = end.Label,
            warning = result.Warning,
            options = result.Options.Take(3).Select(o =>
            {
                var best = o.Variants.OrderBy(v => v.TotalMinutes).FirstOrDefault();
                var city = cityRates.For(o.Slug, StreetParkingZones.LocalTime(DateTime.UtcNow));
                return new
                {
                    parking = o.Name,
                    free_spaces = o.Available,
                    capacity = o.Capacity,
                    drive_minutes = Math.Round(o.DriveMinutes),
                    then = best is null ? null : $"{(best.Type == "walk" ? "te voet" : "met het openbaar vervoer")} naar de bestemming",
                    total_minutes = best is null ? (double?)null : Math.Round(best.TotalMinutes),
                    hourly_rate_eur = city?.Periods.FirstOrDefault(p => p.Key == city.ActiveKey)?.HourlyEur ?? o.ManualRate?.WeekdayHourlyEur,
                };
            }),
        };
    }

    // ---------- scherm ----------

    private static readonly Dictionary<string, string> Pages = new()
    {
        ["events"] = "/events",
        ["route"] = "/route",
        ["friends"] = "/vrienden",
        ["about"] = "/over",
    };

    private async Task<object> OpenPage(JsonObject args, List<AssistantAction> actions, CancellationToken ct)
    {
        var page = Text(args, "page")?.ToLowerInvariant();
        var target = Text(args, "target");

        switch (page)
        {
            case "parking":
                var parking = await FindParking(target, ct);
                if (parking is null) return new { error = "Die parking kennen we niet." };
                actions.Add(new AssistantAction("navigate", $"/parking/{Uri.EscapeDataString(parking.Slug)}"));
                return new { opened = parking.Name };
            case "event":
                if (target is null) return new { error = "Geef de id of de naam van het evenement." };
                var events = await db.Events.AsNoTracking().ToListAsync(ct);
                var wanted = Normalize(target);
                var e = events.FirstOrDefault(x => x.Id == target)
                    ?? events.Where(x => wanted.Length >= 3 && Normalize(x.Name).Contains(wanted)).OrderBy(x => x.IsPast).ThenBy(x => x.StartsAtUtc).FirstOrDefault();
                if (e is null) return new { error = "Dat evenement kennen we niet." };
                actions.Add(new AssistantAction("navigate", $"/events/{Uri.EscapeDataString(e.Id)}"));
                return new { opened = e.Name };
            default:
                if (page is null || !Pages.TryGetValue(page, out var path))
                    return new { error = "Pagina moet events, route, friends, about, parking of event zijn." };
                actions.Add(new AssistantAction("navigate", path));
                return new { opened = page };
        }
    }

    private static object SetMapOptions(JsonObject args, List<AssistantAction> actions)
    {
        var lez = Flag(args, "low_emission_zone");
        var charging = Flag(args, "charging_stations");
        var bikes = Flag(args, "rental_bikes");
        var works = Flag(args, "roadworks");
        var ez = Flag(args, "ez_park");
        if (lez is null && charging is null && bikes is null && works is null && ez is null)
            return new { error = "Geef minstens één kaartoptie op." };

        actions.Add(new AssistantAction("route", "/route", EzPark: ez, Lez: lez, Charging: charging, RentalBikes: bikes, Works: works));
        return new { applied = new { low_emission_zone = lez, charging_stations = charging, rental_bikes = bikes, roadworks = works, ez_park = ez } };
    }

    // ---------- plaatsen opzoeken ----------

    private async Task<AssistantPlace?> ResolveAsync(string? text, CancellationToken ct)
    {
        if (text is null) return null;

        var parking = await FindParking(text, ct);
        if (parking is not null) return new AssistantPlace(parking.Latitude, parking.Longitude, parking.Name);

        using var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(8);
        var addressLike = text.Any(char.IsDigit);
        try
        {
            if (addressLike && await FlemishAsync(http, text, ct) is { } address) return address;
            if (await PlaceLookup.FindAsync(http, text, ct) is { } place) return new AssistantPlace(place.Lat, place.Lon, text);
            return addressLike ? null : await FlemishAsync(http, text, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning(ex, "Plaats opzoeken voor de assistent mislukte.");
            return null;
        }
    }

    private static async Task<AssistantPlace?> FlemishAsync(HttpClient http, string text, CancellationToken ct)
    {
        var q = text.Contains("gent", StringComparison.OrdinalIgnoreCase) ? text : $"{text} Gent";
        using var res = await http.GetAsync($"https://geo.api.vlaanderen.be/geolocation/v4/Location?c=5&q={Uri.EscapeDataString(q)}", ct);
        if (!res.IsSuccessStatusCode) return null;

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("LocationResult", out var hits)) return null;

        JsonElement? chosen = null;
        foreach (var hit in hits.EnumerateArray())
        {
            chosen ??= hit;
            if (hit.TryGetProperty("Municipality", out var m) && string.Equals(m.GetString(), "Gent", StringComparison.OrdinalIgnoreCase))
            {
                chosen = hit;
                break;
            }
        }
        if (chosen is not { } c || !c.TryGetProperty("Location", out var loc)) return null;
        return new AssistantPlace(
            loc.GetProperty("Lat_WGS84").GetDouble(),
            loc.GetProperty("Lon_WGS84").GetDouble(),
            c.TryGetProperty("FormattedAddress", out var label) ? label.GetString() ?? text : text);
    }

    // ---------- argumenten ----------

    // Kleine modellen sturen getallen en booleans soms als tekst; daarom lezen we alles tolerant.
    private static string? Text(JsonObject a, string key) =>
        a[key] is JsonValue v && v.ToString().Trim() is { Length: > 0 } s && !s.Equals("null", StringComparison.OrdinalIgnoreCase) ? s : null;

    // Kleine modellen vullen een filter graag in met "alles" of "geen"; dat betekent: niet filteren.
    private static readonly HashSet<string> NoFilter = ["alles", "all", "any", "geen", "none", "n/a", "na", "onbekend", "unknown", "evenement", "evenementen", "event", "events"];

    private static string? Filter(JsonObject a, string key) =>
        Text(a, key) is { } v && !NoFilter.Contains(v.Trim().ToLowerInvariant()) ? v : null;

    private static bool? Flag(JsonObject a, string key) => Text(a, key)?.ToLowerInvariant() switch
    {
        "true" or "ja" or "yes" or "1" => true,
        "false" or "nee" or "no" or "0" => false,
        _ => null,
    };

    private static int? Int(JsonObject a, string key) =>
        int.TryParse(Text(a, key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    private static DateOnly? Date(JsonObject a, string key) =>
        DateOnly.TryParseExact(Text(a, key), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Kleine letters zonder accenten en leestekens, zodat "Sint-Pietersplein" en "sint pietersplein" gelijk zijn.</summary>
    public static string Normalize(string value, bool keepSpaces = false)
    {
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (keepSpaces && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    // ---------- definities voor het model ----------

    private static JsonArray BuildDefinitions()
    {
        static JsonObject P(string type, string description, params string[] values)
        {
            var p = new JsonObject { ["type"] = type, ["description"] = description };
            if (values.Length > 0) p["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
            return p;
        }

        static JsonObject Tool(string name, string description, JsonObject? properties = null, params string[] required) => new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties ?? new JsonObject(),
                    ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                },
            },
        };

        return new JsonArray(
            Tool("list_parkings",
                "Lijst van de parkings en park-and-rides in Gent met de live bezetting. Zoek met near parkings in de buurt van een plaats. Het antwoord bevat least_busy_now (de minst drukke parking nu) en most_free_spaces_now (de meeste vrije plaatsen).",
                new JsonObject
                {
                    ["kind"] = P("string", "Soort plek.", "garage", "park-and-ride", "bicycle"),
                    ["only_with_space"] = P("boolean", "Alleen plekken met minstens één vrije plaats."),
                    ["query"] = P("string", "Deel van de naam van een parking, niet van de plaats waar je wilt parkeren."),
                    ["near"] = P("string", "Plaats, straat, plein of oriëntatiepunt in Gent waar parkings in de buurt worden gezocht, bijvoorbeeld 'Korenmarkt'."),
                    ["radius_m"] = P("integer", "Straal rond near in vogelvlucht, in meter, 100 tot 3000; standaard 600."),
                    ["sort"] = P("string", "Volgorde: nearest (standaard bij near), least_busy, most_free of name.", "nearest", "least_busy", "most_free", "name"),
                }),
            Tool("get_parking",
                "Alle details van één parking: bezetting, adres, openingsuren en beschikbare tarieven.",
                new JsonObject { ["parking"] = P("string", "Naam, slug of URL van de parking.") }, "parking"),
            Tool("get_parking_trend",
                "Historische gemiddelde bezetting van één parking per weekdag en uur. Gebruik voor vragen wanneer het gewoonlijk rustig of druk is; dit is geen voorspelling.",
                new JsonObject
                {
                    ["parking"] = P("string", "Naam of slug van de parking."),
                    ["weekday"] = P("integer", "Weekdag: maandag 0 tot zondag 6. Laat weg voor alle dagen."),
                    ["hour"] = P("integer", "Lokaal uur van 0 tot 23. Laat weg voor alle uren."),
                }, "parking"),
            Tool("get_street_parking",
                "Zoek de indicatieve parkeerzone, regels en tarieven voor parkeren op straat bij een adres of plaats in Gent; niet voor tarieven van een parkeergarage.",
                new JsonObject { ["address"] = P("string", "Adres of plaats in Gent.") }, "address"),
            Tool("get_roadworks",
                "Zoek lopende wegenwerken en hinderzones binnen 500 meter van een parking, adres of plaats in Gent. Dit bepaalt niet of een parking bereikbaar is.",
                new JsonObject { ["location"] = P("string", "Naam, URL of adres van de parking of plaats.") }, "location"),
            Tool("get_stats", "Totaal aantal vrije autoplaatsen en de gemiddelde bezetting over alle gemeten parkings."),
            Tool("search_events",
                "Zoek evenementen in Gent in de databank en geef hun namen, tijd en plaats. Gebruik dit voor elke vraag naar evenementen op een dag, in een periode, op een plek of van een soort, bijvoorbeeld 'welke evenementen zijn er op oudejaarsavond'. Voor één dag: from_date en to_date gelijk.",
                new JsonObject
                {
                    ["query"] = P("string", "Zoekwoorden of een omschrijving van waar het over gaat; ook evenementen die er qua betekenis op lijken worden gevonden, zoals 'kaartspelen' voor een Pokémon-ruilbeurs."),
                    ["from_date"] = P("string", "Vanaf deze datum, jjjj-mm-dd."),
                    ["to_date"] = P("string", "Tot en met deze datum, jjjj-mm-dd."),
                    ["place"] = P("string", "Naam van de zaal of plaats."),
                    ["near"] = P("string", "Alleen evenementen in de buurt van deze plek: een straat, plein, bezienswaardigheid of zaal in Gent, zoals 'Sint-Jacobs' of 'Korenmarkt'. Gebruik dit voor 'bij', 'vlakbij' of 'in de buurt van'."),
                    ["radius_m"] = P("integer", "Straal rond 'near' in meter, 100 tot 3000; standaard 600."),
                    ["kind"] = P("string", "Soort evenement, bijvoorbeeld muziek of theater."),
                    ["tags"] = P("string", "Alleen evenementen met al deze tags, gescheiden door komma's, bijvoorbeeld 'techno, free'. Bekende tags: " + string.Join(", ", EventTags.Listed) + ". Een andere naam of spelling ('hip hop', 'kaartspelen') wordt gekoppeld aan de dichtstbijzijnde tag. Niet alle evenementen hebben al tags."),
                    ["sort"] = P("string", "Volgorde: soon (eerstvolgende, standaard) of popular (meeste interesse).", "soon", "popular"),
                    ["limit"] = P("integer", "Hoeveel evenementen, 1 tot 15."),
                    ["include_past"] = P("boolean", "Ook voorbije evenementen."),
                }),
            Tool("get_event",
                "Alle details van één evenement uit de databank (beschrijving, tijd, plaats, prijs, interesse). De gebruiker wordt daarbij naar de pagina van dat evenement gebracht. Gebruik dit zodra de vraag over één bepaald evenement gaat.",
                new JsonObject { ["event"] = P("string", "De id of de naam van het evenement.") }, "event"),
            Tool("get_hotspots",
                "Waar het op een dag druk wordt in Gent, gebaseerd op de evenementen.",
                new JsonObject { ["date"] = P("string", "jjjj-mm-dd; standaard vandaag.") }),
            Tool("plan_route",
                "Plan een route met het gekozen vervoermiddel en toon ze op de kaart van de routepagina. Dit is de enige functie voor routes: te voet, fiets, auto, openbaar vervoer en EZ Park (parkeren en dan verder). Zonder 'from' start de route bij de locatie van de gebruiker.",
                new JsonObject
                {
                    ["to"] = P("string", "Bestemming: adres, plaats, evenementzaal of parking."),
                    ["from"] = P("string", "Vertrekpunt; laat weg om de locatie van de gebruiker te gebruiken."),
                    ["mode"] = P("string", "Vervoermiddel: foot (te voet), bike (fiets), car (auto) of transit (bus/tram).", "foot", "bike", "car", "transit"),
                    ["depart_in_minutes"] = P("integer", "Over hoeveel minuten de gebruiker vertrekt (0 tot 720); standaard nu."),
                    ["ez_park"] = P("boolean", "EZ Park: de beste open parking bij de bestemming, daarna te voet of met het OV verder. Geldt voor de auto."),
                    ["avoid_lez"] = P("boolean", "Alleen auto: de lage-emissiezone vermijden."),
                    ["show_charging_stations"] = P("boolean", "Alleen auto: laadpalen tonen."),
                    ["show_rental_bikes"] = P("boolean", "Alleen fiets: deelfietsen (Dott, Bolt) tonen."),
                    ["show_roadworks"] = P("boolean", "Wegenwerken op de kaart tonen."),
                }, "to"),
            Tool("open_page",
                "Open een pagina van de site voor de gebruiker.",
                new JsonObject
                {
                    ["page"] = P("string", "De pagina.", "events", "route", "friends", "about", "parking", "event"),
                    ["target"] = P("string", "Alleen bij parking of event: de naam of id."),
                }, "page"),
            Tool("get_about_info",
                "Informatie van de Over-pagina: waar de gegevens vandaan komen, welke datasets er zijn, wat de site niet is, hoe ze kloppen en wie het maakte. Gebruik dit voor vragen over de site zelf.",
                new JsonObject { ["topic"] = P("string", "Onderwerp.", "source", "limitations", "accuracy", "data", "origin", "all") }),
            Tool("set_map_options",
                "Zet kaartopties aan of uit op de routepagina: lage-emissiezone, laadpalen, deelfietsen, wegenwerken of EZ Park.",
                new JsonObject
                {
                    ["low_emission_zone"] = P("boolean", "De lage-emissiezone tonen en vermijden."),
                    ["charging_stations"] = P("boolean", "Laadpalen tonen."),
                    ["rental_bikes"] = P("boolean", "Deelfietsen tonen (bij fietsroutes)."),
                    ["roadworks"] = P("boolean", "Wegenwerken tonen."),
                    ["ez_park"] = P("boolean", "EZ Park aan of uit."),
                }));
    }
}
