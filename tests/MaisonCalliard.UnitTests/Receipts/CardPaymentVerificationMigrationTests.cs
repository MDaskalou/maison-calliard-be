using FluentAssertions;
using MaisonCalliard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MaisonCalliard.UnitTests.Receipts;

public sealed class CardPaymentVerificationMigrationTests
{
    [Fact]
    public void MigrationMatchesModelAndGeneratesOfflinePostgresScript()
    {
        // No connection is opened; use only the provider's model and SQL generator.
        using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=database.invalid;Database=offline_model_check;Username=test;Password=test")
            .Options);
        context.Database.HasPendingModelChanges().Should().BeFalse();
        var script = context.GetService<IMigrator>().GenerateScript(
            "20261004220000_AddOrderArchivedAt", "20261202120000_AddStripeCardPaymentVerifiedAt");
        script.Should().Contain("ADD \"StripeCardPaymentVerifiedAt\" timestamp with time zone");
        script.Should().NotContain("UPDATE \"Orders\"");
    }
}
