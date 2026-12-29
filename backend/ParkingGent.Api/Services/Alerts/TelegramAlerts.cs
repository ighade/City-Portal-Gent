using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace ParkingGent.Api.Services.Alerts;

/// <summary>
/// Stuurt fouten uit de log als Telegram-bericht: alle Error/Fatal, plus waarschuwingen uit onze eigen code
/// die een exception bij zich hebben. Herhalingen worden gedempt en loggen wacht nooit op Telegram.
/// </summary>
public sealed class TelegramAlertSink : ILogEventSink, IDisposable
{
    public const string ClientSource = "ParkingGent.Api.ClientError";
    private const string RequestLogSource = "Serilog.AspNetCore.RequestLoggingMiddleware";

    private static readonly MessageTemplateTextFormatter Message = new("{Message:lj}", CultureInfo.InvariantCulture);

    private readonly Func<string, CancellationToken, Task> send;
    private readonly AlertRedactor redactor;
    private readonly string environment;
    private readonly AlertThrottle server;
    // Meldingen uit de browser zijn anoniem; met een eigen, kleinere limiet kunnen ze serverfouten niet verdringen.
    private readonly AlertThrottle client;
    private readonly Queue<string> alertedRequests = new();
    private readonly Channel<string> queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Task worker;

    public TelegramAlertSink(Func<string, CancellationToken, Task> send, AlertRedactor redactor, string environment, TimeProvider? time = null)
    {
        this.send = send;
        this.redactor = redactor;
        this.environment = environment;
        server = new AlertThrottle(time ?? TimeProvider.System, perHour: 20);
        client = new AlertThrottle(time ?? TimeProvider.System, perHour: 5);
        worker = Task.Run(RunAsync);
    }

    /// <summary>Null als <c>TELEGRAM_BOT_TOKEN</c> of <c>TELEGRAM_CHAT_ID</c> ontbreekt.</summary>
    public static TelegramAlertSink? Create(IConfiguration configuration, string environment)
    {
        var token = configuration["TELEGRAM_BOT_TOKEN"]?.Trim();
        var chatId = configuration["TELEGRAM_CHAT_ID"]?.Trim();
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(chatId)) return null;

        // Bewust geen IHttpClientFactory: die logt de URL, en daar staat het bot-token in.
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        return new TelegramAlertSink(async (text, ct) =>
        {
            using var response = await http.PostAsJsonAsync(
                $"https://api.telegram.org/bot{token}/sendMessage",
                new { chat_id = chatId, text, link_preview_options = new { is_disabled = true } }, ct);
            if (!response.IsSuccessStatusCode)
                Console.Error.WriteLine($"Telegram-melding niet verstuurd: HTTP {(int)response.StatusCode}.");
        }, AlertRedactor.From(configuration), environment);
    }

    public void Emit(LogEvent logEvent)
    {
        var source = Scalar(logEvent, "SourceContext") ?? "";
        if (!ShouldSend(logEvent, source)) return;

        var writer = new StringWriter();
        Message.Format(logEvent, writer);
        var message = writer.ToString();
        var error = logEvent.Exception;
        // Getallen weg uit de sleutel: anders is elke regel met een duur of id "nieuw".
        var key = error is null
            ? $"{source}|{Regex.Replace(message, @"\d+", "#")}"
            : $"{error.GetType().FullName}|{error.Message}|{error.StackTrace?.Split('\n')[0]}";

        int suppressed;
        lock (alertedRequests)
        {
            var request = Scalar(logEvent, "RequestId");
            // De afsluitregel van een verzoek voegt niets toe als de oorzaak al gemeld is.
            if (source == RequestLogSource && request is not null && alertedRequests.Contains(request)) return;
            if (!(source == ClientSource ? client : server).TryAcquire(key, out suppressed)) return;
            if (request is not null)
            {
                alertedRequests.Enqueue(request);
                if (alertedRequests.Count > 100) alertedRequests.Dequeue();
            }
        }

        queue.Writer.TryWrite(Build(logEvent.Level.ToString(), source, message,
            Scalar(logEvent, "RequestPath"), error, suppressed, logEvent.Timestamp));
    }

    /// <summary>Voor een crash buiten de logger om (bv. bij het opstarten): meteen versturen, want het proces stopt.</summary>
    public void SendCrash(Exception error)
    {
        try
        {
            // Docker herstart na een crash. Dit bestandje overleeft dat, zodat een crashlus niet blijft berichten.
            var marker = Path.Combine(Path.GetTempPath(), "parkinggent-crash");
            var key = $"{error.GetType().FullName}|{error.Message}";
            if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < AlertThrottle.Window
                && File.ReadAllText(marker) == key) return;
            File.WriteAllText(marker, key);

            var text = Build("Fatal", "Program", "De backend is gecrasht.", null, error, 0, DateTimeOffset.Now);
            send(text, CancellationToken.None).Wait(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Telegram-melding niet verstuurd: {ex.GetType().Name}.");
        }
    }

    private static bool ShouldSend(LogEvent e, string source) =>
        e.Level >= LogEventLevel.Error
        || (e.Level == LogEventLevel.Warning && e.Exception is not null and not OperationCanceledException
            && (source.StartsWith("ParkingGent", StringComparison.Ordinal) || source.StartsWith("Hangfire", StringComparison.Ordinal)));

    private static string? Scalar(LogEvent e, string name) =>
        e.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: { } scalar }
            ? Convert.ToString(scalar, CultureInfo.InvariantCulture)
            : null;

    private string Build(string level, string source, string message, string? path, Exception? error, int suppressed, DateTimeOffset at)
    {
        var text = new StringBuilder().AppendLine($"🚨 ParkingGent fout ({environment})");
        if (AlertExplainer.Explain(source, error) is { } explanation)
            text.AppendLine($"Probleem: {explanation.What}").AppendLine($"Oorzaak: {explanation.Why}").AppendLine();
        text.AppendLine($"Tijd: {at.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}")
            .AppendLine($"Niveau: {level}")
            .AppendLine($"Bron: {source}");
        if (path is not null) text.AppendLine($"Verzoek: {path}");
        text.AppendLine($"Melding: {message}");
        for (var inner = error; inner is not null; inner = inner.InnerException)
            text.AppendLine($"Exception: {inner.GetType().Name}: {inner.Message}");
        if (suppressed > 0) text.AppendLine($"({suppressed} meldingen onderdrukt sinds de vorige)");
        if (error?.StackTrace is { } stack)
            text.AppendLine("Stack (begin):").AppendJoin('\n', stack.Split('\n').Take(5));

        var result = redactor.Redact(text.ToString());
        return result.Length <= 4000 ? result : result[..4000] + "…";
    }

    private async Task RunAsync()
    {
        await foreach (var text in queue.Reader.ReadAllAsync())
        {
            try
            {
                await send(text, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Niet via de logger: dat zou zichzelf blijven melden.
                Console.Error.WriteLine($"Telegram-melding niet verstuurd: {ex.GetType().Name}.");
            }
        }
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        worker.Wait(TimeSpan.FromSeconds(5));
    }
}

