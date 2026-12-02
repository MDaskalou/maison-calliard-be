# Azure: interna aviseringar om betalda beställningar

Se [deployunderlaget](order-notifications-deploy-review.md) för granskad migrations-SQL,
kontroll av målmiljö, releaseordning, återställning och verifiering per plats.

Efter senare godkänd deploy ska följande värden användas:

```text
Resend__Enabled=true
Receipt__FromEmail=info@maisoncaillard.com
Receipt__OrderNotificationEmail=info@maisoncaillard.com,vincent.caillard@outlook.com
```

Behåll befintlig `Resend__ApiKey` utan att skriva ut den. Ersätt det gamla
Hotmail-värdet i `Receipt__OrderNotificationEmail`. Ta bort `ORDER_NOTIFICATION_EMAIL`
och rotinställningen `OrderNotificationEmail` om de finns, eftersom de har högre
prioritet och annars skuggar Receipt-inställningen. Kontrollera även motsvarande
`Receipt:OrderNotificationEmail` i andra konfigurationskällor och deployment-slots.

Prioritet: `ORDER_NOTIFICATION_EMAIL`, `OrderNotificationEmail`,
`Receipt:OrderNotificationEmail`, därefter bundet `ReceiptOptions`-värde.
Första icke-tomma värdet används; en ogiltig högre prioriterad lista faller inte tillbaka.
`ORDER_REQUEST_TO_EMAIL` och `ORDER_REQUEST_FROM_EMAIL` gäller Gallery-förfrågningar
via `/api/order-requests` och ändras inte för denna uppgift.

Samma inställningar stöder fortsatt en ensam adress. Komma och semikolon är
avskiljare, whitespace och tomma delar tas bort och dubbletter ignoreras utan
hänsyn till stora/små bokstäver. Endast rena e-postadresser accepteras, inte
visningsnamn. En ogiltig adress stoppar hela den interna aviseringen och lämnar
`InternalNotificationSentAt` tomt. Kundkvittot har en separat mottagare och påverkas
inte av fel i den interna listan.

Den interna aviseringen skickas som **ett** Resend-anrop med separata element i
`to`-listan. Båda mottagarna ser samma innehåll och varandras adresser. Fältet
`InternalNotificationSentAt` sätts endast när hela anropet fått ett lyckat API-svar.
Det betyder accepterat av leverantören, inte verifierad leverans till inkorgarna.
En senare bounce eller partiell faktisk leverans syns inte i detta fält.
Mottagarlistan kräver ingen egen tabell, men verifieringskravet nedan kräver en ny
nullable kolumn: `StripeCardPaymentVerifiedAt`.

## Återförsök och samtidighet

Befintliga tidsstämplar för kund och intern avisering används separat. Upprepade
anrop hoppar över accepterade utskick. Vid internt API-fel, nätverksfel eller timeout
lämnas intern status tom, medan ett accepterat kundkvitto sparas. Om något utskick
återstår kastar mejltjänsten ett fel **efter** att accepterade utskick har sparats.
Webhooken svarar då `503`, så att Stripe schemalägger återförsök. Detta gäller även
saknad/ogiltig mottagarkonfiguration eller avstängd Resend. Betalningen förblir sparad
som verifierad/betald; mejlfel gör inte betalningen misslyckad.

Stripes automatiska återförsök är tidsbegränsade (i live-läge upp till tre dagar).
Det finns ingen lokal bakgrundskö eller garanti om obegränsade återförsök. Vid längre
fel måste driftansvarig åtgärda orsaken och återleverera händelsen i Stripe. Övervaka
misslyckade webhookleveranser och verifierade order med tomma utskickstidsstämplar.
Ett confirm-anrop som träffar mejlfel kan också misslyckas trots att betalningen redan
sparats; återförsök måste använda samma order, inte skapa en ny betalning.

