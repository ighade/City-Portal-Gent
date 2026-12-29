using System.Net.Sockets;
using System.Text.Json;

namespace ParkingGent.Api.Services.Alerts;

/// <summary>Wat er mis is en waarom, in gewone taal, zodat een Telegram-melding niet met een stacktrace hoeft te beginnen.</summary>
public sealed record AlertExplanation(string What, string Why);

public static class AlertExplainer
{
    /// <summary>Null als de fout geen herkenbaar patroon heeft; de melding toont dan alleen de technische regels.</summary>
    public static AlertExplanation? Explain(string source, Exception? error)
    {
        if (source == TelegramAlertSink.ClientSource)
            return new("Een bezoeker kreeg een fout in de browser.",
                "De code in de app liep vast op het toestel van de bezoeker. De melding is anoniem en onbevestigd; kijk bij 'Melding' welke pagina en fout het zijn.");

        var overNetwork = false;
        for (var inner = error; inner is not null; inner = inner.InnerException)
        {
            overNetwork |= inner is HttpRequestException;
            if (Match(inner, overNetwork) is { } found) return found;
        }

        return error is null
            ? null
            : new("Er ging iets onverwachts mis in de code.",
                "Dit is geen bekende soort fout (netwerk, database, tijdslimiet of onverwachte gegevens). Kijk bij 'Exception' en 'Stack' waar het misging.");
    }

    private static AlertExplanation? Match(Exception e, bool overNetwork)
    {
        var type = e.GetType().FullName ?? "";

        if (e is Npgsql.PostgresException { SqlState: "57P01" or "57P02" or "57P03" })
            return new("Postgres werd afgesloten terwijl de backend nog een query uitvoerde.",
                "De database is bewust gestopt of herstart (bv. docker compose down/up of een herstart van de container). Dit gebeurt ook als een oude backend zich bij het afsluiten nog wil uitschrijven. Het is onschuldig tenzij het blijft terugkomen.");

        if (type.StartsWith("Npgsql", StringComparison.Ordinal))
            return new("De database gaf een fout.",
                "De verbinding met PostgreSQL viel weg, is niet bereikbaar of een query werd geweigerd. Controleer of de databasecontainer draait en of de migraties zijn uitgevoerd.");

        if (e is HttpRequestException { StatusCode: { } status })
            return Http((int)status);

        if (e is SocketException socket)
            return socket.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.TryAgain =>
                    new("Een externe dienst is niet gevonden.", "De naam van de server kon niet worden opgezocht (DNS). Het adres klopt niet of de server heeft geen internet."),
                SocketError.ConnectionRefused =>
                    new("Een externe dienst weigert de verbinding.", "Er luistert niets op dat adres en die poort. De dienst (bv. Ollama of de database) draait waarschijnlijk niet."),
                _ => new("De verbinding met een externe dienst viel weg.", "Het netwerk werd onderbroken of de andere kant sloot de verbinding."),
            };

        // Zonder statuscode is dit een omhulsel; een binnenste fout (bv. SocketException) zegt meer.
        if (e is HttpRequestException && e.InnerException is null)
            return new("Een externe dienst was niet bereikbaar.", "Het verzoek kwam niet aan. De dienst ligt eruit, het adres klopt niet of de server heeft geen internet.");

        if (e is TaskCanceledException or TimeoutException)
            return new("Een externe dienst antwoordde niet op tijd.", "De dienst was te traag of hing, waardoor de tijdslimiet verliep.");

        if (e is JsonException or FormatException)
            return new("De ontvangen gegevens hadden een onverwacht formaat.", "De bron heeft zijn structuur gewijzigd of stuurde een foutpagina in plaats van data.");

        if (type.Contains("Smtp", StringComparison.Ordinal) || type.Contains("MailKit", StringComparison.Ordinal))
            return new("De mail kon niet verstuurd worden.", "De mailserver is niet bereikbaar of weigert de login of het bericht. Controleer de Mail-instellingen.");

        if (e is IOException && overNetwork)
            return new("De verbinding met een externe dienst werd verbroken.", "De andere kant sloot de verbinding midden in het antwoord, of de beveiligde verbinding (TLS) mislukte.");

        if (e is FileNotFoundException or DirectoryNotFoundException)
            return new("Een bestand ontbreekt.", "Het bestand staat niet in de container of het pad in de instellingen klopt niet.");

        if (e is IOException or UnauthorizedAccessException)
            return new("Een bestand kon niet gelezen of geschreven worden.", "Het bestand is in gebruik of de app heeft geen rechten op die map.");

        if (e is OutOfMemoryException)
            return new("Het geheugen is op.", "De server kreeg te veel te verwerken voor het beschikbare geheugen.");

        return null;
    }

    private static AlertExplanation Http(int status) => status switch
    {
        401 or 403 => new($"Een externe dienst weigerde ons (HTTP {status}).", "De API-sleutel of het token ontbreekt, is verlopen of heeft geen rechten."),
        404 => new("Een externe pagina of dataset bestaat niet meer (HTTP 404).", "Het adres is verplaatst of verwijderd bij de bron."),
        429 => new("Een externe dienst vindt dat we te vaak vragen (HTTP 429).", "De limiet van de dienst is bereikt. Het volgt vanzelf als we even wachten."),
        >= 500 => new($"Een externe dienst heeft een storing (HTTP {status}).", "Het probleem zit bij de andere partij, niet bij ons. Meestal lost het zichzelf op."),
        _ => new($"Een externe dienst weigerde het verzoek (HTTP {status}).", "Het verzoek was onjuist of niet toegestaan."),
    };
}
