# Produktdesigner

## Regler och arkitektur

En produkt har noll eller flera `ProductDesign` med stabilt UUID, obligatoriskt
grundnamn och egen bild. `nameSe` och `nameEn` är frivilliga översättningar;
saknad översättning faller tillbaka till `name`. Backendens svenska mejl använder
`nameSe` om det finns, annars grundnamnet. Alla designer delar produktens
`priceOptions`, moms och storlekar.

| Katalogläge | Ny orderrad utan designId |
| --- | --- |
| Produkten saknar designer | Tillåten, designfälten blir null |
| Exakt en tillgänglig design | Backend väljer och sparar den automatiskt |
| Flera tillgängliga designer | 400, kunden måste välja |
| Designer finns men samtliga är inaktiva | 400, produkten kan inte beställas |

Angivet designId måste alltid tillhöra produkten och vara tillgängligt.
Produktens egen `isAvailable` måste också vara true. Validering sker när en ny
orderrad skapas eller ett katalogval ändras. Betalningsåteranrop gör ingen ny
katalogtolkning av en redan skapad order.

- Domain: `ProductDesign`, produktrelationen, repositorykontrakt och orderns
  historiska designfält. Inga EF-, HTTP- eller mejlberoenden.
- Application: `ProductDesignService`, design-DTO:er, ordervalidering och
  serverstyrda ögonblicksbilder. Samma tjänstemönster som befintlig produktlogik.
- Infrastructure: EF-konfiguration, migration, repositoryimplementationer,
  referensskyddad bildlagring, Stripe och mejlrendering.
- API: administratörsskyddade HTTP-endpoints som anropar Application.

## Produktrespons

`GET /api/products` behåller befintliga fält och kompletteras med:

```json
{
  "id": "11111111-1111-4111-8111-111111111111",
  "isAvailable": true,
  "canOrder": true,
  "designSelectionRequired": true,
  "priceOptions": [{ "label": "8 bitar", "price": 495 }],
  "designs": [
    {
      "id": "22222222-2222-4222-8222-222222222222",
      "name": "Design 1",
      "nameSe": null,
      "nameEn": "Design One",
      "imageUrl": "/uploads/design-1.webp",
      "imagePosition": "50% 50%",
      "isAvailable": true,
      "sortOrder": 0
    },
    {
      "id": "33333333-3333-4333-8333-333333333333",
      "name": "Design 2",
      "nameSe": null,
      "nameEn": null,
      "imageUrl": "/uploads/design-2.webp",
      "imagePosition": "50% 50%",
      "isAvailable": true,
      "sortOrder": 1
    }
  ]
}
```

Exemplet är ett utdrag och använder exempelpris. Listan innehåller även inaktiva
designer, sorterade på sortOrder och ID. Kundgränssnittet ska endast erbjuda
tillgängliga designer. `isAvailable` är fortsatt produktens administrativa flagga;
`canOrder` tar dessutom hänsyn till om någon design går att beställa.
`designSelectionRequired` är beräknat från antalet tillgängliga designer, inte ett
nytt administrativt inställningsfält.

## Administration

Samtliga endpoints kräver rollen `admin`:

| Metod | Endpoint | Resultat |
| --- | --- | --- |
| GET | `/api/products/{productId}/designs` | Alla designer, även inaktiva |
| POST | `/api/products/{productId}/designs` | Skapa, 201 med servergenererat ID |
| PUT | `/api/products/{productId}/designs/{designId}` | Redigera, 200; samma ID |
| PATCH | `/api/products/{productId}/designs/{designId}/availability` | Sätt tillgänglighet, 200 |

POST/PUT använder multipart/form-data med `name`, frivilliga `nameSe`/`nameEn`,
`imagePosition` (standard `50% 50%`), `isAvailable` (standard true), `sortOrder`
(standard 0) samt filfältet `image`. Bild krävs vid skapande, men kan utelämnas
vid redigering för att behålla nuvarande bild. Namn får ha högst 200 tecken.
PUT ersätter metadata; utelämnad översättning tas bort. Bildvalidering och
WebP-optimering återanvänds från befintlig lagring.

PATCH använder JSON: `{ "isAvailable": false }`. Ingen fysisk DELETE för enskild
design införs; inaktivera i stället. Okänd produkt eller design under fel produkt
ger 404. Ogiltiga metadata eller saknad skapandebild ger 400.

## Orderkontrakt

`POST /api/orders` använder befintliga orderhuvudfält och följande rader:

```json
{
  "items": [
    {
      "cartId": "line-a",
      "productId": "11111111-1111-4111-8111-111111111111",
      "designId": "22222222-2222-4222-8222-222222222222",
      "optionLabel": "8 bitar",
      "quantity": 1
    },
    {
      "cartId": "line-b",
      "productId": "11111111-1111-4111-8111-111111111111",
      "designId": "33333333-3333-4333-8333-333333333333",
      "optionLabel": "8 bitar",
      "quantity": 1
    }
  ]
}
```

Backend slår inte ihop rader. `cartId` är frivilligt på nya rader, men varje angivet
ID måste vara unikt inom ordern efter trimning. Backend genererar saknade ID:n.
Frontend ska behålla returnerat cartId vid redigering och endast slå ihop
varukorgsrader när produkt, design och storlek är lika.

