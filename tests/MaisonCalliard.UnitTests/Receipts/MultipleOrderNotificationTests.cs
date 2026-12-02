using System.Net;
using System.Text.Json;
using FluentAssertions;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Options;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace MaisonCalliard.UnitTests.Receipts;

public sealed class MultipleOrderNotificationTests
{
    private readonly Order _order = new()
    {
        Id = Guid.NewGuid(), Email = "customer@example.com", CustomerName = "Customer",
        Status = OrderStatus.Paid, PaidAt = DateTime.UtcNow, StripeCardPaymentVerifiedAt = DateTime.UtcNow,
        ReceiptNumber = "MC-2026-000001", PaymentMethod = "Stripe kortbetalning"
    };
    private readonly Mock<IOrderRepository> _repository = new();
    private readonly RecordingHandler _handler = new();

    private OrderReceiptService CreateService(Dictionary<string, string?> settings, string fallback = "")
    {
        _repository.Setup(r => r.GetByIdAsync(_order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        var options = Options.Create(new ReceiptOptions
        {
            FromEmail = "sender@example.com", OrderNotificationEmail = fallback
        });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("Resend")).Returns(new HttpClient(_handler)
        {
            BaseAddress = new Uri("https://example.invalid/")
        });
        var sender = new ResendOrderReceiptSender(factory.Object,
            Options.Create(new ResendOptions { Enabled = true, ApiKey = "fake-test-key" }),
            options, NullLogger<ResendOrderReceiptSender>.Instance);
        return new OrderReceiptService(_repository.Object, sender, options,
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            NullLogger<OrderReceiptService>.Instance);
    }

    [Theory]
    [InlineData("first@example.com,second@example.com", 2)]
    [InlineData(" first@example.com ; ; SECOND@example.com,first@EXAMPLE.com, ", 2)]
    [InlineData("first@example.com", 1)]
    public async Task SendsDistinctInternalRecipientsSeparatelyFromCustomer(string recipients, int count)
    {
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = recipients });
        await service.TrySendReceiptAsync(_order.Id);
        await service.TrySendReceiptAsync(_order.Id);

