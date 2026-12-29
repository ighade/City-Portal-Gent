using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services;
using ParkingGent.Api.Tests.Infrastructure;
using Xunit;

namespace ParkingGent.Api.Tests;

public class EventDigestTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Theory]
    // Winter- en zomertijd, net voor en net na het moment.
    [InlineData("2026-12-29T10:30:00Z", "2026-12-29T10:30:00Z")]
    [InlineData("2026-12-29T10:29:00Z", "2026-12-22T10:30:00Z")]
    [InlineData("2027-07-09T12:00:00Z", "2027-07-06T09:30:00Z")]
    public void The_send_moment_is_tuesday_half_past_eleven_in_Belgium(string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), EventDigest.LastSlotUtc(DateTimeOffset.Parse(now)));

    [Fact]
    public async Task A_subscriber_gets_one_mail_with_their_taste_first_and_can_unsubscribe()
    {
        // Ver in de toekomst: een vast dinsdagmoment, los van de dag waarop de test draait.
        var now = new DateTimeOffset(2030, 1, 8, 10, 31, 0, TimeSpan.Zero);
        EventEntity Event(string id, string name, int days, int popularity, params string[] tags) => new()
        {
            Id = id, Name = name, Tags = tags, InterestedCount = popularity,
            StartsAtUtc = now.UtcDateTime.AddDays(days), ImportedAtUtc = now.UtcDateTime,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Events.AddRange(
                Event("liked", "Vorige trance", -30, 0, "music", "nightlife", "trance"),
                Event("pop", "Populair concert", 1, 9000, "music", "nightlife"),
                Event("trance", "Trance avond", 5, 1, "music", "trance"),
                Event("late", "Te ver weg", 40, 1, "trance"),
                // Valt pas in de mails van de weken erna, zodat daar iets te versturen is.
                Event("next", "Latere markt", 17, 1, "markets"),
                Event("full", "Uitverkochte trance", 2, 1, "trance", EventTags.SoldOut));
            await db.SaveChangesAsync();
        });

        var client = factory.NewClient(handleCookies: true);
        var register = await client.PostAsJsonAsync("/api/friends/register", new { username = "trancefan", email = "fan@example.be", password = "heel-geheim-123" });
        register.EnsureSuccessStatusCode();
        (await client.PutAsync("/api/friends/interests/liked", null)).EnsureSuccessStatusCode();

        Assert.Equal(0, await RunAsync(now));
        (await client.PutAsJsonAsync("/api/friends/me", new { mailEventTips = true })).EnsureSuccessStatusCode();
        Assert.Equal(0, await RunAsync(now.AddHours(3)));
        Assert.Equal(1, await RunAsync(now));
        Assert.Equal(0, await RunAsync(now.AddMinutes(1)));

        var (to, subject, text) = Assert.Single(factory.Mail.Sent);
        Assert.Equal("fan@example.be", to);
        Assert.Equal("Ik denk dat je deze evenementen leuk vindt", subject);
        Assert.InRange(text.IndexOf("Trance avond", StringComparison.Ordinal), 0, text.IndexOf("Populair concert", StringComparison.Ordinal));
        Assert.DoesNotContain("Vorige trance", text);
        Assert.DoesNotContain("Te ver weg", text);
        Assert.DoesNotContain("Uitverkochte", text);

        var link = new Uri(text[(text.IndexOf("Uitschrijven: ", StringComparison.Ordinal) + "Uitschrijven: ".Length)..].Trim()).PathAndQuery;
        var anonymous = factory.NewClient();
        (await anonymous.GetAsync(link)).EnsureSuccessStatusCode();
        Assert.Equal(1, await RunAsync(now.AddDays(7)));
        (await anonymous.PostAsync(link, null)).EnsureSuccessStatusCode();
        Assert.Equal(0, await RunAsync(now.AddDays(14)));
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsync("/api/mail/unsubscribe?token=fout", null)).StatusCode);
    }

    private async Task<int> RunAsync(DateTimeOffset now)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EventDigest>().RunAsync(now, CancellationToken.None);
    }
}
