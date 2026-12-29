using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services.Social;

public sealed record LinkupParticipantDto(
    Guid UserId, string Username, string? Avatar, string Status, string? Mode,
    DateTime? EtaAtUtc, DateTime? EtaComputedAtUtc, DateTime? ArrivedAtUtc,
    DateTime? DepartAtUtc, double? StartLat, double? StartLon, bool AvoidLez, string? ParkingName, List<LinkupRouteSegment>? Route);

/// <summary>Een stuk van een route: soort (drive, walk, bus, tram, ...), kleur zonder # en punten [lat, lon], met optioneel lijn, van/naar, tijden en afstand voor het routeoverzicht.</summary>
public sealed record LinkupRouteSegment(
    string Kind, string? Color, List<double[]> Points,
    string? Line = null, string? From = null, string? To = null,
    DateTime? DepartureAt = null, DateTime? ArrivalAt = null, double? DistanceKm = null);

public sealed record LinkupDto(
    Guid Id, Guid ConversationId, Guid CreatedByUserId, string PlaceName, double Lat, double Lon,
    string? EventId, DateTime ScheduledAtUtc, bool IsNow, DateTime CreatedAtUtc, List<LinkupParticipantDto> Participants);

/// <summary><paramref name="ScheduledAtUtc"/> blijft bestaan om een moment in de toekomst duidelijk te kunnen weigeren.</summary>
public sealed record CreateLinkupRequest(string? PlaceName, double Lat, double Lon, string? EventId, DateTime? ScheduledAtUtc = null);
public sealed record LinkupRespondRequest(string? Status);
public sealed record LinkupTravelRequest(
    string? Mode, double DurationMinutes, double DepartInMinutes = 0, double? StartLat = null, double? StartLon = null,
    bool AvoidLez = false, string? ParkingName = null, List<LinkupRouteSegment>? Route = null);

/// <summary>
/// Linkups: een afspraak in een chat met een plek, altijd voor nu, en per deelnemer een antwoord,
/// vervoermiddel, verwachte aankomst en "ik ben er". Alleen leden van de chat zien en wijzigen iets.
/// </summary>
public sealed class Linkups(AppDbContext db)
{
    public static readonly string[] Modes = ["foot", "bike", "car", "transit"];
    /// <summary>Een afspraak blijft zo lang zichtbaar na het afgesproken moment.</summary>
    public static readonly TimeSpan VisibleAfter = TimeSpan.FromHours(6);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    public async Task<(LinkupDto? Linkup, string? Error)> CreateAsync(FriendUser me, Guid conversationId, CreateLinkupRequest body, CancellationToken ct)
    {
        if (!await IsMemberAsync(conversationId, me.Id, ct)) return (null, "Dat gesprek bestaat niet of je bent er geen lid van.");

        var place = (body.PlaceName ?? "").Trim();
        if (place.Length == 0 || place.Length > 200) return (null, "Kies een plek voor de linkup.");
        if (!double.IsFinite(body.Lat) || !double.IsFinite(body.Lon) || body.Lat is < -90 or > 90 || body.Lon is < -180 or > 180)
            return (null, "Die plek is ongeldig.");

        var eventId = string.IsNullOrWhiteSpace(body.EventId) ? null : body.EventId.Trim();
        if (eventId is not null && !await db.Events.AnyAsync(e => e.Id == eventId, ct)) return (null, "Dat evenement kennen we niet.");

        // Een linkup gebeurt altijd nu; een afspraak voor later bestaat niet.
        if (body.ScheduledAtUtc is { } planned && planned.ToUniversalTime() > DateTime.UtcNow + FutureTolerance)
            return (null, "Een linkup kan alleen nu; plannen voor later kan niet.");
        var now = DateTime.UtcNow;

        var linkup = new Linkup
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            CreatedByUserId = me.Id,
            PlaceName = place,
            Latitude = body.Lat,
            Longitude = body.Lon,
            EventId = eventId,
            ScheduledAtUtc = now,
            IsNow = true,
            CreatedAtUtc = now,
        };
        db.Linkups.Add(linkup);

