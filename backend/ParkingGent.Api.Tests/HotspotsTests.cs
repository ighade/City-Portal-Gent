using Microsoft.EntityFrameworkCore;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services;

namespace ParkingGent.Api.Tests;

/// <summary>
/// Vandaag: Kuipke 150 (+ een nu bezige van gisteren, 10), Vooruit 100 en Overgang 40 liggen 55 m uit elkaar
/// (samen 140), Concertzaal 120, Club 110, Café 30, Zaaltje 20. Daarnaast een online evenement, een evenement
/// zonder plaats en een verouderd "nu bezig" dat niet mogen meetellen. Morgen: één klein evenement.
/// </summary>
public class HotspotsFactory : ApiFactory
{
    public static readonly DateTime Now = DateTime.UtcNow;
    public static readonly string Today = Hotspots.DayOf(Now).ToString("yyyy-MM-dd");
    public static readonly string Tomorrow = Hotspots.DayOf(Now).AddDays(1).ToString("yyyy-MM-dd");

    private static readonly Dictionary<string, (double Lat, double Lon)> Known = new()
    {
        ["Kuipke"] = (51.0400, 3.7300),
        ["Vooruit"] = (51.0500, 3.7250),
        ["Overgang"] = (51.0505, 3.7250),
        ["Concertzaal"] = (51.0600, 3.7000),
        ["Club"] = (51.0700, 3.7600),
        ["Café"] = (51.0300, 3.7100),
        ["Zaaltje"] = (51.0200, 3.7400),
        ["Morgenzaal"] = (51.0450, 3.7200),
        ["Buitenland"] = (48.8566, 2.3522),
    };

    protected override void ConfigureFakes() => Geo.Responder = request =>
    {
        if (request.RequestUri!.Host.Contains("photon")) return StubHandler.Respond(HttpStatusCode.OK, new { features = Array.Empty<object>() });
        var q = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["q"] ?? "";
        return Known.TryGetValue(q, out var at)
            ? StubHandler.Respond(HttpStatusCode.OK, new[] { new { lat = at.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture), lon = at.Lon.ToString(System.Globalization.CultureInfo.InvariantCulture), display_name = q } })
            : StubHandler.Respond(HttpStatusCode.OK, Array.Empty<object>());
    };

    protected override async Task SeedAsync(AppDbContext db)
    {
        var places = new[] { "Kuipke", "Vooruit", "Overgang", "Concertzaal", "Club", "Café", "Zaaltje", "Morgenzaal", "Buitenland", "Onbekend" }
            .ToDictionary(n => n, n => new EventPlaceEntity { Id = "p-" + n, Name = n });
        db.EventPlaces.AddRange(places.Values);

        db.Events.AddRange(
            Event("kuipke", places["Kuipke"], Now, interested: 120, going: 30),
            Event("kuipke-bezig", places["Kuipke"], Now.AddHours(-30), interested: 10, happeningNow: true),
            Event("vooruit", places["Vooruit"], Now, interested: 80, going: 20),
            Event("overgang", places["Overgang"], Now, interested: 40),
            Event("concertzaal", places["Concertzaal"], Now, interested: 120),
            Event("club", places["Club"], Now, interested: 100, going: 10),
            Event("cafe", places["Café"], Now, interested: 30),
            Event("zaaltje", places["Zaaltje"], Now, interested: 20),
            Event("online", places["Kuipke"], Now, interested: 500, online: true),
            Event("zonder-plaats", null, Now, interested: 500),
            Event("verouderd", places["Kuipke"], Now.AddDays(-3), interested: 999, happeningNow: true),
            Event("buitenland", places["Buitenland"], Now, interested: 400),
            Event("onbekend", places["Onbekend"], Now, interested: 300),
            Event("morgen", places["Morgenzaal"], Now.AddDays(1), interested: 30));
        await db.SaveChangesAsync();
    }

    private static EventEntity Event(string id, EventPlaceEntity? place, DateTime start, int interested, int? going = null,
        bool online = false, bool happeningNow = false) => new()
    {
        Id = id, Url = "https://facebook.test/events/" + id, Name = id, StartsAtUtc = start, Place = place,
        InterestedCount = interested, GoingCount = going, IsOnline = online, IsHappeningNow = happeningNow, ImportedAtUtc = Now,
    };
}

public class HotspotsTests(HotspotsFactory factory) : IClassFixture<HotspotsFactory>
{
    private readonly HttpClient client = factory.NewClient();

