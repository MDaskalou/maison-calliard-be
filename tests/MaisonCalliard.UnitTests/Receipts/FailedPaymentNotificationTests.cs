using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;

namespace MaisonCalliard.UnitTests.Receipts;

public sealed class FailedPaymentNotificationTests
{
    [Theory]
    [InlineData("payment_intent.payment_failed", "payment_intent")]
    [InlineData("checkout.session.expired", "checkout.session")]
    public async Task VerifiedUnsuccessfulWebhookDoesNotSendConfirmation(string eventType, string objectType)
    {
        const string secret = "whsec_test_only";
        var receipt = new Mock<IOrderReceiptService>(MockBehavior.Strict);
        var repository = new Mock<IOrderRepository>(MockBehavior.Strict);
        var service = new StripePaymentService(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Stripe:WebhookSecret"] = secret
            }).Build(), repository.Object, receipt.Object, NullLogger<StripePaymentService>.Instance);
        var payload = JsonSerializer.Serialize(new
        {
            id = "evt_test", @object = "event", type = eventType,
            api_version = StripeConfiguration.ApiVersion,
            data = new { @object = new { id = "pi_test", @object = objectType } }
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}"))).ToLowerInvariant();

        await service.HandleWebhookAsync(payload, $"t={timestamp},v1={signature}");

        receipt.VerifyNoOtherCalls();
        repository.VerifyNoOtherCalls();
    }
}
