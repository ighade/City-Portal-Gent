using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services;
using ParkingGent.Api.Services.Rag;

namespace ParkingGent.Api.Tests;

/// <summary>
/// Vier evenementen met een beschrijving: een Pokémon-ruilbeurs, een techno-nacht, een jazzavond en een RnB-avond.
/// De nep-embeddings werken op gedeelde woorden, dus de afstanden zijn ruim gezet (zie Configure).
/// </summary>
public class TagRagFactory : ApiFactory
{
    public static readonly DateTime Now = DateTime.UtcNow;

    protected override void Configure(Dictionary<string, string?> settings)
    {
        // Met een nep-model telt alleen overlap in woorden; zonder overlap is de afstand 1.
        settings["Rag:MaxEventDistance"] = "0.9";
        settings["Rag:MaxTagDistance"] = "0.5";
    }

    protected override async Task SeedAsync(AppDbContext db)
    {
        db.Events.AddRange(
            Event("pokemon-fair", "Pokémon Ruilbeurs", "Kom ruilen met je Pokémon kaarten en trading cards. Er is ook een Pokémon TCG toernooi."),
            Event("techno-night", "Warehouse Night", "Een nacht vol techno en hardtekno met internationale DJ's."),
            Event("jazz-night", "Zomerse Avond", "Live jazz in het park, met een band uit Antwerpen."),
            Event("rnb-night", "Smooth Evening", "Een avond met RnB, soul en een gastzanger."));
        await db.SaveChangesAsync();
    }

    private static EventEntity Event(string id, string name, string description) => new()
    {
        Id = id, Url = "https://facebook.test/events/" + id, Name = name, StartsAtUtc = Now.AddDays(3), ImportedAtUtc = Now,
        Description = description, DescriptionFetchedAtUtc = Now,
    };
}

/// <summary>Tags met een vocabulaire in de database: seeds, tags per evenement, eigen voorstellen van het model en zoeken op betekenis.</summary>
public class TagRagTests(TagRagFactory factory) : IClassFixture<TagRagFactory>, IAsyncLifetime
{
    private static HttpResponseMessage Reply(object payload) =>
        StubHandler.Respond(HttpStatusCode.OK, new { message = new { role = "assistant", content = JsonSerializer.Serialize(payload) } });

    private static HttpResponseMessage Tags(IEnumerable<(string Tag, string Evidence)> tags, IEnumerable<(string Tag, string Evidence)>? proposed = null) =>
        Reply(new
        {
            tags = tags.Select(t => new { tag = t.Tag, evidence = t.Evidence }),
            proposed = (proposed ?? []).Select(t => new { tag = t.Tag, evidence = t.Evidence }),
        });

    private static HttpResponseMessage Verdicts(params (string Tag, bool Valid)[] verdicts) =>
        Reply(new { verdicts = verdicts.Select(v => new { tag = v.Tag, valid = v.Valid }) });

    private static string BodyOf(HttpRequestMessage r) => r.Content!.ReadAsStringAsync().Result;

