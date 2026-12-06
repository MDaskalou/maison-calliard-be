using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;

namespace MaisonCalliard.Application.Orders;

public interface IOrderService
{
    Task<IReadOnlyList<OrderDto>> GetAllAsync(bool includeArchived = false, CancellationToken cancellationToken = default);
    Task<OrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<OrderDto> CreateAsync(CreateOrderRequest request, CancellationToken cancellationToken = default);
    Task<OrderDto> UpdateAsync(Guid id, UpdateOrderRequest request, CancellationToken cancellationToken = default);
    Task<OrderDto> UpdateCheckoutAsync(Guid id, UpdateCheckoutRequest request, CancellationToken cancellationToken = default);
    Task<OrderDto> UpdateStatusAsync(Guid id, UpdateOrderStatusRequest request, CancellationToken cancellationToken = default);
    Task<OrderDto> ArchiveAsync(Guid id, CancellationToken cancellationToken = default);
    Task<OrderDto> UnarchiveAsync(Guid id, CancellationToken cancellationToken = default);
    Task ResendReceiptAsync(Guid id, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

internal sealed class OrderService : IOrderService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly IOrderReceiptService _orderReceiptService;
    private readonly IPaymentService _paymentService;

    public OrderService(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IOrderReceiptService orderReceiptService,
        IPaymentService paymentService)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _orderReceiptService = orderReceiptService;
        _paymentService = paymentService;
    }

