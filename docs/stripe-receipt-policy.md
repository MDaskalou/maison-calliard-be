# Stripe-betalningar och Resend-kvitton

## Grundorsak och ansvar

Den tidigare koden angav PaymentIntentCreateOptions.ReceiptEmail vid skapande
och skrev PaymentIntentUpdateOptions.ReceiptEmail vid ändrad e-post i checkout.
Enligt [Stripe](https://docs.stripe.com/receipts#automatic) kan en uttrycklig
receipt_email utlösa live-kvitton även när Successful payments är avstängt.
Detta är en verifierad lokal kodorsak, inte bevis för den driftsatta versionen.

Stripe hanterar fortsatt betalningen. Backend verifierar betalningen och
lagrar order/betalningsinformation. Resend skickar kundens betalningskvitto.
Dashboard-inställningar kan fortfarande utlösa Stripe-mejl även när backend
inte begär dem; se manuella kontroller nedan.

## Implementerade ändringar

### Infrastructure: StripePaymentService

- CreatePaymentIntentAsync lämnar ReceiptEmail helt osatt.
- GetReusablePaymentIntentAsync verifierar ett befintligt intent och anropar
  EnsureReceiptDisabledAsync innan en clientSecret lämnas tillbaka.
- EnsureUnpaidCheckoutReusableAsync rensar eventuell kvittoadress oberoende av
  om kundens e-post har ändrats. Parametrarna email/updateReceiptEmail finns kvar
  för anropskompatibilitet men styr inte kvittopolicyn.
- EnsureReceiptDisabledAsync skickar ReceiptEmail=string.Empty, kontrollerar
  uppdateringssvaret och gör en separat GET för att verifiera beständigt tillstånd.
  ID, belopp, valuta och status kontrolleras; ordervalidering bevaras i återanvändningen.
- CreateSessionAsync anger fortsatt customer_email för Checkout, men ingen
  payment_intent_data.receipt_email och ingen fakturaskapning. En befintlig
  Sessions PaymentIntent kontrolleras/rensas före återanvändning av URL:en.
- En ny Session kan sakna PaymentIntent tills Stripe skapar det senare. Den
  skapas då utan någon explicit kvittoadress. Det är inte en garanti för hur en
  Session skapad av andra system eller med andra Dashboard-inställningar fungerar.
- Osäker status, fel i hämtning/rensning eller kvarvarande kvittoadress ger ett
  kontrollerat förberedelsefel, aldrig automatisk fallback till en ny betalning.
- Ett orderutkast växlar inte automatiskt mellan fristående PaymentIntent och
  hosted Session när det andra betalningsspåret redan finns.
- Nya betalningar får en stabil idempotensnyckel per order, gemensam för båda
  skapande-endpoints. Nätverks-/databassparfel ska inte skapa ett nytt intent vid
  återförsök med samma order. Stripes idempotenslagring är tidsbegränsad; den
  ersätter inte betalningsreferenser eller statusverifiering i databasen.
- IStripeClient kan injiceras i Infrastructure för isolerade SDK-/HTTP-tester.
  Produktionsregistreringen använder fortsatt befintlig Stripe-konfiguration.

### Application och API

PaymentPreparationException representerar ett tillstånd där klienten ska
behålla ordern/betalningen och försöka igen. Create-intent, create-session och
checkout-uppdatering mappar detta till HTTP 503 med en generell feltext, utan
nycklar, clientSecret eller kunduppgifter. Befintliga request-/success-modeller
behålls. Det nya felutfallet måste vara stoppande i klienten.

Order.Email sparas och används som tidigare. OrderService, Resend-tjänsten,
kvittonummer, signaturverifiering, belopp/valuta, statusaktivering, interna
notifieringar och deras utskicksskydd behålls. SDK-version och kontonycklar
förändras inte. Ingen databasmigrering tillkommer för kvittopolicyn.

### Nödvändig frontendändring

I frontendprojektets useCheckoutPayment och confirmPreparedPayment:

- Samma order/intent kontrolleras via befintlig create-intent omedelbart före
  stripe.confirmPayment, även om clientSecret redan ligger i klientens minne.
- Den returnerade hemligheten måste motsvara den som befintliga Elements använder.
- Ett osäkert checkoutfel leder inte automatiskt till en ersättningsorder eller
  betalning med gamla kunduppgifter. Kända orderutkast behålls för återförsök.
- Kunduppgifter sparas efter att ett tidigare misslyckat betalningsutkast återhämtats.
- Om betalningen hunnit slutföras i en annan flik görs verifiering via befintlig
  confirm-intent. En verifierad betald order kan slutföras lokalt utan ett nytt
  betalningsförsök. Ett obekräftat/processing-/nätverksfel fortsätter blockera betalning.

Dessa ändringar behövdes eftersom den tidigare frontendkoden både kunde behålla
en gammal hemlighet efter fel och skapa ersättningsorder efter vissa 400/409-svar.
Inga nya API-fält krävs. Övriga pågående frontendändringar har lämnats kvar.

## Befintliga PaymentIntents

| Status/tillstånd | Hantering |
| --- | --- |
| requires_payment_method | Rensa eventuell adress och verifiera före återanvändning |
| requires_confirmation | Samma kontroll om ingen gammal pågående Charge gör ändringen osäker |
| requires_action | Samma kontroll när ingen gammal pågående Charge gör ändringen osäker |
| Äldre challenge/confirmation med LatestCharge och receipt_email | Stoppa, ändra eller ersätt inte pågående försök automatiskt |
| processing | Ingen mutation, ny betalning eller återutlämning som nytt betalningsförsök |
| succeeded | Ingen retroaktiv kvittoändring; normal betalningsverifiering och Resend-pipeline består |
| requires_capture/canceled/okänd status | Ingen automatisk mutation eller ersättningsbetalning |

En gammal browser med gammal JavaScript och redan utlämnad clientSecret kan
fortfarande prata direkt med Stripe. Backend kan inte retroaktivt lägga in den
nya preflightkontrollen i en sådan flik. Det finns också en tidslucka mellan
statusläsning och ett annat samtidigt betalningsförsök. Därför får gamla aktiva
live-utkast inte antas vara sanerade enbart för att den nya koden driftsatts.

Ingen automatisk massrensning, cancellation, Session-expiration eller ny
betalning införs. Sådana åtgärder kan annars påverka en betalning som redan
pågår. Tillstånd som inte säkert kan återanvändas behöver kontrollerad hantering.

## Verifiering

Slutlig körning 6 december 2026:

| Kontroll | Resultat |
| --- | --- |
| Hela backendens testsamling | 240 godkända, 0 misslyckade |
| Hela frontendens testsamling | 165 godkända, 0 misslyckade |
| Frontend TypeScript-kontroll | Godkänd |
| Fullständig backendbuild | Godkänd, 0 fel |
| Frontendbuild | Godkänd |
| SDK-rensning mot Stripes test-API, utan bekräftelse | Godkänd, även separat GET |

Byggningar/tester kördes med isolerade utdata för att inte stoppa den vanliga
lokala API-processen. Ett första fulltest fick ett sökvägsfel i ett befintligt
bildtest som antar fem nivåer upp till repositoryroten. Efter anpassning av
utdatakatalogens djup gick hela samlingen igenom utan ändring av bildtest/-kod.
Befintliga ImageSharp-/EF-paketvarningar och frontendens Browserslist-varning
kvarstår. Ingen ny schema- eller miljökonfiguration har tillämpats.

Mockade tester använder den verkliga Stripe.net 51.1.0-klienten/formkodaren
mot en egen HTTP-handler som aldrig skickar trafik till Stripe. De kontrollerar
avsaknad av receipt_email på create, explicit tomvärde på update, separat GET,
statusbyten, misslyckade anrop, ändrad/oförändrad e-post, kunddatabevarande,
återanvändning, idempotens, Session-spåret och båda platsnycklarna inklusive fallback.
Befintliga webhook-/Resend-/signaturtester körs som regressionstester.

Med en redan konfigurerad testnyckel verifierades även en riktig SDK-request mot
Stripes test-API, version 2026-04-22.dahlia:

1. Skapa ett obetalt kort-intent i testläge med en syntetisk example.invalid-adress.
2. Skicka ReceiptEmail=string.Empty.
3. Kontrollera att uppdateringssvaret saknar adress.
4. Gör oberoende GET och kontrollera tom/null adress och requires_payment_method.
5. Avbryt endast det egna obetalda testobjektet.

Resultat: **godkänt**. Ingen betalning bekräftades och inget kundmejl skickades.
Inga nycklar eller miljöinställningar ändrades. Detta verkliga API-test avsåg
requires_payment_method; övriga statusfall verifierades med mockar.

Testlägeskontrollen bevisar inte att live-mejl är avstängda. Den bevisar att den
använda SDK-/API-versionen accepterar rensningen och återläser tom kvittoadress.
Gamla live-objekt, flera verkliga konton, aktiv 3DS, gamla browserflikar och
slutlig mejlleverans i produktion har inte verifierats här.

## Betalningstester utan mejlutskick i dev

Automatiska ordermejl kan hoppas över utan leveransfel endast när alla följande
villkor är uppfyllda: appmiljön är `Development` eller `Staging`,
`Resend:Enabled` är uttryckligen `false`, och minst en Stripe-hemlig nyckel är
konfigurerad samt alla konfigurerade sådana nycklar börjar med `sk_test_`.
Azure-dev kör `Staging`; App Setting `Resend__Enabled=false` stänger av utskicken.

Undantaget lämnar samtliga utskickstidsstämplar orörda. Stripe-signatur,
betalningsstatus, belopp, valuta och orderkoppling verifieras som vanligt.
`Production`, saknad miljö, saknade nycklar, live-nycklar och aktiverad Resend
behåller leveranskraven. Manuellt omskick rapporterar fortfarande fel om inget
mejl accepterats. Om utskick senare aktiveras kan ett återanrop eller omskick
skicka tidigare väntande testordermejl; använd därför endast testmottagare då.

## Manuella kontroller och säker utrullning

1. Identifiera faktiska konton för Stripe:Locations:Molndal, Jarntorget och
   fallback Stripe:SecretKey. Kontrollera matchande frontendnyckel och miljö.
2. Kontrollera Successful payments för respektive live-konto. Refunds och
   fakturamejl är separata inställningar. Identifiera om rapporterade mejl är
   kvitton, fakturor, manuella utskick eller autentiseringsmeddelanden.
3. Granska request-/kvittohistoriken för berörda betalningar. Bekräfta version,
   kontotillhörighet och eventuella gamla receipt_email-värden. Exponera inte kunddata.
4. Planera en samordnad release av backend och frontend under kontrollerade
   checkoutförhållanden. Den här uppgiften har inte driftsatt någonting.
5. Före godkännande av utrullningen: inventera gamla obetalda utkast per konto.
   Sanera bara verifierat säkra tillstånd, kontrollera även kopplade Charges och
   låt processing/aktiva challenges avslutas eller hanteras manuellt. Ingen
   automatisk ny debitering ska vara reservlösning när statusen är osäker.
6. Säkerställ att gamla frontendversioner/öppna flikar inte fortsätter förbi den
   nya kontrollen. Enbart frontend-cacheinvalidering påverkar inte redan öppna flikar;
   gamla betalningsobjekt måste också hanteras innan man lovar att live-problemet är löst.
7. Efter separat godkännande: verifiera den driftsatta versionens requestparametrar,
   betalningsstatus, Resend-kvitto, interna notifieringar och Stripe-kvittohistorik.
   Skicka inte provbetalningar eller kundmejl utan uttryckligt tillstånd.

Rulla inte tillbaka till kod som åter sätter ReceiptEmail utan att först bedöma
kvittorisken. Inga schemaändringar krävs för rollback; betalningsobjektens status
och redan accepterade mejl ska inte återställas.

Officiella referenser: [PaymentIntent update](https://docs.stripe.com/api/payment_intents/update?api-version=2026-04-22.dahlia),
[Stripe receipts](https://docs.stripe.com/receipts),
[Session expiration](https://docs.stripe.com/api/checkout/sessions/expire).

## Berörda filer

Backend:

- Infrastructure/Services/StripePaymentService.cs: skapande, återanvändning,
  receipt-rensning/återläsning, säkra statuskontroller och injicerbar SDK-klient.
- Application/Payments/PaymentPreparationException.cs: nytt stoppande förberedelsefel.
- Application/Payments/IPaymentService.cs: dokumentation av bevarade parametrar.
- Api/Controllers/PaymentsController.cs: CreateIntent/CreateSession mappar förberedelsefel till 503.
- Api/Controllers/OrdersController.cs: UpdateCheckout mappar samma fel till 503.
- Tests/StripeReceiptPolicyTests.cs: SDK/HTTP-policy- och regressionsfall.
- Tests/OrderServiceCheckoutTests.cs: namn på tidigare test justerat för den nya policyn.

Frontendprojektet:

- src/customer/hooks/useCheckoutPayment.ts: behåll känt utkast, stoppa osäkra
  fel och kontrollera/verifiera samma betalning före bekräftelse.
- src/customer/utils/confirmPreparedPayment.ts: avgränsad preflight-/återhämtningslogik.
- src/customer/utils/confirmPreparedPayment.test.ts: åtta mockade testfall.

Resend-kod, databasmodeller, migreringar, nycklar och miljövariabler ändras inte
av denna kvittoimplementation. Tidigare, orelaterade lokala ändringar ligger kvar.