    /// <summary>Wat het model per evenement antwoordt, op de titel in de aanvraag; ronde 3 geeft voor elke tag "geldig".</summary>
    private void Model(Func<string, HttpResponseMessage?> ask)
    {
        factory.Ollama.Responder = r =>
        {
            var body = BodyOf(r);
            if (body.Contains("verdicts"))
            {
                var user = JsonNode.Parse(body)!["messages"]![1]!["content"]!.GetValue<string>();
                var candidates = user[(user.IndexOf("Candidate tags:", StringComparison.Ordinal) + 15)..]
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimStart('-', ' ').Split(':')[0]).ToArray();
                return Verdicts(candidates.Select(c => (c, true)).ToArray());
            }
            var title = JsonNode.Parse(body)!["messages"]![1]!["content"]!.GetValue<string>().Split('\n')[0];
            return ask(title) ?? Tags([]);
        };
    }

    public async Task InitializeAsync()
    {
        factory.Services.GetRequiredService<Embedder>().ResetBackoff();
        factory.Embeddings.Responder = HashEmbedding.Respond;
        await factory.WithDbAsync(async db =>
        {
            await db.Events.ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Tags, new string[0])
                .SetProperty(e => e.TagsGeneratedAtUtc, (DateTime?)null)
                .SetProperty(e => e.TagsUsedDescription, false)
                .SetProperty(e => e.TagPasses, 0)
                .SetProperty(e => e.Embedding, (Pgvector.Vector?)null)
                .SetProperty(e => e.EmbeddedHash, (string?)null));
            await db.EventTagDefinitions.Where(d => d.IsProposed).ExecuteDeleteAsync();
        });
        factory.Ollama.Requests.Clear();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task RunAllAsync()
    {
        for (var i = 0; i <= EventTags.TagPassCount; i++)
        {
            using var scope = factory.Services.CreateScope();
            var (_, more) = await scope.ServiceProvider.GetRequiredService<EventTagger>().RunOnceAsync(CancellationToken.None);
            if (!more) break;
        }
    }

    private Task<string[]> TagsOf(string id) =>
        factory.WithDbAsync(async db => (await db.Events.AsNoTracking().SingleAsync(e => e.Id == id)).Tags);

    [Fact]
    public async Task Every_listed_tag_is_in_the_database_with_a_vector()
    {
        Model(_ => null);

        await RunAllAsync();

        await factory.WithDbAsync(async db =>
        {
            var defs = await db.EventTagDefinitions.AsNoTracking().ToListAsync();
            Assert.Equal(EventTags.Ai.Count + EventTagSeeds.All.Count, defs.Count(d => !d.IsProposed));
            Assert.All(defs, d => Assert.NotNull(d.Embedding));
            Assert.Contains(defs, d => d.Tag == "hip-hop" && d.Group == EventTagSeeds.Genre);
            Assert.Contains(defs, d => d.Tag == "pokemon" && d.Group == EventTagSeeds.Topic);
        });
    }

    [Fact]
    public async Task The_model_gets_the_general_tags_plus_the_closest_genres_and_topics_not_the_whole_list()
    {
        Model(_ => null);

        await RunAllAsync();

        var request = factory.Ollama.Requests.Select(r => JsonNode.Parse(BodyOf(r))!)
            .First(b => b["messages"]![1]!["content"]!.GetValue<string>().Contains("Title: Pokémon Ruilbeurs") && b["format"]!["properties"]!["tags"] is not null);
        var system = request["messages"]![0]!["content"]!.GetValue<string>();
        var listed = system[(system.IndexOf("Tags:\n", StringComparison.Ordinal) + 6)..].Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var names = string.Join(", ", listed.Select(l => l.Split(':')[0].TrimStart('-', ' ')));
        Assert.True(listed.Any(l => l.StartsWith("- pokemon:")), names);
        Assert.True(listed.Any(l => l.StartsWith("- card-games:")), names);
        Assert.True(listed.Any(l => l.StartsWith("- outdoor:")), names);
        Assert.True(listed.Length < EventTags.Ai.Count + EventTagSeeds.All.Count, $"{listed.Length} tags in de prompt");
    }

    [Fact]
    public async Task A_pokemon_card_event_gets_pokemon_and_card_games()
    {
        Model(title => title.Contains("Pokémon")
            ? Tags([("pokemon", "Pokémon kaarten"), ("card-games", "trading cards")])
            : null);

        await RunAllAsync();

        Assert.Equal(["card-games", "pokemon"], (await TagsOf("pokemon-fair")).Order());
    }

    [Fact]
    public async Task A_music_genre_needs_its_word_in_the_text_and_brings_music_along()
    {
        Model(title => title switch
        {
            _ when title.Contains("Warehouse") => Tags([("techno", "techno en hardtekno"), ("tekno", "hardtekno")]),
            // Het citaat klopt wel, maar "techno" staat niet in de tekst: verzonnen genre.
            _ when title.Contains("Zomerse") => Tags([("techno", "Live jazz in het park"), ("jazz", "Live jazz")]),
            _ => null,
        });

        await RunAllAsync();

        Assert.Equal(["music", "techno", "tekno"], (await TagsOf("techno-night")).Order());
        Assert.Equal(["jazz", "music"], (await TagsOf("jazz-night")).Order());
    }

    [Fact]
    public async Task Own_proposals_are_merged_with_existing_tags_or_stored_as_new_when_the_text_supports_them()
    {
        Model(title => title switch
        {
            // "RnB" is een alias van r-and-b: samengevoegd, geen nieuwe tag.
            _ when title.Contains("Smooth") => Tags([], [("rnb", "Een avond met RnB"), ("evenement", "Een avond"), ("gospel", "Een avond met RnB")]),
            // Nieuw onderwerp met bewijs in de tekst.
            _ when title.Contains("Zomerse") => Tags([], [("live-band", "met een band uit Antwerpen")]),
            _ => null,
        });

        await RunAllAsync();

        Assert.Equal(["music", "r-and-b"], (await TagsOf("rnb-night")).Order());
        // "evenement" is te algemeen en "gospel" staat niet in het citaat.
        Assert.Equal(["live-band"], await TagsOf("jazz-night"));
        await factory.WithDbAsync(async db =>
        {
            var proposed = await db.EventTagDefinitions.AsNoTracking().Where(d => d.IsProposed).ToListAsync();
            Assert.Equal(["live-band"], proposed.Select(d => d.Tag));
            Assert.NotNull(proposed[0].Embedding);
        });
    }

    [Fact]
    public async Task Without_the_embedding_model_the_tagger_still_tags_with_the_fixed_list()
    {
        factory.Embeddings.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");
        Model(title => title.Contains("Pokémon") ? Tags([("pokemon", "Pokémon kaarten")]) : null);

        await RunAllAsync();

        Assert.Equal(["pokemon"], await TagsOf("pokemon-fair"));
        var system = JsonNode.Parse(BodyOf(factory.Ollama.Requests.First()))!["messages"]![0]!["content"]!.GetValue<string>();
        Assert.Contains("opera:", system);
    }

    [Fact]
    public async Task Tags_created_without_vectors_are_regenerated_after_embeddings_recover()
    {
        factory.Embeddings.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");
        Model(title => title.Contains("Pokémon") ? Tags([("pokemon", "Pokémon kaarten")]) : null);
        await RunAllAsync();

        await factory.WithDbAsync(async db =>
        {
            var e = await db.Events.AsNoTracking().SingleAsync(x => x.Id == "pokemon-fair");
            Assert.Equal(EventTags.TagPassCount, e.TagPasses);
            Assert.False(e.TagsUsedEmbedding);
        });

        factory.Services.GetRequiredService<Embedder>().ResetBackoff();
        factory.Embeddings.Responder = HashEmbedding.Respond;
        Model(title => title.Contains("Pokémon")
            ? Tags([("pokemon", "Pokémon kaarten"), ("card-games", "trading cards")])
            : null);
        await RunAllAsync();

        await factory.WithDbAsync(async db =>
        {
            var e = await db.Events.AsNoTracking().SingleAsync(x => x.Id == "pokemon-fair");
            Assert.Equal(EventTags.TagPassCount, e.TagPasses);
            Assert.True(e.TagsUsedEmbedding);
            Assert.Equal(["card-games", "pokemon"], e.Tags.Order());
        });
    }

    [Fact]
    public async Task Events_get_a_vector_that_follows_their_text()
    {
        Model(_ => null);
        await RunAllAsync();

        string? before = null;
        await factory.WithDbAsync(async db =>
        {
            var e = await db.Events.AsNoTracking().SingleAsync(x => x.Id == "jazz-night");
            Assert.NotNull(e.Embedding);
            before = e.EmbeddedHash;
        });

        await factory.WithDbAsync(async db =>
        {
            var e = await db.Events.SingleAsync(x => x.Id == "jazz-night");
            e.Description = "Live jazz in het park, nu met een dansworkshop.";
            await db.SaveChangesAsync();
        });
        await RunAllAsync();

        await factory.WithDbAsync(async db =>
            Assert.NotEqual(before, (await db.Events.AsNoTracking().SingleAsync(x => x.Id == "jazz-night")).EmbeddedHash));
    }

    private async Task Prepare()
    {
        // Eerst taggen, zodat de zoektests op vectoren en tags draaien zoals in productie.
        Model(title => title switch
        {
            _ when title.Contains("Pokémon") => Tags([("pokemon", "Pokémon kaarten"), ("card-games", "trading cards")]),
            _ when title.Contains("Warehouse") => Tags([("techno", "techno en hardtekno"), ("tekno", "hardtekno")]),
            _ when title.Contains("Smooth") => Tags([("r-and-b", "RnB")]),
            _ => null,
        });
        await RunAllAsync();
    }

    private async Task<JsonNode> SearchAsync(object args) => await AssistantProbe.ToolResultAsync(factory, "search_events", args);

    private static string[] Names(JsonNode result) => result["events"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).Order().ToArray();

    [Fact]
    public async Task Searching_a_tag_by_another_name_finds_the_tag_it_means()
    {
        await Prepare();

        // "hip hop" bestaat als tag; "r&b" en "tekno" vinden hun tag via het alias-patroon, "pokemon cards" vindt twee tags.
        Assert.Equal(["Smooth Evening"], Names(await SearchAsync(new { tags = "r&b" })));
        Assert.Equal(["Warehouse Night"], Names(await SearchAsync(new { tags = "hardtekno, music" })));
        Assert.Equal(["Pokémon Ruilbeurs"], Names(await SearchAsync(new { tags = "pokemon cards" })));
        var understood = (await SearchAsync(new { tags = "pokemon cards" }))["tags_understood"]![0]!;
        Assert.Equal("alias", understood["via"]!.GetValue<string>());
        Assert.Contains("card-games", understood["tags"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public async Task Searching_by_meaning_finds_events_whose_text_does_not_contain_the_words()
    {
        await Prepare();

        // Geen naam of plaats bevat "trading cards", alleen de beschrijving; de vector vindt het toch.
        var result = await SearchAsync(new { query = "trading cards" });

        Assert.Contains("Pokémon Ruilbeurs", Names(result));
        Assert.True(result["matched_by_meaning"]!.GetValue<int>() >= 1);
    }

    [Fact]
    public async Task A_tag_that_means_nothing_known_falls_back_to_searching_by_meaning()
    {
        await Prepare();

        var result = await SearchAsync(new { tags = "toernooi" });

        Assert.Equal(["Pokémon Ruilbeurs"], Names(result));
        Assert.Empty(result["tags_understood"]![0]!["tags"]!.AsArray());
    }

    [Fact]
    public async Task Search_works_without_the_embedding_model()
    {
        await Prepare();
        factory.Embeddings.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");

        Assert.Equal(["Warehouse Night"], Names(await SearchAsync(new { tags = "techno" })));
        // Zonder vector alleen trefwoorden in naam, plaats en soort.
        Assert.Empty(Names(await SearchAsync(new { query = "trading cards" })));
    }
}
