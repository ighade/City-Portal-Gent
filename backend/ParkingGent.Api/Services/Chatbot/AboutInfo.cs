namespace ParkingGent.Api.Services.Chatbot;

/// <summary>
/// De inhoud van de Over-pagina (<c>frontend/src/pages/Over.tsx</c>) in korte vorm, voor vragen over de site
/// zelf. Bij een wijziging van die pagina hoort deze tekst mee te veranderen.
/// </summary>
public static class AboutInfo
{
    private static readonly Dictionary<string, string> Topics = new()
    {
        ["source"] =
            "Alle gegevens komen van data.stad.gent, het open dataportaal van Stad Gent: de realtime bezetting van 13 parkeergarages, " +
            "de locaties van 36 openbare parkings (17 parkings en 19 park-and-rides) met capaciteit, de realtime bezetting van de fietsenstallingen " +
            "(Graslei en Stadskantoor) en de lage-emissiezone (LEZ, een grens en geen meting). Ze worden elke 5 minuten opgehaald en bewaard, " +
            "zodat het verloop en het gemiddelde per weekdag en uur berekend kunnen worden.",
        ["limitations"] =
            "De site toont geen straatparkeren (niemand meet hoeveel plaats er langs de weg is), geen fietsnietjes op straat, en geen voorspelling: " +
            "'hoe druk is het normaal' is een gemiddelde van wat gemeten is. Valt de bron weg, dan blijft de laatste stand staan met de vermelding hoe oud die is; " +
            "een meting ouder dan een kwartier is achterstallig.",
        ["accuracy"] =
            "De twee lijsten van de stad noemen dezelfde parking soms anders en geven verschillende capaciteiten (Sint-Pietersplein: 708 in de catalogus, 700 in de meting); " +
            "de meting telt. Spreekt een meting zichzelf tegen (meer vrije plaatsen dan plaatsen), dan staat er geen percentage. " +
            "The Loop is in de realtime-lijst één parking van 2490 plaatsen en in de catalogus vier deelparkings van samen 2931.",
        ["data"] =
            "Alles wat de kaart toont is ook rechtstreeks op te halen als JSON (/api/parkings) of GeoJSON (/api/geojson), als open data.",
        ["origin"] =
            "De site begon als de graduaatsproef van Asilhan Tavukcu (HoGent, maart 2025) en is daarna herbouwd.",
    };

    public static object Get(string? topic, List<AssistantAction> actions)
    {
        actions.Add(new AssistantAction("navigate", "/over"));

        var key = topic?.ToLowerInvariant();
        if (key is not null && Topics.TryGetValue(key, out var text))
            return new { page_opened = true, topic = key, info = text };
        return new { page_opened = true, info = string.Join(" ", Topics.Values) };
    }
}
