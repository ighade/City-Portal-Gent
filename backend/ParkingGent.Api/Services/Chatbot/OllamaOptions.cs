namespace ParkingGent.Api.Services.Chatbot;

/// <summary>De Ollama-server achter de assistent. Standaard de sidecar uit docker-compose.</summary>
public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    public string BaseUrl { get; set; } = "http://ollama:11434";

    /// <summary>Moet functie-aanroepen (tool calling) ondersteunen, zoals qwen3.5, llama3.1 of qwen2.5.</summary>
    public string Model { get; set; } = "qwen3.5:4b";

    /// <summary>Hoe lang één antwoord hoogstens duurt, alle functie-aanroepen samen; een CPU-only server is traag.</summary>
    public int TimeoutSeconds { get; set; } = 150;

    /// <summary>Het contextvenster; een groter venster kost geheugen: op 8 GB RAM begint llama3.1 dan te swappen.</summary>
    public int NumCtx { get; set; } = 4096;

    /// <summary>Hoeveel keer de assistent achter elkaar functies mag aanroepen voor één vraag.</summary>
    public int MaxToolRounds { get; set; } = 5;

    /// <summary>Hoeveel aanvragen tegelijk naar Ollama gaan; de rest wacht even.</summary>
    public int MaxConcurrent { get; set; } = 2;
}
