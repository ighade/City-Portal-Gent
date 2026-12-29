using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services;
using ParkingGent.Api.Services.Chatbot;
using ParkingGent.Api.Services.Rag;

namespace ParkingGent.Api.Tests;

/// <summary>
/// Sint-Jacobs ligt op (51.0570, 3.7260). Giraf ligt er ongeveer 100 m vandaan, een verre zaal 2,7 km, en van
/// "Onbekende zaal" is geen plek te vinden. Vooruit krijgt pas zijn coördinaten van de geocodering.
/// </summary>
public class RagFactory : ApiFactory
{
    public static readonly DateTime Now = DateTime.UtcNow;

    public static HttpResponseMessage OverpassResult() => StubHandler.Respond(HttpStatusCode.OK, new
    {
        elements = new object[]
        {
            new { type = "node", id = 1, lat = 51.0570, lon = 3.7260, tags = new Dictionary<string, string> { ["name"] = "Sint-Jacobs", ["place"] = "square" } },
            new { type = "way", id = 2, center = new { lat = 51.0575, lon = 3.7265 }, tags = new Dictionary<string, string> { ["name"] = "Sint-Jacobskerk", ["building"] = "church", ["alt_name"] = "Église Saint-Jacques, Saint James' Church" } },
            new { type = "way", id = 3, center = new { lat = 51.0580, lon = 3.7270 }, tags = new Dictionary<string, string> { ["name"] = "Sint-Jacobsnieuwstraat", ["highway"] = "residential" } },
            new { type = "way", id = 4, center = new { lat = 51.0590, lon = 3.7280 }, tags = new Dictionary<string, string> { ["name"] = "Sint-Jacobsnieuwstraat", ["highway"] = "residential" } },
            new { type = "node", id = 5, lat = 51.0540, lon = 3.7215, tags = new Dictionary<string, string> { ["name"] = "Korenmarkt", ["place"] = "square" } },
            new { type = "node", id = 6, lat = 51.0500, lon = 3.7250, tags = new Dictionary<string, string> { ["amenity"] = "bench" } },
        },
    });

    protected override void ConfigureFakes()
    {
        Overpass.Responder = _ => OverpassResult();
        Geo.Responder = request =>
        {
            if (request.RequestUri!.Host.Contains("photon")) return StubHandler.Respond(HttpStatusCode.OK, new { features = Array.Empty<object>() });
            var q = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["q"] ?? "";
            return q == "Vooruit"
                ? StubHandler.Respond(HttpStatusCode.OK, new[] { new { lat = "51.0495", lon = "3.7230", display_name = "Vooruit" } })
                : StubHandler.Respond(HttpStatusCode.OK, Array.Empty<object>());
        };
    }

    protected override async Task SeedAsync(AppDbContext db)
    {
        var giraf = new EventPlaceEntity { Id = "p-giraf", Name = "Giraf, Sint-Jacobsnieuwstraat 9, Ghent", Latitude = 51.0562, Longitude = 3.7255 };
        var far = new EventPlaceEntity { Id = "p-far", Name = "Verre Zaal", Latitude = 51.0350, Longitude = 3.7100 };
        var unknown = new EventPlaceEntity { Id = "p-unknown", Name = "Onbekende zaal" };
        var vooruit = new EventPlaceEntity { Id = "p-vooruit", Name = "Vooruit" };
        db.EventPlaces.AddRange(giraf, far, unknown, vooruit);
        db.Events.AddRange(
            Event("giraf-night", "Giraf Night", giraf, Now.AddDays(2)),
            Event("giraf-later", "Giraf Later", giraf, Now.AddDays(20)),
            Event("far-concert", "Far Concert", far, Now.AddDays(2)),
            Event("mystery-party", "Mystery Party", unknown, Now.AddDays(2)),
            Event("vooruit-show", "Vooruit Show", vooruit, Now.AddDays(3)));
        db.Parkings.AddRange(
            ParkingAt("near", "Z Dicht", 51.0545),
            ParkingAt("farther", "A Verder", 51.0565, status: new ParkingStatus
            {
                AvailableSpaces = 30, TotalCapacity = 100, OccupancyPct = 70, IsPlausible = true,
                IsOpen = true, MeasuredAtUtc = Now, FetchedAtUtc = Now,
            }),
            ParkingAt("distant", "Ver Weg", 51.0650),
            ParkingAt("bike", "Fietsenstalling", 51.0545, kind: ParkingKind.Bicycle),
            ParkingAt("private", "Privé", 51.0545, isPublic: false));
        await db.SaveChangesAsync();
    }