Referens: [Stripe webhook retries](https://docs.stripe.com/webhooks#automatic-retries).

## Enbart serververifierad kortbetalning och migrering

`StripeCardPaymentVerifiedAt` sätts endast av Stripe-flödet efter verifierad webhook
eller serverhämtad betalning med lyckad status, matchande order, belopp, valuta och
kortbetalning. Nya PaymentIntents tillåter uttryckligen `card`. För äldre intents med
flera möjliga betalmetoder kontrolleras faktiskt använd betalmetod. Manuell
betalningsmarkering sätter inte verifieringsfältet och anropar inte mejltjänsten.
Både automatiska utskick och manuella kundkvittoomskick kräver verifieringsfältet,
betalningstidpunkt, kvittonummer, betalningsmetod och bekräftad orderstatus.

Migreringen `20261202120000_AddStripeCardPaymentVerifiedAt` måste tillämpas enligt
projektets vanliga deployrutin **innan den nya koden körs**. Migreringen är förberedd,
men har inte körts mot någon databas. Den lägger till en nullable PostgreSQL-kolumn
med typen `timestamp with time zone` och gör ingen automatisk backfill. Befintliga
Stripe-ID:n och manuella betalningsfält är inte bevis på verifierad kortbetalning.
Historiska kortorder måste verifieras igen via serverns Stripe-flöde innan omskick;
redan sparade utskickstidsstämplar respekteras även efter verifieringen.

## Svensk upphämtningstid

Både kundkvitto och intern avisering konverterar UTC-tidpunkten till
`Europe/Stockholm`, oberoende av serverns lokala tidszon. Svensk vinter- och sommartid
hanteras av tidszonsdatabasen. PostgreSQL lagrar en UTC-tidpunkt; eventuella
`DateTimeKind.Unspecified`-värden behandlas uttryckligen som UTC. API-klienter ska
skicka en tidpunkt med korrekt UTC-offset eller `Z`, inte en odefinierad lokal klocktid.

Interna anrop använder `Idempotency-Key: internal-order/{orderId utan bindestreck}`.
Resend deduplicerar samma nyckel och payload i 24 timmar. Samtidiga anrop kan få
konfliktsvar och försöka igen senare. Ändrad orderinformation, avsändare eller
mottagarlista inom detta fönster kan ge konflikt och kräver granskning, inte en ny
slumpmässig nyckel. Om API:t accepterar men processen kraschar innan databasen sparas
kan ett nytt utskick efter 24 timmar fortfarande bli en dubblett. Kundkvittot behåller
befintlig pipeline och har fortfarande ett samtidighets-/kraschfönster mellan API-anrop
och sparad tidsstämpel. Detta är inte en garanti om exakt ett utskick.
Redan aviserade historiska order skickas inte om när mottagarlistan ändras.

Referens: [Resend idempotency keys](https://resend.com/docs/dashboard/emails/idempotency-keys).

## Kontroll efter senare godkänd deploy

1. Tillämpa den granskade migreringen enligt deployrutinen. Kontrollera ovanstående inställningar och att gamla overrides saknas utan att visa
   API-nyckeln. Ändra inte historiska ordertidsstämplar för att testa.
2. I en separat godkänd testmiljö: genomför en serververifierad testbetalning och
   kontrollera att kundkvittot endast adresseras till kunden och den interna aviseringen
   endast till de två interna adresserna. Kontrollera order-ID, rader, belopp och hämtning.
3. Kontrollera Resends API-acceptans och databasens separata tidsstämplar. Kontrollera
   därefter leveranshändelser per mottagare i Resend samt båda inkorgarna/skräpposten.
   Ett lyckat API-svar ensamt verifierar inte leverans.
4. Återspela samma betalningsbesked, även samtidigt med confirm-anropet. Kontrollera
   att en redan sparad intern avisering inte skickas igen och granska eventuella konflikter.
5. Testa misslyckad/avbruten betalning och obetalt utkast: inga kundkvitton eller interna
   betald-order-aviseringar, och inga utskickstidsstämplar.
6. Simulera providerfel i testmiljön. Kontrollera webhookstatus `503`, Stripes schemalagda
   återförsök och att redan accepterat kundkvitto inte skickas om. Intern status ska sättas
   först vid acceptans. Testa också manuell betalningsmarkering utan några utskick samt
   svensk upphämtningstid på vinter- och sommardatum. Verkliga produktionsmejl/betalningar
   kräver separat godkännande.
