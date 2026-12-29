using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ParkingGent.Api.Data;
using ParkingGent.Api.Endpoints;
using ParkingGent.Api.Services;
using ParkingGent.Api.Services.Alerts;
using ParkingGent.Api.Services.Chatbot;
using ParkingGent.Api.Services.Rag;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

var telegram = TelegramAlertSink.Create(builder.Configuration, builder.Environment.EnvironmentName);
if (telegram is not null)
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    {
        if (e.ExceptionObject is Exception error) telegram.SendCrash(error);
    };

builder.Host.UseSerilog((context, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console();
    if (telegram is not null) configuration.WriteTo.Sink(telegram);
});

builder.Services.Configure<GentOptions>(builder.Configuration.GetSection(GentOptions.SectionName));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.Configure<RoutePlannerOptions>(builder.Configuration.GetSection(RoutePlannerOptions.SectionName));
builder.Services.Configure<TransitOptions>(builder.Configuration.GetSection(TransitOptions.SectionName));
// De sleutel staat in .env onder de naam van de header zelf.
builder.Services.PostConfigure<TransitOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.SubscriptionKey)) o.SubscriptionKey = builder.Configuration["Ocp-Apim-Subscription-Key"];
});
builder.Services.Configure<SocialfetchOptions>(builder.Configuration.GetSection(SocialfetchOptions.SectionName));
builder.Services.Configure<HotspotOptions>(builder.Configuration.GetSection(HotspotOptions.SectionName));
builder.Services.Configure<LlmOptions>(builder.Configuration.GetSection(LlmOptions.SectionName));
// De sleutel staat in .env onder de naam van de aanbieder.
builder.Services.PostConfigure<LlmOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.ApiKey)) o.ApiKey = builder.Configuration["OPENROUTER_API_KEY"];
});
builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection(OllamaOptions.SectionName));
builder.Services.Configure<EventTaggingOptions>(builder.Configuration.GetSection(EventTaggingOptions.SectionName));
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection(MailOptions.SectionName));
builder.Services.PostConfigure<MailOptions>(o =>
    o.AllowedOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
builder.Services.AddSingleton<IMailSender, SmtpMailSender>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ParkingGent.Admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.Path = "/api/admin";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=parkinggent-postgres;Database=parkinggent;Username=parkinggent;Password=parkinggent";
builder.Services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(connectionString, npgsql => npgsql.UseVector())
    // De transit-tabellen gebruiken een handmatig gecontroleerde migratie omdat de SDK-tool
    // niet beschikbaar is in de runtimecontainer; de migratie zelf blijft de bron van waarheid.
    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)));

var importSettings = builder.Configuration.GetSection(TransitImportOptions.SectionName).Get<TransitImportOptions>()
    ?? new TransitImportOptions();
var isTransitImport = args.Contains("--import-transit", StringComparer.Ordinal);
builder.Services.Configure<TransitImportOptions>(builder.Configuration.GetSection(TransitImportOptions.SectionName));
builder.Services.AddHttpClient(TransitImportJob.ClientName, c =>
{
    c.Timeout = TimeSpan.FromMinutes(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ParkingGent/2.0");
});
builder.Services.AddTransient<TransitImportJob>();
if (importSettings.Enabled && !isTransitImport)
{
    builder.Services.AddHangfire(configuration => configuration
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UsePostgreSqlStorage(options => options.UseNpgsqlConnection(connectionString)));
    builder.Services.AddHangfireServer();
}

// De veerkrachtlaag van .NET rond data.stad.gent: opnieuw proberen met oplopende wachttijd, een
// stroomonderbreker als de dienst plat ligt, en een tijdslimiet. Zonder dit zou één trage nacht
// bij de stad hier een ophaalronde van minuten opleveren.
builder.Services.AddHttpClient<GentOpenData>((sp, c) =>
    {
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GentOptions>>().Value;
        c.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        c.Timeout = TimeSpan.FromSeconds(30);
        // De stad vraagt in haar voorwaarden om herkenbaar verkeer. Het contactadres komt uit de
        // omgeving (Gent:ContactUrl), zodat wie deze code overneemt niet ongemerkt het adres van
        // iemand anders meestuurt.
        var contact = options.ContactUrl;
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            string.IsNullOrWhiteSpace(contact) ? "ParkingGent/2.0" : $"ParkingGent/2.0 (+{contact.Trim()})");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    })
    .AddStandardResilienceHandler();

