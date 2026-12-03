namespace ParkingGent.Api.Domain;

/// <summary>Een afspraak in een chat: een plek (evenement, parking of een punt op de kaart), altijd voor nu.</summary>
public class Linkup
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public string PlaceName { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    /// <summary>Gevuld als de plek een evenement is.</summary>
    public string? EventId { get; set; }
    public DateTime ScheduledAtUtc { get; set; }
    /// <summary>Altijd true: linkups gebeuren nu en <see cref="ScheduledAtUtc"/> is het aanmaakmoment.</summary>
    public bool IsNow { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public ChatConversation Conversation { get; set; } = null!;
    public List<LinkupParticipant> Participants { get; set; } = new();
}

/// <summary>Een deelnemer: antwoord, vervoermiddel, aankomsttijd en of die er al is.</summary>
public class LinkupParticipant
{
    public Guid LinkupId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>pending, accepted of declined.</summary>
    public string Status { get; set; } = LinkupStatus.Pending;
    /// <summary>foot, bike, car of transit.</summary>
    public string? Mode { get; set; }
    /// <summary>De verwachte aankomst, eenmalig berekend op <see cref="EtaComputedAtUtc"/>.</summary>
    public DateTime? EtaAtUtc { get; set; }
    public DateTime? EtaComputedAtUtc { get; set; }
    public DateTime? ArrivedAtUtc { get; set; }
    /// <summary>Wanneer de deelnemer vertrekt, zodat de aankomst klopt met de afspraak (of zo vroeg mogelijk).</summary>
    public DateTime? DepartAtUtc { get; set; }
    public double? StartLat { get; set; }
    public double? StartLon { get; set; }
    /// <summary>Bij de auto: de route mijdt de LEZ.</summary>
    public bool AvoidLez { get; set; }
    /// <summary>Bij de auto: naam van de EZ Park-parking waar de auto blijft staan.</summary>
    public string? ParkingName { get; set; }
    /// <summary>De gekozen route als JSON: lijst van stukken met soort, kleur en punten [lat, lon].</summary>
    public string? RouteJson { get; set; }

    public Linkup Linkup { get; set; } = null!;
}

public static class LinkupStatus
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
}
