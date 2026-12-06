using FluentAssertions;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Options;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MaisonCalliard.Api.Controllers;
using MaisonCalliard.Application.Orders;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Stripe;

namespace MaisonCalliard.UnitTests.Receipts;

public sealed class DisabledTestEmailTests
{
    private readonly Order _order = new()
    {
        Id = Guid.NewGuid(), Status = OrderStatus.Paid, PaidAt = DateTime.UtcNow,
        StripeCardPaymentVerifiedAt = DateTime.UtcNow, Email = "customer@example.invalid",
        ReceiptNumber = "MC-OFFLINE-000001", PaymentMethod = "Stripe kortbetalning"
    };
    private readonly Mock<IOrderRepository> _orders = new();
    private readonly Mock<IOrderReceiptSender> _sender = new();

    public DisabledTestEmailTests()
    {
        _orders.Setup(r => r.GetByIdAsync(_order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_order);
    }

    private OrderReceiptService Service(string? environment, string? enabled = "false",
        string? defaultKey = "sk_test_offline", string? locationKey = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Resend:Enabled"] = enabled,
            ["Stripe:SecretKey"] = defaultKey,
            ["Stripe:Locations:Jarntorget:SecretKey"] = locationKey,
            ["Receipt:OrderNotificationEmail"] = "cafe@example.invalid"
        }).Build();
        var host = new Mock<IHostEnvironment>();
        host.SetupGet(h => h.EnvironmentName).Returns(environment ?? "Production");
        return new OrderReceiptService(_orders.Object, _sender.Object, Options.Create(new ReceiptOptions()),
            configuration, NullLogger<OrderReceiptService>.Instance, environment is null ? null : host.Object);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public async Task DisabledTestEmailsAllowRepeatedPaymentCallbacksWithoutRecordingSends(string environment)
    {
        var service = Service(environment);
        await service.TrySendReceiptAsync(_order.Id);
        await service.TrySendReceiptAsync(_order.Id);

        _sender.VerifyNoOtherCalls();
        _orders.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
        _order.ReceiptSentAt.Should().BeNull();
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.InternalNotificationSentAt.Should().BeNull();
    }

