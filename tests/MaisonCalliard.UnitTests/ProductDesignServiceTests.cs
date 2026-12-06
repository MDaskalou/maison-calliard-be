using FluentAssertions;
using MaisonCalliard.Application.Files;
using MaisonCalliard.Application.Products;
using MaisonCalliard.Application.Products.Dtos;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using Moq;

namespace MaisonCalliard.UnitTests;

public sealed class ProductDesignServiceTests
{
    private readonly Mock<IProductRepository> _products = new();
    private readonly Mock<IProductDesignRepository> _designs = new();
    private readonly Mock<IFileStorageService> _storage = new();
    private readonly Product _product = new() { Id = Guid.NewGuid() };
    private ProductDesignService Service => new(_products.Object, _designs.Object, _storage.Object);

    public ProductDesignServiceTests()
    {
        _products.Setup(r => r.GetByIdAsync(_product.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_product);
        _storage.Setup(s => s.SaveAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("new.webp");
        _designs.Setup(r => r.AddAsync(It.IsAny<ProductDesign>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _designs.Setup(r => r.UpdateAsync(It.IsAny<ProductDesign>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task ProductAvailabilityAndSelectionFollowAvailableDesignCount()
    {
        var productService = new ProductService(_products.Object, _storage.Object);
        _products.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { _product });
        var legacy = (await productService.GetAllAsync()).Single();
        legacy.CanOrder.Should().BeTrue(); legacy.DesignSelectionRequired.Should().BeFalse();
        _product.Designs.Add(new ProductDesign { Id = Guid.NewGuid(), ProductId = _product.Id, IsAvailable = false });
        var disabled = (await productService.GetAllAsync()).Single();
        disabled.IsAvailable.Should().BeTrue(); disabled.CanOrder.Should().BeFalse();
        _product.Designs[0].IsAvailable = true;
        (await productService.GetAllAsync()).Single().DesignSelectionRequired.Should().BeFalse();
        _product.Designs.Add(new ProductDesign { Id = Guid.NewGuid(), ProductId = _product.Id });
        (await productService.GetAllAsync()).Single().DesignSelectionRequired.Should().BeTrue();
    }

    [Fact]
    public async Task CreateRequiresImageButTranslationsAreOptional()
    {
        var action = () => Service.SaveAsync(_product.Id, null, new SaveProductDesignRequest { Name = "Design" }, null, null, null);
        await action.Should().ThrowAsync<ArgumentException>();
        using var stream = new MemoryStream([1]);
        var dto = await Service.SaveAsync(_product.Id, null, new SaveProductDesignRequest { Name = " Design ", NameEn = " " }, stream, "x.png", "image/png");
        dto.Name.Should().Be("Design"); dto.NameEn.Should().BeNull(); dto.NameSe.Should().BeNull();
        dto.Id.Should().NotBeEmpty(); dto.ImageUrl.Should().Be("new.webp");
    }

    [Fact]
    public async Task EditKeepsStableIdAndCanRemoveOptionalTranslation()
    {
        var design = new ProductDesign { Id = Guid.NewGuid(), ProductId = _product.Id, Name = "Old", NameEn = "Old EN", ImageUrl = "old.webp" };
        _product.Designs.Add(design);
        var dto = await Service.SaveAsync(_product.Id, design.Id, new SaveProductDesignRequest { Name = "New" }, null, null, null);
        dto.Id.Should().Be(design.Id); dto.Name.Should().Be("New"); dto.NameEn.Should().BeNull(); dto.ImageUrl.Should().Be("old.webp");
    }

    [Fact]
    public async Task FailedInsertCleansUpNewUpload()
    {
        _designs.Setup(r => r.AddAsync(It.IsAny<ProductDesign>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        using var stream = new MemoryStream([1]);
        var action = () => Service.SaveAsync(_product.Id, null, new SaveProductDesignRequest { Name = "Design" }, stream, "x.png", "image/png");
        await action.Should().ThrowAsync<InvalidOperationException>();
        _storage.Verify(s => s.DeleteAsync("new.webp", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CannotEditDesignFromOtherProduct()
    {
        var action = () => Service.SetAvailabilityAsync(_product.Id, Guid.NewGuid(), false);
        await action.Should().ThrowAsync<KeyNotFoundException>();
    }
}
