using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;
using ParkingGent.Api.Services.Chatbot;
using Pgvector.EntityFrameworkCore;

namespace ParkingGent.Api.Services.Rag;

public sealed record LocationHit(string Name, string Kind, double Lat, double Lon, string Source, double Score);

/// <summary>
/// Zoekt een straat, plein, bezienswaardigheid of zaal bij een naam. Twee bronnen samen: de tekst (precieze
/// namen, ook "st-jacobs" voor "Sint-Jacobs") en de betekenis (een andere spelling, een tikfout, een naam in een andere taal).
/// Een treffer op tekst gaat voor; vectoren vullen aan met alleen wat dicht genoeg ligt.
/// </summary>
public sealed class LocationSearch(AppDbContext db, Embedder embedder, IOptions<RagOptions> options)
{
    private static readonly Dictionary<string, int> KindRank = new() { ["venue"] = 0, ["landmark"] = 1, ["square"] = 2, ["street"] = 3 };

    /// <summary>Zoeksleutel: kleine letters, zonder accenten en leestekens, en "st" als "sint".</summary>
    public static string Key(string? text)
    {
        var words = AssistantTools.Normalize(text ?? "", keepSpaces: true)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w is "st" or "saint" ? "sint" : w);
        return string.Join(' ', words);
    }

    public async Task<IReadOnlyList<LocationHit>> FindAsync(string query, int limit, CancellationToken ct)
    {
        var key = Key(query);
        if (key.Length < 2) return [];
        var tokens = key.Split(' ').Where(t => t.Length >= 2).Distinct().ToArray();

        var hits = new Dictionary<Guid, (PlaceLocation Row, double Score)>();

        if (tokens.Length > 0)
        {
            var textual = db.Locations.AsNoTracking();
            foreach (var token in tokens) textual = textual.Where(l => EF.Functions.Like(l.SearchKey, "%" + token + "%"));
            foreach (var row in await textual.OrderBy(l => l.SearchKey.Length).Take(25).ToListAsync(ct))
            {
                var nameKey = Key(row.Name);
                var score = nameKey == key ? 0.0 : nameKey.StartsWith(key, StringComparison.Ordinal) ? 0.05 : 0.10 + Math.Min(0.2, (nameKey.Length - key.Length) / 200.0);
                hits[row.Id] = (row, score);
            }
        }

        var vector = await embedder.TryEmbedAsync(query, ct);
        if (vector is not null)
        {
            var max = options.Value.MaxLocationDistance;
            var near = await db.Locations.AsNoTracking()
                .Where(l => l.Embedding != null)
                .Select(l => new { Row = l, Distance = l.Embedding!.CosineDistance(vector) })
                .OrderBy(x => x.Distance).Take(Math.Max(limit * 3, 10))
                .ToListAsync(ct);
            foreach (var x in near.Where(x => x.Distance <= max))
                // Op tekst gevonden is al beter dan op betekenis; de afstand komt daarbovenop als tiebreak.
                if (!hits.ContainsKey(x.Row.Id)) hits[x.Row.Id] = (x.Row, 0.3 + x.Distance);
        }

        return hits.Values
            .OrderBy(h => h.Score).ThenBy(h => KindRank.GetValueOrDefault(h.Row.Kind, 9)).ThenBy(h => h.Row.Name.Length)
            .Take(Math.Max(1, limit))
            .Select(h => new LocationHit(h.Row.Name, h.Row.Kind, h.Row.Latitude, h.Row.Longitude, h.Row.Source, Math.Round(h.Score, 3)))
            .ToList();
    }
}
