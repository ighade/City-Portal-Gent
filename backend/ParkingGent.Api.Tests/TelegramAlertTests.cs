using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using ParkingGent.Api.Services.Alerts;
using ParkingGent.Api.Tests.Infrastructure;
using Serilog;

namespace ParkingGent.Api.Tests;

public sealed class TelegramAlertTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static List<string> Capture(Action<ILogger, Clock> log, params string[] secrets)
    {
        var sent = new ConcurrentQueue<string>();
        var clock = new Clock();
        var sink = new TelegramAlertSink((text, _) => { sent.Enqueue(text); return Task.CompletedTask; },
            new AlertRedactor(secrets), "Test", clock);
        using (var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger())
            log(logger, clock);
        return [.. sent];
    }

    [Fact]
    public void Sends_details_without_secrets()
    {
        var sent = Capture((log, _) =>
        {
            var ours = log.ForContext("SourceContext", "ParkingGent.Api.Services.Test");
            ours.Warning("Zonder exception");
            ours.Warning(new OperationCanceledException(), "Geannuleerd");
            log.ForContext("SourceContext", "Microsoft.Iets").Warning(new InvalidOperationException("x"), "Niet van ons");
            ours.Warning(new InvalidOperationException(
                "geheim-sleutel Password=abc123; jan@example.com 51.05432 https://a.test/x?token=1"), "Ophalen mislukt");
        }, "geheim-sleutel");

        var text = Assert.Single(sent);
        Assert.Contains("Ophalen mislukt", text);
        Assert.Contains("InvalidOperationException", text);
        foreach (var leaked in new[] { "geheim-sleutel", "abc123", "jan@example.com", "51.05432", "token=1" })
            Assert.DoesNotContain(leaked, text);
    }

    [Fact]
    public void Explains_the_problem_in_plain_language_before_the_stack()
    {
        var sent = Capture((log, _) =>
        {
            var ours = log.ForContext("SourceContext", "ParkingGent.Api.Services.Test");
            ours.Warning(new HttpRequestException("x", null, HttpStatusCode.Unauthorized), "Route mislukt");
            ours.Warning(new HttpRequestException("y", new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionRefused)), "Ollama mislukt");
            log.ForContext("SourceContext", TelegramAlertSink.ClientSource).Error("Fout in de browser");
            ours.Warning(new Npgsql.PostgresException("terminating connection due to administrator command", "FATAL", "FATAL", "57P01"), "Server stoppen");
        });

        Assert.Equal(4, sent.Count);
        Assert.Contains("Postgres werd afgesloten", sent[3]);
        Assert.Contains("Probleem: Een externe dienst weigerde ons (HTTP 401)", sent[0]);
        Assert.Contains("Oorzaak: De API-sleutel", sent[0]);
        Assert.Contains("weigert de verbinding", sent[1]);
        Assert.Contains("Probleem: Een bezoeker kreeg een fout in de browser", sent[2]);
    }

    [Fact]
    public void Repeats_are_held_back_and_counted()
    {
        var sent = Capture((log, clock) =>
        {
            for (var i = 0; i < 3; i++) log.Error("Verzoek {Nr} mislukt", i);
            clock.Now += AlertThrottle.Window;
            log.Error("Verzoek {Nr} mislukt", 9);
        });

        Assert.Equal(2, sent.Count);
        Assert.Contains("2 meldingen onderdrukt", sent[1]);
    }

    [Fact]
    public void Browser_reports_cannot_crowd_out_server_errors()
    {
        var sent = Capture((log, _) =>
        {
            var browser = log.ForContext("SourceContext", TelegramAlertSink.ClientSource);
            for (var c = 'a'; c <= 'z'; c++) browser.Error("Fout {Soort}", c);
            log.Error("Serverfout");
        });

        Assert.Equal(6, sent.Count);
        Assert.Contains("Serverfout", sent[^1]);
    }
}

public sealed class ClientErrorEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Accepts_a_report_and_rejects_an_empty_one()
    {
        var client = factory.NewClient();

        var ok = await client.PostAsJsonAsync("/api/client-errors", new { message = "TypeError: x", page = "/" });
        var empty = await client.PostAsJsonAsync("/api/client-errors", new { message = " " });

        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }
}
