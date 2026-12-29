namespace ParkingGent.Api.Services.Rag;

/// <summary>Instellingen voor zoeken op betekenis (vectoren): plaatsen, evenementen en tags.</summary>
public sealed class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>Of de achtergrondtaak plaatsen importeert, evenementen embedt en tags verzamelt.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Hoe lang er tussen twee rondes zit als er niets te doen is.</summary>
    public int IntervalMinutes { get; set; } = 10;

    /// <summary>De Overpass-server voor OpenStreetMap (straten, pleinen, bezienswaardigheden, zalen).</summary>
    public string OverpassUrl { get; set; } = "https://overpass-api.de/api/interpreter";

    /// <summary>Na hoeveel dagen de OpenStreetMap-gegevens opnieuw worden opgehaald.</summary>
    public int OsmRefreshDays { get; set; } = 30;

    /// <summary>Hoeveel plaatsen van evenementen één ronde hoogstens opzoekt (Nominatim: één aanvraag per seconde).</summary>
    public int MaxGeocodesPerRound { get; set; } = 20;

    /// <summary>Cosinusafstand (0 = gelijk, 2 = tegengesteld) waarbinnen een plaats nog "dezelfde" telt als de gezochte.</summary>
    public double MaxLocationDistance { get; set; } = 0.40;

    /// <summary>Cosinusafstand waarbinnen een evenement bij een zoekvraag past.</summary>
    public double MaxEventDistance { get; set; } = 0.53;

    /// <summary>Cosinusafstand waarbinnen een gevraagde of voorgestelde tag dezelfde is als een bestaande.</summary>
    public double MaxTagDistance { get; set; } = 0.38;

    /// <summary>Hoeveel genres, onderwerpen en voorgestelde tags het taalmodel per evenement aangeboden krijgt, bovenop de algemene tags.</summary>
    public int TagCandidates { get; set; } = 25;

    /// <summary>Hoeveel gelijkende, al getagde evenementen het taalmodel als voorbeeld krijgt.</summary>
    public int SimilarExamples { get; set; } = 3;

    /// <summary>Hoe dicht een al getagd evenement moet liggen om als voorbeeld mee te mogen.</summary>
    public double MaxSimilarDistance { get; set; } = 0.40;
}
