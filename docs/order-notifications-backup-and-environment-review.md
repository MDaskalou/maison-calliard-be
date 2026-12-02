# Backup och byte till Production för orderaviseringar

Granskningsförslag för `codex/order-notifications-multiple-recipients`, 2 december
2026. Detta är inte ett godkännande att skapa backup/kopia, installera verktyg,
aktivera betaltjänster, migrera, byta miljövärde, starta om eller deploya. Målappen är
`maison-calliard-be`; Supabase-projektet är `frcoybsquqfwnyofumsg`.

## Senare avgränsning för genomförande

Operatören har efter denna plan begärt en avgränsad release med skyddad logisk
backup och kontroll av integritet/innehållsförteckning, men utan att detta beskrivs
som en genomförd provåterställning. Production-bytet och bredare förbättringar
skjuts upp. För denna release gäller den senare avgränsningen i deployunderlaget;
förslaget om isolerad provåterställning nedan ligger kvar som separat arbete.

Strikt TLS-handshake till den konfigurerade poolerhosten har nu lyckats med det
av operatören hämtade offentliga CA-certifikatet, utan sänkt validering. CA-filens
SHA256 är `700723581420dd1ac98fd7e9ac529f0ef210eadcaf87fc868a3ad7d114c2f3b7`.
En certifikatvaliderad, autentiserad Npgsql-session har därefter läst enbart metadata
med read_only=on. Den visar åtta public-tabeller med SELECT-behörighet och RLS på,
men inte tvingad; källrollen kan kringgå RLS. Inga korsschematiska FK, egna triggers
eller public-sekvenser hittades i den kontrollen. Backupen ska stoppa vid RLS-/dumpfel,
inte exportera en tyst filtrerad delmängd.

User Secrets-koden och den aktuella app-processens Development-miljö är bekräftade.
Appens APPDATA är `C:\local\AppData`; inget DOTNET_ENVIRONMENT eller fallback-dir
hittades. SCM:s HEAD mot motsvarande secrets.json gav 404, men detta bevisar inte
avsaknad i appen: `WEBSITE_DISABLE_SCM_SEPARATION` är inte satt och den temporära
lagringen för app och SCM är separerad. Ingen separation har ändrats och ingen
minnesdump, debuggeranslutning eller ny diagnostikkod har använts. Filförekomst och
alla vinnande User Secrets-värden är därför inte säkert fastställda. Ett miljöbyte
är fortsatt separat och inte godkänt.

Förekomst av 18 kända driftinställningar kontrollerades i den verkliga app-processens
miljö utan att visa värden: databas, Logto Endpoint/Audience, App BaseUrl, CORS-CSV,
Resend, Receipt/override, Supabase Storage samt globala/platsbundna Stripe-värden.
Samtliga var icke-tomma. Dessa miljövariabler har högre konfigurationsprioritet än
User Secrets, så de försvinner inte enbart genom ett senare miljöbyte. Detta bevisar
inte att ytterligare, okända lägre prioriterade inställningar är irrelevanta.

## Verifierade fakta och återstående kontroller

| Kontroll | Verifierat resultat och evidens |
| --- | --- |
| Supabase-plan | Free, bekräftat av operatören i Billing/Subscription |
| Backup och PITR i dashboard | Inga tillgängliga återställningspunkter; sidan visar betalalternativ enligt operatören |
| Retention och senaste punkt | Ingen tillgänglig retention eller senaste återställningspunkt har kunnat identifieras på den nuvarande planen |
| Behörighet | Operatören är Owner enligt kontroll i Team/Members; en faktisk restore har inte provats |
| Tidigare provåterställning och repetition | Okänd enligt operatören; inget dokumenterat godkänt resultat finns i detta underlag |
| Databas | `postgres`, schema `public`, PostgreSQL 17.6; 12 831 891 byte enligt read-only-preflight. Detta är inte dumpens storlek. |
| EF-bas och schema | Alla 9 upptäckta basmigreringar finns; alla 11 kontrollerade befintliga kolumndefinitioner matchar |
| Ny migrering | `20261202120000_AddStripeCardPaymentVerifiedAt` är `not_applied_column_absent`; ingen historikrad eller ny kolumn finns |
| Lokal verktygsberedskap | EF:s offline-listning fungerar. PostgreSQL-klientverktyg hittades inte; Docker-klient finns men dess motor är inte tillgänglig. Inget har installerats eller startats. |
| Säker direktanslutning | Tidigare VerifyFull-försök misslyckades vid certifikatvalidering. Detta måste lösas med betrodd CA/korrekt host innan en CLI-dump används. TLS ska inte försvagas. |

