using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Data;

namespace MaisonCalliard.Infrastructure.Repositories;

internal sealed class ProductDesignRepository(AppDbContext context) : IProductDesignRepository
{
    public async Task AddAsync(ProductDesign design, CancellationToken cancellationToken = default)
    {
        context.ProductDesigns.Add(design);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(ProductDesign design, CancellationToken cancellationToken = default)
    {
        context.ProductDesigns.Update(design);
        await context.SaveChangesAsync(cancellationToken);
    }
}
