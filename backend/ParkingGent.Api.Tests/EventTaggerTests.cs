using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services;

namespace ParkingGent.Api.Tests;

/// <summary>Tags van evenementen: eigen regels, en het lokale model met een nep-Ollama.</summary>
public class EventTaggerTests(SeededFactory factory) : IClassFixture<SeededFactory>
{
    [Theory]
    [InlineData("2027-01-15T00:00:00Z", "2027-01-15T01:00:00Z")]
    [InlineData("2027-01-15T01:00:01Z", "2027-01-16T01:00:00Z")]
    [InlineData("2027-07-12T00:00:01Z", "2027-07-13T00:00:00Z")]
    [InlineData("2027-03-28T00:00:00Z", "2027-03-28T01:00:00Z")]
    [InlineData("2027-10-30T23:00:00Z", "2027-10-31T00:00:00Z")]
    [InlineData("2027-10-31T00:30:00Z", "2027-11-01T01:00:00Z")]
    public void Next_run_is_at_two_in_brussels_once_per_local_day(string now, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected), EventTaggingService.NextRunUtc(DateTimeOffset.Parse(now)));
    }

    private static HttpResponseMessage Reply(object payload) =>
        StubHandler.Respond(HttpStatusCode.OK, new { message = new { role = "assistant", content = JsonSerializer.Serialize(payload) } });

    private static HttpResponseMessage Tags(params (string Tag, string Evidence)[] tags) =>
        Reply(new { tags = tags.Select(t => new { tag = t.Tag, evidence = t.Evidence }) });

    private static HttpResponseMessage Verdicts(params (string Tag, bool Valid)[] verdicts) =>
        Reply(new { verdicts = verdicts.Select(v => new { tag = v.Tag, valid = v.Valid }) });

    private static string BodyOf(HttpRequestMessage r) => r.Content!.ReadAsStringAsync().Result;

    // Ronde 3 herken je aan het schema met "verdicts"; ronde 2 aan "Already chosen" in de tekst.
    private void Model(Func<HttpResponseMessage> first, Func<HttpResponseMessage> verify, Func<HttpResponseMessage>? second = null) =>
        factory.Ollama.Responder = r =>
        {
            var body = BodyOf(r);
            return body.Contains("verdicts") ? verify() : body.Contains("Already chosen") ? (second ?? first)() : first();
        };

    private async Task<(int Tagged, bool More)> RunAsync()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EventTagger>().RunOnceAsync(CancellationToken.None);
    }

    /// <summary>Tot alle drie de rondes klaar zijn; geeft het aantal modelrondes terug.</summary>
    private async Task<int> RunAllAsync()
    {
        var total = 0;
        for (var i = 0; i <= EventTags.TagPassCount; i++)
        {
            var (tagged, more) = await RunAsync();
            total += tagged;
            if (!more) break;
        }
        return total;
    }

    // De tests delen één databank en één model; elke test begint met ongetagde evenementen.
    private async Task ResetAsync()
    {
        await factory.WithDbAsync(async db =>
        {
            await db.Events.ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Tags, new string[0])
                .SetProperty(e => e.TagsGeneratedAtUtc, (DateTime?)null)
                .SetProperty(e => e.TagsUsedDescription, false)
                .SetProperty(e => e.TagPasses, 0));
            await db.Events.Where(e => e.Id == SeededFactory.EventFailing).ExecuteUpdateAsync(s => s.SetProperty(e => e.Description, (string?)null));
        });
        factory.Ollama.Requests.Clear();
    }

    private Task<string[]> TagsOf(string id) =>
        factory.WithDbAsync(async db => (await db.Events.AsNoTracking().SingleAsync(e => e.Id == id)).Tags);

    private Task<int> PassesOf(string id) =>
        factory.WithDbAsync(async db => (await db.Events.AsNoTracking().SingleAsync(e => e.Id == id)).TagPasses);

    [Fact]
    public async Task Model_tags_are_stored_and_tags_without_a_listed_name_or_quote_are_dropped()
    {
        await ResetAsync();
        Model(() => Tags(("music", "Concert"), ("bogus", "Concert"), ("outdoor", "Vooruit"), ("art", "iets verzonnen")), () => Verdicts());

        var (tagged, more) = await RunAsync();

        Assert.Equal(5, tagged);
        Assert.True(more);
        Assert.Equal(["music", "outdoor"], await TagsOf(SeededFactory.EventUpcoming));
        Assert.Empty(await TagsOf(SeededFactory.EventPast));

        var body = JsonNode.Parse(BodyOf(factory.Ollama.Requests.First()))!;
        var item = body["format"]!["properties"]!["tags"]!["items"]!["properties"]!;
        Assert.Contains("music", item["tag"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.NotNull(item["evidence"]);
        Assert.Contains("Title: Concert", body["messages"]![1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Each_event_gets_three_passes_then_is_done()
    {
        await ResetAsync();
        // Ronde 1 vindt music, ronde 2 voegt outdoor toe, ronde 3 keurt outdoor af.
        Model(
            first: () => Tags(("music", "Concert")),
            second: () => Tags(("outdoor", "Vooruit")),
            verify: () => Verdicts(("music", true), ("outdoor", false)));

        await RunAsync();
        Assert.Equal(["music"], await TagsOf(SeededFactory.EventUpcoming));
        Assert.Equal(1, await PassesOf(SeededFactory.EventUpcoming));

        await RunAsync();
        Assert.Equal(["music", "outdoor"], await TagsOf(SeededFactory.EventUpcoming));

        var (_, more) = await RunAsync();
        Assert.False(more);
        Assert.Equal(["music"], await TagsOf(SeededFactory.EventUpcoming));
        Assert.Equal(EventTags.TagPassCount, await PassesOf(SeededFactory.EventUpcoming));

        factory.Ollama.Requests.Clear();
        Assert.Equal((0, false), await RunAsync());
        Assert.Empty(factory.Ollama.Requests);
    }

    [Fact]
    public async Task Verification_drops_tags_the_model_does_not_confirm()
    {
        await ResetAsync();
        Model(() => Tags(("music", "Concert"), ("outdoor", "Vooruit")), () => Verdicts(("music", true)));

        await RunAllAsync();

        // outdoor ontbreekt in het oordeel en is dus niet bevestigd.
        Assert.Equal(["music"], await TagsOf(SeededFactory.EventUpcoming));
    }

    [Fact]
    public async Task Event_is_tagged_again_once_its_description_arrives()
    {
        await ResetAsync();
        Model(() => Tags(("art", "Concert")), () => Verdicts(("art", true)));
        await RunAllAsync();
        factory.Ollama.Requests.Clear();
        Assert.Equal(0, (await RunAsync()).Tagged);

        await factory.WithDbAsync(async db =>
        {
            var e = await db.Events.SingleAsync(x => x.Id == SeededFactory.EventFailing);
            e.Description = "Een stand-upavond.";
            await db.SaveChangesAsync();
        });
        Model(() => Tags(("comedy", "stand-upavond")), () => Verdicts(("comedy", true)));

        Assert.Equal(EventTags.TagPassCount, await RunAllAsync());
        Assert.Equal(["comedy"], await TagsOf(SeededFactory.EventFailing));
        Assert.All(factory.Ollama.Requests, r => Assert.Contains("stand-upavond", BodyOf(r)));
    }

    [Fact]
    public async Task Unreachable_model_leaves_events_for_the_next_round()
    {
        await ResetAsync();
        factory.Ollama.Responder = _ => StubHandler.Respond(HttpStatusCode.InternalServerError, "kapot");

        var (tagged, _) = await RunAsync();

        Assert.Equal(0, tagged);
        Assert.Equal(0, await PassesOf(SeededFactory.EventUpcoming));
        Assert.Null((await factory.WithDbAsync(db => db.Events.AsNoTracking().Where(e => e.Id == SeededFactory.EventUpcoming).Select(e => e.TagsGeneratedAtUtc).SingleAsync())));
    }

    [Fact]
    public void Model_tags_need_a_literal_quote_and_risky_tags_a_keyword()
    {
        const string text = "Jazz in het park\nVooruit\nGratis. Het park is rolstoeltoegankelijk, bij elk weer.";
        var kept = EventTags.CleanAi(
        [
            ("music", "jazz in het  park"),             // citaat gevonden (spaties en hoofdletters tellen niet)
            ("outdoor", "Open lucht festival"),          // verzonnen citaat
            ("wheelchair-accessible", "rolstoeltoegankelijk"),
            ("kid-care", "Jazz in het park"),            // citaat klopt, maar geen woord over kinderopvang
            ("rain-or-shine", "bij elk weer"),
            ("bogus", "Vooruit"),
        ], text);

        Assert.Equal(["music", "wheelchair-accessible", "rain-or-shine"], kept);
        Assert.Empty(EventTags.CleanAi([("wheelchair-accessible", "Niet rolstoeltoegankelijk")], "Niet rolstoeltoegankelijk"));
    }

    [Fact]
    public void Own_data_decides_price_online_recurring_and_distance_tags()
    {
        var place = new EventPlaceEntity { Id = "p", Name = "Zaal", Latitude = 51.0536, Longitude = 3.7250 };
        var e = new EventEntity { Name = "Jazz Night", TicketPriceLabel = "Gratis", Place = place };
        IReadOnlyList<(double, double)> near = [(51.0540, 3.7255)];
        IReadOnlyList<(double, double)> far = [(51.2000, 3.9000)];

        Assert.Equal(
            ["free", "recurring", "parking-available", "transit-friendly"],
            EventTags.RuleTags(e, new HashSet<string> { EventTags.RecurringKey("Jazz Night", "p")! }, near, near));
        Assert.Empty(EventTags.RuleTags(new EventEntity { Name = "X", Place = place }, new HashSet<string>(), far, far));
        Assert.Equal(["sold-out", "online"], EventTags.RuleTags(new EventEntity { Name = "Y", TicketPriceLabel = "Uitverkocht", IsOnline = true }, new HashSet<string>(), near, near));
    }

    [Fact]
    public void A_price_with_an_amount_is_not_free_and_recurring_needs_the_same_place()
    {
        var none = new HashSet<string>();
        IReadOnlyList<(double, double)> empty = [];

        Assert.DoesNotContain("free", EventTags.RuleTags(new EventEntity { Name = "X", TicketPriceLabel = "Gratis voor kinderen, €12" }, none, empty, empty));
        Assert.DoesNotContain("recurring", EventTags.RuleTags(
            new EventEntity { Name = "Quiz", PlaceId = "a" }, new HashSet<string> { EventTags.RecurringKey("Quiz", "b")! }, empty, empty));
    }
}
