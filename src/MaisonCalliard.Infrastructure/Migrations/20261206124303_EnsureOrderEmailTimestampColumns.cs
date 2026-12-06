using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaisonCalliard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EnsureOrderEmailTimestampColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Older timestamp migrations were not registered with EF. Repair both
            // fresh databases and environments where only some columns already exist.
            migrationBuilder.Sql("""
                ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ReceiptSentAt" timestamp with time zone NULL;
                ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "CustomerEmailSentAt" timestamp with time zone NULL;
                ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "InternalNotificationSentAt" timestamp with time zone NULL;
                UPDATE "Orders"
                SET "CustomerEmailSentAt" = "ReceiptSentAt"
                WHERE "CustomerEmailSentAt" IS NULL AND "ReceiptSentAt" IS NOT NULL;
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Additive repair: never drop columns that may predate this migration,
            // or lose accepted-email history and cause duplicate notifications.

        }
    }
}
