namespace ParkingGent.Api.Services.Chatbot;

/// <summary>
/// Het taalmodel achter de chatbot: elke aanbieder met een OpenAI-compatibele <c>/chat/completions</c>
/// (standaard OpenRouter). Een andere aanbieder is alleen een andere BaseUrl, Model en ApiKey.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";

    /// <summary>Moet functie-aanroepen (tool calling) ondersteunen. Standaard een gratis model van OpenRouter (de ":free" hoort bij de naam).</summary>
    public string Model { get; set; } = "nvidia/nemotron-3.5-super-vl:free";

    /// <summary>Hoe lang een redeneermodel (gpt-oss) nadenkt: low, medium of high. Leeg laten voor een model dat dit niet kent.</summary>
    public string? ReasoningEffort { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>Reserve-aanbieder voor als de limiet van de hoofdaanbieder bereikt is (HTTP 429). Zonder sleutel is er geen reserve.</summary>
    public string FallbackBaseUrl { get; set; } = "https://api.groq.com/openai/v1";

    /// <summary>Moet functie-aanroepen ondersteunen.</summary>
    public string FallbackModel { get; set; } = "llama-3.3-70b-versatile";

    public string? FallbackReasoningEffort { get; set; }

    public string? FallbackApiKey { get; set; }

    /// <summary>Hoe lang één antwoord hoogstens duurt, alle functie-aanroepen samen.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Hoeveel keer de assistent achter elkaar functies mag aanroepen voor één vraag.</summary>
    public int MaxToolRounds { get; set; } = 5;

    /// <summary>Hoeveel aanvragen tegelijk naar het model gaan; de rest wacht even. Gratis abonnementen hebben een aanvraaglimiet.</summary>
    public int MaxConcurrent { get; set; } = 4;
}
