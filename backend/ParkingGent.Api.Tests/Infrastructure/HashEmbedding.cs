using System.Text;
using System.Text.Json.Nodes;
using ParkingGent.Api.Services.Rag;

namespace ParkingGent.Api.Tests.Infrastructure;

/// <summary>
/// Een nep-embeddingmodel: woorden (en hun eerste vier letters) worden naar een vaste plek in de vector
/// gehasht. Teksten met dezelfde woorden liggen dus dicht bij elkaar, zonder dat er een model draait.
/// </summary>
public static class HashEmbedding
{
    public static float[] Of(string text)
    {
        var v = new float[EmbeddingClient.Dimensions];
        foreach (var word in Words(text))
        {
            v[Slot(word)] += 1f;
            if (word.Length > 4) v[Slot(word[..4])] += 0.5f;
        }
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        if (norm == 0) v[0] = 1; else for (var i = 0; i < v.Length; i++) v[i] /= norm;
        return v;
    }

    private static IEnumerable<string> Words(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c)); continue; }
            if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static int Slot(string word)
    {
        uint h = 2166136261;
        foreach (var c in word) h = (h ^ c) * 16777619;
        return (int)(h % EmbeddingClient.Dimensions);
    }

    /// <summary>Het antwoord van <c>POST /api/embed</c> voor een aanvraag.</summary>
    public static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var body = JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
        var inputs = body["input"]!.AsArray().Select(n => n!.GetValue<string>());
        return StubHandler.Respond(HttpStatusCode.OK, new { embeddings = inputs.Select(Of).ToArray() });
    }
}
