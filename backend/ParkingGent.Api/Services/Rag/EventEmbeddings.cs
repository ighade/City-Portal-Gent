using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ParkingGent.Api.Data;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Services.Rag;

/// <summary>
/// Geeft evenementen een vector van hun betekenis: naam, soort, plaats, tags en het begin van de beschrijving. Daarmee vindt een
/// zoekvraag als "kaartspelen" ook een evenement waar het woord alleen in de beschrijving als "trading cards" staat.
/// </summary>
public sealed class EventEmbeddings(AppDbContext db, Embedder embedder, ILogger<EventEmbeddings> log)
{
    private const int MaxDescriptionChars = 1200;
    private const int Batch = 16;

    /// <summary>De tekst waarvan de vector komt. Tags staan er leesbaar bij, zodat een genre of onderwerp meetelt.</summary>
    public static string TextOf(string name, string? kind, string? place, IEnumerable<string> tags, string? description)
    {
        var sb = new StringBuilder(name);
        if (!string.IsNullOrWhiteSpace(kind)) sb.Append(". ").Append(kind);
        if (!string.IsNullOrWhiteSpace(place)) sb.Append(". ").Append(place.Split(',')[0].Trim());
        var readable = tags.Where(t => !EventTags.Rule.Contains(t)).Select(t => t.Replace('-', ' ')).ToList();
        if (readable.Count > 0) sb.Append(". ").Append(string.Join(", ", readable));
        if (!string.IsNullOrWhiteSpace(description))
            sb.Append(". ").Append(description.Length <= MaxDescriptionChars ? description : description[..MaxDescriptionChars]);
        return sb.ToString();
    }

    public static string TextOf(EventEntity e) => TextOf(e.Name, e.Kind, e.Place?.Name, e.Tags, e.Description);

    private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    /// <summary>Geeft komende evenementen waarvan de tekst veranderde (of die nog geen vector hebben) een nieuwe vector. Geeft het aantal terug.</summary>
    public async Task<int> EmbedStaleAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var events = await db.Events.Include(e => e.Place)
            .Where(e => !e.IsPast && (e.StartsAtUtc == null || e.StartsAtUtc > now.AddDays(-1)))
            .ToListAsync(ct);
        var stale = events
            .Select(e => (Event: e, Text: TextOf(e)))
            .Select(x => (x.Event, x.Text, Hash: HashOf(x.Text)))
            .Where(x => x.Event.Embedding is null || x.Event.EmbeddedHash != x.Hash)
            .ToList();

        var done = 0;
        foreach (var chunk in stale.Chunk(Batch))
        {
            var vectors = await embedder.TryEmbedManyAsync(chunk.Select(x => x.Text).ToList(), ct);
            if (vectors is null) break;
            for (var i = 0; i < chunk.Length; i++)
            {
                chunk[i].Event.Embedding = vectors[i];
                chunk[i].Event.EmbeddedHash = chunk[i].Hash;
            }
            await db.SaveChangesAsync(ct);
            done += chunk.Length;
        }
        if (done > 0) log.LogInformation("{Count} evenement(en) kregen een vector.", done);
        return done;
    }
}
