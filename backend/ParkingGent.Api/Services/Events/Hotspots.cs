using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services.Events;

public sealed record HotspotEventDto(string Id, string Name, int Interest, DateTime? StartsAtUtc, bool IsHappeningNow);

/// <summary>
/// Eén hotspot op de kaart. <c>Kind</c> is "top" voor de populairste van de dag en "drempel" voor de overige
/// die boven de drempel zitten; <c>Interest</c> (geïnteresseerd plus gaan) bepaalt de grootte.
/// </summary>
public sealed record HotspotDto(
    string Id, string Name, double Lat, double Lon, int Interest, string Kind, int Rank,
    IReadOnlyList<HotspotEventDto> Events);

/// <summary>
/// <c>Complete</c> is false zolang er plaatsen zijn waarvan de coördinaten nog niet gezocht zijn; de hotspots
/// kunnen dan nog aangevuld worden en het antwoord wordt niet bewaard, dus een volgende aanvraag zoekt verder.
/// </summary>
public sealed record HotspotsDto(string Date, IReadOnlyList<HotspotDto> Hotspots, bool Complete = true);

/// <summary>
/// Waar het vandaag druk wordt: de evenementen van één dag worden per plek opgeteld, plekken vlak bij elkaar
/// worden samengevoegd, en wat boven de drempel zit of tot de populairste van de dag hoort is een hotspot.
/// <para>
/// Evenementen hebben geen coördinaten van Facebook. De plaats wordt daarom bij de eerste keer dat ze kan
/// meetellen opgezocht (zie <see cref="PlaceLookup"/>) en bij de plaats bewaard. Per aanvraag zoeken we er
/// hoogstens <see cref="HotspotOptions.MaxGeocodesPerCall"/>, de populairste eerst; de rest volgt bij de
/// volgende aanvraag, dus de eerste dag na een import kan een hotspot nog even ontbreken.
/// </para>
/// </summary>
public sealed class Hotspots(AppDbContext db, HttpClient http, IOptions<HotspotOptions> options, ILogger<Hotspots> log)
{
    private static readonly TimeZoneInfo Brussels = ResolveBrussels();
    private static readonly SemaphoreSlim GeocodeGate = new(1, 1);
    private static readonly TimeSpan RetryFailed = TimeSpan.FromDays(7);

    // Dezelfde grenzen als GENT_BOUNDS in de website.
    private const double MinLat = 50.96, MaxLat = 51.15, MinLon = 3.55, MaxLon = 3.9;
    private const int MaxEventsPerHotspot = 8;

    public const string KindTop = "top";
    public const string KindThreshold = "drempel";

