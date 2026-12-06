using System.Text.Json;
using FluentAssertions;
using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Domain.ValueObjects;
using Moq;

namespace MaisonCalliard.UnitTests;

public sealed class ProductDesignOrderTests
{
    private readonly Mock<IOrderRepository> _orders = new();
    private readonly Mock<IProductRepository> _products = new();
    private readonly Product _product = new()
    {
        Id = Guid.NewGuid(), Name = new LocalizedText { Se = "Triple Chocolate" },
        ImageUrl = "product.webp", PriceOptions = [new PriceOption { Label = "8 bitar", Price = 495 }]
    };

    private OrderService Service => new(_orders.Object, _products.Object,
        Mock.Of<IOrderReceiptService>(), Mock.Of<IPaymentService>());

    public ProductDesignOrderTests()
    {
        _products.Setup(r => r.GetByIdAsync(_product.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_product);
        _orders.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }

    private ProductDesign AddDesign(string name, bool available = true)
    {
        var design = new ProductDesign
        {
            Id = Guid.NewGuid(), ProductId = _product.Id, Name = name, NameEn = name + " EN",
            ImageUrl = name + ".webp", IsAvailable = available
        };
        _product.Designs.Add(design);
        return design;
    }

    private CartItemDto Line(Guid? designId = null, string cartId = "line") => new()
    {
        CartId = cartId, ProductId = _product.Id.ToString(), OptionLabel = "8 bitar", Quantity = 1,
        DesignId = designId, Price = 1, DesignName = "forged", DesignImageUrl = "forged.webp"
    };

    [Fact]
    public async Task LegacyProductNeedsNoDesign()
    {
        var result = await Service.CreateAsync(new CreateOrderRequest { Items = [Line()] });
        result.Items[0].DesignId.Should().BeNull();
        result.Total.Should().Be(495);
    }

    [Fact]
    public async Task SingleAvailableDesignIsAutomaticallySelectedAndSnapshotted()
    {
        AddDesign("Disabled", false);
        var design = AddDesign("Design 1");
        var result = await Service.CreateAsync(new CreateOrderRequest { Items = [Line()] });
        result.Items[0].DesignId.Should().Be(design.Id);
        result.Items[0].DesignName.Should().Be("Design 1");
        result.Items[0].DesignNameEn.Should().Be("Design 1 EN");
        result.Items[0].DesignImageUrl.Should().Be(design.ImageUrl);
        result.Items[0].Price.Should().Be(495);
    }

    [Fact]
    public async Task MultipleDesignsRequireSelection()
    {
        AddDesign("Design 1"); AddDesign("Design 2");
        var action = () => Service.CreateAsync(new CreateOrderRequest { Items = [Line()] });
        await action.Should().ThrowAsync<ArgumentException>();
        _orders.Verify(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TwoDesignsOfSameSizeRemainSeparate()
    {
        var first = AddDesign("Design 1"); var second = AddDesign("Design 2");
        var result = await Service.CreateAsync(new CreateOrderRequest
        {
            Items = [Line(first.Id, "first"), Line(second.Id, "second")]
        });
        result.Items.Should().HaveCount(2);
        result.Items.Select(i => i.DesignId).Should().Equal(first.Id, second.Id);
        result.Total.Should().Be(990);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("foreign")]
    [InlineData("unknown")]
    [InlineData("none-available")]
    public async Task InvalidDesignIsRejected(string scenario)
    {
        var design = AddDesign("Design", scenario != "inactive" && scenario != "none-available");
        if (scenario == "foreign") design.ProductId = Guid.NewGuid();
        var id = scenario == "unknown" ? Guid.NewGuid() : scenario == "none-available" ? (Guid?)null : design.Id;
        var action = () => Service.CreateAsync(new CreateOrderRequest { Items = [Line(id)] });
        await action.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task DuplicateTrimmedCartIdsAreRejected()
    {
        var action = () => Service.CreateAsync(new CreateOrderRequest { Items = [Line(null, "x"), Line(null, " x ")] });
        await action.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AdminEditPreservesDisabledDesignAndOldPriceWithoutCatalogueLookup()
    {
        var oldId = Guid.NewGuid();
        var order = ExistingOrder(oldId);
        SetupUpdate(order);
        var line = Line();
        // Simulate an older client which omits designId entirely.
        line = JsonSerializer.Deserialize<CartItemDto>(JsonSerializer.Serialize(new
        {
            CartId = "line", ProductId = _product.Id.ToString(), OptionLabel = "8 bitar", Quantity = 2
        }))!;
        var result = await Service.UpdateAsync(order.Id, new UpdateOrderRequest { Items = [line] });
        result.Items[0].DesignId.Should().Be(oldId);
        result.Items[0].DesignName.Should().Be("Historical design");
        result.Items[0].Price.Should().Be(400);
        result.Total.Should().Be(800);
        _products.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExplicitDesignChangeIsValidatedPreservesPriceAndRequiresReprint()
    {
        var order = ExistingOrder(Guid.NewGuid()); SetupUpdate(order);
        var design = AddDesign("New design");
        var result = await Service.UpdateAsync(order.Id, new UpdateOrderRequest { Items = [Line(design.Id)] });
        result.Items[0].DesignId.Should().Be(design.Id);
        result.Items[0].Price.Should().Be(400);
        result.IsPrinted.Should().BeFalse();
    }

    [Fact]
    public void JsonDistinguishesOmittedDesignFromExplicitNull()
    {
        JsonSerializer.Deserialize<CartItemDto>("{}")!.DesignIdSpecified.Should().BeFalse();
        JsonSerializer.Deserialize<CartItemDto>("{\"DesignId\":null}")!.DesignIdSpecified.Should().BeTrue();
    }

    private Order ExistingOrder(Guid designId) => new()
    {
        Id = Guid.NewGuid(), IsPrinted = true,
        Items = [new CartItem
        {
            CartId = "line", ProductId = _product.Id.ToString(), Name = "Historical cake",
            OptionLabel = "8 bitar", Price = 400, TaxRate = 12, Quantity = 1,
            DesignId = designId, DesignName = "Historical design", DesignImageUrl = "old.webp"
        }]
    };

    private void SetupUpdate(Order order)
    {
        _orders.Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        _orders.Setup(r => r.SaveOrderUpdateAsync(order, It.IsAny<IReadOnlyList<CartItem>>(), It.IsAny<CancellationToken>()))
            .Callback<Order, IReadOnlyList<CartItem>, CancellationToken>((o, items, _) => o.Items = items.ToList())
            .Returns(Task.CompletedTask);
    }
}
