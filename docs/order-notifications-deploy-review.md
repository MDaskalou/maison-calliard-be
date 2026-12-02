# Deployunderlag för interna orderaviseringar

Granskningsunderlag för `codex/order-notifications-multiple-recipients`, baserat på
`origin/main` vid `cbe8192298ed67879a2459d74d236c343ac6d186`. Produktionskontrollerna
nedan är läsande. Ingen migrering, deploy, omstart, konfigurationsändring, push,
betalning eller mejlsändning har genomförts. SQL har genererats lokalt utan
databasanslutning. Aktuellt genomförande styrs av den senare godkända avgränsningen nedan. Innan
någon databasskrivning ska rätt mål, oförändrad SQL och lyckad skyddad backup
verifieras. Historiska kontroller nedan behåller sina angivna begränsningar.

Den korrigerade preflighten är lokalt granskad och har körts i produktion av
operatören i en read-only-transaktion. Backup-/miljögranskning och ett konkret
förslag för senare beslut finns i
[backup och Production-planen](order-notifications-backup-and-environment-review.md).
Ingen backup, kopia, restore eller miljöändring har genomförts.

## Godkänd avgränsad release

Operatören har därefter begärt genomförande av en avgränsad backendrelease via
`codex/order-notifications-multiple-recipients` → `dev` → `main`. Nytt godkännande
omfattar krypterad logisk backup, integritets-/innehållsförteckningskontroll, enbart
den granskade nya migreringen, backenddeploy och mottagarkonfiguration. En faktisk
provåterställning ingår inte i detta steg och får inte påstås verifierad.

Byte till Production, CORS-/felhanteringshärdning och andra förbättringar skjuts upp.
User Secrets-utredningens kvarstående begränsningar blockerar ett miljöbyte, men
miljövärdet ändras inte i denna release. Ingen frontend publiceras; orders-fliken
ska fortsätta vara dold. Betalning, verkliga testmejl och återspelning av
produktionswebhooks kräver separat avstämning av testupplägget.

