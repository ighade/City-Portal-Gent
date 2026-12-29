using System.Text.Json.Nodes;

namespace ParkingGent.Api.Tests.Infrastructure;

/// <summary>
/// Laat het nep-taalmodel één functie aanroepen en geeft terug wat de server als functieresultaat aan het model terugstuurt.
/// Zo toets je een functie van de assistent zoals die echt loopt, zonder een model.
/// </summary>
public static class AssistantProbe
{
    public static async Task<JsonNode> ToolResultAsync(ApiFactory factory, string tool, object arguments, string question = "Vraag")
    {
        var calls = 0;
        factory.Llm.Requests.Clear();
        factory.Llm.Responder = _ => calls++ == 0
            ? StubHandler.Respond(HttpStatusCode.OK, new
            {
                choices = new[] { new { message = new
                {
                    role = "assistant", content = (string?)null,
                    tool_calls = new[] { new { id = "call_1", type = "function", function = new { name = tool, arguments = JsonSerializer.Serialize(arguments) } } },
                } } },
            })
            : StubHandler.Respond(HttpStatusCode.OK, new { choices = new[] { new { message = new { role = "assistant", content = "Klaar." } } } });

        var client = factory.NewClient();
        await client.PostAsJsonAsync("/api/assistant/chat", new { messages = new[] { new { role = "user", content = question } } });
        var sent = JsonNode.Parse(factory.Llm.Requests.ElementAt(1).Content!.ReadAsStringAsync().Result)!;
        return JsonNode.Parse(sent["messages"]!.AsArray().Last()!["content"]!.GetValue<string>())!;
    }
}