    [Theory]
    [InlineData("Production", "false", "sk_test_offline", null)]
    [InlineData(null, "false", "sk_test_offline", null)]
    [InlineData("Custom", "false", "sk_test_offline", null)]
    [InlineData("Staging", "true", "sk_test_offline", null)]
    [InlineData("Staging", null, "sk_test_offline", null)]
    [InlineData("Staging", "false", "sk_live_offline", null)]
    [InlineData("Staging", "false", "sk_test_offline", "sk_live_offline")]
    [InlineData("Staging", "false", null, null)]
    public async Task OtherConfigurationsStillRequireAcceptedDelivery(string? environment, string? enabled,
        string? defaultKey, string? locationKey)
    {
        var action = () => Service(environment, enabled, defaultKey, locationKey).TrySendReceiptAsync(_order.Id);
        await action.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _sender.Verify(s => s.SendAsync(_order.Email, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Once);
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.InternalNotificationSentAt.Should().BeNull();
    }

    [Fact]
    public async Task DisabledTestEmailsPreserveExistingHistoryIncludingLegacyReceipt()
    {
        var sent = DateTime.UtcNow.AddDays(-1);
        _order.ReceiptSentAt = sent;
        _order.InternalNotificationSentAt = sent;
        await Service("Staging").TrySendReceiptAsync(_order.Id);
        _order.ReceiptSentAt.Should().Be(sent);
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.InternalNotificationSentAt.Should().Be(sent);
        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnablingEmailLaterRequiresRealAcceptanceAndDoesNotSuppressPendingSends()
    {
        await Service("Staging").TrySendReceiptAsync(_order.Id);
        _sender.Setup(s => s.SendAsync(_order.Email, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>(), It.IsAny<string?>())).ReturnsAsync(true);
        _sender.Setup(s => s.SendToManyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<string>())).ReturnsAsync(true);

        await Service("Staging", "true").TrySendReceiptAsync(_order.Id);
        _order.CustomerEmailSentAt.Should().NotBeNull();
        _order.InternalNotificationSentAt.Should().NotBeNull();
        _order.ReceiptSentAt.Should().Be(_order.CustomerEmailSentAt);
    }

    [Fact]
    public async Task ManualResendDoesNotReportSuccessWhenSenderDeclinesDelivery()
    {
        var action = () => Service("Staging").ResendReceiptAsync(_order.Id);
        await action.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.ReceiptSentAt.Should().BeNull();
    }

    [Theory]
    [InlineData("Staging", "payment_intent.succeeded", 200)]
    [InlineData("Staging", "checkout.session.completed", 200)]
    [InlineData("Production", "payment_intent.succeeded", 503)]
    [InlineData("Production", "checkout.session.completed", 503)]
    public async Task SignedPaymentCallbacksSucceedWithoutEmailOnlyInTestEnvironment(string environment,
        string eventType, int expectedStatus)
    {
        const string webhookSecret = "whsec_offline_test_only";
        _order.Status = OrderStatus.AwaitingPayment;
        _order.PaidAt = null;
        _order.StripeCardPaymentVerifiedAt = null;
        _order.Total = 100;
        _order.StripePaymentIntentId = "pi_offline";
        _order.StripeSessionId = "cs_offline";
        _orders.Setup(r => r.GetByStripeSessionIdAsync("cs_offline", It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        _orders.Setup(r => r.GetByStripePaymentIntentIdAsync("pi_offline", It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        _orders.Setup(r => r.MarkAsPaidAsync(_order, It.IsAny<DateTime>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Order, DateTime, string, string?, string?, CancellationToken>((order, paidAt, _, _, _, _) =>
            {
                order.Status = OrderStatus.Paid;
                order.PaidAt = paidAt;
            })
            .Returns(Task.CompletedTask);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Resend:Enabled"] = "false", ["Stripe:SecretKey"] = "sk_test_offline",
            ["Stripe:WebhookSecret"] = webhookSecret,
            ["Receipt:OrderNotificationEmail"] = "cafe@example.invalid"
        }).Build();
        var host = new Mock<IHostEnvironment>();
        host.SetupGet(h => h.EnvironmentName).Returns(environment);
        var receipts = new OrderReceiptService(_orders.Object, _sender.Object, Options.Create(new ReceiptOptions()),
            configuration, NullLogger<OrderReceiptService>.Instance, host.Object);
        var payments = new StripePaymentService(configuration, _orders.Object, receipts,
            NullLogger<StripePaymentService>.Instance, new Mock<IStripeClient>(MockBehavior.Strict).Object);
        var controller = new PaymentsController(payments, Mock.Of<IOrderService>(), NullLogger<PaymentsController>.Instance);
        object payment = eventType == "payment_intent.succeeded"
            ? new { id = "pi_offline", @object = "payment_intent", status = "succeeded", amount = 10000,
                currency = "sek", payment_method_types = new[] { "card" }, metadata = new { orderId = _order.Id.ToString() } }
            : new { id = "cs_offline", @object = "checkout.session", payment_status = "paid", amount_total = 10000,
                currency = "sek", payment_method_types = new[] { "card" }, payment_intent = "pi_offline" };
        var payload = JsonSerializer.Serialize(new { id = "evt_offline", @object = "event", type = eventType,
            api_version = StripeConfiguration.ApiVersion, data = new { @object = payment } });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(webhookSecret),
            Encoding.UTF8.GetBytes($"{timestamp}.{payload}"))).ToLowerInvariant();
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        context.Request.Headers["Stripe-Signature"] = $"t={timestamp},v1={hash}";
        controller.ControllerContext = new ControllerContext { HttpContext = context };

        (await controller.Webhook(default)).Should().BeAssignableTo<StatusCodeResult>()
            .Which.StatusCode.Should().Be(expectedStatus);
        _order.PaidAt.Should().NotBeNull();
        _order.StripeCardPaymentVerifiedAt.Should().NotBeNull();
        _order.ReceiptSentAt.Should().BeNull();
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.InternalNotificationSentAt.Should().BeNull();
        if (environment == "Staging") _sender.VerifyNoOtherCalls();
    }
}
