using System.Text.RegularExpressions;
using MaisonCalliard.Application.Files;
using MaisonCalliard.Application.Products.Dtos;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;

namespace MaisonCalliard.Application.Products;

public interface IProductDesignService
{
    Task<IReadOnlyList<ProductDesignDto>> GetAllAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<ProductDesignDto> SaveAsync(Guid productId, Guid? designId, SaveProductDesignRequest request,
        Stream? image, string? fileName, string? contentType, CancellationToken cancellationToken = default);
    Task<ProductDesignDto> SetAvailabilityAsync(Guid productId, Guid designId, bool available, CancellationToken cancellationToken = default);
}

internal sealed class ProductDesignService(IProductRepository products, IProductDesignRepository designs,
    IFileStorageService storage) : IProductDesignService
{
    public async Task<IReadOnlyList<ProductDesignDto>> GetAllAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await GetProductAsync(productId, cancellationToken);
        return product.Designs.OrderBy(d => d.SortOrder).ThenBy(d => d.Id).Select(MapToDto).ToList();
    }

    public async Task<ProductDesignDto> SaveAsync(Guid productId, Guid? designId, SaveProductDesignRequest request,
        Stream? image, string? fileName, string? contentType, CancellationToken cancellationToken = default)
    {
        var product = await GetProductAsync(productId, cancellationToken);
        var design = designId.HasValue
            ? product.Designs.SingleOrDefault(d => d.Id == designId.Value)
                ?? throw new KeyNotFoundException("Design not found for this product.")
            : new ProductDesign { Id = Guid.NewGuid(), ProductId = productId };

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200
            || request.NameSe?.Trim().Length > 200 || request.NameEn?.Trim().Length > 200)
            throw new ArgumentException("A design name is required; names may contain at most 200 characters.");
        var position = request.ImagePosition?.Trim() ?? "50% 50%";
        if (!Regex.IsMatch(position, @"^(100|[0-9]{1,2})% (100|[0-9]{1,2})%$"))
            throw new ArgumentException("ImagePosition must contain two percentages between 0 and 100.");
        if (!designId.HasValue && image is null)
            throw new ArgumentException("A design image is required.");

        var oldImage = design.ImageUrl;
        string? uploaded = null;
        if (image is not null)
            uploaded = await storage.SaveAsync(image, fileName ?? "image", contentType ?? "application/octet-stream", cancellationToken);
        design.Name = request.Name.Trim();
        design.NameSe = Normalize(request.NameSe);
        design.NameEn = Normalize(request.NameEn);
        design.ImagePosition = position;
        design.IsAvailable = request.IsAvailable;
        design.SortOrder = request.SortOrder;
        design.ImageUrl = uploaded ?? oldImage;
        try
        {
            if (designId.HasValue) await designs.UpdateAsync(design, cancellationToken);
            else await designs.AddAsync(design, cancellationToken);
        }
        catch
        {
            if (uploaded is not null) await storage.DeleteAsync(uploaded, CancellationToken.None);
            throw;
        }
        if (uploaded is not null && oldImage.Length > 0)
            await storage.DeleteAsync(oldImage, cancellationToken);
        return MapToDto(design);
    }

    public async Task<ProductDesignDto> SetAvailabilityAsync(Guid productId, Guid designId, bool available,
        CancellationToken cancellationToken = default)
    {
        var product = await GetProductAsync(productId, cancellationToken);
        var design = product.Designs.SingleOrDefault(d => d.Id == designId)
            ?? throw new KeyNotFoundException("Design not found for this product.");
        design.IsAvailable = available;
        await designs.UpdateAsync(design, cancellationToken);
        return MapToDto(design);
    }

    private async Task<Product> GetProductAsync(Guid id, CancellationToken cancellationToken) =>
        await products.GetByIdAsync(id, cancellationToken) ?? throw new KeyNotFoundException("Product not found.");

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static ProductDesignDto MapToDto(ProductDesign design) => new()
    {
        Id = design.Id, Name = design.Name, NameSe = design.NameSe, NameEn = design.NameEn,
        ImageUrl = design.ImageUrl, ImagePosition = design.ImagePosition,
        IsAvailable = design.IsAvailable, SortOrder = design.SortOrder
    };
}
