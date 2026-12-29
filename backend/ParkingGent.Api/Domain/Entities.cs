namespace ParkingGent.Api.Domain;

/// <summary>Wat voor plek het is. De stad houdt er twee lijsten op na en noemt ze P en P+R.</summary>
public enum ParkingKind
{
    /// <summary>Een parkeergarage of bovengrondse stadsparking.</summary>
    Garage = 0,

    /// <summary>Park and ride: aan de rand, met openbaar vervoer naar het centrum.</summary>
    ParkAndRide = 1,

    /// <summary>
    /// Een fietsenstalling. De stad meet er drie, en publiceert bij géén ervan een coördinaat —
    /// die staan daarom in <c>seed/fietsenstallingen.json</c>, elk met de herkomst erbij.
    /// </summary>
    Bicycle = 2,
}

/// <summary>
/// Eén parkeerplek in Gent, zoals die blijft bestaan tussen twee metingen.
/// <para>
/// Er zijn twee bronnen en die overlappen maar deels: <c>locaties-openbare-parkings-gent</c>
/// kent 36 plekken met hun capaciteit en coördinaten (17 P, 19 P+R), en
/// <c>bezetting-parkeergarages-real-time</c> geeft voor 13 daarvan de echte bezetting. Een rij
/// hier kan dus uit één of uit beide komen; <see cref="HasLiveData"/> zegt welke.
/// </para>
/// <para>
/// De namen in de twee bronnen lopen uiteen ("Dok noord" ↔ "Dok Noord", "Getouw" ↔ "Het
/// Getouw", "B-Park Gent Sint-Pieters" ↔ "Gent Sint-Pieters"), dus wordt er gekoppeld op
/// afstand én genormaliseerde naam — zie <c>Services/Parkings/ParkingSync.cs</c>.
/// </para>
/// </summary>
public class Parking
{
    public int Id { get; set; }

    /// <summary>Wat in het adres van een pagina staat: "sint-pietersplein", "p-r-bourgoyen".</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>
    /// De sleutel van de stad: het <c>urid</c> uit de catalogus ("mob/parking1069"), of bij een
    /// plek die alleen in de realtime-lijst staat het <c>id</c> daarvan (een stad.gent-adres).
    /// </summary>
    public string ExternalId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public ParkingKind Kind { get; set; }

    public double Latitude { get; set; }
    public double Longitude { get; set; }

    public string? Address { get; set; }

    /// <summary>
    /// Het aantal plaatsen zoals de stad het in haar catalogus zet. Wijkt vaak af van de
    /// <c>totalcapacity</c> in de realtime-meting (Sint-Pietersplein: 708 tegenover 700), want
    /// de meting kent alleen de vakken die de tellers zien. Voor het rekenen geldt de meting.
    /// </summary>
    public int Capacity { get; set; }

    /// <summary>De pagina van de stad over deze parking.</summary>
    public string? Url { get; set; }

    public string? Operator { get; set; }
    public string? OpeningHours { get; set; }

    /// <summary>Ligt de parking binnen de lage-emissiezone? Onbekend voor plekken zonder realtime-meting.</summary>
    public bool? InLowEmissionZone { get; set; }

    /// <summary>Gratis parkeren? Onbekend voor plekken zonder realtime-meting.</summary>
    public bool? IsFree { get; set; }

    /// <summary>Komt er bezetting binnen voor deze plek, of staat alleen de capaciteit bekend?</summary>
    public bool HasLiveData { get; set; }

    /// <summary>
    /// Kan iedereen hier terecht? Onwaar voor de personeelsstalling van het Stadskantoor: de stad
    /// publiceert haar bezetting wel, maar je kunt er niet parkeren. Het scherm zegt dat erbij in
    /// plaats van de plek weg te laten — een gemeten plaats verzwijgen is óók misleidend.
    /// </summary>
    public bool IsPublic { get; set; } = true;

    /// <summary>Deze parking is handmatig toegevoegd en hoort niet bij een bronronde van de stad.</summary>
    public bool IsManual { get; set; }

    public DateTime FirstSeenUtc { get; set; }

    /// <summary>Wanneer een bron deze plek voor het laatst noemde. Verdwijnt ze uit beide, dan verouderd dit.</summary>
    public DateTime LastSeenUtc { get; set; }

    public ParkingStatus? Status { get; set; }
    public ManualParkingRate? ManualRate { get; set; }
    public List<Measurement> Measurements { get; set; } = new();
}

