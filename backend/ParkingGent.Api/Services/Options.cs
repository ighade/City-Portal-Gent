namespace ParkingGent.Api.Services;

/// <summary>Social Fetch, waar de beschrijving van een evenement vandaan komt. Zonder sleutel blijft die leeg.</summary>
public sealed class SocialfetchOptions
{
    public const string SectionName = "Socialfetch";

    public string BaseUrl { get; set; } = "https://api.socialfetch.dev";
    public string? ApiKey { get; set; }
}

/// <summary>Waar de open data van Stad Gent staat, en hoe vaak we kijken.</summary>
public sealed class GentOptions
{
    public const string SectionName = "Gent";

    public string BaseUrl { get; set; } = "https://data.stad.gent/api/explore/v2.1";

    /// <summary>De realtime bezetting van de parkeergarages — 13 plekken, elke vijf minuten vernieuwd.</summary>
    public string LiveDataset { get; set; } = "bezetting-parkeergarages-real-time";

    /// <summary>De catalogus van openbare parkings — 36 plekken met capaciteit en coördinaten, P en P+R.</summary>
    public string CatalogueDataset { get; set; } = "locaties-openbare-parkings-gent";

    /// <summary>
    /// De twee datasets met de bezetting van fietsenstallingen. Twee, want de stad heeft het
    /// Stadskantoor in een eigen dataset gezet met andere veldnamen dan de rest.
    /// </summary>
    public string[] BicycleDatasets { get; set; } =
    {
        "real-time-bezettingen-fietsenstallingen-gent",
        "real-time-bezetting-fietsenstalling-stadskantoor-gent",
    };

    /// <summary>
    /// Waar de coördinaten van die stallingen staan, want de stad publiceert ze niet. Elke rij
    /// draagt daar haar herkomst bij zich; zie het bestand zelf.
    /// </summary>
    public string BicycleLocationsPath { get; set; } = "seed/fietsenstallingen.json";

    /// <summary>
    /// De lage-emissiezone: twee vlakken die samen de zone vormen. Achtergrond bij de kaart, geen
    /// meting — ze verandert vrijwel nooit.
    /// </summary>
    public string LowEmissionZoneDataset { get; set; } = "lage-emissie-zone-gent";

    /// <summary>De tariefzones voor parkeren op straat (rood, oranje, geel, groen, blauw).</summary>
    public string ParkingTariffZoneDataset { get; set; } = "parkeertariefzones-gent";

    /// <summary>Hoe vaak we opnieuw ophalen, in minuten. De stad vernieuwt zelf om de vijf minuten.</summary>
    public int RefreshMinutes { get; set; } = 5;

    /// <summary>Hoe lang de losse metingen blijven staan. Daarna ruimt de ophaalronde ze op.</summary>
    public int RetentionDays { get; set; } = 120;

    /// <summary>
    /// Het adres waarop de beheerder van deze installatie aanspreekbaar is. Gaat mee in de
    /// User-Agent naar data.stad.gent, want de stad vraagt in haar voorwaarden om herkenbaar
    /// verkeer. Leeg mag: dan vertrekt alleen de naam van de toepassing.
    /// <para>
    /// Staat niet in de broncode maar in de omgeving, zodat wie deze code overneemt niet ongemerkt
    /// het adres van iemand anders meestuurt.
    /// </para>
    /// </summary>
    public string? ContactUrl { get; set; }

    /// <summary>
    /// Eenmalig bij het opstarten de <c>recente-bezetting-parking-*</c>-reeksen van de stad
    /// inlezen. Die dragen elk 180 metingen (ruim vijftien uur) en geven de trendgrafieken
    /// meteen iets te tonen in plaats van na een week.
    /// </summary>
    public bool BackfillOnStartup { get; set; } = true;
}