/// <summary>Eén melding per soort fout per kwartier, en een plafond per uur. Niet thread-safe.</summary>
public sealed class AlertThrottle(TimeProvider time, int perHour)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Dictionary<string, DateTimeOffset> seen = [];
    private readonly Queue<DateTimeOffset> sent = new();
    private int skipped;

    public bool TryAcquire(string key, out int suppressed)
    {
        var now = time.GetUtcNow();
        while (sent.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromHours(1)) sent.Dequeue();
        suppressed = 0;
        if ((seen.TryGetValue(key, out var last) && now - last < Window) || sent.Count >= perHour)
        {
            skipped++;
            return false;
        }

        if (seen.Count >= 500) seen.Clear();
        seen[key] = now;
        sent.Enqueue(now);
        (suppressed, skipped) = (skipped, 0);
        return true;
    }
}

/// <summary>Haalt geheimen en persoonsgegevens uit een tekst voor die de server verlaat.</summary>
public sealed partial class AlertRedactor(IEnumerable<string> secrets)
{
    private readonly string[] secrets = [.. secrets.Where(s => s.Length >= 6).OrderByDescending(s => s.Length)];

    public static AlertRedactor From(IConfiguration configuration) => new(configuration.AsEnumerable()
        .Where(p => p.Value is not null && SecretName().IsMatch(p.Key))
        .Select(p => p.Value!));

    public string Redact(string text)
    {
        foreach (var secret in secrets) text = text.Replace(secret, "[geheim]", StringComparison.Ordinal);
        text = Credential().Replace(text, "$1[geheim]");
        text = Token().Replace(text, "[geheim]");
        text = QueryString().Replace(text, "$1?…");
        text = Email().Replace(text, "[e-mail]");
        return Coordinate().Replace(text, "[coördinaat]");
    }

    [GeneratedRegex("key|password|secret|token|connectionstring", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"(Bearer\s+|Password\s*=\s*)[^\s;""']+", RegexOptions.IgnoreCase)]
    private static partial Regex Credential();

    [GeneratedRegex(@"sk-[A-Za-z0-9_-]{10,}|\d{6,}:[A-Za-z0-9_-]{30,}")]
    private static partial Regex Token();

    [GeneratedRegex(@"(https?://[^\s?""']+)\?[^\s""']+")]
    private static partial Regex QueryString();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+")]
    private static partial Regex Email();

    [GeneratedRegex(@"-?\b\d{1,3}\.\d{4,}\b(?!\s*ms)")]
    private static partial Regex Coordinate();
}