    /// <summary>De dag zoals een Gentenaar hem telt, niet zoals de server in UTC.</summary>
    public static DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Brussels));

    public async Task<HotspotsDto> ForDayAsync(DateOnly day, DateTime nowUtc, CancellationToken ct)
    {
        var o = options.Value;
        var dayStart = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Brussels);
        var dayEnd = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Brussels);
        var isToday = DayOf(nowUtc) == day;

        var rows = await db.Events.AsNoTracking()
            .Where(e => e.PlaceId != null && !e.IsOnline && !e.IsPast
                && ((e.StartsAtUtc >= dayStart && e.StartsAtUtc < dayEnd) || (isToday && e.IsHappeningNow)))
            .Select(e => new Row(e.Id, e.Name, e.PlaceId!, e.InterestedCount, e.GoingCount, e.StartsAtUtc, e.IsHappeningNow))
            .ToListAsync(ct);

        bool InDay(Row r) => r.StartsAtUtc >= dayStart && r.StartsAtUtc < dayEnd;
        var events = rows
            .Where(r => InDay(r) || !EventLiveState.IsStale(r.StartsAtUtc, nowUtc))
            .Select(r => (r.PlaceId, Event: new HotspotEventDto(
                r.Id, r.Name, (r.Interested ?? 0) + (r.Going ?? 0), r.StartsAtUtc, r.IsHappeningNow && !EventLiveState.IsStale(r.StartsAtUtc, nowUtc))))
            .Where(x => x.Event.Interest > 0)
            .ToList();
        if (events.Count == 0) return new HotspotsDto(day.ToString("yyyy-MM-dd"), []);

        var byPlace = events
            .GroupBy(x => x.PlaceId)
            .Select(g => (PlaceId: g.Key, Interest: g.Sum(x => x.Event.Interest), Events: g.Select(x => x.Event).ToList()))
            .OrderByDescending(g => g.Interest).ThenBy(g => g.PlaceId, StringComparer.Ordinal)
            .ToList();

        var (places, complete) = await GeocodeAsync(byPlace.Select(g => g.PlaceId).ToList(), nowUtc, o, ct);

        var located = byPlace
            .Where(g => places.TryGetValue(g.PlaceId, out var p) && p.Latitude is not null && p.Longitude is not null)
            .Select(g => (g.PlaceId, g.Interest, g.Events, Place: places[g.PlaceId]))
            .ToList();

        // Gulzig, van populair naar minder populair: een plek sluit aan bij de eerste hotspot waarvan het
        // beginpunt dichtbij genoeg ligt. Vergelijken met het beginpunt (niet met het zwaartepunt) houdt
        // de uitkomst voorspelbaar, en het beginpunt is de plek waar de meeste mensen naartoe willen.
        var clusters = new List<Cluster>();
        foreach (var g in located)
        {
            var lat = g.Place.Latitude!.Value;
            var lon = g.Place.Longitude!.Value;
            var home = clusters.FirstOrDefault(c => DistanceMeters(c.SeedLat, c.SeedLon, lat, lon) <= o.ClusterMeters);
            if (home is null) clusters.Add(home = new Cluster(g.PlaceId, g.Place.Name, lat, lon));
            home.Add(lat, lon, g.Interest, g.Events);
        }

        var ranked = clusters.OrderByDescending(c => c.Interest).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var top = ranked.Take(Math.Max(0, o.TopCount)).ToHashSet();
        var overThreshold = ranked.Where(c => c.Interest >= o.MinInterested).Take(Math.Max(0, o.MaxPerDay)).ToHashSet();

        var result = ranked
            .Select((c, i) => (c, rank: i + 1))
            .Where(x => top.Contains(x.c) || overThreshold.Contains(x.c))
            .Select(x => new HotspotDto(
                x.c.Id, ShortName(x.c.Name), x.c.Lat, x.c.Lon, x.c.Interest,
                top.Contains(x.c) ? KindTop : KindThreshold, x.rank,
                x.c.Events.OrderByDescending(e => e.Interest).ThenBy(e => e.StartsAtUtc).Take(MaxEventsPerHotspot).ToList()))
            .ToList();
        return new HotspotsDto(day.ToString("yyyy-MM-dd"), result, complete);
    }

    /// <summary>
    /// Voor de achtergrondtaak: zoekt de coördinaten van plaatsen die er nog geen hebben, zonder de grenzen die
    /// een bezoeker aan een aanvraag mag kosten. Dezelfde regels voor opnieuw proberen en dezelfde poort.
    /// </summary>
    public async Task GeocodePlacesAsync(IReadOnlyList<string> placeIds, int max, CancellationToken ct)
    {
        var o = options.Value;
        await GeocodeAsync(placeIds, DateTime.UtcNow,
            new HotspotOptions { MaxGeocodesPerCall = max, GeocodeBudgetSeconds = Math.Max(30, max * 3), GeocodePauseMs = o.GeocodePauseMs }, ct);
    }

    /// <summary>
    /// Zoekt de coördinaten van plaatsen die er nog geen hebben (populairste eerst, beperkt per aanvraag) en
    /// geeft alle gevraagde plaatsen terug. Eén zoekactie tegelijk in het hele proces, want Nominatim vraagt
    /// om hoogstens één aanvraag per seconde.
    /// </summary>
    private async Task<(Dictionary<string, EventPlaceEntity> Places, bool Complete)> GeocodeAsync(
        IReadOnlyList<string> placeIds, DateTime nowUtc, HotspotOptions o, CancellationToken ct)
    {
        await GeocodeGate.WaitAsync(ct);
        try
        {
            var places = await db.EventPlaces.Where(p => placeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var pending = placeIds
                .Where(id => places.TryGetValue(id, out var p) && p.Latitude is null
                    && (p.GeocodedAtUtc is null || p.GeocodedAtUtc < nowUtc - RetryFailed))
                .Take(Math.Max(0, o.MaxGeocodesPerCall))
                .ToList();

            var started = DateTime.UtcNow;
            var first = true;
            foreach (var id in pending)
            {
                if (!first && DateTime.UtcNow - started > TimeSpan.FromSeconds(o.GeocodeBudgetSeconds)) break;
                if (!first && o.GeocodePauseMs > 0) await Task.Delay(o.GeocodePauseMs, ct);
                first = false;

                var place = places[id];
                var (hit, transient) = await FindAsync(place.Name, o, ct);
                // Een haperende verbinding is geen "niet gevonden": dan proberen we het bij de volgende aanvraag opnieuw.
                if (hit is null && transient) continue;

                place.GeocodedAtUtc = nowUtc;
                if (hit is not null)
                {
                    place.Latitude = hit.Lat;
                    place.Longitude = hit.Lon;
                }
            }
            if (pending.Count > 0) await db.SaveChangesAsync(ct);

            var complete = !placeIds.Any(id => places.TryGetValue(id, out var p) && p.Latitude is null
                && (p.GeocodedAtUtc is null || p.GeocodedAtUtc < nowUtc - RetryFailed));
            return (places, complete);
        }
        finally
        {
            GeocodeGate.Release();
        }
    }

    private async Task<(PlaceHit? Hit, bool Transient)> FindAsync(string place, HotspotOptions o, CancellationToken ct)
    {
        var transient = false;
        var first = true;
        foreach (var query in Candidates(place))
        {
            if (!first && o.GeocodePauseMs > 0) await Task.Delay(o.GeocodePauseMs, ct);
            first = false;
            try
            {
                var hit = await PlaceLookup.FindAsync(http, query, ct);
                if (hit is { } h && h.Lat is >= MinLat and <= MaxLat && h.Lon is >= MinLon and <= MaxLon) return (hit, false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                log.LogWarning(ex, "Plaats {Place} opzoeken via '{Query}' mislukt", place, query);
                transient = true;
            }
        }
        return (null, transient);
    }

    /// <summary>
    /// De zoektermen voor een plaatsnaam, van specifiek naar algemeen. Het adres staat achteraan
    /// ("De Vooruit, Sint-Pietersnieuwstraat 23, Ghent"); daarna de naam zelf, ook zonder "in Gent"
    /// en zonder soortwoord ("Club Wintercircus" wordt "Wintercircus"). Dezelfde volgorde als eventGeo.ts.
    /// </summary>
    public static IReadOnlyList<string> Candidates(string place)
    {
        var parts = place.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>();
        if (place.Any(char.IsDigit))
        {
            list.Add(place.Trim());
            var numbered = Array.FindIndex(parts, p => p.Any(char.IsDigit));
            if (numbered > 0) list.Add(string.Join(", ", parts[numbered..]));
        }

        var name = parts.Length > 0 ? parts[0] : place.Trim();
        var bare = Regex.Replace(name, @"\s+(in\s+)?(gent|ghent)$", "", RegexOptions.IgnoreCase);
        var noKind = Regex.Replace(bare, @"^(club|feestzaal|muziekcentrum|kunstencentrum)\s+", "", RegexOptions.IgnoreCase);
        list.AddRange([name, bare, noKind]);
        return list.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
    }

    /// <summary>"De Vooruit, Sint-Pietersnieuwstraat 23, Ghent" wordt "De Vooruit".</summary>
    private static string ShortName(string place) => place.Split(',', 2)[0].Trim();

    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6_371_000;
        double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Sqrt(a));
    }

    private static TimeZoneInfo ResolveBrussels()
    {
        foreach (var id in new[] { "Europe/Brussels", "Romance Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Utc;
    }

    private sealed record Row(string Id, string Name, string PlaceId, int? Interested, int? Going, DateTime? StartsAtUtc, bool IsHappeningNow);

    private sealed class Cluster(string id, string name, double seedLat, double seedLon)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public double SeedLat { get; } = seedLat;
        public double SeedLon { get; } = seedLon;
        public int Interest { get; private set; }
        public List<HotspotEventDto> Events { get; } = [];
        private double weightedLat, weightedLon;

        public double Lat => weightedLat / Interest;
        public double Lon => weightedLon / Interest;

        public void Add(double lat, double lon, int interest, IEnumerable<HotspotEventDto> events)
        {
            weightedLat += lat * interest;
            weightedLon += lon * interest;
            Interest += interest;
            Events.AddRange(events);
        }
    }
}