Plan- och rolluppgifterna ovan bygger på operatörens kontroll i rätt projekt,
inte på direkt åtkomst till Supabases Management API. Preflightens JSON från samma
projekt visar `transaction_read_only=on`. Kontrollerna säger inget om en säker,
återställbar backupfil: någon sådan har inte skapats eller provats här.

Supabases dokumentation anger dagliga backups med 7 dagars retention för Pro,
14 för Team och upp till 30 för Enterprise. Free-projekt hänvisas till egna exporter.
Databasbackup omfattar inte Storage-objektens faktiska filer. En produktionsrestore
på befintligt projekt innebär avbrott och kan förlora senare databasändringar.
[Database Backups](https://supabase.com/docs/guides/platform/backups).

Owner har återställningsbehörighet enligt rollmatrisen; planens tillgängliga funktioner
måste också finnas. Även Administrator och Developer kan återställa backups enligt
matrisen, medan Read-Only inte kan det. En SQL-roll och en dashboardroll är olika
behörigheter. [Supabase Access Control](https://supabase.com/docs/guides/platform/access-control).

## Förslag A för backup och isolerad repetition

Det minsta nästa beslutet är en skyddad logisk backup av applikationens data och en
provåterställning till en PostgreSQL 17-instans helt utan extern nätverksåtkomst.
Det kräver inte i sig en uppgradering av Supabase-planen. Välj inte ett publikt
Supabase-klonprojekt som standard för denna repetition, eftersom nätisoleringen ska
vara kontrollerbar före återläsning av data, funktioner eller schemalagda jobb.

### Beslut och förberedelser före genomförande

1. Godkänn operatör, körfönster, backupomfattning, lagringsplats, kryptering, tillåtna
   läsbehörigheter och budget för verktyg/isolering. Förslag: krypterad lagring utanför
   git, två åtkomstskyddade kopior, 30 dagars retention för releasens backup och
   borttagning av repetitionsdatabasen senast 48 timmar efter godkänt test. Dessa
   retentionstider är ett förslag, inte en befintlig policy.
2. Verifiera betrodd databas-CA och host. Använd PostgreSQL 17-kompatibla klientverktyg
   och en skyddad libpq-service-/lösenordsfil utanför repot. Inga lösenord eller URI:er
   i kommandorad, chatt eller körlogg. Skaffa inga nya produktionsbehörigheter utan
   beslut; identifiera befintlig godkänd läsidentitet och de rättigheter dumpen kräver.
3. Inventera backupens beroenden utan att skriva ut rader: tabeller, sekvenser,
   constraints, RLS-policyer, nödvändiga roller/extensioner och eventuell koppling till
   auth/storage. Ingen ska kalla enbart ett schema- eller public-utdrag för en komplett
   Supabase-projektbackup. Minimikravet för den här schemaändringen är återställbara
   applikationstabeller i public, sekvenser och EF-historik. Plattformskonfiguration,
   externa Logto-resurser och Storage-filer behöver en separat återställningsplan.
4. Förbered en separat isolerad maskin/nätverkszon med PostgreSQL 17. Blockera all
   extern utgående trafik och produktionsnät redan innan databaskopian återställs.
   Tillåt endast den avgränsade operatörsanslutningen till kopian. Kontrollera regler
   och avsaknad av extern rutt; verifiera inte spärren genom ett riktigt Stripe- eller
   Resend-anrop. Ingen Azure-app, frontend eller webhookdestination får peka på kopian.

### Backup och provåterställning efter separat godkännande

1. Ta en konsekvent logisk dump med godkänd profil och krypterad destination. Föredra
   ett återställningsbart custom-arkiv för det överenskomna applikationsomfånget.
   Om hela Supabase-databasen krävs ska leverantörens backup/restore-rutin följas och
   skyddade scheman, roller och beroenden hanteras uttryckligen. Logga bara målidentitet,
   start/sluttid, omfattning, verktygsversion, filstorlek och SHA256, aldrig innehållet.
2. Kontrollera arkivet med `pg_restore --list`. Återställ sedan till den isolerade
   instansen med stopp på första fel, utan produktionsägare/-lösenord och med en
   granskad roll-/extensionsmappning. Om beroenden saknas: avbryt och utred; ta inte
   bort constraints eller delar av dumpen för att få ett skenbart lyckat test.
3. Kör ingen backend eller annan worker mot kopian. Granska och avaktivera vid behov
   kopierade cron-jobb, databaswebhooks, pg_net/dblink eller andra utgående integrationer
   medan nätspärren ligger kvar. Kopian kan innehålla hemligheter i databasobjekt;
   inga sådana får skrivas ut eller användas. Använd nya lokala autentiseringsuppgifter.
4. Kör den korrigerade preflighten mot kopian. Bekräfta nio basmigreringar, rätt
   kolumndefinitioner, ny kolumn frånvarande och samma anonyma kontrolltotaler som
   backupens konsekventa källa. Förbered dessutom en lokal jämförelse av befintliga
   rader/kolumner inom det återställda materialet utan att skriva ut kunduppgifter.
5. Kontrollera gransknings-SQL:ens hash och kör **endast**
   `StripeCardPaymentVerifiedAt-review.sql` på kopian, med `public` som schema,
   `ON_ERROR_STOP`, kort låstimeout och den befintliga transaktionen. Kör inte en
   generell `database update` eller någon historisk migrering.
6. Kör preflight igen: ny historikrad och korrekt nullable timestamptz-kolumn ska
   finnas tillsammans. Den nya kolumnen ska vara NULL på samtliga återställda rader;
   alla befintliga data, belopp, timestamps, index och constraints ska vara oförändrade.
   Kontrollera att ytterligare en preflight är läsande och rapporterar samma status.
7. Mät återställnings- och migreringstid, dokumentera alla avvikelser och få testet
   granskat. Bevisa återställbarhet genom en lyckad faktisk restore; en dumpfil eller
   dess fillista ensam räcker inte. Ingen produktionsrestore ingår i denna repetition.

Om en separat appstart senare behövs ska den ha egen lokal konfiguration, tomma
Stripe- och webhooknycklar för både globala och platsbundna inställningar,
`Resend__Enabled=false`, inga produktions-Storage-/Logto-inloggningar och fortsatt
blockerad egress. Avstängd Resend ensam skyddar inte betalningsanrop eller databasjobb.
Grundförslaget kräver ingen appstart alls, vilket minimerar dessa risker.

En dump belastar källan med läs-I/O och lås som kan påverka samtidig DDL. Planera ett
lågtrafikfönster och övervaka utan att skriva ut kunddata. Den tar inte automatiskt
betalnings-/webhooktrafik ur drift. För den slutliga releasen behövs en ny verifierad
backup efter den godkända skrivspärren, så att senare order inte tappas bort vid en
återställning. Backupens snapshot-tidpunkt och faktisk uppmätt återställningstid ska
styra RPO/RTO; ingen återställningstid utlovas före provet.

[Supabases logiska backup/restore-rutin](https://supabase.com/docs/guides/platform/migrating-within-supabase/backup-restore)
är referens för komplett projektflytt. Förslaget ovan är en avgränsad applikations-
repetition; separat Storage-backup och plattformskonfiguration tillkommer vid full
sajtåterställning.

## Kostnader och alternativ som kräver beslut

Priser kontrollerade den 2 december 2026, i USD före eventuell skatt, växling och
ytterligare förbrukning. Detta är leverantörspriser, inte projektets faktiska faktura.

| Alternativ | Kostnad och påverkan | Beslut som återstår |
| --- | --- | --- |
| A: logisk export och isolerad lokal/privat restore | Ingen separat Supabase-backupavgift för själva manuella exporten. Arbete, krypterad lagring, befintlig maskinkapacitet/VM och eventuell egress tillkommer; faktisk kostnad ska fastställas före start. | Omfattning, miljö, verktyg, lagring, retention, operatör och körfönster. |
| Pro med daglig leverantörsbackup | Från 25 USD/månad för organisationen; 7 dagars daglig backup. Pro inkluderar compute-kredit för en Micro-instans; ytterligare projekt/compute kan debiteras. | Uppgradering, budget, ansvarig och kontroll att första lyckade återställningspunkt verkligen finns. |
| PITR som tillägg på betald plan | 7 dagar: 0,137 USD/timme, cirka 100 USD/månad; 14 dagar: 0,274, cirka 200; 28 dagar: 0,55, cirka 400. Plan och compute tillkommer. | Behov av finare RPO, retention och återkommande budget; ingen aktivering här. |
| Restore to a new Supabase project | Kräver betald plan och fysisk backup; kopian får separat resurskostnad. Extra Micro-projekt börjar enligt prislistan från 10 USD/månad, men klonens faktiska speglade compute/disk måste prissättas först. | Både kostnad och verifierad egressisolering före första start; inte standardvalet för vår repetition. |

PITR debiteras per påbörjad timme och täcks inte av Spend Cap. Ett dygn med 7-dagars
PITR motsvarar cirka 3,29 USD för enbart tillägget. Att köpa PITR nu skapar inte en
historisk återställningspunkt för tiden innan det aktiverades.
[Pro och compute-priser](https://supabase.com/pricing),
[PITR-priser och debitering](https://supabase.com/docs/guides/platform/manage-your-usage/point-in-time-recovery).

En Supabase-klon kan föra med sig roller, data och krypteringsnyckel; Storage-objekt
och flera projektinställningar följer inte med. Den är därför inte automatiskt en
ofarlig testmiljö eller en komplett sajtkopia.
[Restore to a new project](https://supabase.com/docs/guides/platform/clone-project).

## Hur Development påverkar de två versionerna

Deployad källa är `cbe8192`. Program.cs, Infrastructure/DependencyInjection.cs,
API-projektfilen och grundfilen appsettings.json är identiska i den föreslagna
releaseversionen. Följande slutsatser gäller därför båda; orderaviseringarnas nya
SQL-/mejlregler skapar ingen separat miljögren.

Färsk läsande Azure/SCM-kontroll visar `ASPNETCORE_ENVIRONMENT=Development`, ingen
`DOTNET_ENVIRONMENT`, inga miljööverlagringar i web.config och inget `--environment`
i dess startargument. Hostingmodellen är IIS inprocess. Båda Swagger-URL:erna
`/swagger/index.html` och `/swagger/v1/swagger.json` svarade 200 utan inloggning.
Inga fel provocerades och inga kundendpoints eller betalnings-/mejlendpoints anropades.

Appen använder `WebApplication.CreateBuilder`. I .NET 9 laddas ASPNETCORE-värden först,
DOTNET-värden kan överlagra dem och kommandorads-/explicit hostkonfiguration kan ha
högre prioritet. Nuvarande observerade miljö är Development; sätt inte motsägande
värden vid ett senare byte. Det räcker inte att ändra ett lägre prioriterat värde om
en högre källa finns.
[WebApplicationBuilder i .NET 9](https://github.com/dotnet/aspnetcore/blob/v9.0.0/src/DefaultBuilder/src/WebApplicationBuilder.cs),
[HostApplicationBuilder i .NET 9](https://github.com/dotnet/runtime/blob/v9.0.0/src/libraries/Microsoft.Extensions.Hosting/src/HostApplicationBuilder.cs).

| Område | Nuvarande Development | Vid Production med samma övriga effektiva konfiguration |
| --- | --- | --- |
| Ohanterade fel | Frameworkets utvecklarfelsida kan visa stacktrace och begärandedetaljer. Ingen avsiktlig felprovning har gjorts i produktion. | Den automatiska utvecklarfelsidan kopplas inte in. Koden har ingen generell egen UseExceptionHandler/ProblemDetails-handler; anta inte ett visst vänligt JSON-fel. |
| Explicit felinformation | Flera controller-catchblock skickar fortfarande ex.Message/detail i svar. | Dessa kodade svar finns kvar. Miljöbytet sanerar inte automatiskt explicit feltext. |
| Swagger | UseSwagger/UseSwaggerUI körs endast i IsDevelopment; publika 200-svar bekräftade. | Middlewaret registreras inte; dokumentationsadresserna ska inte längre fungera som Swagger. Det stänger inte själva API-rutterna. |
| Autentisering | JWT/Logto och rollkontroller styrs av konfiguration och Authorize, inte IsDevelopment. Azure har icke-tom Logto Endpoint/Audience. | Samma autentiseringsgren med oförändrade effektiva värden. Production aktiverar inget ytterligare behörighetskrav och ersätter inte Logto. |
| CORS | Explicit lista, AllowAnyHeader/Method, ingen AllowCredentials i den granskade koden. Ingen miljögren. | Samma lista, inklusive localhost om konfigurationen lämnas kvar. |
| Konfigurationsfiler | Grundfil plus eventuell Development-fil och User Secrets, därefter miljövariabler och argument. | Production-filen ersätter Development-filen och User Secrets läses inte som utvecklingskälla. Azure-värden finns kvar. |
| DI-validering | .NET 9:s standardvalidering av scopes/byggd DI-container är aktiv i Development. | Dessa standardvalideringar är inte automatiskt aktiva; miljöbyte är inte ett bevis på att appen fungerar bättre. |

[Utvecklarfelsida i frameworkets kod](https://github.com/dotnet/aspnetcore/blob/v9.0.0/src/DefaultBuilder/src/WebApplicationBuilder.cs)
och [standardkonfiguration/DI i .NET 9](https://github.com/dotnet/runtime/blob/v9.0.0/src/libraries/Microsoft.Extensions.Hosting/src/HostingHostBuilderExtensions.cs)
underbygger miljöskillnaderna; resten följer av projektets kod. Ett säkerhetstest ska
inte provocera exceptioner med riktiga produktionsuppgifter inom detta uppdrag.

### CORS och konfigurationsberoenden som måste bevaras eller beslutas separat

Azure har följande Cors__AllowedOriginsCsv:

```text
https://maisoncaillard.com,https://www.maisoncaillard.com,https://admin.maisoncaillard.com,https://maisoncalliard.netlify.app,http://localhost:5173,http://localhost:3000
```

Grundfilen innehåller dessutom localhost:3000 och localhost:5173 i Cors:AllowedOrigins.
GetAllowedOrigins slår ihop dessa källor och deduplicerar. Att bara ta bort localhost
ur Azure-CSV eller byta miljö tar därför inte bort dem ur den effektiva listan. Ingen
CORS-ändring har gjorts. En eventuell städning kräver separat granskning av både
Azure-värdet och filen samt bekräftade frontend-origins; den ingår inte automatiskt
i förslaget att byta miljö.

Både appsettings.Development.json och appsettings.Production.json saknas på den
faktiskt deployade platsen (404). Grundfilen innehåller Logto/Jwt-konfigurationsnycklar;
endast deras förekomst har kontrollerats, inga nyckelvärden har skrivits ut.
API-projektet har ett UserSecretsId. Förekomst och faktisk användning av en
secrets.json under den körande appidentiteten är **inte verifierad**. Ett byte får
inte godkännas innan det står klart att nödvändiga effektiva värden inte försvinner
när User Secrets slutar läsas. Inventera endast relevanta nyckelnamn, källor och
förekomst i en betrodd operatörssession; skriv aldrig ut hela secrets-filen.
[Standardkonfiguration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0).

## Föreslagen separat övergång till Production

Gör miljöbytet som en egen kontrollerad ändring med samma verifierade backendartefakt,
inte samtidigt som nya orderaviseringar, mottagarbyte eller CORS-städning. Då går det
att isolera eventuella konfigurationsproblem. Följande är en plan, inte utförda steg.

1. Slutför backup/restore-beredskap och granska User Secrets, konfigurationskällor och
   avsedda frontend-/Logto-inställningar. Dokumentera den nuvarande effektiva
   konfigurationen med maskerade hemligheter och bevarade skyddade referenser.
2. Repetera samma artefakts uppstart med Production i en isolerad miljö. Ingen
   backendstart mot produktionsdatabasen för test. Testa felhantering med syntetiska
   uppgifter och existerande fakes samt autentisering/CORS utan verkliga mejl eller
   betalningar. Fullt autentiseringstest kräver kontrollerad lokal/testidentitet;
   blockera fortfarande betalnings-/mejlegress.
3. Besluta om förväntat Swagger-bortfall och hur admin/drift ska använda dokumentation
   efteråt. En separat skyddad dokumentationslösning kräver eget beslut; lägg inte in
   ny middleware inom denna releaseförberedelse.
4. Efter nytt uttryckligt godkännande: använd överenskommen trafikspärr, säkerställ
   återställningsartefakten och kontrollera att DOTNET_ENVIRONMENT fortfarande saknas
   och att web.config/argument inte överlagrar miljön. Ändra endast
   ASPNETCORE_ENVIRONMENT till Production på exakt verifierad app, utan workflowstart.
   Azure-inställningen kan starta om appen; planera detta som driftpåverkan.
5. Verifiera uppstart och läsande endpoint som /api/settings/lead-time, Swagger-bortfall,
   avsedda CORS-svar och autentisering med syntetisk testidentitet/säkra testobjekt.
   Kör inga felprov eller betalnings-/mejlanrop med produktionsdata. Kontrollera båda
   platsernas effektiva konfiguration utan att initiera betalning eller skicka mejl.
6. Vid schema-/konfigurationsfel eller utebliven uppstart: behåll trafikspärren och
   återställ exakt tidigare miljövärde Development samt endast de värden som ändrades
   i denna separata åtgärd. Vänta på omstart och verifiera gammalt beteende. Byt inte
   databas, radera inga historikrader och ändra inga ordertidsstämplar. Återgång till
   Development återför även diagnostikexponeringen och är en tillfällig rollback,
   inte en säkerhetshärdning.
7. När miljöbytet är separat godkänt verifierat: fortsätt med orderreleasens ordning i
   deployunderlaget. Ny kolumn ska fortfarande finnas före ny backendkod. Kontrollera
   artefaktens giltighet och nya backupens återställningsbarhet igen före releasen.

## Beslut som ännu saknas

- Godkännande och budget för backupmetod, säker anslutning, verktyg, lagrings-/isolationsmiljö
  samt faktisk provåterställning och migrationsrepetition.
- Godkänd backupomfattning, retention och ansvarig operatör; inget leverantörstillägg
  ska aktiveras enbart för att det nämns här.
- Klarhet om User Secrets och konfigurationsberoenden vid Production.
- Separat beslut om Production-byte, förväntat driftavbrott och rollback, samt eventuell
  fristående CORS-/feltext-/Swagger-härdning som skulle kräva ytterligare ändringar.

Schema/historik-kontrollen är nu verifierad, men backupens återställbarhet och
Production-övergångens repetition är inte det. Inget klartecken för release ges.