builder.Services.AddHttpClient<RoutePlanner>((sp, c) =>
    {
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RoutePlannerOptions>>().Value;
        c.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        c.Timeout = TimeSpan.FromSeconds(30);
        c.DefaultRequestHeaders.Accept.Clear();
        c.DefaultRequestHeaders.Accept.ParseAdd("application/geo+json");
    })
    .AddStandardResilienceHandler();

builder.Services.AddHttpClient<TransitService>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(45);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ParkingGent/2.0 (+https://parking.gent)");
});

builder.Services.AddHttpClient(TransitRealtimeFeed.ClientName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ParkingGent/2.0 (+https://parking.gent)");
});
builder.Services.AddSingleton<TransitRealtimeFeed>();
builder.Services.AddScoped<TransitDepartures>();

// Geen veerkrachtlaag en geen eigen tijdslimiet: een antwoord van een taalmodel duurt lang, en de
// assistent bewaakt de totale duur zelf. Opnieuw proberen zou het model twee keer laten rekenen.
builder.Services.AddHttpClient<LlmClient>((sp, c) =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LlmOptions>>().Value;
    c.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
    if (!string.IsNullOrWhiteSpace(options.ApiKey)) c.DefaultRequestHeaders.Authorization = new("Bearer", options.ApiKey);
    c.Timeout = Timeout.InfiniteTimeSpan;
});

// Het lokale model voor de tags van evenementen; de tagger bewaakt de duur zelf.
builder.Services.AddHttpClient<OllamaClient>((sp, c) =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OllamaOptions>>().Value;
    c.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
    c.Timeout = Timeout.InfiniteTimeSpan;
});

// Dezelfde Ollama-server zet tekst om in vectoren (zoeken op betekenis); valt hij weg, dan zoeken we op trefwoorden.
builder.Services.AddHttpClient<EmbeddingClient>((sp, c) =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OllamaOptions>>().Value;
    c.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
    c.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddSingleton<Embedder>();
builder.Services.Configure<RagOptions>(builder.Configuration.GetSection(RagOptions.SectionName));
builder.Services.AddHttpClient<LocationIndexer>(c =>
{
    c.Timeout = TimeSpan.FromMinutes(5);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ParkingGent/2.0");
});
builder.Services.AddScoped<LocationSearch>();
builder.Services.AddScoped<EventTagVocabulary>();
builder.Services.AddScoped<EventEmbeddings>();
builder.Services.AddHostedService<LocationIndexService>();

builder.Services.AddHttpClient<EventDescriptions>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<Hotspots>(c => c.Timeout = TimeSpan.FromSeconds(8));

builder.Services.AddSingleton<BicycleLocations>();
builder.Services.AddSingleton<LowEmissionZone>();
builder.Services.AddSingleton<StreetParkingZones>();
builder.Services.AddSingleton<CityRates>();
builder.Services.AddHttpClient<CityRateSync>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ParkingGent/1.0");
});
builder.Services.AddHostedService<TransitWarmupService>();
builder.Services.AddScoped<CallerResolver>();
builder.Services.AddScoped<ParkingSync>();
builder.Services.AddScoped<Backfill>();
builder.Services.AddScoped<Trends>();
builder.Services.AddScoped<EzParkPlanner>();
builder.Services.AddScoped<Friends>();
builder.Services.AddScoped<Chat>();
builder.Services.AddScoped<Linkups>();
builder.Services.AddScoped<AssistantTools>();
builder.Services.AddScoped<Assistant>();
builder.Services.AddScoped<EventTagger>();
builder.Services.AddHostedService<EventTaggingService>();
builder.Services.AddScoped<EventDigest>();
builder.Services.AddHostedService<EventDigestService>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddHostedService<ParkingSyncService>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Deze API staat openbaar op het internet, anders dan de rest van het huis. Daarom een strakkere
// begrenzing dan bij de toepassingen achter Authelia, en per IP in plaats van in het algemeen:
// één bezoeker die blijft hameren mag de kaart niet voor iedereen stilleggen.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromSeconds(10),
                PermitLimit = 60,
                QueueLimit = 0,
            }));
    // Wachtwoord vergeten: elke aanvraag kan een mail naar een vreemde sturen.
    o.AddPolicy(FriendsApi.PasswordRateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 5,
                QueueLimit = 0,
            }));
    // Elke vraag aan de assistent laat een model rekenen; dat is duurder dan een kaartverzoek.
    o.AddPolicy(AssistantApi.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 12,
                QueueLimit = 0,
            }));
    o.AddPolicy(ClientErrorApi.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 5,
                QueueLimit = 0,
            }));
});

