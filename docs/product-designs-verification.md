# Verifiering av produktdesigner – 6 december 2026

## Uppföljning: lokal utvecklingsdatabas och registrerad mejlreparation

Efter den ursprungliga verifieringen nedan infördes
`20261206124303_EnsureOrderEmailTimestampColumns`. Den reparerar de historiskt
saknade kolumnerna utan att skriva över befintliga utskickstidsstämplar.
Regressionstestet har körts om: **19 kontroller godkända**, inklusive saknade
och delvis befintliga kolumner samt backfill från ReceiptSentAt. Enhetstester:
**164 godkända**. Se [lokal databas och start](local-database.md) för den
beständiga utvecklingsdatabasen och verifierat HTTP 200 på localhost:5089.
Den tidigare körningens resultat och avgränsningar dokumenteras nedan.

## Databasmigrering

Verifierad mot en ny, tillfällig PostgreSQL 16 Alpine-container. Databasporten
exponerades enbart på 127.0.0.1. Inga produktionsdata eller anslutningsuppgifter
användes.

EF-genererad idempotent SQL för `20261206114035_AddProductDesigns` tillämpades:

- På historisk releasebas med en äldre produkt, betald order och orderrad.
- En andra gång på samma databas utan duplicerad migrationshistorik.
- På en separat databas utan produkt-/orderdata, efter historiska migrationer.

Äldre orderrad behöll namn och pris; designfälten blev null.

### Befintlig migrationsavvikelse

Enbart de historiska migrationer som EF upptäcker skapar inte kolumnerna
`Orders.ReceiptSentAt`, `CustomerEmailSentAt` och `InternalNotificationSentAt`.
Detta bekräftades genom information_schema efter att den historiska basen
tillämpats i testcontainern. De två äldre migrationsklasserna för mejltidsstämplar
saknar EF-registreringsattribut, vilket också dokumenterats i tidigare
order-notifications-granskning.

För HTTP-testernas databas lades de tre nullable kolumnerna uttryckligen till
som testfixture innan designmigreringen kördes. Den nya designmigreringen
modifierades inte för att dölja avvikelsen. Därför bevisar testet att
designmigreringen fungerar på en komplett releasebas, men inte att hela den
historiska migrationskedjan ensam skapar ett komplett schema för en ny miljö.

Före driftsättning måste målmiljöns faktiska schema och migrationshistorik
kontrolleras. Om kolumnerna saknas krävs en separat granskad schemaåtgärd.
Verifieringen har inte läst eller ändrat målmiljön.

## HTTP-API

API:t kördes i separat miljö `DesignVerification` med tillfällig content root,
lokal JWT-testnyckel, lokal bildlagring och explicit testdatabasanslutning.
Resend var avstängt; Stripe och Supabase användes inte.

Verifierat via riktiga HTTP-anrop, EF och PostgreSQL:

- Äldre order kan hämtas och äldre produkt beställas utan design.
- Designadministration kräver autentisering; saknad skapandebild ger 400.
- En tillgänglig design väljs automatiskt och sparas på orderraden.
- Flera designer utan val, okänt ID, fel produkt, inaktiv design och dubbla
  cartId avvisas med 400.
- Två designer med samma produkt/storlek sparas som två rader och finns kvar
  vid separat hämtning. Priset hämtas från servern trots manipulerad indata.
- Namn- och bildbyte behåller design-ID men ger ny bildversion.
- Alla designer inaktiva blockerar beställning och ger canOrder=false.
- Historiska ordernamn och bild-URL:er påverkas inte av katalogredigering.
- Historisk bild kan fortfarande hämtas efter bildbyte och produktborttagning.
- Adminändring med utelämnat designId bevarar historiska rader även när
  katalogposterna inaktiverats eller raderats.
- Den gemensamma orderlistan visar betald äldre order och utesluter obetald
  designorder enligt aktuell main-logik.

Resultat: **16 grupperade kontroller godkända**, exitkod 0.
API-processen stoppades och den tillfälliga containern togs bort efter körningen.
Ingen applikationskod behövde ändras under denna verifiering.

## Återkörning

Från repositoryroten i PowerShell 7, med Docker igång och postgres:16-alpine
lokalt tillgänglig:

```powershell
dotnet build src/MaisonCalliard.Api/MaisonCalliard.Api.csproj --no-restore -m:1
pwsh -NoProfile -File scripts/verify-product-designs.ps1
```

Skriptet genererar SQL med dotnet-ef, använder en unik container per körning och
stoppar API/container i finally. Loggar, SQL och testbilder lämnas i den
tillfälliga katalog vars sökväg skrivs ut. Alla nycklar och lösenord som skriptet
skapar är avsedda enbart för den tillfälliga lokala testmiljön.

Byggningen lyckades med befintliga ImageSharp-varningar. EF CLI 9.0.6 varnar
också för att runtime 9.0.23 är nyare. Föregående enhetstestkörning hade 163
godkända tester; den upprepades inte eftersom bara verifieringsskript och
dokumentation ändrades i detta steg.

## Återstående verifiering

- Frontendens designadministration, val, varukorg, ordervy och köksutskrift.
- Stripe-testköp och mejlleverans via Resend, inklusive omskick.
- Målmiljöns faktiska databasschema och migrationshistorik före utrullning.
- Ett godkänt lokalt API-test är inte en produktionsdriftsättning.
