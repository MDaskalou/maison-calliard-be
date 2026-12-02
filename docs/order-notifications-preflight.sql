-- Maison Caillard: read-only schema/history preflight, not a release approval.
-- Historical baseline below is EF-discovered, not inferred from migration filenames.
-- Legacy unregistered classes are informational; do not insert their history rows.
-- Run only against the approved project. No credentials or customer rows are output.
-- Missing required tables/columns may abort the report: stop and review, never repair here.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;

WITH discovered_baseline("MigrationId") AS (VALUES
    ('20260521190717_InitialCreate'),
    ('20260529113252_AddDrinkMenuCategory'),
    ('20260624100807_AddOrderReceiptInvoiceData'),
    ('20260726233842_AddCartItemIsPaid'),
    ('20260731083400_AddMenuItemSortOrder'),
    ('20260812204900_AddProductImagePosition'),
    ('20261004190600_RemoveUnpaidStripeDrafts'),
    ('20261004201000_MakeOrderCustomerAddressNullable'),
    ('20261004220000_AddOrderArchivedAt')
), legacy_unregistered("MigrationId") AS (VALUES
    ('20260522120000_AddOrderReceiptSentAt'),
    ('20260624123000_AddOrderEmailSentAtFields')
), release_migration("MigrationId") AS (VALUES
    ('20261202120000_AddStripeCardPaymentVerifiedAt')
), expected_columns(column_name, expected_type, expected_nullable) AS (VALUES
    ('ReceiptSentAt', 'timestamp with time zone', 'YES'),
    ('CustomerEmailSentAt', 'timestamp with time zone', 'YES'),
    ('InternalNotificationSentAt', 'timestamp with time zone', 'YES'),
    ('PaidAt', 'timestamp with time zone', 'YES'),
    ('ArchivedAt', 'timestamp with time zone', 'YES'),
    ('ReceiptNumber', 'text', 'YES'),
    ('PaymentMethod', 'text', 'YES'),
    ('StripePaymentIntentId', 'text', 'YES'),
    ('StripeSessionId', 'text', 'YES'),
    ('Status', 'integer', 'NO'),
    ('Total', 'numeric', 'NO')
), column_checks AS (
    SELECT e.column_name, e.expected_type, e.expected_nullable,
           c.data_type, c.is_nullable, c.column_default,
           c.numeric_precision, c.numeric_scale, c.datetime_precision,
           CASE
             WHEN c.column_name IS NULL THEN 'missing'
             WHEN c.data_type <> e.expected_type
               OR c.is_nullable <> e.expected_nullable
               OR c.column_default IS NOT NULL
               OR (e.expected_type = 'timestamp with time zone' AND c.datetime_precision IS DISTINCT FROM 6)
               OR c.is_identity <> 'NO'
               OR c.is_generated <> 'NEVER'
               OR (e.column_name = 'Total' AND
                   (c.numeric_precision IS DISTINCT FROM 18 OR c.numeric_scale IS DISTINCT FROM 2))
               THEN 'definition_mismatch'
             ELSE 'matches'
           END AS definition_status
    FROM expected_columns e
    LEFT JOIN information_schema.columns c
      ON c.table_schema = 'public' AND c.table_name = 'Orders'
     AND c.column_name = e.column_name
), release_column AS (
    SELECT c.data_type, c.is_nullable, c.column_default,
           c.datetime_precision,
           (c.data_type = 'timestamp with time zone'
             AND c.is_nullable = 'YES' AND c.column_default IS NULL
             AND c.datetime_precision = 6
             AND c.is_identity = 'NO' AND c.is_generated = 'NEVER') AS definition_matches
    FROM information_schema.columns c
    WHERE c.table_schema = 'public' AND c.table_name = 'Orders'
      AND c.column_name = 'StripeCardPaymentVerifiedAt'
), missing_baseline AS (
    SELECT e."MigrationId"
    FROM discovered_baseline e
    LEFT JOIN public."__EFMigrationsHistory" h USING ("MigrationId")
    WHERE h."MigrationId" IS NULL
), history_report AS (
    SELECT h."MigrationId", h."ProductVersion",
           CASE
             WHEN b."MigrationId" IS NOT NULL THEN 'discovered_historical'
             WHEN l."MigrationId" IS NOT NULL THEN 'known_legacy_not_discovered'
             WHEN r."MigrationId" IS NOT NULL THEN 'new_release'
             ELSE 'unclassified_review_required'
           END AS classification
    FROM public."__EFMigrationsHistory" h
    LEFT JOIN discovered_baseline b USING ("MigrationId")
    LEFT JOIN legacy_unregistered l USING ("MigrationId")
    LEFT JOIN release_migration r USING ("MigrationId")
), totals AS (
    SELECT count(*) AS orders_count,
           coalesce(sum("Total"), 0) AS total_amount,
           count("PaidAt") AS paid_at_count,
           count("ReceiptSentAt") AS receipt_sent_count,
           count("CustomerEmailSentAt") AS customer_sent_count,
           count("InternalNotificationSentAt") AS internal_sent_count,
           count(*) FILTER (WHERE "ReceiptSentAt" IS NOT NULL
                              AND "CustomerEmailSentAt" IS NULL)
             AS receipt_without_customer_timestamp
    FROM public."Orders"
)
SELECT jsonb_build_object(
    'target', jsonb_build_object(
        'database', current_database(),
        'schema', current_schema(),
        'checked_schema', 'public',
        'server_version', current_setting('server_version'),
        'search_path', current_setting('search_path'),
        'transaction_read_only', current_setting('transaction_read_only'),
        'database_bytes', pg_database_size(current_database())),
    'discovered_historical', jsonb_build_object(
        'expected_count', (SELECT count(*) FROM discovered_baseline),
        'missing', coalesce((SELECT jsonb_agg("MigrationId" ORDER BY "MigrationId")
                            FROM missing_baseline), '[]'::jsonb)),
    'history', (SELECT jsonb_agg(to_jsonb(h) ORDER BY h."MigrationId") FROM history_report h),
    'legacy_metadata_only', (SELECT jsonb_agg(jsonb_build_object(
        'id', l."MigrationId", 'history_present', EXISTS (
            SELECT 1 FROM public."__EFMigrationsHistory" h
            WHERE h."MigrationId" = l."MigrationId"),
        'absence_is_not_pending', true) ORDER BY l."MigrationId") FROM legacy_unregistered l),
    'required_column_definitions', (SELECT jsonb_agg(to_jsonb(c) ORDER BY c.column_name) FROM column_checks c),
    'new_release', jsonb_build_object(
        'id', (SELECT "MigrationId" FROM release_migration),
        'history_present', EXISTS (SELECT 1 FROM history_report WHERE classification = 'new_release'),
        'column_present', EXISTS (SELECT 1 FROM release_column),
        'column_definition', (SELECT to_jsonb(c) FROM release_column c),
        'state', CASE
          WHEN EXISTS (SELECT 1 FROM release_column WHERE NOT definition_matches)
            THEN 'review_column_definition'
          WHEN EXISTS (SELECT 1 FROM history_report WHERE classification = 'new_release')
            AND EXISTS (SELECT 1 FROM release_column) THEN 'applied_with_expected_definition'
          WHEN EXISTS (SELECT 1 FROM history_report WHERE classification = 'new_release')
            THEN 'review_history_without_column'
          WHEN EXISTS (SELECT 1 FROM release_column) THEN 'review_column_without_history'
          ELSE 'not_applied_column_absent'
        END),
    'anonymous_totals', (SELECT to_jsonb(t) FROM totals t),
    'scope', 'Schema/history observation only; backup, restore readiness and release approval are separate'
) AS preflight;

COMMIT;
