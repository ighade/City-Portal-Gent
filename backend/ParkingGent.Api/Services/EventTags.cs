using System.Text.RegularExpressions;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services;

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

    public const int MaxAiTags = 5;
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

    /// <summary>Het taalmodel kan alleen kiezen uit deze lijst; wat het toch anders schrijft, valt weg.</summary>
    public static IReadOnlyList<string> CleanAi(IEnumerable<string?> tags) =>
        tags.Where(t => t is not null && Ai.ContainsKey(t)).Select(t => t!).Distinct().Take(MaxAiTags).ToList();

    [GeneratedRegex(@"\b(gratis|free|kosteloos|vrije toegang)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FreeLabel();

    [GeneratedRegex(@"(uitverkocht|sold[ -]?out)", RegexOptions.IgnoreCase)]
    private static partial Regex SoldOutLabel();

    /// <param name="recurringNames">Namen (kleine letters) die bij meer dan één evenement voorkomen.</param>
    /// <param name="parkings">Coördinaten van alle parkings.</param>
    /// <param name="stops">Coördinaten van alle haltes.</param>
    public static List<string> RuleTags(
        EventEntity e, ISet<string> recurringNames,
        IReadOnlyList<(double Lat, double Lon)> parkings, IReadOnlyList<(double Lat, double Lon)> stops)
    {
        var tags = new List<string>();
        var price = e.TicketPriceLabel ?? "";
        if (FreeLabel().IsMatch(price)) tags.Add(Free);
        if (SoldOutLabel().IsMatch(price)) tags.Add(SoldOut);
        if (e.IsOnline) tags.Add(Online);
        if (recurringNames.Contains(e.Name.Trim().ToLowerInvariant())) tags.Add(Recurring);

        if (e.Place is { Latitude: { } lat, Longitude: { } lon } && !e.IsOnline)
        {
            if (parkings.Any(p => Hotspots.DistanceMeters(lat, lon, p.Lat, p.Lon) <= ParkingMeters)) tags.Add(ParkingAvailable);
            if (stops.Any(s => Hotspots.DistanceMeters(lat, lon, s.Lat, s.Lon) <= TransitMeters)) tags.Add(TransitFriendly);
        }
        return tags;
    }
}
