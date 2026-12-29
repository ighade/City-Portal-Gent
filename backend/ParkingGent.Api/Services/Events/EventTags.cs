using System.Text.RegularExpressions;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services.Events;

/// <summary>
/// De tags van een evenement. Twee bronnen die elkaar nooit overlappen: <see cref="Rule"/> volgt uit onze eigen
/// gegevens (prijs, plaats, afstand tot een parking of halte) en wordt dus nooit aan het taalmodel gevraagd;
/// <see cref="Ai"/> haalt het taalmodel uit de tekst. Een klein model gokt wat het niet kan zien, dus elke
/// tag hieronder heeft een omschrijving die zegt wanneer hij mag.
/// </summary>
public static partial class EventTags
{
    public const string Free = "free";
    public const string SoldOut = "sold-out";
    public const string Online = "online";
    public const string Recurring = "recurring";
    public const string ParkingAvailable = "parking-available";
    public const string TransitFriendly = "transit-friendly";

    public const int MaxAiTags = 8;

    /// <summary>Tagrondes per evenement: twee keer nieuwe tags zoeken, een derde keer de gevonden tags controleren.</summary>
    public const int TagPassCount = 3;
    public const int MinParkingCapacity = 50;
    public const int MinStopRoutes = 2;
    public const double ParkingMeters = 500;
    public const double TransitMeters = 250;

    public static readonly IReadOnlyList<string> Rule = [Free, SoldOut, Online, Recurring, ParkingAvailable, TransitFriendly];

    /// <summary>Tag en wanneer het taalmodel hem mag kiezen.</summary>
    public static readonly IReadOnlyDictionary<string, string> Ai = new Dictionary<string, string>
    {
        ["donation-based"] = "the text says visitors pay what they want or give a donation",
        ["vip"] = "the text mentions VIP tickets, a VIP area or a VIP experience",
        ["early-bird"] = "the text mentions early-bird or advance-sale prices",
        ["rsvp-required"] = "the text asks people to register, reserve or RSVP",
        ["indoor"] = "it takes place inside a building",
        ["outdoor"] = "it takes place outside: a park, square, street or open air",
        ["hybrid"] = "the text says it can be attended both on site and online",
        ["livestream"] = "the text says it is streamed live",
        ["rooftop"] = "it takes place on a rooftop or terrace high up",
        ["waterfront"] = "it takes place at the water: a quay, canal, river or harbour",
        ["pop-up"] = "it is a temporary or one-off pop-up",
        ["food-and-drink"] = "food, drinks, tasting, restaurant, bar or brewery is the main part",
        ["art"] = "art, exhibition, gallery, museum or visual arts",
        ["music"] = "a concert, band, DJ, live music or festival with music",
        ["nightlife"] = "a club night, party or late-night event",
        ["games"] = "board games, video games, quizzes or game nights",
        ["comedy"] = "stand-up, improv or other comedy",
        ["theater"] = "theatre, dance, musical or opera performance",
        ["film"] = "a film screening or film festival",
        ["tech"] = "technology, software, science or startups",
        ["wellness"] = "yoga, meditation, fitness for wellbeing, spa or mental health",
        ["sports"] = "a sports match, race or sports activity",
        ["markets"] = "a market, fair, flea market or bazaar",
        ["workshops"] = "a workshop, course, class or hands-on session",
        ["networking"] = "meeting professionals, a meetup or business networking",
        ["charity"] = "raising money or awareness for a good cause",
        ["covered"] = "the text says it is held under a roof or tent",
        ["rain-or-shine"] = "the text says it goes ahead in any weather",
        ["wheelchair-accessible"] = "the text explicitly says it is wheelchair accessible",
        ["alcohol-free"] = "the text explicitly says it is alcohol free",
        ["kid-care"] = "the text mentions childcare or activities for children while parents attend",
    };