        var memberIds = await db.GroupMembers.Where(m => m.ConversationId == conversationId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var id in memberIds)
            db.LinkupParticipants.Add(new LinkupParticipant
            {
                LinkupId = linkup.Id,
                UserId = id,
                Status = id == me.Id ? LinkupStatus.Accepted : LinkupStatus.Pending,
            });

        PostMessage(conversationId, me.Id, $"📍 Linkup voorgesteld: {place}");
        await db.SaveChangesAsync(ct);
        return ((await ListAsync(me, conversationId, ct)).FirstOrDefault(l => l.Id == linkup.Id), null);
    }

    public async Task<List<LinkupDto>> ListAsync(FriendUser me, Guid conversationId, CancellationToken ct)
    {
        if (!await IsMemberAsync(conversationId, me.Id, ct)) return [];

        var since = DateTime.UtcNow - VisibleAfter;
        var linkups = await db.Linkups.AsNoTracking()
            .Where(l => l.ConversationId == conversationId && l.ScheduledAtUtc > since)
            .Include(l => l.Participants)
            .OrderBy(l => l.ScheduledAtUtc)
            .ToListAsync(ct);

        var userIds = linkups.SelectMany(l => l.Participants.Select(p => p.UserId)).Distinct().ToList();
        var users = await db.FriendUsers.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);

        return linkups.Select(l => new LinkupDto(
            l.Id, l.ConversationId, l.CreatedByUserId, l.PlaceName, l.Latitude, l.Longitude, l.EventId,
            l.ScheduledAtUtc, l.IsNow, l.CreatedAtUtc,
            l.Participants
                .Where(p => users.ContainsKey(p.UserId))
                .OrderBy(p => users[p.UserId].Username)
                .Select(p => new LinkupParticipantDto(
                    p.UserId, users[p.UserId].Username, users[p.UserId].AvatarDataUrl, p.Status, p.Mode,
                    p.EtaAtUtc, p.EtaComputedAtUtc, p.ArrivedAtUtc,
                    p.DepartAtUtc, p.StartLat, p.StartLon, p.AvoidLez, p.ParkingName, ReadRoute(p.RouteJson)))
                .ToList())).ToList();
    }

    public async Task<bool> RespondAsync(FriendUser me, Guid linkupId, string? status, CancellationToken ct)
    {
        if (status is not (LinkupStatus.Accepted or LinkupStatus.Declined)) return false;
        var (linkup, participant) = await FindAsync(me, linkupId, ct);
        if (linkup is null || participant is null) return false;
        if (participant.ArrivedAtUtc is not null) return false;

        participant.Status = status;
        if (status == LinkupStatus.Declined)
        {
            participant.Mode = null;
            participant.EtaAtUtc = null;
            participant.EtaComputedAtUtc = null;
            ClearRoute(participant);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Bewaart het vervoermiddel, de gekozen route en de aankomst (nu + wachttijd + reisduur).
    /// Opnieuw aanroepen herrekent.
    /// </summary>
    public async Task<bool> SetTravelAsync(FriendUser me, Guid linkupId, LinkupTravelRequest body, CancellationToken ct)
    {
        if (body.Mode is null || !Modes.Contains(body.Mode)) return false;
        if (!InRange(body.DurationMinutes, 24 * 60) || !InRange(body.DepartInMinutes, 366 * 24 * 60)) return false;
        if (body.StartLat is not null != (body.StartLon is not null)) return false;
        if (body.StartLat is { } la && body.StartLon is { } lo && !ValidPoint(la, lo)) return false;
        if (body.ParkingName is { Length: > 200 }) return false;
        var routeJson = SerializeRoute(body.Route);
        if (body.Route is { Count: > 0 } && routeJson is null) return false;

        var (linkup, participant) = await FindAsync(me, linkupId, ct);
        if (linkup is null || participant is null || participant.ArrivedAtUtc is not null) return false;
        if (participant.Status == LinkupStatus.Declined) return false;

        var now = DateTime.UtcNow;
        var depart = now.AddMinutes(body.DepartInMinutes);
        participant.Status = LinkupStatus.Accepted;
        participant.Mode = body.Mode;
        participant.EtaComputedAtUtc = now;
        participant.DepartAtUtc = depart;
        participant.EtaAtUtc = depart.AddMinutes(Math.Ceiling(body.DurationMinutes));
        participant.StartLat = body.StartLat;
        participant.StartLon = body.StartLon;
        participant.AvoidLez = body.Mode == "car" && body.AvoidLez;
        participant.ParkingName = body.Mode == "car" ? body.ParkingName?.Trim() : null;
        participant.RouteJson = routeJson;
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static bool InRange(double v, double max) => double.IsFinite(v) && v >= 0 && v <= max;
    private static bool ValidPoint(double lat, double lon) => double.IsFinite(lat) && double.IsFinite(lon) && lat is >= -90 and <= 90 && lon is >= -180 and <= 180;

    private static void ClearRoute(LinkupParticipant p)
    {
        p.DepartAtUtc = null;
        p.StartLat = null;
        p.StartLon = null;
        p.AvoidLez = false;
        p.ParkingName = null;
        p.RouteJson = null;
    }

    private const int MaxSegments = 20;
    private const int MaxPoints = 6000;

    /// <summary>Controleert de route en maakt er JSON van; null bij een ongeldige of te grote route (of geen route).</summary>
    private static string? SerializeRoute(List<LinkupRouteSegment>? route)
    {
        if (route is null || route.Count == 0 || route.Count > MaxSegments) return null;
        var total = 0;
        foreach (var seg in route)
        {
            if (string.IsNullOrWhiteSpace(seg.Kind) || seg.Kind.Length > 16 || seg.Color is { Length: > 8 } || seg.Points is null) return null;
            if (seg.Line is { Length: > 40 } || seg.From is { Length: > 200 } || seg.To is { Length: > 200 }) return null;
            if (seg.DistanceKm is { } km && (!double.IsFinite(km) || km < 0 || km > 5000)) return null;
            total += seg.Points.Count;
            if (total > MaxPoints) return null;
            if (seg.Points.Any(pt => pt is null || pt.Length != 2 || !ValidPoint(pt[0], pt[1]))) return null;
        }
        return JsonSerializer.Serialize(route, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static List<LinkupRouteSegment>? ReadRoute(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<List<LinkupRouteSegment>>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public async Task<bool> ArriveAsync(FriendUser me, Guid linkupId, CancellationToken ct)
    {
        var (linkup, participant) = await FindAsync(me, linkupId, ct);
        if (linkup is null || participant is null) return false;
        if (participant.ArrivedAtUtc is not null) return true;

        participant.Status = LinkupStatus.Accepted;
        participant.ArrivedAtUtc = DateTime.UtcNow;
        PostMessage(linkup.ConversationId, me.Id, $"📍 Ik ben aangekomen bij {linkup.PlaceName}");
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Alleen wie de linkup maakte mag hem annuleren.</summary>
    public async Task<bool> DeleteAsync(FriendUser me, Guid linkupId, CancellationToken ct)
    {
        var linkup = await db.Linkups.FirstOrDefaultAsync(l => l.Id == linkupId && l.CreatedByUserId == me.Id, ct);
        if (linkup is null) return false;
        db.Linkups.Remove(linkup);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private Task<bool> IsMemberAsync(Guid conversationId, Guid userId, CancellationToken ct) =>
        db.GroupMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId, ct);

    /// <summary>De linkup en de rij van de aanvrager; wie later in de chat kwam, krijgt hier alsnog een rij.</summary>
    private async Task<(Linkup? Linkup, LinkupParticipant? Participant)> FindAsync(FriendUser me, Guid linkupId, CancellationToken ct)
    {
        var linkup = await db.Linkups.FirstOrDefaultAsync(l => l.Id == linkupId, ct);
        if (linkup is null || !await IsMemberAsync(linkup.ConversationId, me.Id, ct)) return (null, null);

        var participant = await db.LinkupParticipants.FirstOrDefaultAsync(p => p.LinkupId == linkupId && p.UserId == me.Id, ct);
        if (participant is null)
        {
            participant = new LinkupParticipant { LinkupId = linkupId, UserId = me.Id };
            db.LinkupParticipants.Add(participant);
        }
        return (linkup, participant);
    }

    private void PostMessage(Guid conversationId, Guid userId, string content) =>
        db.ChatMessages.Add(new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SentByUserId = userId,
            Content = content,
            SentAtUtc = DateTime.UtcNow,
        });
}
