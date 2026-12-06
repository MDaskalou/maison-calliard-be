using MaisonCalliard.Domain.Entities;

namespace MaisonCalliard.Domain.Repositories;

public interface IProductDesignRepository
{
    Task AddAsync(ProductDesign design, CancellationToken cancellationToken = default);
    Task UpdateAsync(ProductDesign design, CancellationToken cancellationToken = default);
}
