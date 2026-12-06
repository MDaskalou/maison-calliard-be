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

public sealed class OrderReceiptServiceResendTests
{
    private readonly Mock<IOrderRepository> _orderRepositoryMock = new();
    private readonly Mock<IOrderReceiptSender> _senderMock = new();
    private readonly OrderReceiptService _sut;

    public OrderReceiptServiceResendTests()
    {
        _sut = new OrderReceiptService(
            _orderRepositoryMock.Object,
            _senderMock.Object,
            Options.Create(new ReceiptOptions { CompanyName = "Maison Caillard" }),
            new ConfigurationBuilder().Build(),
            NullLogger<OrderReceiptService>.Instance);
    }

    [Fact]
    public async Task ResendUsesStoredDesignNameWithoutCatalogueLookup()
    {
        var order = CreateOrder();
        order.Items[0].DesignId = Guid.NewGuid();
        order.Items[0].DesignName = "Historical design";
        order.Items[0].DesignNameSe = "Sparad design";
        _orderRepositoryMock.Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        _senderMock.Setup(s => s.SendAsync(order.Email, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()))
            .ReturnsAsync(true);
        await _sut.ResendReceiptAsync(order.Id);
        _senderMock.Verify(s => s.SendAsync(order.Email, It.IsAny<string>(),
            It.Is<string>(html => html.Contains("Sparad design")), It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task TrySendReceiptAsync_WhenCafeNotificationEmailIsConfigured_SendsCustomerAndCafeEmails()
    {
        var order = CreateOrder();
        var cafeEmail = order.Email;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Receipt:OrderNotificationEmail"] = cafeEmail
            })
            .Build();
        var sut = new OrderReceiptService(
            _orderRepositoryMock.Object,
            _senderMock.Object,
            Options.Create(new ReceiptOptions { CompanyName = "Maison Caillard" }),
            configuration,
            NullLogger<OrderReceiptService>.Instance);

        _orderRepositoryMock
            .Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);
        _senderMock
            .Setup(s => s.SendAsync(
                cafeEmail,
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()))
            .ReturnsAsync(true);

        _senderMock.Setup(s => s.SendToManyAsync(
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>(), It.IsAny<string>())).ReturnsAsync(true);

        await sut.TrySendReceiptAsync(order.Id);

        order.CustomerEmailSentAt.Should().NotBeNull();
        order.InternalNotificationSentAt.Should().NotBeNull();
        _senderMock.Verify(
            s => s.SendAsync(
                cafeEmail,
                It.Is<string>(subject => subject.Contains("Orderbekr")),
                It.Is<string>(html => html.Contains("Kundkopia") && html.Contains("Chokladtarta") && html.Contains("<html lang=\"sv\">")),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()),
            Times.Once);
        _senderMock.Verify(
            s => s.SendToManyAsync(
                It.Is<IReadOnlyList<string>>(emails => emails.Count == 1 && emails[0] == cafeEmail),
                It.Is<string>(subject => subject.StartsWith("New order received - ")),
                It.Is<string>(html => html.Contains("Anna Test") && html.Contains("anna@example.com") && html.Contains("<html lang=\"en\">")),
                It.IsAny<CancellationToken>(),
                $"internal-order/{order.Id:N}"), Times.Once);
        _orderRepositoryMock.Verify(r => r.UpdateAsync(order, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResendReceiptAsync_WhenOrderExists_SendsReceiptAndDoesNotChangeStatus()
    {
        var order = CreateOrder();
        var originalStatus = order.Status;
        var shortOrderId = order.Id.ToString("N")[..8].ToUpperInvariant();

        _orderRepositoryMock
            .Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);
        _senderMock
            .Setup(s => s.SendAsync(
                order.Email,
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()))
            .ReturnsAsync(true);

        await _sut.ResendReceiptAsync(order.Id);

        order.Status.Should().Be(originalStatus);
        order.CustomerEmailSentAt.Should().NotBeNull();
        order.ReceiptSentAt.Should().Be(order.CustomerEmailSentAt);
        _senderMock.Verify(
            s => s.SendAsync(
                order.Email,
                It.Is<string>(subject => subject.Contains(shortOrderId)),
                It.Is<string>(html => html.Contains(order.ReceiptNumber!) && html.Contains("Chokladtarta")),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()),
            Times.Once);
        _orderRepositoryMock.Verify(r => r.UpdateAsync(order, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResendReceiptAsync_WhenOrderDoesNotExist_ThrowsKeyNotFoundException()
    {
        var orderId = Guid.NewGuid();
        _orderRepositoryMock
            .Setup(r => r.GetByIdAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order?)null);

        var act = async () => await _sut.ResendReceiptAsync(orderId);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        _senderMock.Verify(
            s => s.SendAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task ResendReceiptAsync_WhenOrderHasNoEmail_ThrowsInvalidOperationException()
    {
        var order = CreateOrder();
        order.Email = " ";

        _orderRepositoryMock
            .Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        var act = async () => await _sut.ResendReceiptAsync(order.Id);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Ordern saknar e-postadress.");
        _senderMock.Verify(
            s => s.SendAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task ResendReceiptAsync_WhenEmailProviderFails_ThrowsDeliveryException()
    {
        var order = CreateOrder();

        _orderRepositoryMock
            .Setup(r => r.GetByIdAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);
        _senderMock
            .Setup(s => s.SendAsync(
                order.Email,
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<string?>()))
            .ReturnsAsync(false);

        var act = async () => await _sut.ResendReceiptAsync(order.Id);

        await act.Should().ThrowAsync<OrderReceiptDeliveryException>();
        _orderRepositoryMock.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Order CreateOrder()
    {
        var orderId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        return new Order
        {
            Id = orderId,
            ReceiptNumber = "MC-2026-000123",
            PaidAt = DateTime.UtcNow,
            StripeCardPaymentVerifiedAt = DateTime.UtcNow,
            Email = "anna@example.com",
            CustomerName = "Anna Test",
            CustomerAddress = "Testgatan 1",
            Location = "Maison Caillard, Molndal",
            PickupDateTime = new DateTime(2026, 5, 25, 11, 0, 0, DateTimeKind.Utc),
            PaymentMethod = "Stripe kortbetalning",
            Status = OrderStatus.Paid,
            Total = 450m,
            TaxAmount = 54m,
            Items =
            [
                new CartItem
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    Name = "Chokladtarta",
                    OptionLabel = "8 bitar",
                    Price = 450m,
                    Quantity = 1,
                    TaxRate = 12m
                }
            ]
        };
    }
}
