namespace ParkingGent.Api.Services.Chatbot;

/// <summary>De lokale Ollama-server die evenementen van tags voorziet. Standaard de sidecar uit docker-compose.</summary>
public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    public string BaseUrl { get; set; } = "http://ollama:11434";

    /// <summary>Moet gestructureerde uitvoer (een JSON-schema in <c>format</c>) ondersteunen, zoals qwen3.5, llama3.1 of qwen2.5.</summary>
    public string Model { get; set; } = "qwen3.5:4b";

    /// <summary>Het contextvenster; een groter venster kost geheugen.</summary>
    public int NumCtx { get; set; } = 4096;

    /// <summary>Hoe lang één oproep hoogstens duurt; een CPU-only server is traag.</summary>
    public int TimeoutSeconds { get; set; } = 600;

    /// <summary>Het model dat tekst in vectoren omzet voor zoeken op betekenis; meertalig (NL/FR/EN), 1024 dimensies.</summary>
    public string EmbeddingModel { get; set; } = "bge-m3";

    /// <summary>Hoe lang het omzetten van een tekst hoogstens duurt.</summary>
    public int EmbeddingTimeoutSeconds { get; set; } = 60;
}