        _handler.Requests.Should().HaveCount(2);
        _handler.Requests[0].To.Should().Equal(_order.Email);
        _handler.Requests[0].Key.Should().BeNull();
        _handler.Requests[1].To.Should().HaveCount(count).And.NotContain(_order.Email);
        _handler.Requests[1].To[0].Should().Be("first@example.com");
        _handler.Requests[1].Key.Should().Be($"internal-order/{_order.Id:N}");
        _handler.Requests[1].Html.Should().Contain(_order.Email);
        _handler.Requests.Should().OnlyContain(r => r.From.Contains("sender@example.com"));
        _order.CustomerEmailSentAt.Should().NotBeNull();
        _order.InternalNotificationSentAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("first@example.com,invalid")]
    [InlineData("Name <first@example.com>")]
    [InlineData(" , ; ")]
    [InlineData("")]
    public async Task InvalidOrEmptyConfigurationDoesNotSendPartialInternalNotification(string recipients)
    {
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = recipients });
        var send = () => service.TrySendReceiptAsync(_order.Id);
        await send.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _handler.Requests.Should().ContainSingle().Which.To.Should().Equal(_order.Email);
        _order.InternalNotificationSentAt.Should().BeNull();
        _order.CustomerEmailSentAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData("ORDER_NOTIFICATION_EMAIL")]
    [InlineData("OrderNotificationEmail")]
    [InlineData("Receipt:OrderNotificationEmail")]
    public async Task PreservesLegacyConfigurationPriority(string key)
    {
        var settings = new Dictionary<string, string?>();
        foreach (var candidate in new[] { "ORDER_NOTIFICATION_EMAIL", "OrderNotificationEmail", "Receipt:OrderNotificationEmail" })
        {
            if (candidate == key || settings.Count > 0) settings[candidate] = candidate == key ? "winner@example.com" : "lower@example.com";
        }
        var service = CreateService(settings, "fallback@example.com");
        await service.TrySendReceiptAsync(_order.Id);
        _handler.Requests[1].To.Should().Equal("winner@example.com");
    }

    [Fact]
    public async Task BlankOverridesUseOptionsFallback()
    {
        var service = CreateService(new() { ["ORDER_NOTIFICATION_EMAIL"] = " " }, "fallback@example.com");
        await service.TrySendReceiptAsync(_order.Id);
        _handler.Requests[1].To.Should().Equal("fallback@example.com");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InternalFailureKeepsTimestampUnsetAndRetriesWithoutResendingCustomer(bool networkFailure)
    {
        _handler.FailInternal = true;
        _handler.ThrowOnFailure = networkFailure;
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = "one@example.com,two@example.com" });
        var send = () => service.TrySendReceiptAsync(_order.Id);
        await send.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _order.InternalNotificationSentAt.Should().BeNull();
        _order.CustomerEmailSentAt.Should().NotBeNull();
        _repository.Verify(r => r.UpdateAsync(_order, It.IsAny<CancellationToken>()), Times.Once);
        _handler.FailInternal = false;
        await service.TrySendReceiptAsync(_order.Id);
        _handler.Requests.Should().HaveCount(3);
        _handler.Requests[2].To.Should().Equal("one@example.com", "two@example.com");
        _handler.Requests[2].Key.Should().Be(_handler.Requests[1].Key);
        _order.InternalNotificationSentAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData(OrderStatus.AwaitingPayment, true)]
    [InlineData(OrderStatus.Pending, false)]
    [InlineData(OrderStatus.Paid, false)]
    public async Task UnpaidOrderCannotSendOrResend(OrderStatus status, bool hasPaidAt)
    {
        _order.Status = status;
        if (!hasPaidAt) _order.PaidAt = null;
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = "internal@example.com" });
        await service.TrySendReceiptAsync(_order.Id);
        var resend = () => service.ResendReceiptAsync(_order.Id);
        await resend.Should().ThrowAsync<InvalidOperationException>();
        _handler.Requests.Should().BeEmpty();
        _order.CustomerEmailSentAt.Should().BeNull();
        _order.InternalNotificationSentAt.Should().BeNull();
    }

    [Fact]
    public async Task ConcurrentCallbacksUseSameInternalIdempotencyKey()
    {
        _order.CustomerEmailSentAt = DateTime.UtcNow;
        _repository.Setup(r => r.GetByIdAsync(_order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_order);
        var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new Mock<IOrderReceiptSender>(MockBehavior.Strict);
        sender.Setup(s => s.SendToManyAsync(
            It.Is<IReadOnlyList<string>>(emails => emails.SequenceEqual(new[] { "one@example.com", "two@example.com" })),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
            $"internal-order/{_order.Id:N}")).Returns(accepted.Task);
        var service = new OrderReceiptService(_repository.Object, sender.Object,
            Options.Create(new ReceiptOptions()),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Receipt:OrderNotificationEmail"] = "one@example.com,two@example.com"
            }).Build(), NullLogger<OrderReceiptService>.Instance);

        var first = service.TrySendReceiptAsync(_order.Id);
        var second = service.TrySendReceiptAsync(_order.Id);
        _order.InternalNotificationSentAt.Should().BeNull();
        sender.Verify(s => s.SendToManyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>(), $"internal-order/{_order.Id:N}"), Times.Exactly(2));
        accepted.SetResult(true);
        await Task.WhenAll(first, second);
        _order.InternalNotificationSentAt.Should().NotBeNull();
        // Provider deduplication is external; this verifies both in-flight calls
        // carry the same key rather than assuming timestamp checks serialize them.
    }

    [Fact]
    public async Task InvalidHighPriorityOverrideDoesNotFallBackToAnotherRecipient()
    {
        var service = CreateService(new()
        {
            ["ORDER_NOTIFICATION_EMAIL"] = "invalid",
            ["Receipt:OrderNotificationEmail"] = "lower@example.com"
        });
        var send = () => service.TrySendReceiptAsync(_order.Id);
        await send.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _handler.Requests.Should().ContainSingle();
        _order.InternalNotificationSentAt.Should().BeNull();
    }

    [Theory]
    [InlineData("2026-01-15T10:00:00Z", "2026-01-15", "11:00")]
    [InlineData("2026-07-15T10:00:00Z", "2026-07-15", "12:00")]
    [InlineData("2026-07-15T22:30:00Z", "2026-07-16", "00:30")]
    public async Task BothEmailsUseStockholmTime(string utc, string date, string time)
    {
        _order.PickupDateTime = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = "internal@example.com" });
        await service.TrySendReceiptAsync(_order.Id);
        _handler.Requests.Should().HaveCount(2);
        _handler.Requests.Should().OnlyContain(r => r.Html.Contains(date) && r.Html.Contains(time));
    }

    [Fact]
    public async Task ManualPaymentWithExistingStripeDraftCannotSendOrResendEmails()
    {
        _order.StripeCardPaymentVerifiedAt = null;
        _order.StripePaymentIntentId = "pi_unpaid_draft";
        _order.PaymentMethod = "Manuell betalning";
        var service = CreateService(new() { ["Receipt:OrderNotificationEmail"] = "internal@example.com" });
        await service.TrySendReceiptAsync(_order.Id);
        var resend = () => service.ResendReceiptAsync(_order.Id);
        await resend.Should().ThrowAsync<InvalidOperationException>();
        _handler.Requests.Should().BeEmpty();
    }

    private sealed record Captured(string[] To, string From, string Html, string? Key);
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];
        public bool FailInternal { get; set; }
        public bool ThrowOnFailure { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root = json.RootElement;
            var key = request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null;
            Requests.Add(new(root.GetProperty("to").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                root.GetProperty("from").GetString()!, root.GetProperty("html").GetString()!, key));
            if (key is not null && FailInternal)
            {
                if (ThrowOnFailure) throw new HttpRequestException("Simulated network failure");
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("test failure") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"test-id\"}") };
        }
    }
}
