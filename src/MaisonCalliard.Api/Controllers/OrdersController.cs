using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Receipts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MaisonCalliard.Api.Controllers;

[ApiController]
[Route("api/orders")]
public sealed class OrdersController : ControllerBase
{
    private readonly IOrderService _orderService;
    private readonly ILogger<OrdersController> _logger;

    public OrdersController(IOrderService orderService, ILogger<OrdersController> logger)
    {
        _orderService = orderService;
        _logger = logger;
    }

    [Authorize(Roles = "admin")]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        var orders = await _orderService.GetAllAsync(includeArchived, cancellationToken);
        return Ok(orders);
    }

    [Authorize(Roles = "admin")]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var order = await _orderService.GetByIdAsync(id, cancellationToken);
        return order is null ? NotFound() : Ok(order);
    }

    [AllowAnonymous]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrderRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { title = ex.Message });
        }
    }

    [AllowAnonymous]
    [HttpPut("{id:guid}/checkout")]
    public async Task<IActionResult> UpdateCheckout(Guid id, [FromBody] UpdateCheckoutRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.UpdateCheckoutAsync(id, request, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = CheckoutUpdateMessages.NotFound });
        }
        catch (CheckoutDraftConflictException ex)
        {
            _logger.LogWarning(ex, "Checkout draft {OrderId} can no longer be reused.", id);
            return Conflict(new { message = ex.Message });
        }
        catch (PaymentPreparationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = PaymentPreparationException.RetryMessage });
        }
        catch (InvalidOperationException ex) when (ex.Message == CheckoutUpdateMessages.NotUpdatable)
        {
            return BadRequest(new { message = CheckoutUpdateMessages.NotUpdatable });
        }
    }

    [Authorize(Roles = "admin")]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateOrderRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.UpdateAsync(id, request, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (OrderConcurrencyException ex)
        {
            _logger.LogWarning(ex, "Order update conflict for order {OrderId}.", id);
            return Conflict(new { title = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { title = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Order update failed for order {OrderId}.", id);
            throw;
        }
    }

    [Authorize(Roles = "admin")]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateOrderStatusRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.UpdateStatusAsync(id, request, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { title = ex.Message });
        }
    }

    [Authorize(Roles = "admin")]
    [HttpPost("{orderId}/receipt/resend")]
    public async Task<IActionResult> ResendReceipt(string orderId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(orderId, out var id))
        {
            return NotFound();
        }

        try
        {
            await _orderService.ResendReceiptAsync(id, cancellationToken);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (OrderReceiptDeliveryException ex)
        {
            _logger.LogError(ex, "Receipt resend failed for order {OrderId}.", id);
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Kunde inte skicka kvittot just nu." });
        }
    }

    [Authorize(Roles = "admin")]
    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.ArchiveAsync(id, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize(Roles = "admin")]
    [HttpPost("{id:guid}/unarchive")]
    public async Task<IActionResult> Unarchive(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _orderService.UnarchiveAsync(id, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize(Roles = "admin")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _orderService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