// Antwoordcache. De gegevens veranderen om de vijf minuten; een bezoeker hoeft de databank dus
// niet voor elke muisbeweging te raken. "lang" is voor de trendgrafiek, die over maanden rekent.
builder.Services.AddOutputCache(o =>
{
    o.AddPolicy("kort", p => p.Expire(TimeSpan.FromSeconds(30)).SetVaryByQuery("hours", "days"));
    o.AddPolicy("parkings", p => p.Expire(TimeSpan.FromSeconds(30)).SetVaryByQuery("hours", "days").Tag("parking-details"));
    o.AddPolicy("lang", p => p.Expire(TimeSpan.FromMinutes(30)).SetVaryByQuery("days"));
    o.AddPolicy("plaats", p => p.Expire(TimeSpan.FromHours(12)).SetVaryByQuery("q"));
    o.AddPolicy("events", p => p.Expire(TimeSpan.FromMinutes(30)).SetVaryByQuery("days").Tag("events"));
    o.AddPolicy("hotspots", p => p.Expire(TimeSpan.FromMinutes(10)).SetVaryByQuery("date").Tag("events"));
});

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("databank");

// nginx staat ervoor, en Caddy daar weer voor. Zonder dit is het bezoekers-IP dat van de
// containerbrug, en dan deelt iedereen dezelfde emmer van de snelheidsbegrenzer.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// CORS voor de Expo-webversie; native apps hebben dit niet nodig. Origins komen uit
// Cors:AllowedOrigins (komma-gescheiden), standaard de Expo-ontwikkelserver.
var corsOrigins = (builder.Configuration["Cors:AllowedOrigins"]
        ?? "http://localhost:8081,http://localhost:19006,http://192.168.2.160:8081")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
// In Development staat elke origin toe, zodat de app vanaf een telefoon (LAN-IP) werkt.
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (builder.Environment.IsDevelopment())
        p.SetIsOriginAllowed(_ => true);
    else
        p.WithOrigins(corsOrigins);
    p.AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 256 * 1024);

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors();
app.UseAuthentication();
app.UseSerilogRequestLogging(o => o.EnrichDiagnosticContext = (diagnostics, context) =>
    diagnostics.Set("RequestId", context.TraceIdentifier));
app.UseRateLimiter();
app.UseOutputCache();