/// <summary>De huidige stand van één parking — precies één rij per parking, telkens overschreven.</summary>
public class ParkingStatus
{
    public int ParkingId { get; set; }
    public Parking Parking { get; set; } = null!;

    public int AvailableSpaces { get; set; }

    /// <summary>De capaciteit volgens de meting zelf.</summary>
    public int TotalCapacity { get; set; }

    /// <summary>
    /// Hoe vol, in procent. Zelf gerekend uit vrij en totaal, en begrensd op 0–100: de stad
    /// stuurt soms meer vrije plaatsen dan er plaatsen zijn (B-Park Dampoort gaf 142 vrij van 90)
    /// en zet <c>occupation</c> dan op 0, wat "leeg" suggereert waar het "onbekend" is.
    /// </summary>
    public short OccupancyPct { get; set; }

    /// <summary>Is de capaciteit geloofwaardig? Zo niet, dan toont het scherm geen percentage.</summary>
    public bool IsPlausible { get; set; }

    public bool IsOpen { get; set; }
    public bool TemporarilyClosed { get; set; }

    /// <summary>Wat de stad zelf over de richting zegt. Staat in de praktijk vrijwel altijd op "unknown".</summary>
    public string? SourceTrend { get; set; }

    /// <summary>Het tijdstip dat de stad aan de meting hangt (<c>lastupdate</c>).</summary>
    public DateTime MeasuredAtUtc { get; set; }

    /// <summary>Wanneer wij het ophaalden. Verschilt van <see cref="MeasuredAtUtc"/> als de stad blijft stilstaan.</summary>
    public DateTime FetchedAtUtc { get; set; }
}

/// <summary>
/// Eén meting in de tijdreeks. Hier zit de waarde die de oorspronkelijke opzet niet had: met
/// een paar weken hiervan is te zeggen hoe druk een parking op een gewone donderdag om 9 u ís,
/// en niet alleen hoe druk hij nú is.
/// </summary>
public class Measurement
{
    public long Id { get; set; }

    public int ParkingId { get; set; }
    public Parking Parking { get; set; } = null!;

    /// <summary>Het tijdstip van de stad, niet van ons. Uniek per parking, zodat dubbel ophalen niets toevoegt.</summary>
    public DateTime MeasuredAtUtc { get; set; }

    public int AvailableSpaces { get; set; }
    public int TotalCapacity { get; set; }
    public short OccupancyPct { get; set; }
}

/// <summary>Wat een ophaalronde deed. Staat er zodat "de kaart is oud" een antwoord heeft.</summary>
public class SyncRun
{
    public long Id { get; set; }
    public DateTime StartedUtc { get; set; }
    public int DurationMs { get; set; }
    public bool Ok { get; set; }

    /// <summary>"opstart", "klok", "handmatig".</summary>
    public string Trigger { get; set; } = "klok";

    public int LiveCount { get; set; }
    public int CatalogueCount { get; set; }
    public int MeasurementsAdded { get; set; }
    public int MeasurementsPruned { get; set; }
    public string? Message { get; set; }
}

public class TransitStopEntity
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public List<TransitStopRouteEntity> Routes { get; set; } = new();
}

public class TransitRouteEntity
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Mode { get; set; } = "bus";
    /// <summary>De lijnkleur uit routes.txt, zonder #, bv. "8C2B87".</summary>
    public string? Color { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public List<TransitStopRouteEntity> Stops { get; set; } = new();
}

public class TransitStopRouteEntity
{
    public string StopId { get; set; } = string.Empty;
    public TransitStopEntity Stop { get; set; } = null!;
    public string RouteId { get; set; } = string.Empty;
    public TransitRouteEntity Route { get; set; } = null!;
}

