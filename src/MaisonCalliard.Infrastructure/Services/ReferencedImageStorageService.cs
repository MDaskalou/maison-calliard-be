using MaisonCalliard.Application.Files;
using MaisonCalliard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MaisonCalliard.Infrastructure.Services;

// All cleanup paths use this decorator, including catalogue updates and optimization.
internal sealed class ReferencedImageStorageService(IFileStorageService inner, AppDbContext context) : IFileStorageService
{
    public Task<string> SaveAsync(Stream stream, string fileName, string contentType, CancellationToken cancellationToken = default) =>
        inner.SaveAsync(stream, fileName, contentType, cancellationToken);

    public async Task DeleteAsync(string fileUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileUrl)) return;
        if (await context.CartItems.AnyAsync(i => i.ImageUrl == fileUrl || i.DesignImageUrl == fileUrl, cancellationToken)
            || await context.ProductDesigns.AnyAsync(d => d.ImageUrl == fileUrl, cancellationToken)
            || await context.Products.AnyAsync(p => p.ImageUrl == fileUrl, cancellationToken)
            || await context.NewsItems.AnyAsync(n => n.ImageUrl == fileUrl, cancellationToken)
            || await context.MenuItems.AnyAsync(m => m.ImageUrl == fileUrl, cancellationToken)) return;
        await inner.DeleteAsync(fileUrl, cancellationToken);
    }
}