    private static Regex Kw(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Tags die iets beweren wat je niet uit een titel afleidt. Het model mag ze alleen geven als er ook een
    /// woord (NL/FR/EN) in de tekst staat dat erbij past.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Regex> Corroboration = new Dictionary<string, Regex>
    {
        ["donation-based"] = Kw(@"vrije bijdrage|vrijwillige bijdrage|pay[ -]what you|donati\w*|\bgifte?n?\b|prix libre|naar eigen believen"),
        ["vip"] = Kw(@"\bvip\b"),
        ["early-bird"] = Kw(@"early[ -]?bird|vroege? ?vogel|voorverkoop|pre-?sale|prévente"),
        ["rsvp-required"] = Kw(@"rsvp|inschrijv\w*|registr\w*|reserv\w*|aanmeld\w*|sign[ -]?up|inscri\w*"),
        ["hybrid"] = Kw(@"hybride?|hybrid|online|livestream|streaming|virtu\w+|en ligne"),
        ["livestream"] = Kw(@"live[ -]?stream\w*|streaming|gestreamd|streamed|en direct|webcast"),
        ["rooftop"] = Kw(@"rooftop|dakterras|op het dak|\btoit\b"),
        ["waterfront"] = Kw(@"kaai|\bkade\b|gracht|\bleie\b|schelde|haven|graslei|korenlei|vaart|waterfront|\bquai\b|canal|rivi[eè]re|harbou?r|\bdock\b"),
        ["pop-up"] = Kw(@"pop[ -]?up|eenmalig|tijdelijk"),
        ["covered"] = Kw(@"overdekt|overkapt|onder (een )?(dak|tent)|\btent\b|covered|couvert|chapiteau"),
        ["rain-or-shine"] = Kw(@"rain or shine|regen of zon|(bij|ongeacht) (elk|het) weer|elk weer|any weather|par tous les temps|quel que soit le temps"),
        // "niet rolstoeltoegankelijk" mag de tag niet geven.
        ["wheelchair-accessible"] = Kw(@"(?<!\b(?:niet|geen|not|non|pas|no|zonder|without)\s+(?:\w+\s+){0,3})(?:rolstoel\w*|wheelchair\w*|fauteuils? roulants?|\bpmr\b|\bpbm\b)"),
        ["alcohol-free"] = Kw(@"alcohol[ -]?(?:vrij\w*|free|loos)|zonder alcohol|sans alcool|alcoolvrij"),
        ["kid-care"] = Kw(@"kinderopvang|kinderoppas|kinderbegeleiding|\boppas\b|child[ -]?care|babysit\w*|garderie|cr[eè]che|kinderhoek|kids?[ -](corner|area)"),
    };

    private static string Squash(string s) => Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();

    /// <summary>Genres en onderwerpen uit <see cref="EventTagSeeds"/>, met hun betekenis.</summary>
    public static readonly IReadOnlyDictionary<string, string> Specific =
        EventTagSeeds.All.ToDictionary(s => s.Tag, s => s.Description);

    private static readonly IReadOnlyDictionary<string, Regex> SeedCorroboration =
        EventTagSeeds.All.ToDictionary(s => s.Tag, s => Kw(s.Pattern));

    /// <summary>Elke tag die een zoeker kan opvragen: eigen regels, algemene tags, genres en onderwerpen.</summary>
    public static IEnumerable<string> Listed => Rule.Concat(Ai.Keys).Concat(Specific.Keys);

    /// <summary>De tags uit het vocabulaire waarvan het patroon in <paramref name="text"/> staat; dient ook als alias bij zoeken.</summary>
    public static IReadOnlyList<string> SeedsMatching(string text) =>
        EventTagSeeds.All.Where(s => SeedCorroboration[s.Tag].IsMatch(text)).Select(s => s.Tag).ToList();

    /// <summary>Een genre betekent ook dat er muziek is; dat hoeft het model niet apart te vinden.</summary>
    public static IReadOnlyList<string> AddImplied(IReadOnlyList<string> tags) =>
        tags.Any(t => EventTagSeeds.ByTag.TryGetValue(t, out var seed) && seed.Group == EventTagSeeds.Genre) && !tags.Contains("music")
            ? [.. tags, "music"]
            : tags;

    /// <summary>
    /// Houdt een tag alleen over als hij in de lijst staat (of als voorgesteld vocabulaire in <paramref name="vocabulary"/>), het model
    /// een letterlijk stuk uit de tekst als bewijs gaf en, voor de risicovolle tags, er ook een passend woord in de tekst staat.
    /// </summary>
    public static IReadOnlyList<string> CleanAi(
        IEnumerable<(string? Tag, string? Evidence)> found, string text, IReadOnlyCollection<string>? vocabulary = null)
    {
        var squashed = Squash(text);
        return AddImplied(found
            .Where(f => f.Tag is not null && IsKnown(f.Tag, vocabulary) && Quoted(f.Evidence, squashed) && Corroborated(f.Tag, text))
            .Select(f => f.Tag!).Distinct().Take(MaxAiTags).ToList());
    }

    /// <summary>Behoudt alleen de tags uit de lijst waarvoor, indien nodig, ook een passend woord in de tekst staat.</summary>
    public static IReadOnlyList<string> KeepCorroborated(IEnumerable<string> tags, string text, IReadOnlyCollection<string>? vocabulary = null) =>
        tags.Where(t => IsKnown(t, vocabulary) && Corroborated(t, text)).Distinct().Take(MaxAiTags).ToList();

    public static bool IsKnown(string tag, IReadOnlyCollection<string>? vocabulary = null) =>
        Ai.ContainsKey(tag) || Specific.ContainsKey(tag) || (vocabulary?.Contains(tag) ?? false);

    /// <summary>Of de tekst een woord heeft dat bij de tag past; voor tags zonder patroon (algemene of voorgestelde) is dat altijd zo.</summary>
    public static bool Corroborated(string tag, string text) =>
        Corroboration.TryGetValue(tag, out var re) ? re.IsMatch(text)
        : !SeedCorroboration.TryGetValue(tag, out var seed) || seed.IsMatch(text);

    private static bool Quoted(string? evidence, string squashedText)
    {
        var quote = Squash((evidence ?? "").TrimEnd('.', '…'));
        return quote.Length >= 3 && squashedText.Contains(quote, StringComparison.Ordinal);
    }


    [GeneratedRegex(@"\b(gratis|free|kosteloos|vrije toegang)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FreeLabel();

    /// <summary>Een bedrag in het label: dan is het niet (volledig) gratis, bv. "Gratis voor kinderen, €12".</summary>
    [GeneratedRegex(@"[€$£]|\d|\b(eur|euro)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmountLabel();

    /// <summary>Een terugkerend evenement is dezelfde naam op dezelfde plaats; twee losse "Quiz"-avonden elders zijn dat niet.</summary>
    public static string? RecurringKey(string name, string? placeId) =>
        placeId is null ? null : $"{name.Trim().ToLowerInvariant()}|{placeId}";

    [GeneratedRegex(@"(uitverkocht|sold[ -]?out)", RegexOptions.IgnoreCase)]
    private static partial Regex SoldOutLabel();

    /// <param name="recurringKeys">Sleutels (<see cref="RecurringKey"/>) die bij meer dan één evenement voorkomen.</param>
    /// <param name="parkings">Coördinaten van de parkings met een echte capaciteit.</param>
    /// <param name="stops">Coördinaten van de haltes met meerdere lijnen of een tram.</param>
    public static List<string> RuleTags(
        EventEntity e, ISet<string> recurringKeys,
        IReadOnlyList<(double Lat, double Lon)> parkings, IReadOnlyList<(double Lat, double Lon)> stops)
    {
        var tags = new List<string>();
        var price = e.TicketPriceLabel ?? "";
        if (FreeLabel().IsMatch(price) && !AmountLabel().IsMatch(price)) tags.Add(Free);
        if (SoldOutLabel().IsMatch(price)) tags.Add(SoldOut);
        if (e.IsOnline) tags.Add(Online);
        if (RecurringKey(e.Name, e.PlaceId ?? e.Place?.Id) is { } key && recurringKeys.Contains(key)) tags.Add(Recurring);

        if (e.Place is { Latitude: { } lat, Longitude: { } lon } && !e.IsOnline)
        {
            if (parkings.Any(p => Hotspots.DistanceMeters(lat, lon, p.Lat, p.Lon) <= ParkingMeters)) tags.Add(ParkingAvailable);
            if (stops.Any(s => Hotspots.DistanceMeters(lat, lon, s.Lat, s.Lon) <= TransitMeters)) tags.Add(TransitFriendly);
        }
        return tags;
    }
}