Efter `git fetch` pekar featurebasen, origin/dev och origin/main alla på `cbe8192`.
Inga extra dev/main-commits följer med integrationen. Endast releasefillistan får
stagas; ospårade admin-SQL-filer, scripts och dev_start-tester lämnas utanför.
Projektet har tidigare använt PR (#1); releasen genomförs därför med en PR till dev
och därefter en PR från dev till main. Produktionsmigreringen ska vara klar innan
den andra PR:en mergas. Release-build och 140 tester har passerat lokalt före
integration; slutligt integrationsresultat kontrolleras också.

Den lästa backend-workflowfilen triggas endast av main-push/manuell körning, inte dev
eller PR. Inga GitHub-repohooks hittades. Den separata appen `maison-caillard-dev`
visar scmType=None och ingen repo-/branchkoppling i Deployment Source. Ingen automatisk
devdeploy från detta backend-repo har identifierats. Appens databasinställning
kontrolleras separat och ska inte ändras för en ren branchintegration.

Portabla PostgreSQL 17-klientverktyg har godkänts separat, utan Windows-tjänst eller
betalda molnresurser. EDB-arkiv 17.12-2 verifierades mot SHA256
`520c8c6f19abb3b31fa83ec5e486e2f769eedd7593d94e60a7cda8a5bfb4df91`.
Backupens genomföranderesultat, PR:er, commit-SHA, migrering och deploy ska redovisas
i slutrapporten; plantexten är inte i sig bevis på att dessa moment har utförts.

## Resultat från läsande preflight 2 december 2026

### Azure mål

Följande är verifierat live i Azure efter förnyad CLI-inloggning:

| Uppgift | Resultat |
| --- | --- |
| Subscription | Azure subscription 1, `27b62b7d-6a25-46b7-9bc8-ab29ddf670df` |
| Tenant | `d540ebf7-6a5c-42e7-9145-9dc6f7baf821` |
| Resource group | `MaisonCalliard` |
| App Service | `maison-calliard-be`, status `Running` |
| Produktionshost | `maison-calliard-be-g6ddd9fsf9cxeube.swedencentral-01.azurewebsites.net`, exakt match mot beställt mål |
| Resurs-ID | `/subscriptions/27b62b7d-6a25-46b7-9bc8-ab29ddf670df/resourceGroups/MaisonCalliard/providers/Microsoft.Web/sites/maison-calliard-be` |
| Slots | Inga slots returnerades av Azure |
| Aktiv Azure-deploy | `fb9c63618d01423aa253024683b5ccfb`, `OneDeploy`, status 4, avslutad 2026-10-14 20:29 svensk tid |

GitHubs aktuella `main` är fortfarande
`cbe8192298ed67879a2459d74d236c343ac6d186`. Workflowfilen på GitHub är samma som den
lokalt granskade: app `maison-calliard-be`, miljö `Production`, ingen slotparameter.
Det identifierar workflowets målapp men exponerar inte hemligheten för workflowets
subscription; den faktiska aktiva appen är separat verifierad i Azure.

Senaste GitHub-körningen är [run 38615176669](https://github.com/MDaskalou/maison-calliard-be/actions/runs/38615176669),
run number 23. Både build och deploy är lyckade. Artefakt `dotnet-app`, ID
`11919243140`, 15 871 639 byte, är inte utgången och löper enligt GitHub ut
2027-01-12 19:26 svensk tid. Arkivets registrerade och faktiskt lästa SHA256 stämmer:
`4f1d3b2779875916b23f6a414cb2a43d404785daa587a9adc9aefe62798b7746`.
Artefakten har endast lästs i processminnet och har inte deployats eller packats upp
på disk.

Produktionsappens `MaisonCalliard.Infrastructure.dll` har lästs via SCM och matchar
artefaktens DLL byte för byte. DLL-filens SHA256 är
`db0bcc1e483254a8f1f6b0b760add87371f9b4775602187cb644077eb84daf9a`.
Det ger en innehållskontroll utöver korrelationen mellan Azure- och GitHub-deploytider.
Även API-, Application- och Domain-DLL:erna matchar samma artefakt byte för byte.
Den deployade backendversionen är därmed verifierad mot releasen
`cbe8192298ed67879a2459d74d236c343ac6d186` för alla fyra lager. Artefakten för den
nuvarande releasen är identifierad som återställningskandidat inför nästa release,
men ingen provåterställning eller återdeploy har utförts. Äldre lyckad run
`31640192333` från 12 augusti returnerar ingen tillgänglig `dotnet-app`-artefakt.

### Produktionsdatabas och migrationsstatus

Den enda identifierade Azure-källan för `DefaultConnection` är App Setting
`ConnectionStrings__DefaultConnection`; den separata listan Connection strings är tom.
Anslutningen har parsats i processminnet utan att visas:

| Uppgift | Resultat |
| --- | --- |
| Leverantör och projekt | Supabase, `frcoybsquqfwnyofumsg` |
| Konfigurerad host | `aws-0-eu-west-1.pooler.supabase.com` |
| Port och databas | 5432, `postgres` |
| Schema och PostgreSQL-version | `public`, PostgreSQL `17.6`, verifierat via operatörskörd metadatafråga i rätt projekt |
| TLS i befintlig konfiguration | `Require`, ingen explicit root certificate konfigurerad |
| Ny verifieringskolumn och historikrad | Båda saknas i det operatörsdelade liveresultatet |
| Migrationshistorik och EF-registrering | Korrigerad kontroll: 9 förväntade upptäckta basmigreringar, missing=[]; äldre ReceiptSentAt-rad klassas separat. Ingen okänd historikrad. |

Ett anslutningsförsök med `VerifyFull`, sessionens `default_transaction_read_only=on`,
korta timeouts och den förberedda preflight-SQL:en blockerades av TLS-
certifikatvalideringen (`AuthenticationException`) innan SQL kunde köras. TLS-
kontrollen har inte sänkts. Ett lösenord finns konfigurerat, men värdet har inte
visats. Hosten och anslutningskällan är verifierade som konfiguration. Databasen/schema har
därefter verifierats genom operatörens SQL Editor-resultat i det identifierade
produktionsprojektet. Ingen direkt TLS-verifierad klientanslutning lyckades inom
uppdraget. Orsaken till certifikatfelet är inte fullständigt diagnostiserad.

`psql`, en libpq-serviceprofil och Python PostgreSQL-drivrutiner hittades inte i den
kontrollerade miljön. Befintlig Npgsql användes utan installation eller kodändring.
Databaskontrollerna leddes därför ett steg i taget via operatören i det identifierade
Supabase-projektet. Operatören bekräftade uttryckligen att detta är produktion, inte
dev. JSON-resultat och bilder av enbart metadata/anonyma aggregat delades i chatten.
Efter korrigeringen körde operatören hela `docs/order-notifications-preflight.sql`
i produktionsprojektets SQL Editor. Det delade JSON-resultatet visar
`transaction_read_only=on`, `postgres/public`, PostgreSQL 17.6 och databasstorlek
12 831 891 byte. Alla nio upptäckta basmigreringar finns. Samtliga elva kontrollerade
befintliga kolumndefinitioner har `definition_status=matches`, inklusive precision,
NULL-tillåtelse och avsaknad av default. Ny migrering har
`state=not_applied_column_absent`; både kolumn och historikrad saknas. Ingen schema-
eller historikrättning har försökts.

**Korrigerad bedömning efter granskning av Git och EF-registrering:**
`20260624123000_AddOrderEmailSentAtFields` saknas i historiken, men tas inte heller
upp av EF i den aktuella koden. Det är därför inte belagt att en tillämpad
migrationshistorikrad har raderats eller att en registrerad basmigrering väntar.
Tidigare preflight jämförde filnamn i stället för EF-upptäckta migreringar och drog
för stark slutsats av denna rad. Se utredningen nedan innan migrationsstatus bedöms.

`CustomerEmailSentAt` och `InternalNotificationSentAt` finns som nullable
`timestamp with time zone`, utan default. Även `ReceiptSentAt`, `PaidAt` och
`ArchivedAt` visades med denna definition. `StripeCardPaymentVerifiedAt` visades inte.
Hur de två mejlkolumnerna ursprungligen skapades är fortfarande inte spårat till en
verifierad produktionskörning. Inga kolumner eller historikrader ska ändras enbart
för att få historiken att matcha filnamnen.

Anonyma liveresultat från operatörskörd kontroll den 2 december:

| Kontroll | Resultat |
| --- | --- |
| Orderantal | 32 |
| Summa Total | 7 714,00 |
| PaidAt satt | 4 |
| ReceiptSentAt satt | 1 |
| CustomerEmailSentAt satt | 1 |
| InternalNotificationSentAt satt | 4 |
| ReceiptSentAt satt men CustomerEmailSentAt saknas | 0 |

Nollan i sista raden visar nuvarande dataförhållande, inte att den historiska
backfill-operationen har utförts. Dessa totaler togs medan normal trafik var tillåten;
de är en nulägesbild, inte frysta totaler inför migrering eller bevis på backup.

### Produktionskonfiguration

App Settings har jämförts skiftlägesokänsligt och med `__` normaliserat till `:`.
Endast relevanta icke-hemliga värden samt boolesk förekomst av hemligheter visades.

| Inställning | Verifierat livevärde |
| --- | --- |
| `Resend__Enabled` | `true` |
| `Receipt__FromEmail` | `info@maisoncaillard.com` |
| `Receipt__OrderNotificationEmail` | `mikael.daskalou@hotmail.com` |
| `ORDER_NOTIFICATION_EMAIL` | `mikael.daskalou@hotmail.com`, aktivt högre prioriterat override |
| Rotinställningen `OrderNotificationEmail` | Hittades inte bland Azure App Settings |
| Alternativa stavningar eller kolonvariant för dessa inställningar | Inga ytterligare träffar i Azure App Settings |

Samtliga träffade inställningar har `slotSetting=false`. Ingen slot finns. De lästa
inställningarna är inte Key Vault- eller App Configuration-referenser. Förekomst och
icke-tomma värden bekräftades för `Resend__ApiKey`, global `Stripe__SecretKey` samt
båda platsernas `SecretKey` och `WebhookSecret`. Global `Stripe__WebhookSecret`
hittades inte; platsspecifika webhookhemligheter finns för både Mölndal och Järntorget.
Nycklarnas giltighet, kontotillhörighet och rätt live/testläge har inte verifierats
med Stripe-/Resend-anrop inom detta uppdrag. Inga nyckelvärden har skrivits ut.

Även deployad `appsettings.json` lästes med endast tillåtna mejlvärden i utdata:
`Resend:Enabled=false` i filen överlagras av Azure-värdet `true`, och Receipt-värdena
är samma avsändare och Hotmail-mottagare som ovan. Inget ytterligare root-override
hittades i filen. **Miljöavvikelse:** produktionsappen har
`ASPNETCORE_ENVIRONMENT=Development`. Deployad `appsettings.Development.json` saknas
(SCM returnerade 404), och ingen `DOTNET_ENVIRONMENT`-inställning hittades. Miljövalet
har nu granskats för både den deployade och föreslagna versionen i
[backup och Production-planen](order-notifications-backup-and-environment-review.md).
Färsk kontroll visar ingen miljööverlagring i web.config eller startargument;
Swagger-UI och JSON svarar 200. Både Development- och Production-JSON saknas.
CORS-listan innehåller localhost i både Azure och grundfilen och ändras inte av
miljövalet. Eventuell User Secrets-användning under appidentiteten återstår att
verifiera. Ingen konfiguration, omstart eller säkerhetsändring har gjorts.

Mottagarlistan är oförändrad. Vid senare godkänd konfigurationsändring måste
`ORDER_NOTIFICATION_EMAIL` tas bort; att bara uppdatera Receipt-inställningen skulle
fortfarande lämna Hotmail som effektiv mottagare. Den avsedda nya Receipt-listan är
`info@maisoncaillard.com,vincent.caillard@outlook.com`. Avsändaren ska behållas.

### Backup och återställning

Uppgiften att backup saknades följdes upp, i stället för att användas som ett
antagande. Operatören bekräftade Free-plan i Billing/Subscription, ingen tillgänglig
backup/återställningspunkt eller PITR i projektets Backups-vy, samt Owner-roll i
Team/Members. Retention och senaste användbara återställningspunkt kan inte anges
för någon tillgänglig backup i nuvarande plan. Detta säger inget om leverantörens
interna katastrofskydd; ingen åtkomlig kundrestore är styrkt.

En tidigare provåterställning och repetition är okänd enligt operatören. Ingen har
genomförts här. Owner-rollen matchar leverantörens behörighetskrav, men gör inte
betalfunktioner tillgängliga på Free. Azure App Service visar fortfarande inga
registrerade appbackuper; det är separat från Supabase-databasen.

[Backup och Production-planen](order-notifications-backup-and-environment-review.md)
innehåller kostnadsalternativ och ett konkret förslag för krypterad logisk backup,
helt egressisolerad provåterställning och repetition av endast den nya migreringen.
Ingen backup, databaskopia, restore eller betaltjänst har skapats/aktiverats.
**Återställningsberedskap är inte fastställd och blockerar release.**

### Möjlig trafikspärr

Appens publika åtkomst är aktiverad. App Service Access Restrictions visar endast
`Allow all` för `Any` och prioritet `2147483647`; ingen spärr är aktiv.
`scmIpSecurityRestrictionsUseMain=false`. En möjlig releasemetod är därför en
kontrollerad åtkomstspärr på själva appen, med separat SCM-åtkomst för deploy och
avgränsad operatörsåtkomst för kontroller. Metod, behörighet, reglernas konsekvenser,
pågående begäranden och eventuella andra skrivande integrationer måste granskas före
aktivering. Spärrade webhooks ska få icke-2xx, inte en underhållssida med 200.
Ingen regel har lagts till eller ändrats.

### Kvarstående hinder och nästa steg

1. Besluta om backupmetod, omfattning, säker anslutning/CA, krypterad lagring och
   isolationsmiljö enligt det konkreta förslaget. Genomför först efter separat
   godkännande en provåterställning och repetition av den nya migreringen. Inget
   sådant testresultat finns ännu; någon återställningstid kan inte utlovas.
2. Verifiera eventuell User Secrets-användning under appidentiteten och repetera
   Production-uppstart innan en separat miljöändring godkänns. Värdet är fortfarande
   Development och inga säkerhets-/CORS-ändringar har gjorts.
3. Schema/historik-kontrollen är nu verifierad mot EF:s upptäckta bas och riktiga
   kolumndefinitioner. Lägg inte till gamla historikrader eller återaktivera gamla
   migrationsklasser för att få dem att motsvara filnamnen.
4. Fastställ senare trafikspärr och kontrollera att återställningsartefakten fortfarande
   är tillgänglig vid release. Eventuella miljö-/säkerhetsändringar ska skiljas från
   själva orderreleasen enligt planen.
5. Behåll produktionen oförändrad. Migrering, deploy, konfigurationsändring och
   betaltjänster kräver nya uttryckliga beslut när respektive underlag är granskat.

## Utredning av migrationsregistrering 2 december 2026

Utredningen är läsande: lokala Git-refs, migrations-/SQL-filer och EF:s offline-lista
har granskats. Ingen ny databasfråga, databasskrivning eller ändring av applikationskod
eller migrationskod har gjorts. Operatören uppgav att endast testorder från
Stripe-testköp raderats, inte tabeller eller migrationshistorik.

### Varför EmailSentAt saknas i historiken

Commit `10f0f77fdeef59942199ea6e5f76606162898736`, `added email send`, den 24 juni
2026 kl 13:44 svensk tid lade till
`20260624123000_AddOrderEmailSentAtFields.cs` och lade samtidigt in båda
mejltidsstämplarna i EF:s model snapshot. Klassen saknar `[Migration(...)]` och
`[DbContext(...)]`. Ingen `.Designer.cs` eller annan partial-klass tillför dessa
attribut. Den ursprungliga committen saknar också attributen; det finns ingen senare
ändring av den filen i de granskade Git-refsen.

Detta bekräftades med en lokal offlinekontroll mot byggd kod:

```powershell
dotnet ef migrations list --no-connect --no-build --project src/MaisonCalliard.Infrastructure --startup-project src/MaisonCalliard.Api
```

EF listar 9 historiska migreringar plus den nya, ännu inte tillämpade
`20261202120000_AddStripeCardPaymentVerifiedAt`. Den listar inte
`20260624123000_AddOrderEmailSentAtFields`. Inte heller
`20260522120000_AddOrderReceiptSentAt` upptäcks; även den filen saknar attribut och
designerfil, men dess rad finns i produktionshistoriken. Det är ytterligare tecken
på att äldre filer och historik inte kan jämföras enbart utifrån filnamn.
`--no-connect` innebär att kommandot inte läser produktionsdatabas eller avgör live
pending-status. Verktygets meddelande om att tillämpningsstatus inte kan avgöras är
förväntat i denna kontroll.

De 9 registrerade basmigreringarna är:

```text
20260521190717_InitialCreate
20260529113252_AddDrinkMenuCategory
20260624100807_AddOrderReceiptInvoiceData
20260726233842_AddCartItemIsPaid
20260731083400_AddMenuItemSortOrder
20260812204900_AddProductImagePosition
20261004190600_RemoveUnpaidStripeDrafts
20261004201000_MakeOrderCustomerAddressNullable
20261004220000_AddOrderArchivedAt
```

Samtliga finns i det redan delade produktionsresultatet. Det saknas alltså ingen av
de historiska migreringar som EF faktiskt upptäcker i releasebasen.
Snapshoten beskriver däremot mejlkolumnerna, så senare migrationsgenerering behöver
inte lägga till dem på nytt. En matchande snapshot eller ett passerat modelltest
bevisar därför inte att varje historisk migrationsklass är registrerad eller att
dess Up-operationer någonsin körts i produktion.

### Vad tidigare SQL och annan branch visar

På `feature/admin-auth` finns
`20261110132511_EnsureOrderEmailTimestampColumns`, införd i commit
`9e84c9440b13cc13b99fc0b2d0d2c962d8eaee74` den 18 november 2026. Den har en
designerfil med korrekt EF-registrering och använder `ADD COLUMN IF NOT EXISTS` för
ReceiptSentAt och de två mejlkolumnerna. Dess Down-metod säger uttryckligen att
kolumnerna redan finns i PROD och inte ska tas bort vid rollback. Kommentaren är
en uppgift i källkoden, inte en oberoende produktionslogg.

Den befintliga, ospårade lokala filen `EnsureOrderEmailTimestampColumns-review.sql`
innehåller samma ALTER-operationer och en INSERT av historikraden
`20261110132511_EnsureOrderEmailTimestampColumns` i samma transaktion. Den innehåller
inte historik-ID:t för migreringen från juni och gör ingen backfill. Filen är inte
Git-spårad och bevisar inte att något har körts i produktion.

Det delade produktionsresultatet innehåller varken raden från juni eller Ensure-raden.
Att hela review-skriptet har körts och committats mot denna databas med historiken
bevarad stöds därför inte av resultatet. Om bara ett ALTER-utdrag har körts separat
skulle det kunna förklara kolumnerna utan historikrad, men det finns inget
körningsbevis för det i de granskade filerna. Den aktuella deployen är dessutom från
`main` vid `cbe8192`; Ensure-migreringen ingår inte i den releasebasen.

### Testdataradering förklarar inte detta fynd

Befintlig `OrderRepository.DeleteAsync` tar bort ordern och sparar via EF, utan att
röra migrationshistorik. Den historiska migreringen
`20261004190600_RemoveUnpaidStripeDrafts` raderar endast matchande Orders-rader;
CartItems tas via FK-cascade. Ingen av dessa operationer tar bort migrationsrader
eller tabeller. I granskad Git-historik hittades ingen direkt kod som raderar denna
migrationshistorikrad. Det finns inget belägg för att användarens testdataradering
orsakade att den saknas.

### Slutsats och fortsatt läsande spårning

Den uteblivna EF-registreringen förklarar varför en normal EF-körning från den
committade koden inte skulle skapa historikraden för migreringen från juni. Det exakta
ursprunget för de fysiska kolumnerna är däremot inte bevisat av Git. Tidigare manuell
DDL eller annan databas-/releaseväg är möjliga förklaringar, inte fastställda fakta.
Originalmigreringen innehåller backfill, medan Ensure-skriptet inte gör det; nuvarande
anonyma data visar inget kvarstående backfill-behov för ReceiptSentAt, men daterar
inte skapandet och bevisar ingen historisk körning.

Nästa läsande steg, om full körningsproveniens behövs, är tidigare operatörsanteckningar,
SQL Editor-historik eller bevarade databas-/deployloggar med endast relevant DDL och
tidsmetadata. Läs inte kundresultat eller hemligheter ur sådana loggar. Om loggarna
inte finns går exakta aktören/tidpunkten inte att fastställa från Git ensam.

### Korrigering av preflight efter utredningen

`docs/order-notifications-preflight.sql` är nu korrigerad. Den har nio EF-upptäckta
historiska migreringar, två separat klassade äldre metadatafall och ett eget avsnitt
för den nya release-migreringen. Den kräver inte historikrader för de oregistrerade
klasserna och tar inte upp dem som väntande migreringar. Den kontrollerar även elva
befintliga kolumndefinitioner och kombinationen av ny kolumn/historikrad; okända
historikrader och felaktiga definitioner ska granskas, inte korrigeras automatiskt.

Lokal kontroll verifierade listan mot EF:s faktiska offline-utdata, read-only-
statementtyper, rapportstruktur och förväntade kolumndefinitioner. Ingen lokal
PostgreSQL-motor kördes för test; den färdiga SQL:en har därefter körts framgångsrikt
av operatören i produktion med `transaction_read_only=on`. Kontrollen ger en
schema-/historikobservation, inte ett automatiskt klartecken för release.

Verifierad preflightfil SHA256:
`241206e464c2b07317fc74a749ac8e82b5280a790bfffe22c9c6fbfba526e93b`.
JSON-resultatet visar `missing=[]`, alla elva definitioner `matches` och
`not_applied_column_absent` för den nya migreringen. Detta förändrar inte
backupkraven eller kravet på separat godkännande för produktionsändringar.

## Befintlig migrationsrutin och deployrutin

Koden registrerar EF Core med Npgsql och anslutningen `DefaultConnection` i
`DependencyInjection.cs`. Databasen är PostgreSQL. README:s äldre beskrivning av SQL
Server ska inte användas för detta arbete. Migreringar finns i Infrastructure och
körs separat från applikationen. Varken `Program.cs` eller deployflödet kör migrering
automatiskt. Befintliga migreringar med en fristående migrationsklass och uppdaterad
snapshot är mönstret för den nya kolumnen.

`.github/workflows/main_maison-calliard-be.yml` triggas av push till `main` och av
`workflow_dispatch`. Flödet återställer paket, bygger och testar i Release med .NET 9,
publicerar och laddar upp artefakten `dotnet-app`, och deployar sedan direkt till
App Service `maison-calliard-be` via miljön `Production`. Ingen slot anges. Utgå inte
från att ett godkännandestopp eller slot finns: det måste kontrolleras i GitHub/Azure.
Ingen workflowändring föreslås i denna release.

**Kolumnen måste finnas före push/merge till main eller manuell workflowstart**, eftersom
befintligt flöde annars kan starta den nya backendkoden direkt. Migreringen är
bakåtkompatibel med nuvarande kod: en ny nullable kolumn utan default eller backfill.

## Migrations SQL för granskning

Filen [StripeCardPaymentVerifiedAt-review.sql](../StripeCardPaymentVerifiedAt-review.sql)
är EF-genererad från endast den senaste befintliga migreringen till den nya:

```powershell
dotnet ef migrations script 20261004220000_AddOrderArchivedAt 20261202120000_AddStripeCardPaymentVerifiedAt --project src/MaisonCalliard.Infrastructure --startup-project src/MaisonCalliard.Api --no-build --output StripeCardPaymentVerifiedAt-review.sql
```

Kommandot genererar SQL och kör ingen migrering. Koden måste vara byggd från granskad
revision innan `--no-build` används. Här användes EF CLI 9.0.6 och EF-runtime 9.0.23;
verktyget varnar för versionsskillnaden. Ingen verktygsuppgradering ingår. SQL kan
ändras om verktyg eller beroenden ändras och ska då granskas och hashkontrolleras igen.

Efter EF-generering har endast den extra tomraden vid filslut tagits bort för git diff --check. SQL-operationerna är oförändrade. SQL består av en transaktion med exakt:

- `ALTER TABLE "Orders" ADD "StripeCardPaymentVerifiedAt" timestamp with time zone`.
- En `INSERT` i `__EFMigrationsHistory` för `20261202120000_AddStripeCardPaymentVerifiedAt`
  med ProductVersion `9.0.23`.
- `START TRANSACTION` och `COMMIT`.

Kolumnen är nullable utan default, index eller constraint. Befintliga rader får NULL;
inga ordervärden, orderstatusar eller utskickstidsstämplar skrivs om. Det finns ingen
`UPDATE`, `DELETE`, `DROP`, backfill eller annan tabelländring i filen. Historikraden
är nödvändig EF-bokföring och läggs till atomärt med kolumnen. Skriptet är **inte
idempotent** och får inte köras om när kolumnen/historikraden redan finns.

SHA256 för den granskade filen:
`B57C8F54BABB5A807891E15AE23D72BF0616BCB77DCEF9E75D02BFBE81486589`.
Kontrollera med `Get-FileHash -Algorithm SHA256 StripeCardPaymentVerifiedAt-review.sql`.
Om Git eller filöverföring ändrar radslut måste den överförda filen jämföras på nytt;
hashvärdet gäller filens bytes, inte bara SQL-innehållet.

EF-modellen och snapshot har kontrollerats utan databasanslutning. Ett lokalt test
genererar även PostgreSQL-skriptet. Detta ersätter inte en restore- och
migreringsrepetition mot en separat återställd databas före produktionsgodkännande.
[PostgreSQL beskriver att nya kolumner utan default får NULL](https://www.postgresql.org/docs/18/ddl-alter.html).

## Kontroll av Azure och databas utan hemligheter

Fyll före godkännandet i subscription-ID, tenant-ID, resource group, App Service
resource-ID, produktionsslot, databasleverantör/projekt, server/host, databasnamn och
schema. Dokumentera även aktuell deployad commit, tidigare fungerande workflow-run och
återställningsartefaktens identitet. Liveutfallet för denna preflight står ovan.
Förnya kontrollerna inför själva releasen; appnamnet räcker inte ensamt för att
identifiera miljön.

Följande är mallar för upprepad **läsande** kontroll inför release. Utfallet för
kontrollerna i detta uppdrag står ovan. Använd explicit subscription så att en annan
inloggad prenumeration inte väljs av misstag:

```powershell
$releaseSubscription = '<bekräftat subscription-ID>'
$releaseResourceGroup = '<bekräftad resource group>'
az account show --subscription $releaseSubscription --query "{subscription:id,tenant:tenantId,name:name}" --output json
az webapp show --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "{id:id,name:name,state:state,host:defaultHostName,kind:kind}" --output json
az webapp deployment slot list --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "[].{id:id,name:name,state:state}" --output json
```

Det granskade workflowet riktar sig mot produktionsappen utan `--slot`. Om faktisk
deploy ska gå via en slot måste den planen och dess slotbundna inställningar granskas
separat innan något ändras. Jämför GitHubs `Production`-miljö och inloggningens
subscription med det bekräftade Azure-resurs-ID:t.

Inventera först alla inställningsnamn utan värden, eftersom .NET-konfigurationen
är skiftlägesokänslig och ett override kan vara skrivet med annan casing. Sök i
namnlistan utan hänsyn till stora/små bokstäver efter de angivna override-namnen
samt kolon/dubbla understreck. Följande värdefilter visar endast standardstavningen;
om en annan stavning hittas ska just den ofarliga mejlinställningen granskas separat.
Visa aldrig hela värdelistan för att hitta ett override.

Visa därefter endast en uttrycklig lista med icke-hemliga mejlinställningar:

```powershell
az webapp config appsettings list --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "[].{name:name,slotSetting:slotSetting}" --output json
az webapp config appsettings list --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "[?name=='ORDER_NOTIFICATION_EMAIL'||name=='OrderNotificationEmail'||name=='Receipt__OrderNotificationEmail'||name=='Receipt:OrderNotificationEmail'||name=='Receipt__FromEmail'||name=='Resend__Enabled'].{name:name,value:value,slotSetting:slotSetting}" --output json
az webapp config appsettings list --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "[?name=='Resend__ApiKey'||name=='ConnectionStrings__DefaultConnection'||name=='ConnectionStrings:DefaultConnection'].{name:name,slotSetting:slotSetting}" --output json
az webapp config connection-string list --subscription $releaseSubscription --resource-group $releaseResourceGroup --name maison-calliard-be --query "[].{name:name,type:type,slotSetting:slotSetting}" --output json
```

Skriv inte ut alla App Settings eller anslutningssträngar. Använd inte `--debug`,
publiceringsprofiler eller oskyddad loggning/transkribering. Nyckeln ska finnas kvar;
kontrollera att referensen kan lösas och värdet är konfigurerat i en betrodd operatörsvy
utan att kopiera värdet. Namnlistan ovan bevisar bara att en inställning finns.
Kontrollera motsvarande konfigurationsnamn för `Stripe:Locations:Molndal` och
`Stripe:Locations:Jarntorget` utan att skriva ut nycklar eller webhookhemligheter.
Koden kan falla tillbaka till globala Stripe-inställningar; verifiera vilken källa
som faktiskt används för respektive plats, rätt Stripe-konto och live/testläge.

Databasens anslutningsuppgifter hämtas via befintlig skyddad operatörsanslutning eller
hemlighetsförvaltare. Läs endast host och databasnamn ur den effektivt använda
`DefaultConnection`, exempelvis med `NpgsqlConnectionStringBuilder` i minnet. Logga
aldrig hela strängen eller lösenordet. Kontrollera även App Services separata
Connection strings och eventuella Key Vault-referenser. Följ den upplösta källan;
dra inte slutsatsen att databasen är en Azure SQL-resurs bara för att API:t kör i Azure.

Anslut till samma PostgreSQL-mål med en skyddad profil och kör senare den läsande
[order-notifications-preflight.sql](order-notifications-preflight.sql). Den visar
identifiering, migrationshistorik, kolumndefinition och anonyma kontrollsummor för
orderantal, belopp och utskickstidsstämplar. Ingen kundadress eller nyckel visas.
Jämför databasidentiteten med leverantörens bekräftade databas/projekt; en poolers
server-IP behöver inte vara samma adress som den publika hosten.

Före migrering ska `discovered_historical.missing` vara tom, alla poster i
`required_column_definitions` ha `definition_status=matches` och inga historikrader
ha `unclassified_review_required`. `legacy_metadata_only` är endast information om
äldre oregistrerade klasser och kräver inga nya historikrader. Före första tillämpning
ska `new_release.state` vara `not_applied_column_absent`; den nya migreringen ingår
inte i antalet historiska basmigreringar. Rapportens scope ger inget releasegodkännande.

**Stoppa vid ej förklarad avvikelse**: exempelvis autentiseringsmigreringar från en
annan branch kräver avstämning av releasebasen, inte körning av äldre migreringar eller
radering av historik. Basen innehåller också äldre datarensning som inte får följa med
av misstag. Använd inte ett skript från migration 0 eller en generell `database update`
som kan tillämpa andra väntande migreringar.

Om både nya kolumnen och historikraden redan finns: kontrollera typ, NULL-tillåtelse
och default och hoppa över migreringen. Finns bara en av dem, fel typ/default eller
annan schemaägare/search_path: stoppa och utred schemaavvikelsen. Gissa inte att det
är säkert att köra igen eller att markera migreringen som tillämpad.

## Exakt releaseordning efter godkännande

1. **Fastställ mål och återställningspaket.** Bekräfta identiteter och historik enligt
   ovan, granskad releasecommit och allowlist. Kontrollera senaste fungerande backend-
   artefakt, dess checksumma och att den fortfarande går att deploya. Spara relevanta
   tidigare icke-hemliga inställningar och referenser/slotbindning till hemligheter
   i skyddad driftförvaring, inte i repot. Kontrollera miljöskydd i GitHub. Starta inte
   workflow och pusha/merga inte till main ännu.
2. **Spärra inkommande beställningar och webhooks under fönstret.** Använd en i förväg
   bekräftad underhålls-/åtkomstspärr som förblir aktiv över deploy och konfigurations-
   omstarter. Låt pågående skrivningar avslutas. Säkerställ att spärrade webhooks får
   ett icke-2xx-svar, aldrig en underhållssida med `200`. Inga nya betalningar ska
   initieras under fönstret. App Service kan starta den nya koden vid deploy; enbart
   ett tillfälligt appstopp är därför inte ett tillräckligt trafikskydd. Metoden och
   operatörsåtkomsten för läsande kontroller måste vara bestämda före releasen.
3. **Ta och verifiera backup.** Följ det separat godkända alternativet i
   [backup och Production-planen](order-notifications-backup-and-environment-review.md).
   Bekräfta exakt omfattning, återställningspunkt, retention och åtkomst. Den nuvarande
   Free-planen ger ingen tillgänglig leverantörsbackup att utgå från. En avgränsad
   applikationsdump får inte beskrivas som en komplett Supabase-/Storage-backup.
   Där rutinen använder PostgreSQL-verktyg: `pg_dump --format=custom` via en skyddad anslutningsprofil
   till krypterad lagring utanför repot. Kontrollera att dumpen är läsbar med
   `pg_restore --list` och gör en provåterställning till en separat isolerad databas
   med `--exit-on-error`. Kör ingen applikation med Resend/Stripe aktiverade mot kopian.
   En fillista ensam verifierar inte återställbarhet. Notera backuptid och anonymiserade
   kontrolltotaler efter att skrivningar upphört. Ta aldrig en backup som kan hamna i git.
4. **Repetera migreringen på den återställda kopian och godkänn SQL.** Kontrollera samma
   historik före, kör endast granskningsfilen och kontrollera historik, typ och NULL-
   tillåtelse efteråt. Jämför befintliga kolumners data mot kopian före ändringen;
   kontrolltotalerna är ett komplement till jämförelsen. Bekräfta att gamla backend-
   artefakten fungerar mot det utökade schemat utan externa utskick.
5. **Migrera produktionsdatabasen separat.** Kontrollera målet och migrationsstatus igen
   direkt före körning. Bekräfta SQL-filens hash och `public` som avsett schema. Använd
   en klient som stoppar på första fel, en kort låstimeout och en överenskommen
   statement-timeout. `ALTER TABLE` kan behöva ett exklusivt lås; vid timeout avbryts
   försöket i stället för att lämnas väntande. Filens transaktion ska behållas.
6. **Verifiera schemat innan nya koden tillåts starta.** Kör preflight igen. Kolumnen ska
   vara `timestamp with time zone`, nullable, utan default, och historikraden ska finnas.
   Samtliga befintliga order ska fortfarande ha NULL i den nya kolumnen direkt efter
   migrering. Orderantal, belopp och befintliga utskickstidsstämplar ska vara oförändrade
   medan skrivningar är spärrade. Misslyckad kontroll innebär att deploy stoppas.
7. **Backenddeploy via befintligt workflow.** Först nu får den godkända committen nå
   main och utlösa workflowet, alternativt väljas vid en separat godkänd manuell körning.
   Kontrollera checkout-ref/SHA, Release-build, tester, artefakt och målapp i körningen.
   Kör inte både en onödig manuell release och pushutlöst release. Trafikspärren ligger
   kvar och inga funktionella betalnings-/mejltester körs ännu.
8. **Ändra mottagarkonfigurationen på rätt app.** Sätt den nya listan och behåll
   avsändaren enligt nästa avsnitt. Ta bort högre prioriterade overrides i samma
   kontrollerade ändringsomgång. Behåll API-nyckeln och nuvarande Stripe-inställningar.
   App Settings kan starta om appen; vänta på omstart och kontrollera rätt artefakt och
   att inga schemafel uppstår innan trafikspärren släpps.
9. **Läsande rökkontroll och trafiköppning.** Kontrollera ett känt läsande API-anrop och
   uppstart/loggar utan kunddata eller hemligheter. Kontrollera konfigurationen med
   filtrerad utdata igen. Öppna trafiken när app, schema och inställningar stämmer.
   Kontrollera att uppskjutna Stripe-webhooks återkommer; fel som hunnit lämna
   återförsöksfönstret behöver återlevereras manuellt efter separat godkännande.
10. **Verifiera för båda platserna.** Följ matrisen nedan i godkänd testmiljö först.
    Produktionsbetalningar, verkliga mottagare och återspelning av produktionshändelser
    kräver separat uttryckligt godkännande. Avsluta med dokumenterade resultat och
    övervakning av kvarstående `503` och verifierade order med saknade utskick.

Exempel för en senare godkänd SQL-körning med befintlig, skyddad libpq-serviceprofil
(denna mall har inte körts och serviceprofilen är inte skapad här):

```powershell
psql -X --set=ON_ERROR_STOP=1 --dbname="service=maison-caillard-prod-approved" --command="SET search_path=public,pg_catalog; SET lock_timeout='5s'; SET statement_timeout='60s';" --file=StripeCardPaymentVerifiedAt-review.sql
```

Timeoutvärdena ska godkännas för miljön. Anslutningsprofil/lösenordsfil ska vara
åtkomstskyddad och ligga utanför repot. Kör inte med lösenord/URI på kommandoraden.
[PostgreSQLs ALTER TABLE](https://www.postgresql.org/docs/18/sql-altertable.html),
[pg_dump](https://www.postgresql.org/docs/18/app-pgdump.html) och
[pg_restore](https://www.postgresql.org/docs/18/app-pgrestore.html) beskriver låsning,
backupformat och återställning.

Efter migreringen, innan nya koden och ordertrafiken startas, kan följande läsande
kontroll köras i samma bekräftade databas. Resultatet `verified_rows` ska då vara 0:

```sql
SELECT count(*) AS orders_count,
       count("StripeCardPaymentVerifiedAt") AS verified_rows
FROM public."Orders";
```

Efter trafiköppning kan kvarstående utskick följas utan att visa kunduppgifter:

```sql
SELECT "Location", count(*) AS pending_orders
FROM public."Orders"
WHERE "StripeCardPaymentVerifiedAt" IS NOT NULL
  AND (("CustomerEmailSentAt" IS NULL AND "ReceiptSentAt" IS NULL)
       OR "InternalNotificationSentAt" IS NULL)
GROUP BY "Location";
```

## Mottagare och overrides efter deploy

```text
Receipt__OrderNotificationEmail=info@maisoncaillard.com,vincent.caillard@outlook.com
Receipt__FromEmail=info@maisoncaillard.com
Resend__Enabled=true
```

Behåll befintlig `Resend__ApiKey`. Ersätt det gamla Hotmail-värdet i
`Receipt__OrderNotificationEmail`. Ta bort `ORDER_NOTIFICATION_EMAIL` och
rotinställningen `OrderNotificationEmail`; dessa har högre prioritet. Kontrollera
även kolonvarianten `Receipt:OrderNotificationEmail`, slotbundna värden, Key Vault-
referenser och andra tillförda konfigurationskällor. Ha en entydig Receipt-inställning.
Prioritet i koden är `ORDER_NOTIFICATION_EMAIL`, `OrderNotificationEmail`,
`Receipt:OrderNotificationEmail`, därefter bundet optionsvärde. Första icke-tomma värdet
vinner, även om listan är ogiltig. `ORDER_REQUEST_*` gäller Gallery och ingår inte.
[Azure dokumenterar omstart vid App Settings-ändring](https://learn.microsoft.com/en-us/azure/app-service/configure-common).

## Återställning vid fel

| Felpunkt | Åtgärd |
| --- | --- |
| Fel före migrering | Behåll gammal kod och konfiguration. Avbryt releasen. Öppna trafik först efter kontroll att inget ändrats. |
| SQL-fel eller låstimeout före commit | Stoppa klienten med `ON_ERROR_STOP`. Rulla tillbaka transaktionen om anslutningen är kvar, annars avslutas den utan commit. Kontrollera schema/historik läsande. Kör inte deploy. |
| Tappad anslutning med okänt commitresultat | Kontrollera kolumn och historik via ny läsande anslutning. Finns båda korrekt är migreringen klar; finns ingen är den inte tillämpad. Blandat tillstånd kräver utredning. Kör aldrig skriptet blint igen. |
| Migrering klar men deploy misslyckas | Behåll den extra nullable kolumnen och historikraden. Återställ föregående fungerande backendartefakt och relevanta tidigare inställningar. Gammal kod ska ha verifierats kompatibel på databaskopian. |
| Deploy klar men mottagare, mejl eller webhookflöde felar | Behåll/återinför trafikspärren, utred och återställ vid behov gammal artefakt och tidigare giltiga inställningar tillsammans. Gammal kod stödjer inte listan som en enda adress; lämna inte den nya listan med den gamla koden. |
| Faktisk dataskada | Stoppa skrivningar. Återställ backup/PITR till en separat databas, verifiera och planera kontrollerad övergång med avstämning mot Stripe. En hel databasrestore kan förlora senare order och måste godkännas separat. |

Normal rollback är **kod och konfiguration**, inte `Down()` på databasändringen.
Att ta bort kolumnen skulle radera verifieringsinformationen från nya betalningar.
Radera inte migrationshistoriken medan kolumnen behålls och kör inte en generell
nedmigrering. Backupåterställning är sista utväg, inte standardåtgärd för ett appfel.

Mejl som redan accepterats av Resend kan inte tas tillbaka genom rollback. Spara
order-ID, provider-ID och utfall i skyddat driftunderlag. Betalningarna finns kvar i
Stripe även om databasen återställs. Stäm av dessa innan händelser återlevereras;
undvik nya betalningar för att testa samma order och nollställ inte utskickstidsstämplar.

## Verifiering för Mölndal och Järntorget

Genomför varje rad separat för båda platserna. Kontrollera att platsens avsedda
Stripe-konto och webhookhemlighet används. Kodens platsnycklar är `Molndal` och
`Jarntorget`; den normaliserar ä/ö och väljer Järntorget när platsnamnet innehåller
`jarntorget`, annars Mölndal. Använd de verkliga platsvärdena och kontrollera utfallet,
inte ett godtyckligt testnamn. Mejlets avsändare och interna mottagarlista är gemensamma.

| Kontroll | Mölndal | Järntorget | Förväntat resultat |
| --- | --- | --- | --- |
| Serververifierad lyckad kortbetalning | Ej utförd | Ej utförd | Rätt order/belopp/valuta; verifieringsfält och PaidAt sätts; kvittonummer finns. |
| Kundmejl | Ej utförd | Ej utförd | Endast kundens adress i kundutskicket; befintlig kvittomall, rätt orderrader, belopp, moms och plats. |
| Interna mejl | Ej utförd | Ej utförd | Ett API-anrop med två separata to-element: info och Vincent, ingen kund i to/cc/bcc; samma relevanta orderinformation till båda. |
| Avsändare och leverans | Ej utförd | Ej utförd | Avsändare info@maisoncaillard.com; kontrollera API-acceptans och därefter leveranshändelse per intern adress och kundens adress samt inkorg/skräppost. |
| Svensk hämtningstid | Ej utförd | Ej utförd | UTC 2026-01-15 10:00 ger 11:00 svensk tid; UTC 2026-07-15 10:00 ger 12:00; UTC 2026-07-15 22:30 ger 2026-07-16 00:30. |
| Internt providerfel och återförsök | Ej utförd | Ej utförd | I isolerad testmiljö: simulera API-fel/nätverksfel. Webhook 503, internt fält tomt, accepterat kundkvitto sparat. Efter åtgärd och återleverans: 200, intern status satt, inget nytt kundkvitto. |
| Båda webhooktyperna | Ej utförd | Ej utförd | Kör återförsöksfallet för payment_intent.succeeded och checkout.session.completed om respektive flöde används; serververifiering ska ske före utskick. |
| Upprepade och samtidiga besked | Ej utförd | Ej utförd | Återspela samma event och webhook + confirm för samma order. Kontrollera accepterade utskick och stabil intern idempotensnyckel; inga nya betalningar. |
| Misslyckad eller obetald order | Ej utförd | Ej utförd | payment_failed, avbrutet/utgånget flöde och sparat utkast ger inga bekräftelseutskick eller verifieringstidsstämpel. |
| Manuell betalningsmarkering | Ej utförd | Ej utförd | Ingen Stripe-verifieringsstämpel och inga automatiska mejl. Kundomskick för overifierad order blockeras. |
| Historisk kortorder | Ej utförd | Ej utförd | Verifiering krävs på nytt före omskick; gamla utskickstidsstämplar bevaras och interna aviseringar skickas inte om enbart för att listan ändrats. |

Simulera inte providerfel genom att byta produktionsnyckel eller sabotera riktig
konfiguration. Gör sådana tester med befintliga lokala fakes eller i en separat
isolerad testmiljö. Verkliga mottagare eller Stripe testkort gör inte i sig testet
utskicksfritt. Efter senare godkännande måste båda interna inkorgarna kontrolleras
individuellt: `InternalNotificationSentAt` betyder endast att Resend accepterat det
gemensamma anropet, inte verifierad leverans till båda inkorgarna.

Stripes återförsök är tidsbegränsade. Efter återförsöksfönstret behövs manuell
återleverans. Resends interna idempotensnyckel skyddar samma payload i 24 timmar;
ändrad payload kan ge konflikt. Krasch efter API-acceptans men före sparad status och
kundmejlets befintliga samtidighetsfönster innebär att exakt ett utskick inte garanteras.
Se [befintliga begränsningar](azure-resend-settings.md) och
[Stripes webhookdokumentation](https://docs.stripe.com/webhooks).

## Filer som ingår och filer som utesluts

[order-notifications-release-files.txt](order-notifications-release-files.txt) är den
exakta allowlisten för hela ändringen, inklusive implementation, tester och detta
underlag. Läs diffen för dessa filer före eventuell staging. Använd inte `git add .`
eller `git add -A`. Inga filer är stagade eller committade som del av förberedelsen.

Uteslut `AddAdminAuth-review.sql`, `AddAdminPasswordChange-review.sql`,
`EnsureOrderEmailTimestampColumns-review.sql`, hela `scripts/` och `tests/dev_start/`.
Dessa befintliga lokala filer hör till annat arbete. Uteslut även bin/obj, lokala
konfigurationsfiler, anslutningsprofiler, backups och driftloggar. Workflowfilen och
autentiseringskod ingår inte som ändringar i denna release.

Före release ska aktuell main och faktiskt deployad revision jämföras med basen.
Om main eller produktion innehåller ytterligare funktioner måste ändringen integreras
och testas mot rätt releasebas; deploya inte en äldre main-bas som råkar ta bort dem.
Nytt godkännande gäller den slutligt granskade committen, SQL-filen och miljön.