    private static Parking ParkingAt(string slug, string name, double lat, ParkingKind kind = ParkingKind.Garage,
        bool isPublic = true, ParkingStatus? status = null) => new()
    {
        Slug = slug, ExternalId = "ext-" + slug, Name = name, Kind = kind, IsPublic = isPublic,
        Latitude = lat, Longitude = 3.7215, Capacity = 100, Status = status, HasLiveData = status is not null,
        FirstSeenUtc = Now, LastSeenUtc = Now,
    };

    private static EventEntity Event(string id, string name, EventPlaceEntity place, DateTime start) => new()
    {
        Id = id, Url = "https://facebook.test/events/" + id, Name = name, StartsAtUtc = start, Place = place, ImportedAtUtc = Now,
    };
}

/// <summary>Plaatsen: import uit OpenStreetMap, plaatsen van evenementen, zoeken, en "evenementen bij ..." via de assistent.</summary>
public class LocationTests(RagFactory factory) : IClassFixture<RagFactory>, IAsyncLifetime
{
    // Elke test begint met een geïndexeerde lijst; de import werkt bij en is dus herhaalbaar.
    public async Task InitializeAsync()
    {
        factory.Embeddings.Responder = HashEmbedding.Respond;
        factory.Services.GetRequiredService<Embedder>().ResetBackoff();
        using var scope = factory.Services.CreateScope();
        var indexer = scope.ServiceProvider.GetRequiredService<LocationIndexer>();
        await indexer.ImportOsmAsync(CancellationToken.None);
        await indexer.SyncEventPlacesAsync(CancellationToken.None);
        await indexer.EmbedMissingAsync(CancellationToken.None);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<IReadOnlyList<LocationHit>> Find(string query)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LocationSearch>().FindAsync(query, 5, CancellationToken.None);
    }

    [Fact]
    public async Task Import_keeps_named_places_once_per_street_and_skips_unnamed_things()
    {
        await factory.WithDbAsync(async db =>
        {
            var osm = await db.Locations.Where(l => l.Source == "osm").ToListAsync();
            Assert.Equal(4, osm.Count);
            Assert.Single(osm, l => l.Name == "Sint-Jacobsnieuwstraat");
            Assert.Equal("street", osm.Single(l => l.Name == "Sint-Jacobsnieuwstraat").Kind);
            Assert.Equal("square", osm.Single(l => l.Name == "Sint-Jacobs").Kind);
            Assert.Equal("Église Saint-Jacques, Saint James' Church", osm.Single(l => l.Name == "Sint-Jacobskerk").Aliases);
            Assert.All(osm, l => Assert.NotNull(l.Embedding));
        });
    }

    [Fact]
    public async Task Event_places_join_the_list_with_their_name_first_and_get_geocoded_when_unknown()
    {
        await factory.WithDbAsync(async db =>
        {
            var giraf = await db.Locations.SingleAsync(l => l.Source == "event-place" && l.SourceId == "p-giraf");
            Assert.Equal("Giraf", giraf.Name);
            Assert.Equal("venue", giraf.Kind);
            Assert.Contains("Sint-Jacobsnieuwstraat 9", giraf.Aliases);

            // Vooruit had geen coördinaten; de geocodering vond ze en de plaats staat nu in de lijst.
            Assert.Equal(51.0495, (await db.Locations.SingleAsync(l => l.SourceId == "p-vooruit")).Latitude, 4);
            // Een plaats die niet gevonden wordt, staat er niet in.
            Assert.False(await db.Locations.AnyAsync(l => l.SourceId == "p-unknown"));
        });
    }

