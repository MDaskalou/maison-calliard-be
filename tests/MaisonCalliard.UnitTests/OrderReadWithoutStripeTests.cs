using FluentAssertions;
using MaisonCalliard.Api.Controllers;
using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MaisonCalliard.UnitTests;

public sealed class OrderReadWithoutStripeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderListWorksWithoutStripeConfiguration(bool includeArchived)
    {
        var orders = new Mock<IOrderRepository>(MockBehavior.Strict);
        orders.Setup(r => r.GetAllAsync(includeArchived, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Order> { new() { Id = Guid.NewGuid(), PaidAt = DateTime.UtcNow } });
        var receipts = new Mock<IOrderReceiptService>(MockBehavior.Strict);
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        var configuration = new ConfigurationBuilder().Build();
        var payments = new StripePaymentService(configuration, orders.Object, receipts.Object,
            NullLogger<StripePaymentService>.Instance);
        var service = new OrderService(orders.Object, products.Object, receipts.Object, payments);
        var controller = new OrdersController(service, NullLogger<OrdersController>.Instance);

        var response = await controller.GetAll(includeArchived);

        response.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeAssignableTo<IReadOnlyList<OrderDto>>().Which.Should().ContainSingle();
        orders.Verify(r => r.GetAllAsync(includeArchived, It.IsAny<CancellationToken>()), Times.Once);
        orders.VerifyNoOtherCalls();
        receipts.VerifyNoOtherCalls();
        products.VerifyNoOtherCalls();
    }
}
