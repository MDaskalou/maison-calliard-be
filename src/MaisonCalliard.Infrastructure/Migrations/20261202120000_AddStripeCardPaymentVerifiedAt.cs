using System;
using MaisonCalliard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaisonCalliard.Infrastructure.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261202120000_AddStripeCardPaymentVerifiedAt")]
public partial class AddStripeCardPaymentVerifiedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "StripeCardPaymentVerifiedAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);
        // No backfill: a manually marked order or existing Stripe ID is not proof
        // of a successful card payment. Legacy orders must be verified by Stripe.
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "StripeCardPaymentVerifiedAt", table: "Orders");
    }
}
