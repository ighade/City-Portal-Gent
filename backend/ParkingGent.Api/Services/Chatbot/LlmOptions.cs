namespace ParkingGent.Api.Services.Chatbot;

/// <summary>
/// Het taalmodel achter de chatbot: elke aanbieder met een OpenAI-compatibele <c>/chat/completions</c>
/// (standaard Groq). Een andere aanbieder is alleen een andere BaseUrl, Model en ApiKey.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";

    /// <summary>Moet functie-aanroepen (tool calling) ondersteunen.</summary>
    public string Model { get; set; } = "openai/gpt-oss-120b";

    /// <summary>Hoe lang een redeneermodel (gpt-oss) nadenkt: low, medium of high. Leeg laten voor een model dat dit niet kent.</summary>
    public string? ReasoningEffort { get; set; } = "low";

    public string? ApiKey { get; set; }

    /// <summary>Hoe lang één antwoord hoogstens duurt, alle functie-aanroepen samen.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Hoeveel keer de assistent achter elkaar functies mag aanroepen voor één vraag.</summary>
    public int MaxToolRounds { get; set; } = 5;

    /// <summary>Hoeveel aanvragen tegelijk naar het model gaan; de rest wacht even. Gratis abonnementen hebben een aanvraaglimiet.</summary>
    public int MaxConcurrent { get; set; } = 4;
}