// Wie er aan de lijn hangt: één keer per verzoek, vóór de eindpunten. Een lege beller is de
// normale toestand — lezen mag iedereen.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Items["caller"] = context.RequestServices.GetRequiredService<CallerResolver>().Resolve(context);
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    }
    await next();
});

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    // De transitmigratie is bewust ook idempotent als SQL opgenomen: de productiecontainer bevat
    // de EF-runtime maar niet de design-time migratietool, en zo blijft een bestaande database
    // bij een deploy altijd opstartbaar.
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "TransitRoutes" (
            "Id" character varying(120) NOT NULL PRIMARY KEY,
            "Name" character varying(250) NOT NULL,
            "Mode" character varying(20) NOT NULL,
            "UpdatedAtUtc" timestamp with time zone NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "TransitStops" (
            "Id" character varying(120) NOT NULL PRIMARY KEY,
            "Name" character varying(250) NOT NULL,
            "Latitude" double precision NOT NULL,
            "Longitude" double precision NOT NULL,
            "UpdatedAtUtc" timestamp with time zone NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "TransitConnections" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "TripId" character varying(160) NOT NULL,
            "RouteId" character varying(120) NOT NULL,
            "FromStopId" character varying(120) NOT NULL,
            "ToStopId" character varying(120) NOT NULL,
            "DepartureSeconds" integer NOT NULL,
            "ArrivalSeconds" integer NOT NULL,
            "ServiceId" character varying(120) NOT NULL,
            "ShapeId" character varying(160) NOT NULL DEFAULT '',
            "UpdatedAtUtc" timestamp with time zone NOT NULL
        );
        ALTER TABLE "TransitConnections" ADD COLUMN IF NOT EXISTS "ShapeId" character varying(160) NOT NULL DEFAULT '';
        CREATE TABLE IF NOT EXISTS "TransitShapePoints" (
            "ShapeId" character varying(160) NOT NULL,
            "Sequence" integer NOT NULL,
            "Latitude" double precision NOT NULL,
            "Longitude" double precision NOT NULL,
            PRIMARY KEY ("ShapeId", "Sequence")
        );
        CREATE INDEX IF NOT EXISTS "IX_TransitShapePoints_ShapeId" ON "TransitShapePoints" ("ShapeId");
        CREATE TABLE IF NOT EXISTS "TransitStopRoutes" (
            "StopId" character varying(120) NOT NULL,
            "RouteId" character varying(120) NOT NULL,
            PRIMARY KEY ("StopId", "RouteId"),
            CONSTRAINT "FK_TransitStopRoutes_TransitStops" FOREIGN KEY ("StopId") REFERENCES "TransitStops" ("Id") ON DELETE CASCADE,
            CONSTRAINT "FK_TransitStopRoutes_TransitRoutes" FOREIGN KEY ("RouteId") REFERENCES "TransitRoutes" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_TransitStops_Name" ON "TransitStops" ("Name");
        CREATE INDEX IF NOT EXISTS "IX_TransitRoutes_Name" ON "TransitRoutes" ("Name");
        CREATE INDEX IF NOT EXISTS "IX_TransitConnections_FromStopId_DepartureSeconds" ON "TransitConnections" ("FromStopId", "DepartureSeconds");
        CREATE INDEX IF NOT EXISTS "IX_TransitConnections_RouteId_TripId" ON "TransitConnections" ("RouteId", "TripId");
        CREATE INDEX IF NOT EXISTS "IX_TransitStopRoutes_RouteId" ON "TransitStopRoutes" ("RouteId");
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        SELECT '20261007150000_TransitData', '10.0.12'
        WHERE NOT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261007150000_TransitData');
        """, CancellationToken.None);
    // Vriendenservice: idempotent aangemaakt om dezelfde reden als de transit-tabellen hierboven.
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "FriendUsers" (
            "Id" uuid NOT NULL PRIMARY KEY,
            "Username" character varying(40) NOT NULL,
            "Email" character varying(200) NOT NULL,
            "PasswordHash" character varying(200) NOT NULL,
            "AvatarDataUrl" character varying(150000) NULL,
            "ShareLocation" boolean NOT NULL DEFAULT FALSE,
            "ShowFriendsOnMap" boolean NOT NULL DEFAULT FALSE,
            "Latitude" double precision NULL,
            "Longitude" double precision NULL,
            "LocationAtUtc" timestamp with time zone NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_FriendUsers_Username" ON "FriendUsers" ("Username");
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_FriendUsers_Email" ON "FriendUsers" ("Email");
        CREATE TABLE IF NOT EXISTS "FriendLinks" (
            "RequesterId" uuid NOT NULL,
            "AddresseeId" uuid NOT NULL,
            "Accepted" boolean NOT NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL,
            PRIMARY KEY ("RequesterId", "AddresseeId")
        );
        CREATE INDEX IF NOT EXISTS "IX_FriendLinks_AddresseeId" ON "FriendLinks" ("AddresseeId");
        CREATE TABLE IF NOT EXISTS "FriendInterests" (
            "UserId" uuid NOT NULL,
            "EventId" character varying(60) NOT NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL,
            PRIMARY KEY ("UserId", "EventId")
        );
        CREATE INDEX IF NOT EXISTS "IX_FriendInterests_EventId" ON "FriendInterests" ("EventId");
        CREATE TABLE IF NOT EXISTS "FriendSessions" (
            "TokenHash" character varying(64) NOT NULL PRIMARY KEY,
            "UserId" uuid NOT NULL,
            "ExpiresAtUtc" timestamp with time zone NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_FriendSessions_UserId" ON "FriendSessions" ("UserId");
        CREATE TABLE IF NOT EXISTS "PasswordResetTokens" (
            "TokenHash" character varying(64) NOT NULL PRIMARY KEY,
            "UserId" uuid NOT NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL,
            "ExpiresAtUtc" timestamp with time zone NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_UserId" ON "PasswordResetTokens" ("UserId");
        DROP TABLE IF EXISTS "PushTokens";
        ALTER TABLE "FriendUsers" ADD COLUMN IF NOT EXISTS "IsSuspended" boolean NOT NULL DEFAULT FALSE;
        ALTER TABLE "FriendUsers" ADD COLUMN IF NOT EXISTS "MailEventTips" boolean NOT NULL DEFAULT FALSE;
        ALTER TABLE "FriendUsers" ADD COLUMN IF NOT EXISTS "UnsubscribeToken" character varying(64) NULL;
        ALTER TABLE "FriendUsers" ADD COLUMN IF NOT EXISTS "EventMailSentAtUtc" timestamp with time zone NULL;
        CREATE TABLE IF NOT EXISTS "AuditLogs" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "AtUtc" timestamp with time zone NOT NULL,
            "Actor" character varying(200) NOT NULL,
            "Action" character varying(60) NOT NULL,
            "Target" character varying(300) NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_AuditLogs_AtUtc" ON "AuditLogs" ("AtUtc");
        CREATE TABLE IF NOT EXISTS "CityParkingRates" (
            "Key" character varying(80) NOT NULL PRIMARY KEY,
            "Name" character varying(120) NOT NULL,
            "PeriodsJson" text NOT NULL,
            "UpdatedAtUtc" timestamp with time zone NOT NULL,
            "CheckedAtUtc" timestamp with time zone NOT NULL
        );
        """, CancellationToken.None);
    await db.Database.MigrateAsync();
    // Npgsql onthoudt de typen van de database vanaf de eerste verbinding; de migratie maakte het vectortype pas aan.
    await db.Database.OpenConnectionAsync();
    try { ((Npgsql.NpgsqlConnection)db.Database.GetDbConnection()).ReloadTypes(); }
    finally { await db.Database.CloseConnectionAsync(); }
    await scope.ServiceProvider.GetRequiredService<CityRates>().LoadAsync(CancellationToken.None);

    if (isTransitImport)
    {
        await scope.ServiceProvider.GetRequiredService<TransitService>().ImportSeedAsync(CancellationToken.None);
        return;
    }

    // Eén ronde bij het opstarten, zodat het scherm meteen iets toont, en daarna eenmalig de
    // reeksen van de stad erbij zodat de trendgrafieken niet leeg beginnen. Beide mogen falen:
    // de achtergrondtaak probeert het over vijf minuten opnieuw.
    try
    {
        await scope.ServiceProvider.GetRequiredService<ParkingSync>().RunAsync("opstart", CancellationToken.None);
        if (scope.ServiceProvider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<GentOptions>>().Value.BackfillOnStartup)
        {
            await scope.ServiceProvider.GetRequiredService<Backfill>().RunAsync(CancellationToken.None);
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "De eerste ophaalronde mislukte; de achtergrondtaak neemt het over.");
    }
}

if (importSettings.Enabled && !isTransitImport)
    TransitImportSchedule.Register(app.Services, importSettings);

// Leeft de container? Dit mag nooit op de stad wachten — docker leest het elke tien seconden.
app.MapHealthChecks("/api/health");

// Is de bron bereikbaar? Apart, want dit praat met data.stad.gent en duurt dus soms.
app.MapGet("/api/health/source", async (GentOpenData gent, CancellationToken ct) =>
{
    var ok = await gent.PingAsync(ct);
    return ok ? Results.Ok(new { ok = true }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.MapApi();
app.MapFriendsApi();
app.MapAssistantApi();
app.MapClientErrorApi();
app.MapMailApi();

app.Run();
