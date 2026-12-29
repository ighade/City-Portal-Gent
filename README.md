# City Portal Gent

Evenementen, routes en de live bezetting van de parkings en park-and-rides van Gent, uit de open data van de stad.
Begonnen als de graduaatsproef van **Asilhan Tavukcu** (HoGent, maart 2025) en in september
2026 herbouwd (.NET + React).

De webapp opent met Gentse evenementen; de routeplanner behoudt onder meer de OV-routeoptie.

EZ Park geeft autoroutes voorrang en beperkt de routingevaluatie tot 12 seconden, na het
selecteren van parkings. Als niet alles lukt, toont het beschikbare opties met een waarschuwing;
een ontbrekende wandelroute wordt daarbij als rechte-lijnschatting aangeduid.

Wie aangemeld is, kan openbare autoparkings als favoriet bewaren. EZ Park geeft die voorrang
binnen de shortlist van maximaal zes beschikbare parkings. Bij evenementen toont de app
parkings binnen 800 meter in vogelvlucht en een prijsindicatie voor een zelfgekozen parkeerduur.
De routeplanner verwijst voor de voertuigcontrole naar de officiële LEZ-check van Stad Gent.

De backend houdt één regel aan: **lezen mag iedereen, schrijven vraagt een identiteit.**

Omdat de dienst op het open internet staat, is de begrenzing strakker dan elders: 60 verzoeken
per tien seconden **per IP-adres**, en een antwoordcache van 30 seconden (30 minuten voor de
trendgrafiek) zodat honderd bezoekers in dezelfde minuut de databank één keer raken.

## De bron, en wat ze niet geeft