/// <summary>
/// Wie de beheerknoppen mag gebruiken. Het lézen is openbaar — dit is data van de stad en de
/// hele opzet is dat een Gentenaar de kaart gewoon kan bekijken.
/// <para>
/// Schrijven vraagt een beheerdersidentiteit uit een beveiligde proxy of een ingelogde
/// admin-sessie. Proxy-identiteitskoppen worden alleen geloofd met het proxygeheim.
/// </para>
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";
    public string HeaderName { get; set; } = "Remote-Email";
    public string NameHeader { get; set; } = "Remote-Name";
    public string ProxyKeyHeader { get; set; } = "X-Proxy-Key";
    public string? ProxyKey { get; set; }

    /// <summary>
    /// Wie beheerder is: adressen gescheiden door een puntkomma of een komma. Leeg betekent
    /// <b>niemand</b>, en dan zijn de beheerknoppen dicht — dat is de veilige kant om op te falen.
    /// <para>
    /// Eén string en geen lijst, met opzet: een array vullen vanuit een omgevingsvariabele vraagt
    /// <c>Auth__AdminEmails__0</c>, <c>__1</c> enzovoort, en dan ligt het aantal vast in de compose.
    /// </para>
    /// <para>
    /// De waarde staat <b>niet in de repo</b>, net zomin als het proxygeheim: ze komt uit
    /// <c>PARKINGGENT_ADMIN_EMAILS</c> in de server-<c>.env</c>. Zo draagt de broncode geen
    /// persoonsgegevens mee als ze wordt doorgegeven.
    /// </para>
    /// </summary>
    public string? AdminEmails { get; set; }

    /// <summary>Gedeeld wachtwoord voor beheerders die met e-mailadres en wachtwoord aanmelden.</summary>
    public string? AdminPassword { get; set; }

    /// <summary>De adressen uit <see cref="AdminEmails"/>, opgesplitst en genormaliseerd.</summary>
    public IEnumerable<string> Admins() =>
        (AdminEmails ?? string.Empty)
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.ToLowerInvariant());
}

public sealed class RoutePlannerOptions
{
    public const string SectionName = "RoutePlanner";

    public string BaseUrl { get; set; } = "https://api.heigit.org/openrouteservice";
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class TransitOptions
{
    public const string SectionName = "Transit";

    public string StaticFilePath { get; set; } = "seed/delijn-gtfs";
    public string TripUpdatesUrl { get; set; } = "https://gtfs.flatturtle.cloud/delijn/_realtime/trip-update";
    public string AlertsUrl { get; set; } = "https://gtfs.flatturtle.cloud/delijn/_realtime/alert";
    /// <summary>De officiële De Lijn GTFS-realtime (vertragingen en geschrapte ritten). Zonder sleutel valt alles terug op <see cref="TripUpdatesUrl"/>.</summary>
    public string DeLijnRealtimeUrl { get; set; } = "https://api.delijn.be/gtfs/v3/realtime";
    /// <summary>De Ocp-Apim-Subscription-Key van De Lijn; wordt als header meegestuurd, nooit in de URL.</summary>
    public string? SubscriptionKey { get; set; }
    public int StaticRefreshHours { get; set; } = 12;
    public int RealtimeRefreshSeconds { get; set; } = 30;
    public double GentMinLatitude { get; set; } = 50.97;
    public double GentMaxLatitude { get; set; } = 51.14;
    public double GentMinLongitude { get; set; } = 3.55;
    public double GentMaxLongitude { get; set; } = 3.90;
}

public sealed class TransitImportOptions
{
    public const string SectionName = "TransitImport";
    public bool Enabled { get; set; } = true;
    public string FeedUrl { get; set; } = "https://gtfs.flatturtle.cloud/delijn/_latest/delijn-gtfs.zip";
    public string WorkDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "parkinggent-transit");
    public string Cron { get; set; } = "0 18 * * *";
    public string TimeZone { get; set; } = "Europe/Brussels";
}

/// <summary>Wanneer een plek op de kaart een hotspot is; zie <c>Hotspots</c>.</summary>
public sealed class HotspotOptions
{
    public const string SectionName = "Hotspots";

    /// <summary>Geïnteresseerd plus gaan, opgeteld over de evenementen van één plek, vanaf waar het een "drempel"-hotspot is.</summary>
    public int MinInterested { get; set; } = 100;

    /// <summary>Hoeveel "drempel"-hotspots er per dag maximaal zijn.</summary>
    public int MaxPerDay { get; set; } = 5;

    /// <summary>Hoeveel populairste hotspots van de dag altijd meetellen, ook onder de drempel.</summary>
    public int TopCount { get; set; } = 3;

    /// <summary>Plaatsen binnen deze afstand van elkaar vormen één hotspot.</summary>
    public int ClusterMeters { get; set; } = 250;

    /// <summary>Hoeveel nieuwe plaatsen één aanvraag hoogstens opzoekt; de rest volgt bij de volgende aanvraag.</summary>
    public int MaxGeocodesPerCall { get; set; } = 4;

    /// <summary>Hoe lang één aanvraag hoogstens plaatsen opzoekt, in seconden; daarna volgt een onvolledig antwoord dat niet bewaard wordt.</summary>
    public int GeocodeBudgetSeconds { get; set; } = 10;

    /// <summary>Pauze tussen twee zoekopdrachten bij Nominatim, dat om hoogstens één per seconde vraagt.</summary>
    public int GeocodePauseMs { get; set; } = 1100;
}
