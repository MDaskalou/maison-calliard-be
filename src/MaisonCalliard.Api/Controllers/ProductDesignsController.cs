using MaisonCalliard.Application.Products;
using MaisonCalliard.Application.Products.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MaisonCalliard.Api.Controllers;

[ApiController]
[Authorize(Roles = "admin")]
[Route("api/products/{productId:guid}/designs")]
public sealed class ProductDesignsController(IProductDesignService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(Guid productId, CancellationToken cancellationToken)
    {
        try { return Ok(await service.GetAllAsync(productId, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    [HttpPost]
    public Task<IActionResult> Create(Guid productId, [FromForm] SaveProductDesignRequest request,
        IFormFile? image, CancellationToken cancellationToken) => Save(productId, null, request, image, cancellationToken);

    [HttpPut("{designId:guid}")]
    public Task<IActionResult> Update(Guid productId, Guid designId, [FromForm] SaveProductDesignRequest request,
        IFormFile? image, CancellationToken cancellationToken) => Save(productId, designId, request, image, cancellationToken);

    [HttpPatch("{designId:guid}/availability")]
    public async Task<IActionResult> SetAvailability(Guid productId, Guid designId,
        [FromBody] SetDesignAvailabilityRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await service.SetAvailabilityAsync(productId, designId, request.IsAvailable, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    private async Task<IActionResult> Save(Guid productId, Guid? designId, SaveProductDesignRequest request,
        IFormFile? image, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = image?.OpenReadStream();
            var result = await service.SaveAsync(productId, designId, request, stream, image?.FileName, image?.ContentType, cancellationToken);
            return designId.HasValue ? Ok(result) : CreatedAtAction(nameof(GetAll), new { productId }, result);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException ex) { return BadRequest(new { title = ex.Message }); }
    }
}