Vier datasets van [data.stad.gent](https://data.stad.gent), elke vijf minuten opgehaald:

- **`bezetting-parkeergarages-real-time`** — 13 parkings met hun werkelijke bezetting.
- **`locaties-openbare-parkings-gent`** — 36 plekken (17 parkings, 19 park-and-rides) met
  ligging en capaciteit, zonder bezetting.
- **`real-time-bezettingen-fietsenstallingen-gent`** — de fietsenparking Graslei.
- **`real-time-bezetting-fietsenstalling-stadskantoor-gent`** — het Stadskantoor, met een
  openbare stalling (486) en een personeelsstalling (444).
- **`lage-emissie-zone-gent`** — twee vlakken die samen de LEZ vormen. Achtergrond bij de kaart,
  geen meting: ze wordt pas opgehaald als iemand het vinkje aanzet en daarna een dag lang
  hergebruikt. Valt de bron weg, dan blijft de laatst gelukte versie staan — voor een grens die
  jaren hetzelfde blijft is oude informatie beter dan geen.

Samen 40 rijen: 36 uit de catalogus, "The Loop" (die alleen in de realtime-lijst staat) en de
drie fietsenstallingen.

### Fietsplaatsen worden nooit bij autoplaatsen opgeteld

`/api/stats` houdt ze apart. 486 fietsplaatsen bij 7 351 autoplaatsen optellen levert een getal
op dat niets betekent, en "38 % bezet" zou dan over twee onvergelijkbare dingen gaan. De
personeelsstalling telt niet mee in het fietstotaal — je kunt er niet terecht — maar staat wel
op de kaart, met de vermelding erbij.

### De coördinaten van de fietsenstallingen staan hier, niet in de open data

Dit is het enige stukje van de toepassing waar een plaats **niet** uit de bron komt: Stad Gent
publiceert bij geen van de drie gemeten stallingen een coördinaat (`geo_point_2d` is leeg in de
ene dataset en ontbreekt in de andere). Zonder meer stonden ze dus nergens.

Ze staan in **`backend/ParkingGent.Api/seed/fietsenstallingen.json`**, elk mét de herkomst van
de coördinaat erbij. Dat veld is geen sier: een speld waarvan niemand meer weet waar hij vandaan
komt, is niet te onderhouden en niet te corrigeren. Waar ze vandaan komen:

| stalling | coördinaat uit |
|---|---|
| Graslei | Stad Gent zelf — `fietsenstallingen-gent`, rij `mob/ftsst13995`, de enige openbare rij daar met `bezettingsinfo=True` |
| Stadskantoor (beide) | het Vlaamse adressenregister, Woodrow Wilsonplein 1 |

De Graslei-koppeling verdiende uitzoekwerk: het stadsregister noemt die stalling **Korenmarkt**
(Pakhuisstraat 2, 215 plaatsen), de realtime-feed **Gent Graslei** (220) en De Fietsambassade
**Graslei, onder de Sint-Michielsbrug, via de Pakhuisstraat** (203). Het adrespunt van
Pakhuisstraat 1 ligt 50 m van het registerpunt, dus het gaat om één stalling met drie namen.

Staat een gemeten stalling niet in dat bestand, dan verschijnt ze niet op de kaart en zegt het
logboek welke sleutel ontbrak — liever geen speld dan een geraden plaats. Verschijnt er ooit wél
een coördinaat in de open data, dan hoort die rij uit het bestand te verdwijnen.

Wat er **niet** is, en waarom dat zo blijft:

- **Straatparkeren.** De oude opzet toonde "parkeerzones" met een bezetting die met
  `Math.random()` verzonnen was. Er bestaan datasets van parkeerautomaten en tariefzones, maar
  die zeggen waar je betaalt, niet of er plaats is. Liever geen cijfer dan een verzonnen cijfer.
- **Fietsnietjes op straat.** De stad kent ruim 7 000 fietsbeugels mét hun ligging
  (`fietsenstallingen-gent`), maar van geen enkele wordt geteld of er een fiets in staat. Ze
  zeggen dus niets over plaats. Alleen de drie gemeten stallingen staan er.
- **P+R-bezetting.** `real-time-bezetting-pr-gent` bestaat niet meer (404). De P+R's staan er
  met hun capaciteit; meer meet de stad niet.

## Waar de twee lijsten elkaar tegenspreken

Dit is het echte werk in `Services/Parkings/ParkingSync.cs`, en het is de reden dat de koppeling niet op
afstand alleen gebeurt:

- **Andere namen.** "Dok Noord" ↔ "Dok noord", "Het Getouw" ↔ "Getouw", "Gent Sint-Pieters" ↔
  "B-Park Gent Sint-Pieters". Er wordt gekoppeld op een genormaliseerde naam (zonder accenten,
  leestekens en de woordjes `b-park`, `parking`, `het`, `de`), en alleen bij een exacte match.
- **Naamgenoten.** "Ledeberg" bestaat als parking én als P+R. Dan beslist de afstand — en
  alleen als die catalogusrij ook de naaste is van álle naamgenoten.
- **Een optelsom die geen parking is.** De realtime-lijst kent één "The Loop" van 2490
  plaatsen; de catalogus kent The Loop A0, B, C en D van samen 2931. De namen zijn niet gelijk,
  dus blijft "The Loop" een eigen rij en houden de vier hun capaciteit zonder bezetting. Een
  koppeling op afstand zou de meting aan een willekeurige van de vier hangen.
- **Metingen die zichzelf tegenspreken.** B-Park Dampoort gaf "142 vrij van 90 plaatsen" met
  `occupation: 0`, wat als een lege parking leest. Het veld `occupation` van de stad wordt
  daarom niet gebruikt: het percentage wordt zelf gerekend, en is onmogelijk, dan toont het
  scherm het aantal vrije plaatsen **zonder** percentage, en blijft die meting uit de tijdreeks.
- **Twee capaciteiten.** Sint-Pietersplein: 708 in de catalogus, 700 in de meting. De meting
  telt, want die telt de vakken die de sensoren zien.

## Wat er bijgekomen is: de geschiedenis

De oorspronkelijke opzet toonde alleen de stand van nu. Hier wordt elke meting bewaard (ruim
honderd dagen, daarna ruimt de ophaalronde op), en daaruit komen twee dingen:

- het **verloop** van de vrije plaatsen over 6 uur tot een week;
- de **drukte per weekdag en uur** — "hoe druk is het hier normaal op donderdag om negen uur",
  gerekend in Belgische tijd, met een leeg vakje waar minder dan drie metingen staan.

Om niet een week leeg te beginnen, leest de dienst bij het opstarten eenmalig de negen reeksen
`recente-bezetting-parking-*` van de stad in — elk 180 metingen. Welke dat zijn, wordt aan de
catalogus gevraagd in plaats van in de code gezet; `savaanstraat` hoort daarbij bij `Savaan`.

## De vorm

| | |
|---|---|
| backend | .NET 10 minimal API, EF Core 10 + Npgsql, Serilog |
| databank | PostgreSQL-sidecar op `/mnt/data/parkinggent-postgres` |
| bron ophalen | `IHttpClientFactory` + `AddStandardResilienceHandler` (nieuwe pogingen, stroomonderbreker, tijdslimiet) |
| frontend | React 19, Vite 8, react-router 7, Leaflet 1.9 — geen grafiekbibliotheek, de SVG's staan in `components/` |
| kaart | GRB-basiskaart van Digitaal Vlaanderen, met OpenStreetMap als tweede keuze |
| uitrol | nginx + Caddy, `docker-compose.yml` van deze repo |

De achtergrondkaart is een afweging; ze staat uitgeschreven in `frontend/src/leaflet.ts`. Eén toevoeging hier: de GRB-dienst tekent elke tegel ter plekke, en doet
er ongeveer een seconde over. Een kaartbeeld van deze grootte kostte zo twintig oproepen en
laadde zichtbaar traag; met tegels van 512 px in plaats van 256 zijn het er vijf.

## Instellen

Deze waarden komen uit de omgeving en staan **niet in de broncode**:

| | |
|---|---|
| `PARKINGGENT_DB_PASSWORD` | het wachtwoord van de postgres-sidecar; zonder dit start die niet |
| `PARKINGGENT_PROXY_KEY` | het proxygeheim; zonder geheim worden proxy-identiteitskoppen geweigerd |
| `PARKINGGENT_ADMIN_EMAILS` | wie beheerder is, gescheiden door een puntkomma; **leeg = niemand** |
| `PARKINGGENT_ADMIN_PASSWORD` | gedeeld sterk wachtwoord voor admin-aanmelding; leeg schakelt admin-aanmelding uit |

Deze waarden staan bewust buiten de repo: zo draagt de broncode geen persoonsgegevens of
wachtwoorden mee als ze wordt doorgegeven. Zonder beheerders of ingesteld wachtwoord zijn de
beheerknoppen dicht, niet open.

De app zelf heeft verder niets nodig: er is geen sleutel of registratie voor de open data van
Stad Gent.

Voor de evenementenimport is er één extra sleutel nodig:

| | |
|---|---|
| `Socialfetch__ApiKey` | API-sleutel voor `api.socialfetch.dev` (Facebook events) |

## De assistent

Rechtsonder staat een chatbubbel (`frontend/src/components/Assistant.tsx`). De assistent praat met
een taalmodel op [OpenRouter](https://openrouter.ai) (standaard het gratis `nvidia/nemotron-3.5-super-vl:free`; de `:free`
in de modelnaam zorgt dat er niets wordt gerekend, met een lagere aanvraaglimiet). Maak een sleutel op openrouter.ai/keys en zet die als
`OPENROUTER_API_KEY` in `.env`; kies een ander model met `LLM_MODEL` (zie `GET https://openrouter.ai/api/v1/models`; zet `LLM_REASONING_EFFORT=` leeg bij een model
zonder redeneerniveau, zoals `qwen/qwen3.8-27b`). Elke andere aanbieder met een OpenAI-compatibele API werkt ook: zet
`LLM_BASE_URL`, `LLM_MODEL` en de sleutel (`Llm__ApiKey`). De assistent antwoordt altijd in het Nederlands. Het model moet
functie-aanroepen (tool calling) ondersteunen. Is de limiet bereikt of de sleutel ongeldig, dan antwoordt de API 503
en toont de chat dat de assistent niet beschikbaar is. Let op: vragen en functieresultaten (parkings, evenementen)
gaan naar de aanbieder.

Met `GROQ_API_KEY` schakelt de assistent bij een 429 van de hoofdaanbieder over op Groq, standaard met
`openai/gpt-oss-120b`. Kies een ander model met `LLM_FALLBACK_MODEL`; Groq-gebruik kan kosten meebrengen.

De code staat in `backend/ParkingGent.Api/Services/Chatbot/`. Het model krijgt functies (`AssistantTools`)
om parkings, tarieven, evenementen, hotspots en de Over-pagina op te vragen, en met één functie (`plan_route`) routes te plannen (te voet, fiets, auto, OV of EZ Park, met vertrektijd en kaartopties); wie naar één evenement vraagt, komt op de pagina van dat evenement; die lopen op de server met
dezelfde gegevens als de rest van de API. Wat het scherm moet doen (een pagina openen, een route
met start, bestemming en vervoermiddel tonen, de lage-emissiezone, laadpalen, deelfietsen, wegenwerken of
EZ Park aan- of uitzetten) komt als *actie* terug in het antwoord; de frontend voert die uit.

Voor parkeerinformatie kan de assistent ook historische bezetting per weekdag en uur en indicatieve
straatparkeerzones bij een adres opvragen. Historische gemiddelden zijn geen voorspelling; voor
straatparkeren hebben verkeersborden altijd voorrang.
Op een parkeerpagina kan de assistent vragen over die parking beantwoorden. Hij kan ook lopende
hinderzones binnen 500 meter opzoeken; die bewijzen niet of een parking bereikbaar is.

Er is bewust **geen functie die iets wijzigt**: evenementbeschrijvingen komen van derden en belanden in het
model, dus een misleid model mag hooguit een pagina openen. Het eindpunt is openbaar, met een eigen
begrenzing van 12 vragen per minuut per IP-adres.

### Tags van evenementen

Elk evenement krijgt tags (`free`, `music`, `outdoor`, `transit-friendly`, …; zie `Services/Events/EventTags.cs`). Ze staan in
`Events.Tags`, komen mee in `GET /api/events` en de evenementdetails, en de assistent kan erop filteren
(`search_events` met `tags`). Er zijn twee bronnen:

- **Eigen regels** (geen model): `free` en `sold-out` uit het prijslabel, `online`, `recurring` (zelfde naam bij meerdere
  evenementen), `parking-available` (parking binnen 500 m van de plaats) en `transit-friendly` (halte binnen 250 m).
- **Lokaal model** (Ollama, `OLLAMA_MODEL`, geen tokens): leest titel, soort, plaats, prijs en beschrijving en kiest
  hoogstens acht tags met een letterlijk citaat uit de tekst als bewijs. Het JSON-schema laat alleen de aangeboden tags toe, en
  wat toch afwijkt, wordt weggegooid. Het model mag ook hoogstens twee eigen tags voorstellen (zie hieronder).

Het vocabulaire is groter dan de algemene lijst (`EventTags.Ai`): `Services/Events/EventTagSeeds.cs` heeft muziekgenres (techno, tekno,
bounce, hip-hop, r-and-b, afro, …; elk geeft ook `music`) en onderwerpen (pokemon, card-games, tabletop, anime-manga, …). Elke
tag heeft een patroon (NL/FR/EN) dat in de tekst moet staan, naast het citaat, zodat een genre niet verzonnen kan zijn.

### Zoeken op betekenis (RAG)

Twee dingen gebruiken vectoren (pgvector in Postgres, `db/Dockerfile`; embeddings van het lokale model `OLLAMA_EMBEDDING_MODEL`,
standaard `bge-m3`, meertalig, 1024 dimensies). Valt het embeddingmodel weg, dan werkt alles op trefwoorden zoals voorheen.

- **Plaatsen** (`Services/Rag/LocationIndexer.cs`): straten, pleinen, bezienswaardigheden en zalen uit OpenStreetMap (Overpass, elke
  `Rag:OsmRefreshDays` dagen, ongeveer 6000 plaatsen) plus de plaatsen van onze evenementen (coördinaten via dezelfde geocodering als de
  hotspots). `search_events` heeft `near` en `radius_m`: "evenementen bij Sint-Jacobs deze week" zoekt Sint-Jacobs op (tekst en betekenis,
  `LocationSearch`) en geeft evenementen binnen de straal, met de afstand. Evenementen van een plaats zonder coördinaten worden geteld,
  niet verzwegen. Ook `list_parkings` gebruikt `near` en `radius_m`; zonder opgegeven straal zoekt die binnen 600 m en sorteert op afstand
  in vogelvlucht. De vector gebruikt de plaatsnaam; alternatieve namen blijven beschikbaar voor tekstzoeken.
- **Tags en evenementen** (`EventTagVocabulary`, `EventEmbeddings`): elke tag en elk evenement heeft een vector. De tagger krijgt per
  evenement de algemene tags plus de `Rag:TagCandidates` (25) genres en onderwerpen die er het dichtst bij liggen, en een paar gelijkende
  evenementen met hun tags als voorbeeld. Een door het model voorgestelde tag telt alleen met citaat en een woord van de tag erin, en wordt
  samengevoegd met een bestaande tag als hij dezelfde betekenis heeft (alias of vector), anders als nieuwe tag bewaard. Zoeken: een gevraagde
  tag ("hip hop", "r&b", "pokemon cards") wordt vertaald naar tags die evenementen echt hebben, en `query` vindt ook evenementen waarvan alleen
  de beschrijving erbij past.

Tags die zonder beschikbare vectoren zijn gemaakt, worden opnieuw gegenereerd zodra het embeddingmodel en het tagvocabulaire beschikbaar
zijn. De bestaande tags blijven staan tot de eerste nieuwe ronde klaar is. Na de migratie gebeurt dit ook voor bestaande evenementen.
Het lokale tagmodel krijgt standaard tien minuten per aanvraag (`Ollama:TimeoutSeconds`); op een CPU kan het taggen lang duren.

De afstanden (`Rag:MaxLocationDistance`, `MaxEventDistance`, `MaxTagDistance`, `MaxSimilarDistance`) zijn gemeten met `bge-m3`: echte treffers
liggen op 0,2 tot 0,5, ongerelateerde paren boven 0,57. Wissel je van embeddingmodel, meet ze dan opnieuw en zet `Ollama:EmbeddingModel` en
de kolomgrootte (`vector(1024)`) mee.

`EventTaggingService` start dagelijks om 02:00 Brusselse tijd en verwerkt per ronde `EventTagging:BatchSize` (25) evenementen,
met vijf seconden tussen de rondes zolang er werk is. Bij de overgang naar zomertijd start hij om 03:00; bij de overgang
naar wintertijd gebruikt hij de eerste 02:00. Is de backend uitgeschakeld op het geplande tijdstip, dan wacht hij tot de
volgende dag. Een evenement zonder beschrijving wordt opnieuw getagd bij de volgende dagelijkse run nadat die beschikbaar is
(de beschrijving wordt opgehaald bij het eerste bezoek van de detailpagina). Is Ollama niet bereikbaar, dan probeert de tagger
het de volgende dag opnieuw. Zet `EventTagging__Enabled=false` om het uit te zetten.

## Ontwikkelen

```bash
docker run -d --name pg-parkinggent-dev \
  -e POSTGRES_USER=parkinggent -e POSTGRES_PASSWORD=parkinggent -e POSTGRES_DB=parkinggent \
  -p 5434:5432 pgvector/pgvector:pg16

cd backend/ParkingGent.Api
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:5101 dotnet run

cd ../../frontend && npm install && npm run dev      # :5175, proxyt /api naar :5101
```

Evenementen inladen (volgt de paginering, maximaal 10 oproepen = 10 credits):

```bash
./scripts/import-events.sh
```

Poort 5434 en niet de gebruikelijke 5432: zo botst deze databank niet met een postgres die
al op je machine draait. Ook lokaal is een expliciete admin-aanmelding vereist; Development geeft
geen automatische identiteit meer.

### Tests

```bash
cd backend && dotnet test ParkingGent.Api.Tests     # Docker moet draaien: Testcontainers start een postgres met pgvector
```

Zonder Testcontainers (de server moet pgvector hebben, bv. `pgvector/pgvector:pg16`): zet `TEST_POSTGRES="Host=localhost;Port=5433;Username=postgres;Password=pw"` naar een
bestaande server; elke testklasse krijgt daarin een eigen lege database. Stad Gent, OpenRouteService en de
evenementenbron worden vervangen door vaste nepantwoorden. De optionele modelevaluaties sturen wel aanvragen naar de
ingestelde taalmodelprovider en kunnen tokens kosten. Zet `EVAL_LLM_API_KEY` in de omgeving en draai bijvoorbeeld:

```bash
EVAL_FILTER=rag EVAL_RUNS=1 ./scripts/run-tests.sh --filter Category=Eval
```

De RAG-evaluaties controleren de gekozen functie en argumenten; de gewone locatie- en tagtests controleren ook de zoekresultaten.
De nieuwe categorieën `rag_location` en `rag_tags` hebben nog geen baseline of slaagdrempel; bekijk hun individuele resultaten.
Resultaten van modelevaluaties staan in `backend/ParkingGent.Api.Tests/Evals/results/`.

## Evenemententips per mail

Wie bij Vrienden, onder Instellingen, **Evenemententips** aanzet, krijgt elke dinsdag om 11:30
(Belgische tijd) een mail met tot 6 evenementen van de komende 14 dagen. De volgorde komt van de tags
van de evenementen waarbij je op "Geïnteresseerd" klikte: een genre of onderwerp (zoals trance) gaat
voor een algemene tag (zoals music). Elke mail heeft een uitschrijflink.

De mail gebruikt dezelfde `PARKINGGENT_MAIL_*`-instellingen als wachtwoord herstellen. De links in de
mail volgen het domein van `PARKINGGENT_RESET_URL`. Staat de server om 11:30 uit, dan wordt de mail
tot 12:30 ingehaald.

## Foutmeldingen op Telegram

1. Maak een bot bij [@BotFather](https://t.me/BotFather) en stuur die bot zelf een bericht.
2. Lees je chat-id af op `https://api.telegram.org/bot<token>/getUpdates` (`message.chat.id`).
3. Zet `TELEGRAM_BOT_TOKEN` en `TELEGRAM_CHAT_ID` in `.env` en draai `docker compose up -d --build`.

Zonder die twee waarden staat alles uit. Wat je dan krijgt:

- **Backend:** elke `Error`/`Fatal`, waarschuwingen uit eigen code of Hangfire die een exception hebben, en een crash bij
  het opstarten. Waarschuwingen zonder exception worden niet verstuurd.
- **Browser:** onverwachte fouten in de webfrontend, via `POST /api/client-errors`. Iedereen kan dat eindpunt aanroepen,
  dus behandel zo'n melding als onbevestigd. De Expo-app meldt niets.
- **Tests:** de service `startup-tests` draait bij elke `docker compose up` alle tests en meldt alleen fouten en overgeslagen
  tests. De modelevaluaties worden daar altijd overgeslagen (geen API-sleutel), dus dat bericht komt na elke run.
  Een herstart van de server zelf draait de tests niet opnieuw. Log: `docker compose logs startup-tests`.

Dezelfde fout komt hoogstens eens per kwartier, met maximaal 20 serverfouten en 5 browserfouten per uur. Bekende
sleutels, wachtwoorden, e-mailadressen en coördinaten worden uit de tekst gehaald. Ligt de server zelf plat, dan kan hij
niets melden; gebruik daarvoor een externe controle op `/api/health`.

## Eindpunten

| | |
|---|---|
| `GET /api/parkings` | alles, met de huidige stand |
| `GET /api/parking-rates` | stadstarieven per parkingslug; `null` als er geen bekend is |
| `GET /api/parkings/{slug}` | één parking |
| `GET /api/parkings/{slug}/history?hours=24` | de reeks, 1 uur tot 14 dagen |
| `GET /api/parkings/{slug}/trend?days=60` | gemiddelde per weekdag en uur |
| `GET /api/stats` | de optelsom over wat gemeten wordt |
| `GET /api/meta` | bron, versheid, aantal bewaarde metingen |
| `GET /api/events` | evenementen in Gent, ingelezen via `scripts/import-events.sh` |
| `GET /api/hotspots?date=jjjj-mm-dd` | drukke plekken van een dag (standaard vandaag): evenementen per plek opgeteld (geïnteresseerd + gaan), plekken binnen 250 m samengevoegd. `kind` is `top` (3 populairste) of `drempel` (≥ 100, max 5); `interest` bepaalt de grootte. Coördinaten worden bij de eerste aanvraag opgezocht en bewaard; zolang `complete` false is, ontbreken er nog plekken en wordt het antwoord niet gecachet. Instellingen onder `Hotspots:*` |
| `GET /api/geojson` | hetzelfde als `application/geo+json` |
| `GET /api/lez` | de lage-emissiezone als GeoJSON, voor de laag op de kaart |
| `GET /api/friends/favorite-parkings` · `PUT/DELETE /api/friends/favorite-parkings/{slug}` | favoriete parkings van de aangemelde gebruiker |
| `POST /api/assistant/chat` | de chatbot: `{ messages: [{ role, content }] }` geeft `{ reply, actions }`; 503 als het taalmodel niet bereikbaar is |
| `GET /api/health` | leeft de container (databank) |
| `GET /api/health/source` | is data.stad.gent bereikbaar |
| `POST /api/admin/sync` · `POST /api/admin/backfill` · `GET /api/admin/runs` | alleen voor een beheerder |
| `GET /api/admin/street-tariffs` · `PUT /api/admin/street-tariffs` | beheer van de bestaande straatzonetarieven |
| `GET /api/admin/parkings` · `POST /api/admin/parkings` · `PUT/DELETE /api/admin/parkings/{slug}/rate` | handmatige garagetarieven en publieke parkings |
| `DELETE /api/admin/parkings/{slug}` | alleen een handmatig toegevoegde parking verwijderen |
| `GET/POST /api/admin/events` · `DELETE /api/admin/events/{id}` | evenementen met alle opgeslagen velden handmatig toevoegen; alleen handmatige evenementen zijn te verwijderen |

De routekaart toont hotspots van vandaag en de twee volgende dagen. Een plek die op meerdere dagen
voorkomt krijgt één cirkel. De cirkelgrootte volgt het hoogste dagtotaal en is rood als de plek op
minstens één dag tot de top drie behoort.

De pagina **Beheer** bevat nu twee tariefschermen. Straatzonetarieven passen alleen de bedragen aan;
de door de stad bepaalde zones en tijdsduren blijven vast. Bij parkingen kan een tarief worden
gekoppeld aan een bestaande parking, of kan een parking met naam en adres worden toegevoegd. De
locatie wordt in Gent bepaald; die parking verschijnt publiek op de kaart en heeft geen
bezettingsmeting. Handmatige tarieven tonen het weekdag- en weekenduurtarief, de maxima met hun
tijdvakken en het maximum per 24 uur.

### Lokaal beheren

De lokale Compose-configuratie draait standaard in `Production`. Om op je eigen computer lokaal als
beheerder te werken, zet in `.env`:

```dotenv
PARKINGGENT_ADMIN_EMAILS=jouw.admin@voorbeeld.be
PARKINGGENT_ADMIN_PASSWORD=een-lang-uniek-wachtwoord
PARKINGGENT_BIND_ADDRESS=127.0.0.1
```

Gebruik een eigen, lang en uniek wachtwoord en deel het niet in de chat of broncode. Zonder
`PARKINGGENT_PROXY_KEY` worden identiteitskoppen niet vertrouwd; admin-aanmelding loopt dan via
e-mailadres en wachtwoord. Herstart daarna met
`docker compose up -d --force-recreate backend frontend` en open `http://localhost:8080/beheer`.
De beheerpagina verschijnt pas na aanmelden met het toegestane e-mailadres en wachtwoord. Na vijf
mislukte pogingen wordt aanmelden tijdelijk geblokkeerd. De Compose-poorten zijn standaard alleen
aan localhost gebonden; op een publieke server hoort de loginproxy de identiteit door te geven.