    [Theory]
    [InlineData("sint jacobs")]
    [InlineData("St-Jacobs")]
    [InlineData("SINT JACOBS")]
    public async Task Search_finds_the_square_first_whatever_the_spelling(string query)
    {
        var hits = await Find(query);

        Assert.Equal("Sint-Jacobs", hits[0].Name);
        Assert.Equal("square", hits[0].Kind);
    }

    [Fact]
    public async Task Search_finds_an_alias()
    {
        var hits = await Find("Église Saint-Jacques");

        Assert.Equal("Sint-Jacobskerk", hits[0].Name);
    }

    [Fact]
    public async Task A_vector_only_location_match_finds_nearby_events()
    {
        const string query = "mysterieus baken";
        factory.Embeddings.Responder = request =>
        {
            var body = JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            var inputs = body["input"]!.AsArray().Select(n => n!.GetValue<string>());
            return StubHandler.Respond(HttpStatusCode.OK, new
            {
                embeddings = inputs.Select(text => HashEmbedding.Of(text == query ? "Sint-Jacobs" : text)).ToArray(),
            });
        };

        var hit = Assert.Single(await Find(query));
        Assert.Equal("Sint-Jacobs", hit.Name);
        Assert.True(hit.Score >= 0.3);

        var result = await ToolResult(Fresh(query, Day(0), Day(7)));
        Assert.Equal("Sint-Jacobs", result["near"]!["matched"]!.GetValue<string>());
        Assert.Equal(["Giraf Night"], result["events"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ToArray());
    }

    [Fact]
    public async Task A_vector_query_matches_a_name_even_when_the_location_has_aliases()
    {
        const string query = "mysterieus gebedshuis";
        factory.Embeddings.Responder = request =>
        {
            var body = JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            var inputs = body["input"]!.AsArray().Select(n => n!.GetValue<string>());
            return StubHandler.Respond(HttpStatusCode.OK, new
            {
                embeddings = inputs.Select(text => HashEmbedding.Of(text == query ? "Sint-Jacobskerk" : text)).ToArray(),
            });
        };

        var hit = (await Find(query)).First();
        Assert.Equal("Sint-Jacobskerk", hit.Name);
        Assert.True(hit.Score >= 0.3);
    }

    [Fact]
    public async Task Search_returns_nothing_for_gibberish_and_works_without_the_embedding_model()
    {
        Assert.Empty(await Find("Qwxzvbn Plokjh"));

        factory.Embeddings.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");
        Assert.Equal("Sint-Jacobs", (await Find("sint jacobs"))[0].Name);
    }

    private HttpClient Fresh(string near, string from, string to, int? radius = null)
    {
        var calls = 0;
        factory.Llm.Requests.Clear();
        factory.Llm.Responder = _ => calls++ == 0
            ? StubHandler.Respond(HttpStatusCode.OK, new
            {
                choices = new[] { new { message = new
                {
                    role = "assistant", content = (string?)null,
                    tool_calls = new[] { new { id = "call_1", type = "function", function = new { name = "search_events", arguments = JsonSerializer.Serialize(new { near, from_date = from, to_date = to, radius_m = radius }) } } },
                } } },
            })
            : StubHandler.Respond(HttpStatusCode.OK, new { choices = new[] { new { message = new { role = "assistant", content = "Klaar." } } } });
        return factory.NewClient();
    }

    private async Task<JsonNode> ToolResult(HttpClient client)
    {
        await client.PostAsJsonAsync("/api/assistant/chat", new { messages = new[] { new { role = "user", content = "Wat is er bij Sint-Jacobs deze week?" } } });
        var sent = JsonNode.Parse(factory.Llm.Requests.ElementAt(1).Content!.ReadAsStringAsync().Result)!;
        return JsonNode.Parse(sent["messages"]!.AsArray().Last()!["content"]!.GetValue<string>())!;
    }

    private static string Day(int offset) => StreetParkingZones.LocalTime(DateTime.UtcNow.AddDays(offset)).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Events_near_a_landmark_are_found_by_distance_and_period()
    {
        var result = await ToolResult(Fresh("sint jacobs", Day(0), Day(7)));

        var names = result["events"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(["Giraf Night"], names);
        Assert.InRange(result["events"]![0]!["distance_m"]!.GetValue<int>(), 50, 200);
        Assert.Equal("Sint-Jacobs", result["near"]!["matched"]!.GetValue<string>());
        // Mystery Party heeft geen bekende plek: dat zegt het antwoord, zodat het model het niet verzwijgt.
        Assert.Equal(1, result["near"]!["events_without_known_location"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_bigger_radius_and_period_bring_in_more_events()
    {
        var result = await ToolResult(Fresh("Sint-Jacobs", Day(0), Day(30), radius: 3000));

        var names = result["events"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ToArray();
        Assert.Contains("Far Concert", names);
        Assert.Contains("Giraf Later", names);
        Assert.Equal("Giraf Night", names[0]);
    }

    [Fact]
    public async Task An_unknown_place_is_reported_instead_of_ignored()
    {
        var result = await ToolResult(Fresh("Qwxzvbn Plokjh", Day(0), Day(7)));

        Assert.Equal(0, result["total_matches"]!.GetValue<int>());
        Assert.Contains("niet in de lijst", result["note"]!.GetValue<string>());
    }

    [Fact]
    public async Task Parking_search_uses_location_vectors_and_orders_cards_by_distance()
    {
        factory.Embeddings.Responder = request =>
        {
            var body = JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            var inputs = body["input"]!.AsArray().Select(n => n!.GetValue<string>());
            return StubHandler.Respond(HttpStatusCode.OK, new
            {
                embeddings = inputs.Select(text => HashEmbedding.Of(text == "koremarkt" ? "Korenmarkt" : text)).ToArray(),
            });
        };
        using var scope = factory.Services.CreateScope();
        var tools = scope.ServiceProvider.GetRequiredService<AssistantTools>();
        var cards = new List<AssistantCard>();
        var result = JsonNode.Parse(await tools.ExecuteAsync("list_parkings",
            new JsonObject { ["near"] = "koremarkt" }, [], cards, CancellationToken.None))!;

        Assert.Equal("Korenmarkt", result["near"]!["matched"]!.GetValue<string>());
        Assert.Equal(2, result["count"]!.GetValue<int>());
        Assert.Equal(["Z Dicht", "A Verder"], result["parkings"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.InRange(result["parkings"]![0]!["distance_m"]!.GetValue<int>(), 45, 65);
        Assert.Equal(["Z Dicht", "A Verder"], Assert.Single(cards).Parkings!.Select(p => p.Name));
        Assert.InRange(cards[0].Parkings![0].DistanceMeters!.Value, 45, 65);
        Assert.Contains("vogelvlucht", result["distance_note"]!.GetValue<string>());
    }

    [Fact]
    public async Task Parking_search_respects_radius_and_reports_unknown_places()
    {
        var near = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Korenmarkt", radius_m = 100 });
        Assert.Equal(["Z Dicht"], near["parkings"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));

        var unknown = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Qwxzvbn Plokjh" });
        Assert.Equal(0, unknown["count"]!.GetValue<int>());
        Assert.Contains("niet in de lijst", unknown["note"]!.GetValue<string>());

        var empty = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Sint-Jacobs", radius_m = 100 });
        Assert.Equal(0, empty["count"]!.GetValue<int>());
        Assert.Contains("Geen parkings binnen 100 m", empty["note"]!.GetValue<string>());
    }

    [Fact]
    public async Task Parking_search_combines_location_with_existing_sort_and_kind_filters()
    {
        var ranked = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Korenmarkt", sort = "least_busy" });
        Assert.Equal("A Verder", ranked["parkings"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("A Verder", ranked["least_busy_now"]!["name"]!.GetValue<string>());

        var bikes = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Korenmarkt", kind = "bicycle" });
        Assert.Equal(["Fietsenstalling"], bikes["parkings"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Parking_search_uses_text_when_embeddings_are_unavailable()
    {
        factory.Embeddings.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");
        var result = await AssistantProbe.ToolResultAsync(factory, "list_parkings", new { near = "Korenmarkt" });
        Assert.Equal(2, result["count"]!.GetValue<int>());
        Assert.Equal("Korenmarkt", result["near"]!["matched"]!.GetValue<string>());
    }
}
