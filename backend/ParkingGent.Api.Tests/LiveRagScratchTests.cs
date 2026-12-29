using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services.Rag;
using Xunit.Abstractions;

namespace ParkingGent.Api.Tests;

// TIJDELIJK: live controle tegen echte Overpass, Nominatim en Ollama. Wordt na gebruik verwijderd.
public class LiveFactory : ApiFactory
{
    private static readonly HttpClient Real = new() { Timeout = TimeSpan.FromMinutes(5) };

    protected override void Configure(Dictionary<string, string?> settings) => settings["Rag:MaxGeocodesPerRound"] = "10";

    protected override void ConfigureFakes()
    {
        Overpass.AsyncResponder = Forward;
        Geo.AsyncResponder = Forward;
        Embeddings.AsyncResponder = async (r, ct) =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "http://localhost:11435/api/embed") { Content = new StringContent(await r.Content!.ReadAsStringAsync(ct), System.Text.Encoding.UTF8, "application/json") };
            return await Real.SendAsync(req, ct);
        };
    }

    private static async Task<HttpResponseMessage> Forward(HttpRequestMessage r, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(r.Method, r.RequestUri);
        if (r.Content is not null) req.Content = new StringContent(await r.Content.ReadAsStringAsync(ct), System.Text.Encoding.UTF8, r.Content.Headers.ContentType?.MediaType ?? "application/json");
        req.Headers.UserAgent.ParseAdd("ParkingGent-live-check/1.0");
        return await Real.SendAsync(req, ct);
    }

    protected override async Task SeedAsync(AppDbContext db)
    {
        var now = DateTime.UtcNow;
        var giraf = new EventPlaceEntity { Id = "p-giraf", Name = "Giraf" };
        var vooruit = new EventPlaceEntity { Id = "p-vooruit", Name = "Vooruit" };
        var kuipke = new EventPlaceEntity { Id = "p-kuipke", Name = "Kuipke" };
        db.EventPlaces.AddRange(giraf, vooruit, kuipke);
        db.Events.AddRange(
            new EventEntity { Id = "e1", Url = "x", Name = "Giraf Club Night", StartsAtUtc = now.AddDays(2), Place = giraf, ImportedAtUtc = now },
            new EventEntity { Id = "e2", Url = "x", Name = "Vooruit Concert", StartsAtUtc = now.AddDays(2), Place = vooruit, ImportedAtUtc = now },
            new EventEntity { Id = "e3", Url = "x", Name = "Kuipke Match", StartsAtUtc = now.AddDays(2), Place = kuipke, ImportedAtUtc = now });
        await db.SaveChangesAsync();
    }
}

public class LiveRagScratchTests(LiveFactory factory, ITestOutputHelper output) : IClassFixture<LiveFactory>
{
    [Fact]
    public async Task Live()
    {
        if (Environment.GetEnvironmentVariable("LIVE_RAG") != "1") return;
        var clock = Stopwatch.StartNew();
        using var scope = factory.Services.CreateScope();
        var indexer = scope.ServiceProvider.GetRequiredService<LocationIndexer>();
        var n = await indexer.ImportOsmAsync(CancellationToken.None);
        output.WriteLine($"OSM: {n} plaatsen in {clock.Elapsed.TotalSeconds:F0}s");
        var changed = await indexer.SyncEventPlacesAsync(CancellationToken.None);
        output.WriteLine($"event places: {changed} ({clock.Elapsed.TotalSeconds:F0}s)");
        var embedded = await indexer.EmbedMissingAsync(CancellationToken.None);
        output.WriteLine($"embedded: {embedded} ({clock.Elapsed.TotalSeconds:F0}s)");

        var search = scope.ServiceProvider.GetRequiredService<LocationSearch>();
        foreach (var q in new[] { "sint jacobs", "st-jacobs", "Sint-Jacobskerk", "giraf", "vooruit", "korenlai", "belfort", "kuipke", "graslei", "gravensteen", "Qwxzvbn Plokjh", "vrijdagmarkt", "sint pieters station" })
        {
            var hits = await search.FindAsync(q, 3, CancellationToken.None);
            output.WriteLine($"{q,-22} -> " + (hits.Count == 0 ? "(niets)" : string.Join(" | ", hits.Select(h => $"{h.Name} [{h.Kind}/{h.Source}] {h.Score:F2} ({h.Lat:F4},{h.Lon:F4})"))));
        }
    }
}


