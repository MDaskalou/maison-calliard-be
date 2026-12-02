START TRANSACTION;
ALTER TABLE "Orders" ADD "StripeCardPaymentVerifiedAt" timestamp with time zone;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261202120000_AddStripeCardPaymentVerifiedAt', '9.0.23');

COMMIT;
