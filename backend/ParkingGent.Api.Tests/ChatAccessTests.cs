namespace ParkingGent.Api.Tests;

public class ChatAccessTests(FriendsFactory factory) : IClassFixture<FriendsFactory>
{
    private static async Task<Guid> GroupAsync(Person owner, params Person[] friends)
    {
        foreach (var f in friends) await owner.BefriendAsync(f);
        var response = await owner.PostAsync("/api/friends/chats/group",
            new { groupName = "Privé", initialMemberIds = friends.Select(f => f.Id).ToArray() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.JsonAsync()).GetProperty("conversationId").GetGuid();
    }

    private static async Task<HashSet<Guid>> ChatIdsAsync(Person who) =>
        (await (await who.Client.GetAsync("/api/friends/chats")).JsonAsync())
            .EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToHashSet();

    [Fact]
    public async Task A_non_member_cannot_read_or_list_a_chat()
    {
        var (a, b, outsider) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);

        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync($"/api/friends/chats/{chat}")).StatusCode);
        Assert.DoesNotContain(chat, await ChatIdsAsync(outsider));
        Assert.Contains(chat, await ChatIdsAsync(b));
    }

    [Fact]
    public async Task A_non_member_cannot_write_to_a_chat_or_change_its_members()
    {
        var (a, b, outsider) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b);
        await outsider.BefriendAsync(a);

        Assert.Equal(HttpStatusCode.BadRequest, (await outsider.PostAsync($"/api/friends/chats/{chat}/messages", new { content = "hallo" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await outsider.PostAsync($"/api/friends/chats/{chat}/members", new { username = outsider.Username })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await outsider.Client.DeleteAsync($"/api/friends/chats/{chat}/members/{b.Id}")).StatusCode);

        var messages = (await (await a.Client.GetAsync($"/api/friends/chats/{chat}")).JsonAsync()).GetProperty("recentMessages");
        Assert.Empty(messages.EnumerateArray());
    }

    [Fact]
    public async Task Only_the_creator_can_delete_a_group_or_remove_members()
    {
        var (a, b, c) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a, b, c);

        Assert.Equal(HttpStatusCode.BadRequest, (await b.Client.DeleteAsync($"/api/friends/chats/{chat}/members/{c.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await b.Client.DeleteAsync($"/api/friends/chats/{chat}")).StatusCode);
        Assert.Contains(chat, await ChatIdsAsync(c));

        Assert.Equal(HttpStatusCode.NoContent, (await a.Client.DeleteAsync($"/api/friends/chats/{chat}")).StatusCode);
    }

    [Fact]
    public async Task A_direct_chat_needs_an_accepted_friendship()
    {
        var (a, b) = (await factory.RegisterAsync(), await factory.RegisterAsync());

        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/friends/chats/direct/{b.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/friends/chats/direct/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/friends/chats/direct/{a.Id}")).StatusCode);

        // Een openstaand verzoek is nog geen vriendschap.
        await a.RequestAsync(b);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/friends/chats/direct/{b.Id}")).StatusCode);
        Assert.Empty(await ChatIdsAsync(b));

        var incoming = (await b.OverviewAsync()).GetProperty("incoming")[0].GetProperty("id").GetGuid();
        await b.AcceptAsync(incoming);
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync($"/api/friends/chats/direct/{b.Id}")).StatusCode);
    }

    [Fact]
    public async Task Non_friends_are_not_added_to_a_new_group()
    {
        var (a, friend, stranger) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        await a.BefriendAsync(friend);

        var response = await a.PostAsync("/api/friends/chats/group",
            new { groupName = "Test", initialMemberIds = new[] { friend.Id, stranger.Id } });
        var chat = (await response.JsonAsync()).GetProperty("conversationId").GetGuid();

        Assert.Contains(chat, await ChatIdsAsync(friend));
        Assert.DoesNotContain(chat, await ChatIdsAsync(stranger));
    }

    [Fact]
    public async Task Only_friends_of_the_adder_can_be_added_to_an_existing_group()
    {
        var (a, friend, stranger) = (await factory.RegisterAsync(), await factory.RegisterAsync(), await factory.RegisterAsync());
        var chat = await GroupAsync(a);
        await a.BefriendAsync(friend);

        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsync($"/api/friends/chats/{chat}/members", new { username = stranger.Username })).StatusCode);
        Assert.DoesNotContain(chat, await ChatIdsAsync(stranger));

        Assert.Equal(HttpStatusCode.NoContent, (await a.PostAsync($"/api/friends/chats/{chat}/members", new { username = friend.Username })).StatusCode);
        Assert.Contains(chat, await ChatIdsAsync(friend));
    }

    [Fact]
    public async Task A_stranger_never_sees_a_location_even_while_sharing()
    {
        var (a, stranger) = (await factory.RegisterAsync(), await factory.RegisterAsync());
        await a.Client.PutAsJsonAsync("/api/friends/me", new { shareLocation = true });
        await a.PostAsync("/api/friends/location", new { lat = 51.05, lon = 3.72 });

        var friends = (await stranger.OverviewAsync()).GetProperty("friends").EnumerateArray();
        Assert.DoesNotContain(friends, f => f.GetProperty("id").GetGuid() == a.Id);
    }
}