    public async Task<IReadOnlyList<OrderDto>> GetAllAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        var orders = await _orderRepository.GetAllAsync(includeArchived, cancellationToken);
        return orders.Select(MapToDto).ToList();
    }

    public async Task<OrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken);
        return order is null ? null : MapToDto(order);
    }

    public async Task<OrderDto> CreateAsync(CreateOrderRequest request, CancellationToken cancellationToken = default)
    {
        ValidateCreateOrderRequest(request);

        var orderItems = new List<CartItem>();
        foreach (var item in request.Items)
        {
            orderItems.Add(await CreateVerifiedOrderItemAsync(item, cancellationToken));
        }

        var order = new Order
        {
            Id = Guid.NewGuid(),
            Items = orderItems,
            PickupDateTime = request.PickupDateTime,
            Location = request.Location,
            CustomerName = request.CustomerName,
            CustomerAddress = string.IsNullOrWhiteSpace(request.CustomerAddress)
                ? null
                : request.CustomerAddress.Trim(),
            Email = request.Email,
            Phone = request.Phone,
            Message = request.Message,
            Status = OrderStatus.AwaitingPayment,
            CreatedAt = DateTime.UtcNow
        };

        order.Total = CalculateTotal(order.Items);
        order.TaxAmount = CalculateVatBreakdown(order.Items).Sum(v => v.TaxAmount);

        await _orderRepository.AddAsync(order, cancellationToken);
        return MapToDto(order);
    }

    public async Task<OrderDto> UpdateAsync(Guid id, UpdateOrderRequest request, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {id} not found.");

        ValidateUpdateOrderRequest(request);

        var paidAt = order.PaidAt;
        var paymentMethod = order.PaymentMethod;
        var stripeSessionId = order.StripeSessionId;
        var stripePaymentIntentId = order.StripePaymentIntentId;
        var receiptNumber = order.ReceiptNumber;
        var isPrinted = order.IsPrinted;
        var customerAddress = order.CustomerAddress;
        var receiptSentAt = order.ReceiptSentAt;
        var customerEmailSentAt = order.CustomerEmailSentAt;
        var internalNotificationSentAt = order.InternalNotificationSentAt;
        var createdAt = order.CreatedAt;

        var orderItems = new List<CartItem>();
        foreach (var item in request.Items)
        {
            var existing = order.Items.FirstOrDefault(i => i.CartId == item.CartId.Trim()
                && !string.IsNullOrWhiteSpace(item.CartId));
            if (existing is not null && Guid.TryParse(existing.ProductId, out var existingProductId)
                && existingProductId == Guid.Parse(item.ProductId) && existing.OptionLabel == item.OptionLabel
                && (!item.DesignIdSpecified || item.DesignId == existing.DesignId))
            {
                // Preserve snapshots even if the catalogue entry is renamed, disabled or deleted.
                orderItems.Add(new CartItem
                {
                    CartId = existing.CartId, ProductId = existing.ProductId, Name = existing.Name,
                    ImageUrl = existing.ImageUrl, OptionLabel = existing.OptionLabel, Price = existing.Price,
                    TaxRate = existing.TaxRate, Quantity = item.Quantity, IsPaid = ResolveIsPaid(item.IsPaid),
                    DesignId = existing.DesignId, DesignName = existing.DesignName,
                    DesignNameSe = existing.DesignNameSe, DesignNameEn = existing.DesignNameEn,
                    DesignImageUrl = existing.DesignImageUrl, DesignImagePosition = existing.DesignImagePosition
                });
            }
            else
            {
                var verified = await CreateVerifiedOrderItemAsync(item, cancellationToken);
                // Changing just the design does not reprice an already ordered size.
                if (existing is not null && existing.ProductId == verified.ProductId
                    && existing.OptionLabel == verified.OptionLabel)
                {
                    verified.Name = existing.Name;
                    verified.ImageUrl = existing.ImageUrl;
                    verified.Price = existing.Price;
                    verified.TaxRate = existing.TaxRate;
                }
                orderItems.Add(verified);
            }
        }

        var designChanged = orderItems.Any(i => order.Items.Any(old => old.CartId == i.CartId && old.DesignId != i.DesignId));

        order.PickupDateTime = request.PickupDateTime;
        order.Location = request.Location;
        order.CustomerName = request.CustomerName;
        order.Email = request.Email;
        order.Phone = request.Phone;
        order.Message = request.Message;
        order.Status = request.Status;
        order.Total = CalculateTotal(orderItems);
        order.TaxAmount = CalculateVatBreakdown(orderItems).Sum(v => v.TaxAmount);

        order.PaidAt = paidAt;
        order.PaymentMethod = paymentMethod;
        order.StripeSessionId = stripeSessionId;
        order.StripePaymentIntentId = stripePaymentIntentId;
        order.ReceiptNumber = receiptNumber;
        order.IsPrinted = designChanged ? false : isPrinted;
        order.CustomerAddress = customerAddress;
        order.ReceiptSentAt = receiptSentAt;
        order.CustomerEmailSentAt = customerEmailSentAt;
        order.InternalNotificationSentAt = internalNotificationSentAt;
        order.CreatedAt = createdAt;

        await _orderRepository.SaveOrderUpdateAsync(order, orderItems, cancellationToken);
        return MapToDto(order);
    }

    public async Task<OrderDto> UpdateCheckoutAsync(Guid id, UpdateCheckoutRequest request, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException(CheckoutUpdateMessages.NotFound);

        if (!CanUpdateUnpaidCheckout(order))
        {
            throw new InvalidOperationException(CheckoutUpdateMessages.NotUpdatable);
        }

        var emailChanged = !string.Equals(order.Email, request.Email, StringComparison.Ordinal);
        await _paymentService.EnsureUnpaidCheckoutReusableAsync(
            order.StripePaymentIntentId,
            order.StripeSessionId,
            order.Location,
            request.Email,
            emailChanged,
            cancellationToken);

        order.PickupDateTime = request.PickupDateTime;
        order.CustomerName = request.CustomerName;
        order.CustomerAddress = string.IsNullOrWhiteSpace(request.CustomerAddress)
            ? null
            : request.CustomerAddress.Trim();
        order.Email = request.Email;
        order.Phone = request.Phone;
        order.Message = request.Message;

        await _orderRepository.UpdateAsync(order, cancellationToken);
        return MapToDto(order);
    }

    public async Task<OrderDto> UpdateStatusAsync(Guid id, UpdateOrderStatusRequest request, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {id} not found.");

        if (request.Status == OrderStatus.Pending && order.Status == OrderStatus.AwaitingPayment)
        {
            throw new InvalidOperationException("Order cannot be activated until payment is confirmed.");
        }

        if (request.Status == OrderStatus.Paid)
        {
            await _orderRepository.MarkAsPaidAsync(
                order,
                DateTime.UtcNow,
                order.PaymentMethod ?? "Manuell betalning",
                order.StripePaymentIntentId,
                order.StripeSessionId,
                cancellationToken);

            // Manual payment status changes do not verify a Stripe card payment
            // and must not trigger the paid-card email pipeline.
            return MapToDto(order);
        }

        order.Status = request.Status;
        await _orderRepository.UpdateAsync(order, cancellationToken);
        return MapToDto(order);
    }

    public async Task<OrderDto> ArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {id} not found.");

        order.Archive(DateTimeOffset.UtcNow);
        await _orderRepository.UpdateAsync(order, cancellationToken);
        return MapToDto(order);
    }

    public async Task<OrderDto> UnarchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {id} not found.");

        order.Unarchive();
        await _orderRepository.UpdateAsync(order, cancellationToken);
        return MapToDto(order);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {id} not found.");

        await _orderRepository.DeleteAsync(order, cancellationToken);
    }

    public async Task ResendReceiptAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _orderReceiptService.ResendReceiptAsync(id, cancellationToken);
    }

    private static OrderDto MapToDto(Order order)
    {
        return new OrderDto
        {
            Id = order.Id,
            ReceiptNumber = order.ReceiptNumber,
            StripeSessionId = order.StripeSessionId,
            StripePaymentIntentId = order.StripePaymentIntentId,
            Items = order.Items.Select(i => new CartItemDto
            {
                CartId = i.CartId,
                ProductId = i.ProductId,
                Name = i.Name,
                ImageUrl = i.ImageUrl,
                DesignId = i.DesignId,
                DesignName = i.DesignName,
                DesignNameSe = i.DesignNameSe,
                DesignNameEn = i.DesignNameEn,
                DesignImageUrl = i.DesignImageUrl,
                DesignImagePosition = i.DesignImagePosition,
                OptionLabel = i.OptionLabel,
                Price = i.Price,
                UnitPrice = i.Price,
                LineTotal = Math.Round(i.Price * i.Quantity, 2, MidpointRounding.AwayFromZero),
                Quantity = i.Quantity,
                TaxRate = i.TaxRate,
                IsPaid = i.IsPaid
            }).ToList(),
            Total = order.Total,
            TaxAmount = order.TaxAmount,
            VatBreakdown = CalculateVatBreakdown(order.Items),
            PickupDateTime = order.PickupDateTime,
            Location = order.Location,
            CustomerName = order.CustomerName,
            CustomerAddress = order.CustomerAddress,
            Email = order.Email,
            Phone = order.Phone,
            Message = order.Message,
            Status = order.Status,
            PaymentMethod = order.PaymentMethod,
            PaidAt = order.PaidAt,
            IsPrinted = order.IsPrinted,
            CustomerEmailSentAt = order.CustomerEmailSentAt ?? order.ReceiptSentAt,
            InternalNotificationSentAt = order.InternalNotificationSentAt,
            ArchivedAt = order.ArchivedAt,
            Seller = new SellerDto(),
            CreatedAt = order.CreatedAt
        };
    }

    private static bool CanUpdateUnpaidCheckout(Order order)
    {
        if (order.Status != OrderStatus.AwaitingPayment || order.PaidAt is not null)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(order.StripePaymentIntentId)
            || !string.IsNullOrWhiteSpace(order.StripeSessionId);
    }

    private static void ValidateCreateOrderRequest(CreateOrderRequest request)
    {
        ValidateCartIds(request.Items);
        if (request.Items.Count == 0)
        {
            throw new ArgumentException("At least one order item is required.");
        }

        foreach (var item in request.Items)
        {
            if (string.IsNullOrWhiteSpace(item.ProductId) || !Guid.TryParse(item.ProductId, out _))
            {
                throw new ArgumentException("Order item ProductId must be a valid product id.");
            }

            if (item.Quantity < 1)
            {
                throw new ArgumentException("Order item quantity must be greater than zero.");
            }
        }
    }

    private static void ValidateUpdateOrderRequest(UpdateOrderRequest request)
    {
        ValidateCartIds(request.Items);
        if (request.Items.Count == 0)
        {
            throw new ArgumentException("At least one order item is required.");
        }

        foreach (var item in request.Items)
        {
            if (string.IsNullOrWhiteSpace(item.ProductId) || !Guid.TryParse(item.ProductId, out _))
            {
                throw new ArgumentException("Order item ProductId must be a valid product id.");
            }

            if (item.Quantity < 1)
            {
                throw new ArgumentException("Order item quantity must be greater than zero.");
            }
        }
    }

    private static void ValidateCartIds(IEnumerable<CartItemDto> items)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
            if (!string.IsNullOrWhiteSpace(item.CartId) && !ids.Add(item.CartId.Trim()))
                throw new ArgumentException("CartId must be unique within an order.");
    }

    private async Task<CartItem> CreateVerifiedOrderItemAsync(CartItemDto item, CancellationToken cancellationToken)
    {
        var productId = Guid.Parse(item.ProductId);
        var product = await _productRepository.GetByIdAsync(productId, cancellationToken)
            ?? throw new ArgumentException($"Product {item.ProductId} was not found.");

        if (!product.IsAvailable)
        {
            throw new ArgumentException($"Product {item.ProductId} is not available.");
        }

        ProductDesign? design = null;
        if (item.DesignId.HasValue)
        {
            design = product.Designs.SingleOrDefault(d => d.Id == item.DesignId && d.ProductId == product.Id && d.IsAvailable)
                ?? throw new ArgumentException("Design is not available for this product.");
        }
        else if (product.Designs.Count > 0)
        {
            var available = product.Designs.Where(d => d.IsAvailable).ToList();
            if (available.Count == 0) throw new ArgumentException("This product has no available designs.");
            if (available.Count > 1) throw new ArgumentException("A design must be selected for this product.");
            design = available[0];
        }

        var option = product.PriceOptions.FirstOrDefault(priceOption =>
            string.Equals(priceOption.Label, item.OptionLabel, StringComparison.Ordinal));

        if (option is null)
        {
            throw new ArgumentException($"Price option '{item.OptionLabel}' is not available for product {item.ProductId}.");
        }

        var taxRate = product.TaxRate.HasValue
            ? Convert.ToDecimal(product.TaxRate.Value)
            : 12m;

        if (taxRate <= 0 || taxRate > 100)
        {
            throw new ArgumentException($"Product {item.ProductId} has an invalid tax rate.");
        }

        return new CartItem
        {
            Id = Guid.NewGuid(),
            CartId = string.IsNullOrWhiteSpace(item.CartId) ? Guid.NewGuid().ToString("N") : item.CartId.Trim(),
            ProductId = product.Id.ToString(),
            Name = string.IsNullOrWhiteSpace(product.Name.Se) ? product.Name.En : product.Name.Se,
            ImageUrl = product.ImageUrl,
            DesignId = design?.Id,
            DesignName = design?.Name,
            DesignNameSe = design?.NameSe,
            DesignNameEn = design?.NameEn,
            DesignImageUrl = design?.ImageUrl,
            DesignImagePosition = design?.ImagePosition,
            OptionLabel = option.Label,
            Price = option.Price,
            Quantity = item.Quantity,
            TaxRate = taxRate,
            IsPaid = ResolveIsPaid(item.IsPaid)
        };
    }

    private static bool ResolveIsPaid(bool? isPaid) => isPaid != false;

    private static decimal CalculateTotal(IEnumerable<CartItem> items)
    {
        return Math.Round(items.Sum(i => i.Price * i.Quantity), 2, MidpointRounding.AwayFromZero);
    }

    private static List<VatBreakdownDto> CalculateVatBreakdown(IEnumerable<CartItem> items)
    {
        return items
            .GroupBy(i => i.TaxRate)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var grossAmount = Math.Round(g.Sum(i => i.Price * i.Quantity), 2, MidpointRounding.AwayFromZero);
                var netAmount = Math.Round(grossAmount / (1 + (g.Key / 100m)), 2, MidpointRounding.AwayFromZero);

                return new VatBreakdownDto
                {
                    TaxRate = g.Key,
                    NetAmount = netAmount,
                    TaxAmount = grossAmount - netAmount,
                    GrossAmount = grossAmount
                };
            })
            .ToList();
    }
}
