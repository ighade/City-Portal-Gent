using Pgvector;

namespace ParkingGent.Api.Domain;

/// <summary>
/// Een plek in Gent die de assistent kan opzoeken: straat, plein, bezienswaardigheid, zaal of club. Bron is
/// OpenStreetMap of de plaatsen van onze evenementen. De vector maakt "bij Sint-Jacobs" vindbaar, ook als
/// iemand de naam anders schrijft.
/// </summary>
public class PlaceLocation
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>street, square, landmark of venue.</summary>
    public string Kind { get; set; } = string.Empty;
    /// <summary>Andere namen, gescheiden door komma's (bv. "Sint-Jacobskerk, St-Jacobs").</summary>
    public string? Aliases { get; set; }
    /// <summary>Naam en aliassen zonder accenten en leestekens, voor zoeken op tekst (zie <c>LocationSearch.Key</c>).</summary>
    public string SearchKey { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    /// <summary>osm of event-place.</summary>
    public string Source { get; set; } = string.Empty;
    /// <summary>Id in de bron (bv. "way/123"), zodat een volgende import dezelfde rij bijwerkt.</summary>
    public string SourceId { get; set; } = string.Empty;
    public Vector? Embedding { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// Een tag die evenementen kunnen krijgen, met zijn betekenis. De vector laat de tagger de tags kiezen die bij een
/// tekst passen en laat zoeken naar "hardstyle" de tag "hardtekno" vinden.
/// </summary>
public class EventTagDefinition
{
    public string Tag { get; set; } = string.Empty;
    /// <summary>genre, topic of general.</summary>
    public string Group { get; set; } = string.Empty;
    /// <summary>Wanneer de tag mag, in het Engels (dat is wat het taalmodel leest).</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Door het taalmodel voorgesteld in plaats van vooraf bepaald.</summary>
    public bool IsProposed { get; set; }
    public int UseCount { get; set; }
    public Vector? Embedding { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