    /// <summary>Vraagt opnieuw tot alle plaatsen gezocht zijn: een aanvraag zoekt er maar een paar.</summary>
    private async Task<JsonElement[]> GetAsync(string query)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var response = await client.GetAsync("/api/hotspots" + query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.JsonAsync();
            if (json.GetProperty("complete").GetBoolean()) return json.GetProperty("hotspots").EnumerateArray().ToArray();
        }
        throw new Xunit.Sdk.XunitException("De hotspots bleven onvolledig.");
    }

    [Fact]
    public async Task Today_has_the_top_three_and_the_ones_over_the_threshold_biggest_first()
    {
        var hotspots = await GetAsync($"?date={HotspotsFactory.Today}");

        // Kuipke 160 (150 + de nu bezige van gisteren), Vooruit + Overgang 140, Concertzaal 120, Club 110.
        // Café (30) en Zaaltje (20) blijven eronder; online, zonder plaats, verouderd en buiten Gent tellen niet.
        Assert.Equal(["Kuipke", "Vooruit", "Concertzaal", "Club"], hotspots.Select(h => h.GetProperty("name").GetString()).ToArray());
        Assert.Equal([160, 140, 120, 110], hotspots.Select(h => h.GetProperty("interest").GetInt32()).ToArray());
        Assert.Equal(["top", "top", "top", "drempel"], hotspots.Select(h => h.GetProperty("kind").GetString()).ToArray());
        Assert.Equal([1, 2, 3, 4], hotspots.Select(h => h.GetProperty("rank").GetInt32()).ToArray());
    }

    [Fact]
    public async Task Places_close_together_become_one_hotspot_at_their_weighted_centre()
    {
        var vooruit = (await GetAsync($"?date={HotspotsFactory.Today}")).Single(h => h.GetProperty("name").GetString() == "Vooruit");

        var lat = vooruit.GetProperty("lat").GetDouble();
        Assert.InRange(lat, 51.0500, 51.0505);
        Assert.Equal(51.0500 + 0.0005 * 40 / 140, lat, 6);
        Assert.Equal(["vooruit", "overgang"], vooruit.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToArray());
    }

    [Fact]
    public async Task An_event_that_is_on_now_counts_today_even_if_it_started_yesterday()
    {
        var kuipke = (await GetAsync($"?date={HotspotsFactory.Today}")).Single(h => h.GetProperty("name").GetString() == "Kuipke");

        var events = kuipke.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(["kuipke", "kuipke-bezig"], events.Select(e => e.GetProperty("id").GetString()).ToArray());
        Assert.True(events[1].GetProperty("isHappeningNow").GetBoolean());
    }

    [Fact]
    public async Task A_quiet_day_still_shows_its_most_popular_spot()
    {
        var hotspots = await GetAsync($"?date={HotspotsFactory.Tomorrow}");

        var only = Assert.Single(hotspots);
        Assert.Equal("Morgenzaal", only.GetProperty("name").GetString());
        Assert.Equal("top", only.GetProperty("kind").GetString());
        Assert.Equal(30, only.GetProperty("interest").GetInt32());
    }

    [Fact]
    public async Task Without_a_date_it_means_today()
    {
        var response = await (await client.GetAsync("/api/hotspots")).JsonAsync();

        Assert.Equal(HotspotsFactory.Today, response.GetProperty("date").GetString());
    }

    [Fact]
    public async Task Coordinates_are_looked_up_once_and_remembered_also_when_nothing_was_found()
    {
        await GetAsync($"?date={HotspotsFactory.Today}");
        var callsAfterFirst = factory.Geo.Requests.Count;
        await client.GetAsync("/api/hotspots");

        Assert.Equal(callsAfterFirst, factory.Geo.Requests.Count);
        var places = await factory.WithDbAsync(db => db.EventPlaces.AsNoTracking().ToDictionaryAsync(p => p.Name));
        Assert.Equal(51.0400, places["Kuipke"].Latitude);
        Assert.NotNull(places["Kuipke"].GeocodedAtUtc);
        // Buiten Gent geldt als niet gevonden.
        Assert.Null(places["Buitenland"].Latitude);
        Assert.NotNull(places["Buitenland"].GeocodedAtUtc);
    }

    [Theory]
    [InlineData("?date=morgen")]
    [InlineData("?date=2020-01-01")]
    [InlineData("?date=2999-01-01")]
    public async Task A_date_that_is_not_valid_or_out_of_range_is_refused(string query)
    {
        var response = await client.GetAsync("/api/hotspots" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void Search_terms_go_from_address_to_bare_name()
    {
        Assert.Equal(
            ["De Vooruit, Sint-Pietersnieuwstraat 23, Ghent", "Sint-Pietersnieuwstraat 23, Ghent", "De Vooruit"],
            Hotspots.Candidates("De Vooruit, Sint-Pietersnieuwstraat 23, Ghent"));
        Assert.Equal(["Club Wintercircus in Gent", "Club Wintercircus", "Wintercircus"], Hotspots.Candidates("Club Wintercircus in Gent"));
    }
}

/// <summary>Een eigen, nog ongeroerde wereld: de plaatsen zijn hier nog door niemand opgezocht.</summary>
public class HotspotsIncompleteTests(HotspotsFactory factory) : IClassFixture<HotspotsFactory>
{
    private readonly HttpClient client = factory.NewClient();

    [Fact]
    public async Task A_response_that_still_lacks_places_is_marked_incomplete_and_not_cached()
    {
        // Vier plaatsen per aanvraag, populairste eerst; twee daarvan (buitenland, onbekend) leveren niets op.
        var first = await (await client.GetAsync($"/api/hotspots?date={HotspotsFactory.Today}")).JsonAsync();
        Assert.False(first.GetProperty("complete").GetBoolean());

        JsonElement last = default;
        for (var i = 0; i < 6; i++)
        {
            last = await (await client.GetAsync($"/api/hotspots?date={HotspotsFactory.Today}")).JsonAsync();
            if (last.GetProperty("complete").GetBoolean()) break;
        }
        Assert.True(last.GetProperty("complete").GetBoolean());
        Assert.Equal(4, last.GetProperty("hotspots").GetArrayLength());
    }
}