public class LiveTagFactory : ApiFactory
{
    private static readonly HttpClient Real = new() { Timeout = TimeSpan.FromMinutes(10) };

    protected override void Configure(Dictionary<string, string?> settings) => settings["Ollama:TimeoutSeconds"] = "600";

    protected override void ConfigureFakes()
    {
        Ollama.AsyncResponder = (r, ct) => Fwd(r, "api/chat", ct);
        Embeddings.AsyncResponder = (r, ct) => Fwd(r, "api/embed", ct);
    }

    private static async Task<HttpResponseMessage> Fwd(HttpRequestMessage r, string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "http://localhost:11435/" + path) { Content = new StringContent(await r.Content!.ReadAsStringAsync(ct), System.Text.Encoding.UTF8, "application/json") };
        return await Real.SendAsync(req, ct);
    }

    protected override async Task SeedAsync(AppDbContext db)
    {
        var now = DateTime.UtcNow;
        EventEntity E(string id, string name, string kind, string desc) => new() { Id = id, Url = "x", Name = name, Kind = kind, StartsAtUtc = now.AddDays(2), ImportedAtUtc = now, Description = desc, DescriptionFetchedAtUtc = now };
        db.Events.AddRange(
            E("a", "Pokémon Ruilbeurs Gent", "Beurs", "Kom ruilen, kopen en verkopen: Pokémon kaarten, trading cards en accessoires. Om 14u start een Pokémon TCG toernooi voor alle leeftijden. Toegang gratis."),
            E("b", "TEKNO FREE PARTY #12", "Feest", "Hardtekno, tribe en acid tekno tot de zon opkomt. Meerdere soundsystems, DJ's uit Frankrijk en België. Binnen in de oude loods. 22u tot 8u."),
            E("c", "Soul & RnB Sessions", "Concert", "Een avond met live R&B en neo-soul. Zangeres Amara brengt haar nieuwe album, daarna een DJ-set met hip hop en afrobeats."),
            E("d", "Boulderen voor beginners", "Workshop", "Leer de basis van het boulderen in de klimzaal. Schoenen te huur. Inschrijven verplicht, max 12 deelnemers."),
            E("e", "Gentse Gezinswandeling in het Citadelpark", "Wandeling", "Een familiewandeling door het park met een gids. Ideaal voor kinderen vanaf 6 jaar. Bij elk weer."));
        await db.SaveChangesAsync();
    }
}

public class LiveTagScratchTests(LiveTagFactory factory, ITestOutputHelper output) : IClassFixture<LiveTagFactory>
{
    [Fact]
    public async Task LiveTags()
    {
        if (Environment.GetEnvironmentVariable("LIVE_RAG") != "1") return;
        // De tags zijn al live gecontroleerd; hier alleen vectoren en zoeken, zonder het trage chatmodel.
        await factory.WithDbAsync(async db =>
        {
            var tags = new Dictionary<string, string[]>
            {
                ["a"] = ["pokemon", "card-games", "collectibles"], ["b"] = ["tekno", "indoor", "music", "nightlife"],
                ["c"] = ["music", "r-and-b", "hip-hop", "afro"], ["d"] = ["workshops", "indoor", "rsvp-required", "sports"],
                ["e"] = ["family-friendly", "outdoor", "rain-or-shine"],
            };
            foreach (var e in db.Events.ToList()) e.Tags = tags[e.Id];
            await db.SaveChangesAsync();
        });
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ParkingGent.Api.Services.Rag.EventTagVocabulary>().EnsureSeedsAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<ParkingGent.Api.Services.Rag.EventEmbeddings>().EmbedStaleAsync(CancellationToken.None);
        }

        foreach (var args in new object[]
        {
            new { query = "kaartspelen" }, new { query = "iets leuks voor kinderen" }, new { query = "elektronische muziek" }, new { query = "klassieke muziek" },
            new { tags = "hip hop" }, new { tags = "pokemon cards" }, new { tags = "hardtek" }, new { tags = "klimmen" }, new { tags = "rnb" },
        })
        {
            var result = await AssistantProbe.ToolResultAsync(factory, "search_events", args);
            var names = result["events"]?.AsArray().Select(e => e!["name"]!.GetValue<string>()) ?? [];
            output.WriteLine($"{System.Text.Json.JsonSerializer.Serialize(args),-45} -> {string.Join(" | ", names)}  [{result["tags_understood"]?.ToJsonString()}]");
        }
    }
}
