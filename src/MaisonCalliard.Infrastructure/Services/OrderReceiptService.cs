using System.Net.Mail;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaisonCalliard.Infrastructure.Services;

internal sealed class OrderReceiptService : IOrderReceiptService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IOrderReceiptSender _sender;
    private readonly ReceiptOptions _receiptOptions;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OrderReceiptService> _logger;
    private readonly bool _skipDisabledTestEmails;

    public OrderReceiptService(
        IOrderRepository orderRepository,
        IOrderReceiptSender sender,
        IOptions<ReceiptOptions> receiptOptions,
        IConfiguration configuration,
        ILogger<OrderReceiptService> logger,
        IHostEnvironment? environment = null)
    {
        _orderRepository = orderRepository;
        _sender = sender;
        _receiptOptions = receiptOptions.Value;
        _configuration = configuration;
        _logger = logger;
        var stripeKeys = configuration.GetSection("Stripe").AsEnumerable()
            .Where(item => item.Key.EndsWith(":SecretKey", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        _skipDisabledTestEmails = environment is not null
            && (environment.IsDevelopment() || environment.IsStaging())
            && configuration.GetValue<bool?>("Resend:Enabled") == false
            && stripeKeys.Length > 0
            && stripeKeys.All(key => key!.StartsWith("sk_test_", StringComparison.Ordinal));
    }

    public async Task TrySendReceiptAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(orderId, cancellationToken);
        if (order is null)
        {
            _logger.LogWarning("Order {OrderId} not found for receipt.", orderId);
            return;
        }

        if (!IsPaidOrder(order))
        {
            _logger.LogWarning("Skipping paid-order emails for unpaid order {OrderId}.", order.Id);
            return;
        }

        if (_skipDisabledTestEmails)
        {
            _logger.LogInformation("Paid-order emails intentionally disabled for test order {OrderId}; send timestamps unchanged.", order.Id);
            return;
        }

        _logger.LogInformation("Order {OrderId} status is {Status} at receipt send time.", order.Id, order.Status);

        var customerEmailSentAt = order.CustomerEmailSentAt ?? order.ReceiptSentAt;
        if (order.CustomerEmailSentAt is null && order.ReceiptSentAt is not null)
        {
            order.CustomerEmailSentAt = order.ReceiptSentAt;
        }

        if (customerEmailSentAt is null && string.IsNullOrWhiteSpace(order.Email))
        {
            _logger.LogWarning("Order {OrderId} has no email; receipt skipped.", orderId);
        }
        else if (customerEmailSentAt is null)
        {
            var model = MapToModel(order);
            var subject = OrderReceiptEmailRenderer.RenderSubject(model);
            var html = OrderReceiptEmailRenderer.RenderHtml(model, _receiptOptions);

            var sent = await _sender.SendAsync(order.Email, subject, html, cancellationToken);
            if (sent)
            {
                var sentAt = DateTime.UtcNow;
                order.ReceiptSentAt = sentAt;
                order.CustomerEmailSentAt = sentAt;
                _logger.LogInformation("Order receipt sent for {OrderId} to {Email}.", orderId, order.Email);
            }
        }

        if (order.InternalNotificationSentAt is null)
        {
            await TrySendInternalNotificationAsync(order, cancellationToken);
        }

        // Persist accepted sends before failing the webhook so its retry only
        // attempts notifications still pending in the database.
        await _orderRepository.UpdateAsync(order, cancellationToken);
        if (order.InternalNotificationSentAt is null || order.CustomerEmailSentAt is null)
        {
            throw new OrderReceiptDeliveryException("Paid-order email acceptance is still pending.");
        }
    }

    public async Task ResendReceiptAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(orderId, cancellationToken)
            ?? throw new KeyNotFoundException($"Order {orderId} not found.");

        if (!IsPaidOrder(order))
        {
            throw new InvalidOperationException("Ordern är inte betald.");
        }

        var email = NormalizeEmail(order.Email);
        if (email is null)
        {
            _logger.LogWarning("Order {OrderId} has no valid email; receipt resend skipped.", orderId);
            throw new InvalidOperationException("Ordern saknar e-postadress.");
        }

        var model = MapToModel(order);
        var subject = OrderReceiptEmailRenderer.RenderSubject(model);
        var html = OrderReceiptEmailRenderer.RenderHtml(model, _receiptOptions);

        bool sent;
        try
        {
            sent = await _sender.SendAsync(email, subject, html, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Receipt resend failed for order {OrderId} to {Email}.", orderId, email);
            throw new OrderReceiptDeliveryException("Receipt email provider failed.", ex);
        }

        if (!sent)
        {
            _logger.LogError("Receipt resend was not accepted for order {OrderId} to {Email}.", orderId, email);
            throw new OrderReceiptDeliveryException("Receipt email provider failed.");
        }

        var sentAt = DateTime.UtcNow;
        order.ReceiptSentAt = sentAt;
        order.CustomerEmailSentAt = sentAt;
        await _orderRepository.UpdateAsync(order, cancellationToken);

        _logger.LogInformation("Order receipt resent for {OrderId} to {Email}.", orderId, email);
    }

    private async Task TrySendInternalNotificationAsync(Order order, CancellationToken cancellationToken)
    {
        var recipients = GetOrderNotificationEmails();
        if (recipients.Count == 0)
        {
            _logger.LogWarning("Internal notification recipients are missing or invalid for {OrderId}.", order.Id);
            return;
        }

        var model = MapToModel(order);
        var subject = InternalOrderNotificationEmailRenderer.RenderSubject(model);
        var html = InternalOrderNotificationEmailRenderer.RenderHtml(model);

        // A single provider request covers the complete recipient set. A rejection must
        // leave the shared timestamp unset so a later payment callback can retry it.
        bool accepted;
        try
        {
            accepted = await _sender.SendToManyAsync(
                recipients, subject, html, cancellationToken, $"internal-order/{order.Id:N}");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Internal notification request failed for {OrderId}.", order.Id);
            return;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Internal notification request timed out for {OrderId}.", order.Id);
            return;
        }

        if (accepted)
        {
            order.InternalNotificationSentAt = DateTime.UtcNow;
            _logger.LogInformation("Resend accepted internal notification for {OrderId}.", order.Id);
        }
    }

    private IReadOnlyList<string> GetOrderNotificationEmails()
    {
        // Preserve the existing override order. Each setting now accepts a CSV or
        // semicolon-separated list, including the legacy single-address setting.
        var candidates = new[]
        {
            _configuration["ORDER_NOTIFICATION_EMAIL"],
            _configuration["OrderNotificationEmail"],
            _configuration["Receipt:OrderNotificationEmail"],
            _receiptOptions.OrderNotificationEmail
        };
        var configured = candidates.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (configured is null) return [];

        var recipients = new List<string>();
        foreach (var value in configured.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var email = NormalizeEmail(value);
            // Fail the whole internal configuration rather than silently omitting a recipient.
            if (email is null) return [];
            if (!recipients.Contains(email, StringComparer.OrdinalIgnoreCase)) recipients.Add(email);
        }
        return recipients;
    }

    private static bool IsPaidOrder(Order order) =>
        order.Status is (OrderStatus.Pending or OrderStatus.Completed or OrderStatus.Paid)
        && order.StripeCardPaymentVerifiedAt is not null
        && order.PaidAt is not null
        && !string.IsNullOrWhiteSpace(order.ReceiptNumber)
        && !string.IsNullOrWhiteSpace(order.PaymentMethod);

    private static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var trimmed = email.Trim();
        try
        {
            var address = new MailAddress(trimmed);
            return string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static OrderReceiptModel MapToModel(Order order)
    {
        // PostgreSQL timestamp with time zone values represent UTC instants.
        // Treat unspecified legacy/test values as UTC rather than using the host zone.
        var pickupUtc = order.PickupDateTime.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(order.PickupDateTime, DateTimeKind.Utc)
            : order.PickupDateTime.ToUniversalTime();
        var pickupLocal = TimeZoneInfo.ConvertTimeFromUtc(
            pickupUtc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"));
        return new OrderReceiptModel
        {
            OrderId = order.Id,
            ShortOrderId = order.Id.ToString("N")[..8].ToUpperInvariant(),
            ReceiptNumber = order.ReceiptNumber,
            CustomerName = order.CustomerName,
            CustomerAddress = order.CustomerAddress ?? string.Empty,
            CustomerEmail = order.Email,
            Phone = order.Phone,
            Message = order.Message,
            Location = order.Location,
            PickupDate = pickupLocal.ToString("yyyy-MM-dd"),
            PickupTime = pickupLocal.ToString("HH:mm"),
            Total = order.Total,
            TaxAmount = order.TaxAmount,
            PaymentMethod = order.PaymentMethod,
            Lines = order.Items.Select(i => new OrderReceiptLineModel
            {
                Name = i.Name,
                DesignName = string.IsNullOrWhiteSpace(i.DesignNameSe) ? i.DesignName : i.DesignNameSe,
                OptionLabel = i.OptionLabel,
                Price = i.Price,
                Quantity = i.Quantity
            }).ToList()
        };
    }
}