Varje returnerad rad innehåller befintliga fält plus:

```json
{
  "designId": "22222222-2222-4222-8222-222222222222",
  "designName": "Design 1",
  "designNameSe": null,
  "designNameEn": "Design One",
  "designImageUrl": "/uploads/design-1.webp",
  "designImagePosition": "50% 50%"
}
```

Samtliga är serverhämtade ögonblicksbilder. Klientens namn, bild och pris används
inte som källa vid nya val. Produktens befintliga imageUrl byter inte betydelse.
Använd designImageUrl när det finns, annars produktbilden.

Vid `PUT /api/orders/{id}` matchas befintliga rader på cartId. Samma produkt,
storlek och design behåller historiskt namn, pris, moms och bilder, även om
katalogposten senare inaktiveras eller tas bort. Antal och isPaid kan uppdateras
enligt befintligt adminflöde. Utelämnat designId bevarar befintligt val för samma
produkt/storlek. Ett annat uttryckligt designId verifieras mot katalogen och
skapar en ny designögonblicksbild. Explicit null gör en ny automatisk upplösning:
en design väljs automatiskt, flera kräver val. Ett rent designbyte behåller
orderradens historiska pris och moms och sätter `isPrinted` till false.

Checkout-uppdateringen ändrar fortsatt bara kund-/upphämtningsuppgifter.

## Betalning, mejl, bilder och utskrift

Stripe Checkout visar produkt, design och storlek från orderraden. PaymentIntent
refererar fortsatt till ordern och totalbeloppet. Inga designprispåslag införs.
Kundkvitto, omskickat kundkvitto och intern notifiering visar sparat designnamn;
kundkvittot visar även antal uttryckligen. Bilder visas inte i mejlen.

Mejlleverantören är fortsatt Resend. Befintliga betalningsverifieringar och
utskickstidsstämplar behålls. En adminändring skickar inte automatiskt något nytt
kund- eller internmejl; kundkvittot kan skickas om manuellt. Köket behöver läsa
om ordern, och frontend måste hantera ny utskrift när isPrinted är false.

All bildradering via IFileStorageService kontrollerar nu sparade orderrader,
designer och övriga katalogreferenser. En bild med kvarvarande referens raderas
inte. Bildoptimering hanterar även designer men skriver aldrig om orderns
ögonblicksbilder. Äldre, redan raderade bildfiler kan inte återställas av detta.

## Migrering och utrullning

Migration: `20261206114035_AddProductDesigns`. Den skapar ProductDesigns med
produktrelation/index och lägger till nullable ögonblicksbildfält på CartItems.
DesignId på orderraden saknar avsiktligt FK till katalogen så att historik kan
finnas kvar efter katalogborttagning. Äldre order får null och produkter får en
tom designsamling. Inga gamla designval gissas. Migrationen ändrar inte befintlig
migrationshistorik eller reparerar tidigare schemadrift.

Den efterföljande registrerade migreringen
`20261206124303_EnsureOrderEmailTimestampColumns` reparerar de tre historiskt
saknade mejlkolumnerna med `ADD COLUMN IF NOT EXISTS` och bevarar utskickshistorik.
Se [lokal databas och start](local-database.md) för den utvecklingsmiljö som
konfigurerats och verifierats separat från delade databaser.

1. Verifiera befintligt schema och migrationshistorik mot aktuell releasebas.
2. Granska och tillämpa den nya additiva migrationen före ny backend.
3. Driftsätt backend. Testa äldre produkter och order.
4. Uppdatera frontend: administration, val, varukorg, ordervy, kvitto och
   köksutskrift. Kundval krävs bara när flera designer är tillgängliga.
5. Skapa designer inaktiva på en produkt som ännu inte säljs, verifiera flödet
   och aktivera sedan avsedda designer.

API-fälten är additiva. När flera designer aktiveras kommer äldre klienter som
inte skickar designId att få 400 för produkten. Alla designer inaktiva blockerar
också nya beställningar. Äldre obetalda utkast behåller redan sparade rader när
de betalas; ingen design väljs retroaktivt.

Rollback av backend kan lämna tabellen och nullable kolumner kvar. Kör inte
Down-migrationen efter riktiga designbeställningar utan att först hantera
förlusten av deras designhistorik.

## Verifiering och återstående frontendarbete

Automatiserade tester täcker urvalsregler, fel produkt/inaktiv design, separata
rader, dubblett-ID:n, serverstyrda uppgifter, historik vid adminredigering,
bildreferenser, repositoryladdning, översättningar, HTML-kodning, kvittoomskick
och migrationsmodell/PostgreSQL-SQL utan databasanslutning.

Migreringen och HTTP-API:t har verifierats mot isolerad lokal PostgreSQL den
6 december 2026; se [verifieringsresultatet](product-designs-verification.md).
Före produktion återstår schemakontroll i målmiljön och end-to-end-verifiering med
frontend, Stripe-testbetalning, Resend och verklig köksutskrift. Inga ändringar
har gjorts i produktionsdatabas eller driftsatt miljö.
