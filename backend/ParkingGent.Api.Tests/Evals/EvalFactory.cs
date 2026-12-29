using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using ParkingGent.Api.Tests.Infrastructure;

namespace ParkingGent.Api.Tests.Evals;

public sealed record ToolCallRecord(string Name, JsonObject Arguments);

/// <summary>
/// De seed-wereld van de gewone tests, maar het taalmodel is het echte (OpenRouter). Elke aanroep wordt vastgelegd,
/// zodat de eval kan nakijken welke functie het model koos en met welke argumenten.
/// </summary>
public sealed class EvalFactory : SeededFactory
{
    private static readonly HttpClient Real = new() { Timeout = TimeSpan.FromSeconds(90) };

    public static string? ApiKey =>
        Environment.GetEnvironmentVariable("EVAL_LLM_API_KEY") is { Length: > 0 } k ? k :
        Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") is { Length: > 0 } o ? o : null;

    public ConcurrentQueue<ToolCallRecord> ToolCalls { get; } = new();
    public int ModelRequests;

    protected override void Configure(Dictionary<string, string?> settings)
    {
        base.Configure(settings);
        settings["Llm:ApiKey"] = ApiKey;
    }

    protected override void ConfigureFakes()
    {
        base.ConfigureFakes();
        Llm.AsyncResponder = Forward;
    }

    public void Reset()
    {
        ToolCalls.Clear();
        Interlocked.Exchange(ref ModelRequests, 0);
    }

    private async Task<HttpResponseMessage> Forward(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref ModelRequests);
        var body = await request.Content!.ReadAsStringAsync(ct);

        // Een gratis abonnement heeft een aanvraaglimiet: bij 429 even wachten en opnieuw.
        for (var attempt = 0; ; attempt++)
        {
            using var outgoing = new HttpRequestMessage(HttpMethod.Post, request.RequestUri)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            outgoing.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);

            var response = await Real.SendAsync(outgoing, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            // Een daglimiet (Retry-After van minuten) is geen reden om te wachten: meteen doorgeven.
            var retryAfter = response.Headers.RetryAfter?.Delta;
            if ((int)response.StatusCode == 429 && attempt < 4 && retryAfter is not { TotalSeconds: > 30 })
            {
                var wait = retryAfter ?? TimeSpan.FromSeconds(5 * (attempt + 1));
                await Task.Delay(wait, ct);
                continue;
            }

            Record(text);
            return new HttpResponseMessage(response.StatusCode)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json"),
            };
        }
    }

    private void Record(string responseText)
    {
        try
        {
            if (JsonNode.Parse(responseText)?["choices"]?[0]?["message"]?["tool_calls"] is not JsonArray calls) return;
            foreach (var call in calls)
            {
                var name = call?["function"]?["name"]?.GetValue<string>();
                if (name is null) continue;
                var raw = call?["function"]?["arguments"];
                var args = raw is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)
                    ? JsonNode.Parse(s) as JsonObject
                    : raw as JsonObject;
                ToolCalls.Enqueue(new ToolCallRecord(name, args ?? new JsonObject()));
            }
        }
        catch (JsonException)
        {
            // Een kapot antwoord telt hier gewoon als "geen functieaanroep".
        }
    }
}
