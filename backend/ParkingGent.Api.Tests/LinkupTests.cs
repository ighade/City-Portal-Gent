namespace ParkingGent.Api.Tests;

public class LinkupTests(FriendsFactory factory) : IClassFixture<FriendsFactory>
{
    private static async Task<Guid> GroupAsync(Person owner, params Person[] others)
    {
        foreach (var other in others) await owner.BefriendAsync(other);
        var response = await owner.PostAsync("/api/friends/chats/group",
            new { groupName = "Linkup-groep", initialMemberIds = others.Select(o => o.Id).ToArray() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.JsonAsync()).GetProperty("conversationId").GetGuid();
    }

    private static Task<HttpResponseMessage> CreateAsync(Person who, Guid chat, DateTime? at = null) =>
        who.PostAsync($"/api/friends/chats/{chat}/linkups",
            new { placeName = "Graslei", lat = 51.0546, lon = 3.7210, scheduledAtUtc = at });

    private static async Task<JsonElement> ParticipantAsync(Person who, Guid chat, Guid linkup, Guid userId)
    {
        var list = await (await who.Client.GetAsync($"/api/friends/chats/{chat}/linkups")).JsonAsync();
        return list.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == linkup)
            .GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == userId);
    }

    [Fact]
    public async Task A_linkup_invites_every_member_and_only_the_creator_starts_accepted()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);

        var response = await CreateAsync(a, chat);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var linkup = await response.JsonAsync();
        Assert.True(linkup.GetProperty("isNow").GetBoolean());
        var statuses = linkup.GetProperty("participants").EnumerateArray()
            .ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("status").GetString());
        Assert.Equal("accepted", statuses[a.Id]);
        Assert.Equal("pending", statuses[b.Id]);

        var messages = (await (await b.Client.GetAsync($"/api/friends/chats/{chat}")).JsonAsync()).GetProperty("recentMessages");
        Assert.Contains(messages.EnumerateArray(), m => m.GetProperty("content").GetString()!.Contains("Graslei"));
    }

    [Fact]
    public async Task Outsiders_cannot_create_see_or_answer_a_linkup()
    {
        var (a, b, outsider) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await CreateAsync(outsider, chat)).StatusCode);
        Assert.Empty((await (await outsider.Client.GetAsync($"/api/friends/chats/{chat}/linkups")).JsonAsync()).EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await outsider.PostAsync($"/api/friends/linkups/{id}/respond", new { status = "accepted" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync($"/api/friends/linkups/{id}/arrived")).StatusCode);
    }

    [Fact]
    public async Task Choosing_a_travel_mode_accepts_and_stores_the_eta_and_can_be_recalculated()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        var put = await b.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new { mode = "bike", durationMinutes = 12.2 });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);

        var mine = await ParticipantAsync(a, chat, id, b.Id);
        Assert.Equal("accepted", mine.GetProperty("status").GetString());
        Assert.Equal("bike", mine.GetProperty("mode").GetString());
        var eta = (mine.GetProperty("etaAtUtc").GetDateTime() - mine.GetProperty("etaComputedAtUtc").GetDateTime()).TotalMinutes;
        Assert.Equal(13, eta, 0.1);

        await b.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new { mode = "car", durationMinutes = 4 });
        Assert.Equal("car", (await ParticipantAsync(a, chat, id, b.Id)).GetProperty("mode").GetString());
    }

    [Fact]
    public async Task A_stored_route_with_ez_park_and_a_later_departure_is_visible_to_the_other_members()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        var put = await b.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new
        {
            mode = "car", durationMinutes = 20, departInMinutes = 30, startLat = 51.04, startLon = 3.72,
            avoidLez = true, parkingName = "P Sint-Pietersstation",
            route = new[]
            {
                new { kind = "drive", color = (string?)null, points = new[] { new[] { 51.04, 3.72 }, new[] { 51.05, 3.73 } } },
                new { kind = "walk", color = (string?)null, points = new[] { new[] { 51.05, 3.73 }, new[] { 51.0546, 3.721 } } },
            },
        });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);

        var seen = await ParticipantAsync(a, chat, id, b.Id);
        Assert.True(seen.GetProperty("avoidLez").GetBoolean());
        Assert.Equal("P Sint-Pietersstation", seen.GetProperty("parkingName").GetString());
        Assert.Equal(2, seen.GetProperty("route").GetArrayLength());
        var gap = (seen.GetProperty("etaAtUtc").GetDateTime() - seen.GetProperty("etaComputedAtUtc").GetDateTime()).TotalMinutes;
        Assert.Equal(50, gap, 0.1);

        // Een route met een ongeldig punt wordt geweigerd.
        var bad = await b.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new
        {
            mode = "car", durationMinutes = 5,
            route = new[] { new { kind = "drive", color = (string?)null, points = new[] { new[] { 999.0, 3.72 } } } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Theory]
    [InlineData("rocket", 5)]
    [InlineData("foot", -1)]
    [InlineData("foot", 100000)]
    public async Task A_bad_travel_mode_or_duration_is_refused(string mode, double minutes)
    {
        var a = await factory.RegisterAsync();
        var chat = await GroupAsync(a);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        var put = await a.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new { mode, durationMinutes = minutes });

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
    }

    [Fact]
    public async Task Arriving_is_visible_to_the_others_and_ends_further_changes()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await b.PostAsync($"/api/friends/linkups/{id}/arrived")).StatusCode);

        var seen = await ParticipantAsync(a, chat, id, b.Id);
        Assert.Equal(JsonValueKind.String, seen.GetProperty("arrivedAtUtc").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await b.Client.PutAsJsonAsync($"/api/friends/linkups/{id}/travel", new { mode = "foot", durationMinutes = 3 })).StatusCode);
    }

    [Fact]
    public async Task A_member_can_decline_and_only_the_creator_can_cancel()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        var id = (await (await CreateAsync(a, chat)).JsonAsync()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await b.PostAsync($"/api/friends/linkups/{id}/respond", new { status = "declined" })).StatusCode);
        Assert.Equal("declined", (await ParticipantAsync(a, chat, id, b.Id)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsync($"/api/friends/linkups/{id}/respond", new { status = "maybe" })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await b.Client.DeleteAsync($"/api/friends/linkups/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Client.DeleteAsync($"/api/friends/linkups/{id}")).StatusCode);
        Assert.Empty((await (await a.Client.GetAsync($"/api/friends/chats/{chat}/linkups")).JsonAsync()).EnumerateArray());
    }

    [Fact]
    public async Task A_linkup_is_always_now_and_one_for_later_is_refused()
    {
        var a = await factory.RegisterAsync();
        var chat = await GroupAsync(a);

        Assert.Equal(HttpStatusCode.BadRequest, (await CreateAsync(a, chat, DateTime.UtcNow.AddDays(2))).StatusCode);

        var now = await CreateAsync(a, chat);
        Assert.Equal(HttpStatusCode.OK, now.StatusCode);
        Assert.True((await now.JsonAsync()).GetProperty("isNow").GetBoolean());
    }

    [Fact]
    public async Task A_linkup_works_for_any_place_without_an_event()
    {
        var a = await factory.RegisterAsync();
        var chat = await GroupAsync(a);

        var linkup = await (await CreateAsync(a, chat)).JsonAsync();

        Assert.False(linkup.TryGetProperty("eventId", out var eventId) && eventId.ValueKind == JsonValueKind.String);
        Assert.Equal("Graslei", linkup.GetProperty("placeName").GetString());
    }
}
