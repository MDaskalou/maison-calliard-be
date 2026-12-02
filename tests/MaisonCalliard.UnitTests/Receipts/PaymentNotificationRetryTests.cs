using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MaisonCalliard.Api.Controllers;
using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Options;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Stripe;

namespace MaisonCalliard.UnitTests.Receipts;

public sealed class PaymentNotificationRetryTests
{
    private const string WebhookSecret = "whsec_local_test_only";
    private readonly Order _order = new()
    {
        Id = Guid.NewGuid(), Email = "customer@example.com", Total = 100m,
        Status = OrderStatus.AwaitingPayment, StripePaymentIntentId = "pi_test", StripeSessionId = "cs_test"
    };
    private readonly Mock<IOrderRepository> _repository = new();
    private readonly Mock<IOrderReceiptSender> _sender = new();

    private PaymentsController CreateController(string eventType, bool mixedMethods = false, string actualMethod = "card")
    {
        _repository.Setup(r => r.GetByIdAsync(_order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        _repository.Setup(r => r.GetByStripeSessionIdAsync("cs_test", It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        _repository.Setup(r => r.MarkAsPaidAsync(_order, It.IsAny<DateTime>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Order, DateTime, string, string?, string?, CancellationToken>((order, paidAt, method, intent, session, _) =>
            {
                order.StripeCardPaymentVerifiedAt.Should().NotBeNull();
                order.Status = OrderStatus.Paid;
                order.PaidAt ??= paidAt;
                order.PaymentMethod = method;
                order.ReceiptNumber = "MC-2026-000001";
            }).Returns(Task.CompletedTask);
        _sender.Setup(s => s.SendAsync(_order.Email, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>(), It.IsAny<string?>())).ReturnsAsync(true);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stripe:WebhookSecret"] = WebhookSecret,
            ["Receipt:OrderNotificationEmail"] = "one@example.com,two@example.com"
        }).Build();
        var receipts = new OrderReceiptService(_repository.Object, _sender.Object,
            Options.Create(new ReceiptOptions()), configuration, NullLogger<OrderReceiptService>.Instance);
        var payments = new StripePaymentService(configuration, _repository.Object, receipts, NullLogger<StripePaymentService>.Instance);
        var controller = new PaymentsController(payments, Mock.Of<IOrderService>(), NullLogger<PaymentsController>.Instance);
        var methods = mixedMethods ? new[] { "card", "klarna" } : new[] { "card" };
        object stripeObject = eventType == "checkout.session.completed"
            ? new
            {
                id = "cs_test", @object = "checkout.session", currency = "sek", amount_total = 10000,
                payment_status = "paid", payment_intent = "pi_test", payment_method_types = methods
            }
            : new
            {
                id = "pi_test", @object = "payment_intent", currency = "sek", amount = 10000,
                status = "succeeded", payment_method_types = methods,
                payment_method = new { id = "pm_test", @object = "payment_method", type = actualMethod },
                metadata = new { orderId = _order.Id.ToString() }
            };
        var payload = JsonSerializer.Serialize(new
        {
            id = "evt_test", @object = "event", type = eventType, api_version = StripeConfiguration.ApiVersion,
            data = new { @object = stripeObject }
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(WebhookSecret),
            Encoding.UTF8.GetBytes($"{timestamp}.{payload}"))).ToLowerInvariant();
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        context.Request.Headers["Stripe-Signature"] = $"t={timestamp},v1={hash}";
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    [Theory]
    [InlineData("payment_intent.succeeded")]
    [InlineData("checkout.session.completed")]
    public async Task InternalFailureReturns503AndNextWebhookRetriesOnlyInternalEmail(string eventType)
    {
        _sender.SetupSequence(s => s.SendToManyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<string>()))
            .ReturnsAsync(false).ReturnsAsync(true);
        var controller = CreateController(eventType);

        var failed = await controller.Webhook(CancellationToken.None);

        failed.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        _order.Status.Should().Be(OrderStatus.Paid);
        _order.StripeCardPaymentVerifiedAt.Should().NotBeNull();
        _order.CustomerEmailSentAt.Should().NotBeNull();
        _order.InternalNotificationSentAt.Should().BeNull();
        _repository.Verify(r => r.UpdateAsync(_order, It.IsAny<CancellationToken>()), Times.Once);
        controller = CreateController(eventType);
        var accepted = await controller.Webhook(CancellationToken.None);
        accepted.Should().BeOfType<OkResult>();
        _order.InternalNotificationSentAt.Should().NotBeNull();
        _sender.Verify(s => s.SendAsync(_order.Email, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Once);
        _sender.Verify(s => s.SendToManyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>(), $"internal-order/{_order.Id:N}"), Times.Exactly(2));
    }

    [Fact]
    public async Task MixedMethodIntentMustHaveActuallyUsedCard()
    {
        var controller = CreateController("payment_intent.succeeded", mixedMethods: true, actualMethod: "klarna");
        var handle = () => controller.Webhook(CancellationToken.None);
        await handle.Should().ThrowAsync<InvalidOperationException>().WithMessage("Payment is not a verified card payment.");
        _order.StripeCardPaymentVerifiedAt.Should().BeNull();
        _order.Status.Should().Be(OrderStatus.AwaitingPayment);
        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MixedMethodIntentThatUsedCardIsVerified()
    {
        _sender.Setup(s => s.SendToManyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<string>())).ReturnsAsync(true);
        var controller = CreateController("payment_intent.succeeded", mixedMethods: true, actualMethod: "card");
        var result = await controller.Webhook(CancellationToken.None);
        result.Should().BeOfType<OkResult>();
        _order.StripeCardPaymentVerifiedAt.Should().NotBeNull();
        _order.InternalNotificationSentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ManualStatusChangeDoesNotInvokeReceiptService()
    {
        _repository.Setup(r => r.GetByIdAsync(_order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        var receipts = new Mock<IOrderReceiptService>(MockBehavior.Strict);
        var service = new OrderService(_repository.Object, Mock.Of<IProductRepository>(), receipts.Object, Mock.Of<IPaymentService>());
        await service.UpdateStatusAsync(_order.Id, new UpdateOrderStatusRequest { Status = OrderStatus.Paid });
        _order.StripeCardPaymentVerifiedAt.Should().BeNull();
        receipts.VerifyNoOtherCalls();
    }
}
