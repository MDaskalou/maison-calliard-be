using FluentAssertions;
using MaisonCalliard.Application.Files;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Infrastructure.Data;
using MaisonCalliard.Infrastructure.Options;
using MaisonCalliard.Infrastructure.Repositories;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;

namespace MaisonCalliard.UnitTests;

public sealed class ProductDesignPersistenceTests
{
    [Fact]
    public void EmailRepairMigrationIsRegisteredAdditiveAndPreservesSendHistory()
    {
        using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=database.invalid;Database=offline;Username=test;Password=test").Options);
        context.Database.HasPendingModelChanges().Should().BeFalse();
        var migrator = context.GetService<IMigrator>();
        var script = migrator.GenerateScript("20261206114035_AddProductDesigns", "20261206124303_EnsureOrderEmailTimestampColumns");
        script.Should().Contain("ADD COLUMN IF NOT EXISTS \"ReceiptSentAt\"")
            .And.Contain("ADD COLUMN IF NOT EXISTS \"CustomerEmailSentAt\"")
            .And.Contain("ADD COLUMN IF NOT EXISTS \"InternalNotificationSentAt\"")
            .And.Contain("WHERE \"CustomerEmailSentAt\" IS NULL AND \"ReceiptSentAt\" IS NOT NULL")
            .And.NotContain("DROP COLUMN");
        var down = migrator.GenerateScript("20261206124303_EnsureOrderEmailTimestampColumns", "20261206114035_AddProductDesigns");
        down.Should().NotContain("DROP COLUMN");
    }

    [Fact]
    public void MigrationMatchesModelAndOnlyAddsDesignStorage()
    {
        using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=database.invalid;Database=offline;Username=test;Password=test").Options);
        context.Database.HasPendingModelChanges().Should().BeFalse();
        var migrator = context.GetService<IMigrator>();
        var script = migrator.GenerateScript("20261202120000_AddStripeCardPaymentVerifiedAt", "20261206114035_AddProductDesigns");
        script.Should().Contain("CREATE TABLE \"ProductDesigns\"").And.Contain("ADD \"DesignId\" uuid")
            .And.NotContain("DROP TABLE").And.NotContain("UPDATE \"CartItems\"");
        var rollback = migrator.GenerateScript("20261206114035_AddProductDesigns", "20261202120000_AddStripeCardPaymentVerifiedAt");
        rollback.Should().Contain("DROP TABLE \"ProductDesigns\"").And.NotContain("DROP TABLE \"CartItems\"");
    }

    private static AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task OrderUpdateAndReloadPreserveTwoDesignSnapshots()
    {
        await using var context = Context();
        var productId = Guid.NewGuid().ToString();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var order = new Order
        {
            Id = Guid.NewGuid(), Items = [new CartItem
            {
                Id = Guid.NewGuid(), CartId = "a", ProductId = productId, OptionLabel = "8 bitar",
                DesignId = first, DesignName = "Old", DesignImageUrl = "old.webp"
            }]
        };
        context.Orders.Add(order); await context.SaveChangesAsync();
        var repository = new OrderRepository(context);
        await repository.SaveOrderUpdateAsync(order,
        [
            new CartItem { CartId = "a", ProductId = productId, OptionLabel = "8 bitar", DesignId = first,
                DesignName = "Design 1", DesignNameEn = "First", DesignImageUrl = "one.webp", DesignImagePosition = "30% 50%", Quantity = 1 },
            new CartItem { CartId = "b", ProductId = productId, OptionLabel = "8 bitar", DesignId = second,
                DesignName = "Design 2", DesignImageUrl = "two.webp", Quantity = 1 }
        ]);
        context.ChangeTracker.Clear();
        var reloaded = await repository.GetByIdAsync(order.Id);
        reloaded!.Items.Should().HaveCount(2);
        reloaded.Items.Single(i => i.CartId == "a").DesignNameEn.Should().Be("First");
        reloaded.Items.Single(i => i.CartId == "a").DesignImagePosition.Should().Be("30% 50%");
        reloaded.Items.Single(i => i.CartId == "b").DesignId.Should().Be(second);
    }

    [Fact]
    public async Task ImageCleanupKeepsHistoricalAndCatalogueReferencesButDeletesOrphans()
    {
        await using var context = Context();
        context.CartItems.Add(new CartItem { Id = Guid.NewGuid(), DesignImageUrl = "historical.webp" });
        context.ProductDesigns.Add(new ProductDesign { Id = Guid.NewGuid(), ImageUrl = "current.webp" });
        await context.SaveChangesAsync();
        var inner = new Mock<IFileStorageService>();
        var storage = new ReferencedImageStorageService(inner.Object, context);
        await storage.DeleteAsync("historical.webp");
        await storage.DeleteAsync("current.webp");
        await storage.DeleteAsync("orphan.webp");
        inner.Verify(s => s.DeleteAsync("historical.webp", It.IsAny<CancellationToken>()), Times.Never);
        inner.Verify(s => s.DeleteAsync("current.webp", It.IsAny<CancellationToken>()), Times.Never);
        inner.Verify(s => s.DeleteAsync("orphan.webp", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProductRepositoryLoadsDesignsForListAndLookup()
    {
        await using var context = Context();
        var product = new Product { Id = Guid.NewGuid() };
        product.Designs.Add(new ProductDesign { Id = Guid.NewGuid(), ProductId = product.Id, Name = "Design" });
        context.Products.Add(product); await context.SaveChangesAsync(); context.ChangeTracker.Clear();
        var repository = new ProductRepository(context);
        (await repository.GetByIdAsync(product.Id))!.Designs.Should().ContainSingle();
        context.ChangeTracker.Clear();
        (await repository.GetAllAsync()).Single().Designs.Should().ContainSingle();
    }

    [Fact]
    public void CustomerAndKitchenEmailsShowSeparateDesignsAndEncodeNames()
    {
        var model = new OrderReceiptModel { Lines =
        [
            new OrderReceiptLineModel { Name = "Cake", DesignName = "Design <1>", OptionLabel = "8 bitar", Quantity = 2, Price = 100 },
            new OrderReceiptLineModel { Name = "Cake", DesignName = "Design 2", OptionLabel = "8 bitar", Quantity = 1, Price = 100 }
        ] };
        var customer = OrderReceiptEmailRenderer.RenderHtml(model, new ReceiptOptions());
        var kitchen = InternalOrderNotificationEmailRenderer.RenderHtml(model);
        foreach (var html in new[] { customer, kitchen })
        {
            html.Should().Contain("Design &lt;1&gt;").And.Contain("Design 2").And.NotContain("Design <1>");
        }
        customer.Should().Contain("2 × Cake");
    }
}
