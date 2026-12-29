using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services.Mailing;

/// <summary>Een evenement in de mail, met de tags waarom het bij deze lezer past.</summary>
public sealed record RankedEvent(EventEntity Event, IReadOnlyList<string> Matches);

/// <summary>
/// De wekelijkse mail met komende evenementen. De volgorde volgt uit de tags van de evenementen waarbij iemand op
/// "Geïnteresseerd" klikte: een genre of onderwerp (trance) weegt altijd zwaarder dan een algemene tag (music).
/// </summary>
public sealed class EventDigest(AppDbContext db, IMailSender mail, IOptions<MailOptions> mailOptions, ILogger<EventDigest> log)
{
    public const int MaxEvents = 6;
    public const int DaysAhead = 14;

    /// <summary>Hoe lang na 11:30 een herstarte server de mail nog inhaalt.</summary>
    public static readonly TimeSpan SendWindow = TimeSpan.FromHours(1);

    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    /// <summary>De laatste dinsdag 11:30 (Belgische tijd) die niet na <paramref name="now"/> ligt.</summary>
    public static DateTimeOffset LastSlotUtc(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Brussels).DateTime;
        var slot = local.Date.AddDays(-(((int)local.DayOfWeek - (int)DayOfWeek.Tuesday + 7) % 7)).AddHours(11.5);
        if (slot > local) slot = slot.AddDays(-7);
        return new DateTimeOffset(slot, Brussels.GetUtcOffset(slot)).ToUniversalTime();
    }

    public static IReadOnlyList<RankedEvent> Rank(IEnumerable<EventEntity> upcoming, IEnumerable<string[]> interestedTags)
    {
        var weights = interestedTags.SelectMany(t => t).Where(t => !EventTags.Rule.Contains(t))
            .GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        int Score(EventEntity e, bool general) =>
            e.Tags.Where(t => EventTags.Ai.ContainsKey(t) == general).Sum(t => weights.GetValueOrDefault(t));

        return upcoming
            // Een reeks staat maar één keer in de mail, met de eerstvolgende datum.
            .OrderBy(e => e.StartsAtUtc).DistinctBy(e => e.Name.Trim().ToLowerInvariant())
            .OrderByDescending(e => Score(e, general: false))
            .ThenByDescending(e => Score(e, general: true))
            .ThenByDescending(e => (e.InterestedCount ?? 0) + (e.GoingCount ?? 0))
            .ThenBy(e => e.StartsAtUtc)
            .Take(MaxEvents)
            .Select(e => new RankedEvent(e, e.Tags.Where(weights.ContainsKey)
                .OrderBy(EventTags.Ai.ContainsKey).ThenByDescending(t => weights[t]).Take(3).ToList()))
            .ToList();
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Verstuurt de mail van deze week aan wie hem nog niet kreeg; buiten het verzendmoment gebeurt er niets.</summary>
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var slot = LastSlotUtc(now);
        if (now - slot >= SendWindow) return 0;

        var slotUtc = slot.UtcDateTime;
        var users = await db.FriendUsers.AsNoTracking()
            .Where(u => u.MailEventTips && !u.IsSuspended && (u.EventMailSentAtUtc == null || u.EventMailSentAtUtc < slotUtc))
            .ToListAsync(ct);
        if (users.Count == 0) return 0;

        var from = now.UtcDateTime;
        var until = from.AddDays(DaysAhead);
        var upcoming = (await db.Events.AsNoTracking().Include(e => e.Place)
                .Where(e => !e.IsPast && e.StartsAtUtc > from && e.StartsAtUtc < until)
                .ToListAsync(ct))
            .Where(e => !e.Tags.Contains(EventTags.SoldOut))
            .ToList();
        if (upcoming.Count == 0) return 0;

        var site = new Uri(mailOptions.Value.ResetUrl).GetLeftPart(UriPartial.Authority);
        var sent = 0;
        foreach (var user in users)
        {
            var interests = await db.FriendInterests.AsNoTracking().Where(i => i.UserId == user.Id)
                .Join(db.Events, i => i.EventId, e => e.Id, (_, e) => new { e.Id, e.Tags })
                .ToListAsync(ct);
            var known = interests.Select(i => i.Id).ToHashSet();
            var ranked = Rank(upcoming.Where(e => !known.Contains(e.Id)), interests.Select(i => i.Tags));
            if (ranked.Count == 0) continue;

            // Eerst afvinken, dan versturen: liever een mail te weinig dan twee keer dezelfde.
            var token = user.UnsubscribeToken ?? NewToken();
            var claimed = await db.FriendUsers
                .Where(u => u.Id == user.Id && u.MailEventTips && (u.EventMailSentAtUtc == null || u.EventMailSentAtUtc < slotUtc))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EventMailSentAtUtc, from).SetProperty(u => u.UnsubscribeToken, token), ct);
            if (claimed == 0) continue;

            try
            {
                var unsubscribe = $"{site}/api/mail/unsubscribe?token={token}";
                var (subject, html, text) = MailTemplates.EventTips(user.Username, ranked, interests.Count > 0, site, unsubscribe);
                await mail.SendAsync(user.Email, subject, html, text, ct, unsubscribe);
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "De evenementenmail voor gebruiker {UserId} mislukte.", user.Id);
            }
        }
        return sent;
    }
}

public sealed class EventDigestService(IServiceScopeFactory scopes, ILogger<EventDigestService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Elke minuut kijken in plaats van een week slapen: dat overleeft ook een computer in slaapstand.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var sent = await scope.ServiceProvider.GetRequiredService<EventDigest>().RunAsync(DateTimeOffset.UtcNow, stoppingToken);
                    if (sent > 0) log.LogInformation("{Count} evenementenmail(s) verstuurd.", sent);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError(ex, "De evenementenmail liep vast.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
