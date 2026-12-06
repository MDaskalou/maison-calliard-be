# Lokal utvecklingsdatabas

## Åtgärd 6 december 2026

Utvecklingsappen på localhost:5089 saknade ProductDesigns i sin databas.
Standardinställningen och Development User Secrets pekade båda på Supabase för
ConnectionStrings:DefaultConnection. Ingen anslutningsoverride fanns i den
körande API-processens kommandorad. De delade databaserna migrerades inte.

I stället skapades en separat beständig lokal PostgreSQL 16 Alpine:

| Inställning | Värde |
| --- | --- |
| Container | maison-calliard-dev-postgres |
| Docker-volym | maison-calliard-dev-postgres-data |
| Värd och port | 127.0.0.1:55432 |
| Databas | maison_calliard_dev |
| Användare | maison_dev |
| API | http://localhost:5089 |

Porten är enbart bunden till loopback. Volymen bevarar lokala data när Docker
startas om. Inga produktionsdata kopierades. En tydligt märkt lokal demoprodukt
med två designer och små platshållarbilder lades till för att verifiera JSON-
fält på en faktisk produkt, inte bara ett tomt arraysvar.

## Konfiguration

ConnectionStrings:DefaultConnection i både gitignorerad
appsettings.Development.json och projektets User Secrets har ändrats till den
lokala databasen. Övriga hemligheter bevarades. Den ursprungliga User Secrets-
filen säkerhetskopierades i gitignorerad `.local/` innan ändringen.

Lösenord, säkerhetskopian, migrations-SQL och API-loggar ligger i `.local/` och
ska inte checkas in eller delas. Ingen anslutningssträng med lösenord finns i
den här dokumentationen. Den spårade appsettings.json har inte ändrats.

Normala `dotnet run --launch-profile http` använder Development och därmed den
lokala anslutningen. Start utan Development/launch profile kan läsa andra
inställningar; anta inte att en sådan process är lokal. Kontrollera alltid
värd, port och databas innan en databasuppdatering. Kommandorad och miljövariabler
kan åsidosätta JSON och User Secrets.

## Migreringsstatus

Alla 12 registrerade migrationer har tillämpats i den lokala databasen, inklusive:

- 20261206114035_AddProductDesigns
- 20261206124303_EnsureOrderEmailTimestampColumns

`dotnet ef migrations list` kördes med uttryckligen verifierad lokal anslutning;
inga registrerade migrationer återstod. ProductDesigns och de tre kolumnerna
Orders.ReceiptSentAt, CustomerEmailSentAt och InternalNotificationSentAt finns.

Den nya mejlreparationen lägger bara till saknade kolumner. Om ReceiptSentAt
redan finns och CustomerEmailSentAt är null kopieras den accepterade
utskickstidpunkten dit. Befintliga CustomerEmailSentAt och
InternalNotificationSentAt skrivs inte över. Down tar avsiktligt inte bort
kolumnerna eftersom de kan ha funnits före reparationsmigreringen.

## Starta eller återställa lokal körning

Docker Desktop behöver vara igång. Skriptet kräver PowerShell 7, den lokala
postgres:16-alpine-imagen, dotnet-ef och en aktuell Debug-byggning.

```powershell
dotnet build src/MaisonCalliard.Api/MaisonCalliard.Api.csproj --no-restore -m:1
pwsh -NoProfile -File scripts/setup-local-database.ps1 -RestartApi -SeedDemo
```

Skriptet återanvänder endast sin egen märkta container på rätt loopbackport och
kontrollerar databasnamnet innan SQL körs. Alla schemaändringar går via
docker exec till just den containern, aldrig via den tidigare fjärranslutningen.
Det stannar om namn, märkning eller port inte stämmer. Idempotent migrerings-SQL
används och befintliga demoposter skrivs inte över vid återkörning.

RestartApi stoppar enbart en lyssnare på port 5089 som tillhör detta projekts
API. Den nya processen får en uttrycklig lokal anslutning på kommandoraden.
Resend stängs av och Supabase-bildlagring kopplas bort för denna start.
API och databas lämnas igång. Utelämna SeedDemo om ingen demodata önskas.

## Verifierat resultat

GET http://localhost:5089/api/products returnerar HTTP 200 med demoprodukten,
två designobjekt, canOrder=true och designSelectionRequired=true. Responsen
innehåller även namn, frivilliga översättningar, bildfält och tillgänglighet.
164 automatiserade tester godkändes efter reparationsmigreringen.
Dessutom godkändes 19 isolerade PostgreSQL-/HTTP-kontroller, inklusive färskt
schema, delvis befintliga mejlkolumner och bevarad utskickshistorik. Dessa
regressionstester kördes i en separat tillfällig container som stoppats efteråt;
den beständiga utvecklingsdatabasen och API:t är kvar igång.

Detta är en lokal schemaåtgärd. Ingen produktion eller annan delad databas har
uppdaterats och ingen kod har pushats eller driftsatts.
