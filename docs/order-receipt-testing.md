# Orderbekräftelse (Resend) – test i Stripe test mode

## Resend

1. Skapa konto på [resend.com](https://resend.com) och en API-nyckel (`re_...`).
2. I utveckling kan du använda avsändaren `onboarding@resend.dev` (Resends testdomän).
3. Sätt i `appsettings.Development.json` (eller User Secrets):

```json
"Resend": {
  "ApiKey": "re_din_nyckel",
  "Enabled": true
}
```

4. Med `"Enabled": false` skickas inget mejl och ordern markeras inte som mailad.
   Webhooken svarar `503` för verifierade kortorder med kvarstående utskick.

## Stripe webhooks lokalt

Stripe skickar `payment_intent.succeeded` till er API. Utan forwarding når bara `confirm-intent` kvittologiken.

```bash
stripe listen --forward-to http://localhost:5089/api/payments/webhook
```

Kopiera webhook signing secret (`whsec_...`) till `Stripe:WebhookSecret` i `appsettings.Development.json`.

## Testkort

`4242 4242 4242 4242` – godkänd betalning. Kunden får:

- Stripes betalningskvitto (via `ReceiptEmail` på PaymentIntent)
- Er orderbekräftelse (Resend), med tidsstämplar för redan accepterade utskick

## Verifiera idempotens

1. Genomför en beställning med webhook + confirm – kontrollera att bara **ett** ordermail skickas.
2. I databasen: `Orders.ReceiptSentAt` ska vara satt efter lyckat utskick.

## Automatiserade tester utan externa utskick

Kör `dotnet test MaisonCalliard.slnx`. Mottagartesterna använder en falsk lokal
HTTP-handler; inga Resend-anrop eller betalningar görs. De täcker separata
kund-/internmottagare, flera adresser, äldre konfiguration, prioritet, validering,
API-/nätverksfel och återförsök. Signerade lyckade webhooks testas genom controller,
med `503` vid internt mejlfel och `200` när återförsöket accepterats utan nytt kundkvitto.
Signerade misslyckade Stripe-händelser, manuella betalningsmarkeringar och svensk
vinter-/sommartid inklusive datumskifte testas också lokalt. Migreringens modell
och PostgreSQL-skript kontrolleras utan databasanslutning.

Utskickstidsstämplarna betyder API-acceptans, inte faktisk leverans.
Se [Azure-anvisningen](azure-resend-settings.md) för idempotensbegränsningar och
kontroll efter senare godkänd deploy.