public class TransitConnectionEntity
{
    public long Id { get; set; }
    public string TripId { get; set; } = string.Empty;
    public string RouteId { get; set; } = string.Empty;
    public string FromStopId { get; set; } = string.Empty;
    public string ToStopId { get; set; } = string.Empty;
    public int DepartureSeconds { get; set; }
    public int ArrivalSeconds { get; set; }
    public string ServiceId { get; set; } = string.Empty;
    public string ShapeId { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
}

public class TransitShapePointEntity
{
    public string ShapeId { get; set; } = string.Empty;
    public int Sequence { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

/// <summary>Straatparkeertarief van Stad Gent: wat <see cref="Hours"/> uur parkeren kost in een zone.</summary>
public class StreetParkingTariff
{
    public long Id { get; set; }

    /// <summary>"rood", "oranje", "geel" of "groen".</summary>
    public string Zone { get; set; } = string.Empty;

    /// <summary>"dag" (9–19 u) of "avond" (19–23 u).</summary>
    public string Period { get; set; } = string.Empty;

    /// <summary>1 tot 5 uur; 0 is het dagtarief (24 u).</summary>
    public int Hours { get; set; }

    /// <summary>Totaalbedrag voor die duur; 0 is gratis. Een duur die niet kan, heeft geen rij.</summary>
    public decimal AmountEur { get; set; }
}

/// <summary>Handmatig beheerd tarief voor een parking waarvan de prijs niet automatisch wordt opgehaald.</summary>
public class ManualParkingRate
{
    public int ParkingId { get; set; }
    public Parking Parking { get; set; } = null!;

    public decimal WeekdayHourlyEur { get; set; }
    public TimeOnly WeekdayStart { get; set; }
    public TimeOnly WeekdayEnd { get; set; }
    public decimal? DaytimeMaximumEur { get; set; }
    public TimeOnly? DaytimeStart { get; set; }
    public TimeOnly? DaytimeEnd { get; set; }
    public decimal? NighttimeMaximumEur { get; set; }
    public TimeOnly? NighttimeStart { get; set; }
    public TimeOnly? NighttimeEnd { get; set; }
    public decimal? DailyMaximumEur { get; set; }
    public decimal WeekendHourlyEur { get; set; }
}

/// <summary>Een locatie waar evenementen plaatsvinden, zoals Facebook ze kent.</summary>
public class EventPlaceEntity
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Gevonden door <c>Hotspots</c>, de eerste keer dat de plaats in een hotspot kon meetellen.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    /// <summary>Wanneer we de plaats voor het laatst zochten; bij een mislukte zoekactie wordt pas na een week opnieuw gezocht.</summary>
    public DateTime? GeocodedAtUtc { get; set; }
    public List<EventEntity> Events { get; set; } = [];
}

/// <summary>Een evenement in Gent, eenmalig opgehaald met scripts/import-events.sh.</summary>
public class EventEntity
{
    public string Id { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? CoverImageUrl { get; set; }
    public string? CoverPhotoId { get; set; }
    public string? CoverAccessibilityCaption { get; set; }
    public bool IsOnline { get; set; }
    public bool IsPast { get; set; }
    public bool IsHappeningNow { get; set; }
    public DateTime? StartsAtUtc { get; set; }
    public string? DayTimeLabel { get; set; }
    public string? PlaceId { get; set; }
    public EventPlaceEntity? Place { get; set; }
    public string? Kind { get; set; }
    public string? SocialSummary { get; set; }
    public int? InterestedCount { get; set; }
    public int? GoingCount { get; set; }
    public int? WentCount { get; set; }
    public string? TicketPriceLabel { get; set; }
    /// <summary>Beschrijving van het evenement; wordt bij het eerste bezoek van de detailpagina opgehaald en bewaard.</summary>
    public string? Description { get; set; }
    public DateTime? DescriptionFetchedAtUtc { get; set; }
    public DateTime ImportedAtUtc { get; set; }
    /// <summary>Tags uit <see cref="Services.Events.EventTags"/>: een deel uit onze eigen gegevens, een deel door het lokale taalmodel uit de tekst.</summary>
    public string[] Tags { get; set; } = [];
    /// <summary>Wanneer het taalmodel dit evenement taggde; null zolang dat nog moet gebeuren.</summary>
    public DateTime? TagsGeneratedAtUtc { get; set; }
    /// <summary>Of het taalmodel de beschrijving kende; zonder beschrijving taggen we opnieuw zodra die er is.</summary>
    public bool TagsUsedDescription { get; set; }
    /// <summary>Of beide tagrondes vectoren en het geïndexeerde tagvocabulaire konden gebruiken.</summary>
    public bool TagsUsedEmbedding { get; set; }
    /// <summary>Hoeveel tagrondes klaar zijn (zie <see cref="Services.Events.EventTags.TagPassCount"/>); bij de laatste is het klaar.</summary>
    public int TagPasses { get; set; }
    /// <summary>De betekenis van naam, soort, plaats, tags en beschrijving als vector, voor zoeken op betekenis.</summary>
    public Pgvector.Vector? Embedding { get; set; }
    /// <summary>Hash van de tekst waarvan <see cref="Embedding"/> komt; verandert de tekst, dan volgt een nieuwe vector.</summary>
    public string? EmbeddedHash { get; set; }
}
