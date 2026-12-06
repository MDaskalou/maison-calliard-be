using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MaisonCalliard.Api.Controllers;
using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Orders.Dtos;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Payments.Dtos;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;

namespace MaisonCalliard.UnitTests;

// Uses the real pinned Stripe SDK and form encoder over an in-process handler.
// No Stripe API key, network connection, payment or email is used.
public sealed class StripeReceiptPolicyTests
{
    [Theory]
    [InlineData("Mölndal", "sk_test_offline_molndal")]
    [InlineData("Järntorget", "sk_test_offline_jarntorget")]
    [InlineData("Other location", "sk_test_offline_molndal")]
    public async Task NewIntentOmitsReceiptEmailAndUsesLocationKey(string location, string expectedKey)
    {
        using var f = new Fixture(); f.Order.StripePaymentIntentId = null; f.Order.Location = location;
        var result = await f.CreateIntent();
        var request = f.Transport.Requests.Single(r => r.Method == "POST");
        request.Path.Should().Be("/v1/payment_intents");
        request.Form.Should().NotContainKey("receipt_email");
        request.Form["amount"].Should().Be("10000");
        request.Form["currency"].Should().Be("sek");
        request.Authorization.Should().Be("Bearer " + expectedKey);
        request.ApiVersion.Should().Be("2026-04-22.dahlia");
        request.IdempotencyKey.Should().NotBeNullOrEmpty();
        result.PaymentIntentId.Should().Be("pi_created");
        f.Order.Email.Should().Be("order@example.invalid");
    }

    [Theory]
    [InlineData("Mölndal")]
    [InlineData("Järntorget")]
    public async Task LegacyDefaultKeyStillWorksWithoutPerLocationKeys(string location)
    {
        using var f = new Fixture(withLocationKeys: false); f.Order.StripePaymentIntentId = null; f.Order.Location = location;
        await f.CreateIntent();
        f.Transport.Requests.Should().OnlyContain(r => r.Authorization == "Bearer sk_test_offline_default");
    }

    [Theory]
    [InlineData("requires_payment_method")]
    [InlineData("requires_confirmation")]
    [InlineData("requires_action")]
    public async Task ExistingIntentIsClearedAndReadBackBeforeReturningSecret(string status)
    {
        using var f = new Fixture(); f.Transport.Status = status;
        var result = await f.CreateIntent();
        result.PaymentIntentId.Should().Be("pi_existing");
        f.Transport.Requests.Select(r => r.Method).Should().Equal("GET", "POST", "GET");
        var update = f.Transport.Requests[1];
        update.Path.Should().Be("/v1/payment_intents/pi_existing");
        update.Form.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("receipt_email", ""));
        f.Transport.Requests.Should().NotContain(r => r.Path == "/v1/payment_intents" && r.Method == "POST");
        f.Orders.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
        f.Receipts.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("requires_action")]
    [InlineData("requires_confirmation")]
    public async Task LegacyChallengeWithPendingChargeIsNotEditedOrReplaced(string status)
    {
        using var f = new Fixture(); f.Transport.Status = status; f.Transport.LatestChargeId = "ch_pending";
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().ContainSingle().Which.Method.Should().Be("GET");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckoutCleanupDoesNotDependOnEmailChange(bool emailChanged)
    {
        using var f = new Fixture();
        await f.Service.EnsureUnpaidCheckoutReusableAsync("pi_existing", null, "Mölndal", "new@example.invalid", emailChanged);
        f.Transport.Requests.Single(r => r.Method == "POST").Form["receipt_email"].Should().BeEmpty();
        f.Transport.Requests.Select(r => r.Method).Should().Equal("GET", "POST", "GET");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task CleanIntentDoesNotNeedStripeUpdate(string? receiptEmail)
    {
        using var f = new Fixture(); f.Transport.ReceiptEmail = receiptEmail;
        await f.CreateIntent();
        f.Transport.Requests.Should().ContainSingle().Which.Method.Should().Be("GET");
    }

    [Theory]
    [InlineData("processing")]
    [InlineData("succeeded")]
    [InlineData("requires_capture")]
    [InlineData("canceled")]
    public async Task UnsafeStatusIsNotMutatedOrReplaced(string status)
    {
        using var f = new Fixture(); f.Transport.Status = status;
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<PaymentPreparationException>();
        await ((Func<Task>)(() => f.Service.EnsureUnpaidCheckoutReusableAsync("pi_existing", null, "Mölndal", "new@example.invalid", true)))
            .Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().OnlyContain(r => r.Method == "GET");
        f.Orders.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
        f.Receipts.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("update-error")]
    [InlineData("lookup-error")]
    [InlineData("retained-update")]
    [InlineData("retained-readback")]
    [InlineData("processing-race")]
    [InlineData("succeeded-race")]
    [InlineData("amount-race")]
    [InlineData("network-error")]
    [InlineData("readback-error")]
    public async Task FailedCleanupNeverFallsBackToCreatingAnotherIntent(string failure)
    {
        using var f = new Fixture();
        f.Transport.FailUpdate = failure == "update-error";
        f.Transport.FailLookup = failure == "lookup-error";
        f.Transport.RetainOnUpdate = failure == "retained-update";
        f.Transport.RetainOnReadback = failure == "retained-readback";
        f.Transport.StatusAfterUpdate = failure == "processing-race" ? "processing" : failure == "succeeded-race" ? "succeeded" : null;
        f.Transport.ChangeAmountOnReadback = failure == "amount-race";
        f.Transport.ThrowNetworkOnUpdate = failure == "network-error";
        f.Transport.FailReadback = failure == "readback-error";
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().NotContain(r => r.Path == "/v1/payment_intents" && r.Method == "POST");
        f.Transport.Requests.Should().NotContain(r => r.Path.Contains("cancel") || r.Path.Contains("confirm"));
        f.Orders.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ChangedEmailIsSavedOnOrderButNotAsStripeReceiptEmail()
    {
        using var f = new Fixture();
        var orders = new OrderService(f.Orders.Object, Mock.Of<IProductRepository>(), f.Receipts.Object, f.Service);
        var updated = await orders.UpdateCheckoutAsync(f.Order.Id, new UpdateCheckoutRequest
        {
            CustomerName = "Customer", Email = "changed@example.invalid", Phone = "0700000000", PickupDateTime = DateTime.UtcNow.AddDays(1)
        });
        updated.Email.Should().Be("changed@example.invalid");
        f.Order.Email.Should().Be("changed@example.invalid");
        f.Transport.Requests.Single(r => r.Method == "POST").Form["receipt_email"].Should().BeEmpty();
    }

    [Fact]
    public async Task FailedCleanupDoesNotSaveChangedOrderDetails()
    {
        using var f = new Fixture(); f.Transport.FailUpdate = true;
        var orders = new OrderService(f.Orders.Object, Mock.Of<IProductRepository>(), f.Receipts.Object, f.Service);
        await ((Func<Task>)(async () => await orders.UpdateCheckoutAsync(f.Order.Id, new UpdateCheckoutRequest { Email = "changed@example.invalid" })))
            .Should().ThrowAsync<PaymentPreparationException>();
        f.Order.Email.Should().Be("order@example.invalid");
        f.Orders.Verify(r => r.UpdateAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("usd", 10000)]
    [InlineData("sek", 9999)]
    public async Task AmountAndCurrencyValidationStillRejectsMismatchedIntent(string currency, long amount)
    {
        using var f = new Fixture(); f.Transport.Currency = currency; f.Transport.Amount = amount;
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<InvalidOperationException>();
        f.Transport.Requests.Should().OnlyContain(r => r.Method == "GET");
    }

    [Fact]
    public async Task NewSessionDoesNotRequestReceiptOrInvoiceAndUsesSameCreationIdempotencyPolicy()
    {
        using var f = new Fixture(); f.Order.StripePaymentIntentId = null; f.Transport.SessionIntentId = null;
        var result = await f.CreateSession();
        result.SessionId.Should().Be("cs_existing");
        var request = f.Transport.Requests.Single(r => r.Method == "POST");
        request.Form.Keys.Should().NotContain(k => k.Contains("receipt_email") || k.StartsWith("invoice_creation"));
        request.Form["customer_email"].Should().Be("request@example.invalid");
        request.Form["mode"].Should().Be("payment");
        request.IdempotencyKey.Should().Be($"order/{f.Order.Id:N}/payment-v1");
    }

    [Fact]
    public async Task OpenSessionCleansItsIntentBeforeReturningExistingUrl()
    {
        using var f = new Fixture(); f.Order.StripeSessionId = "cs_existing";
        await f.CreateSession();
        f.Transport.Requests.Select(r => r.Method).Should().Equal("GET", "GET", "POST", "GET");
        f.Transport.Requests.Single(r => r.Method == "POST").Path.Should().Be("/v1/payment_intents/pi_existing");
    }

    [Fact]
    public async Task CheckoutUpdateResolvesAndCleansSessionIntentWithoutChangingEmail()
    {
        using var f = new Fixture();
        await f.Service.EnsureUnpaidCheckoutReusableAsync(null, "cs_existing", "Järntorget", "order@example.invalid", false);
        f.Transport.Requests.Select(r => r.Method).Should().Equal("GET", "GET", "POST", "GET");
        f.Transport.Requests.Should().OnlyContain(r => r.Authorization == "Bearer sk_test_offline_jarntorget");
    }

    [Theory]
    [InlineData("update-error")]
    [InlineData("lookup-error")]
    [InlineData("processing")]
    [InlineData("expired")]
    [InlineData("paid")]
    public async Task SessionFailureCannotCreateAnotherSession(string failure)
    {
        using var f = new Fixture(); f.Order.StripeSessionId = "cs_existing";
        f.Transport.FailLookup = failure == "lookup-error"; f.Transport.FailUpdate = failure == "update-error";
        if (failure == "processing") f.Transport.Status = "processing";
        if (failure == "expired") f.Transport.SessionStatus = "expired";
        if (failure == "paid") f.Transport.SessionPaymentStatus = "paid";
        await ((Func<Task>)(async () => await f.CreateSession())).Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().NotContain(r => r.Method == "POST" && r.Path == "/v1/checkout/sessions");
    }

    [Fact]
    public async Task ExistingStandaloneIntentPreventsCompetingHostedSession()
    {
        using var f = new Fixture();
        await ((Func<Task>)(async () => await f.CreateSession())).Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingHostedSessionPreventsCompetingStandaloneIntent()
    {
        using var f = new Fixture(); f.Order.StripePaymentIntentId = null; f.Order.StripeSessionId = "cs_existing";
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<PaymentPreparationException>();
        f.Transport.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RetryingAfterDatabaseSaveFailureUsesSameCreationKeyAndPayment()
    {
        using var f = new Fixture(); f.Order.StripePaymentIntentId = null;
        f.Orders.SetupSequence(r => r.UpdateAsync(f.Order, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test database save failed")).Returns(Task.CompletedTask);
        await ((Func<Task>)(async () => await f.CreateIntent())).Should().ThrowAsync<InvalidOperationException>();
        f.Order.StripePaymentIntentId = null; // Simulate the next request reloading the uncommitted order.
        var result = await f.CreateIntent();
        var creates = f.Transport.Requests.Where(r => r.Method == "POST" && r.Path == "/v1/payment_intents").ToList();
        creates.Should().HaveCount(2);
        creates.Select(r => r.IdempotencyKey).Distinct().Should().ContainSingle();
        result.PaymentIntentId.Should().Be("pi_created");
        f.Transport.CreatedPaymentIds.Should().ContainSingle();
    }

    [Fact]
    public async Task ControllersReturnNonReplacement503ForPreparationFailures()
    {
        var payments = new Mock<IPaymentService>();
        payments.Setup(p => p.CreatePaymentIntentAsync(It.IsAny<CreatePaymentIntentRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new PaymentPreparationException());
        payments.Setup(p => p.CreateSessionAsync(It.IsAny<CreatePaymentSessionRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new PaymentPreparationException());
        var controller = new PaymentsController(payments.Object, Mock.Of<IOrderService>(), NullLogger<PaymentsController>.Instance);
        (await controller.CreateIntent(new(), default)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(503);
        (await controller.CreateSession(new(), default)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(503);
        var orders = new Mock<IOrderService>();
        orders.Setup(o => o.UpdateCheckoutAsync(It.IsAny<Guid>(), It.IsAny<UpdateCheckoutRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new PaymentPreparationException());
        var ordersController = new OrdersController(orders.Object, NullLogger<OrdersController>.Instance);
        (await ordersController.UpdateCheckout(Guid.NewGuid(), new(), default)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(503);
    }

    private sealed class Fixture : IDisposable
    {
        public Order Order { get; } = new()
        {
            Id = Guid.NewGuid(), Email = "order@example.invalid", Total = 100, Status = OrderStatus.AwaitingPayment,
            Location = "Mölndal", StripePaymentIntentId = "pi_existing",
            Items = [new CartItem { Name = "Cake", Price = 100, Quantity = 1 }]
        };
        public Mock<IOrderRepository> Orders { get; } = new();
        public Mock<IOrderReceiptService> Receipts { get; } = new(MockBehavior.Strict);
        public OfflineStripeHandler Transport { get; }
        public StripePaymentService Service { get; }
        private readonly HttpClient _http;
        public Fixture(bool withLocationKeys = true)
        {
            Transport = new OfflineStripeHandler(Order);
            _http = new HttpClient(Transport);
            var client = new StripeClient(apiKey: "sk_test_offline", httpClient: new SystemNetHttpClient(_http, maxNetworkRetries: 0));
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Stripe:SecretKey"] = "sk_test_offline_default",
                ["Stripe:Locations:Molndal:SecretKey"] = withLocationKeys ? "sk_test_offline_molndal" : null,
                ["Stripe:Locations:Jarntorget:SecretKey"] = withLocationKeys ? "sk_test_offline_jarntorget" : null
            }).Build();
            Orders.Setup(r => r.GetByIdAsync(Order.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Order);
            Orders.Setup(r => r.UpdateAsync(Order, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            Service = new StripePaymentService(config, Orders.Object, Receipts.Object, NullLogger<StripePaymentService>.Instance, client);
        }
        public Task<CreatePaymentIntentResponse> CreateIntent() => Service.CreatePaymentIntentAsync(new() { OrderId = Order.Id, CustomerEmail = "request@example.invalid" });
        public Task<CreatePaymentSessionResponse> CreateSession() => Service.CreateSessionAsync(new()
        {
            OrderId = Order.Id, CustomerEmail = "request@example.invalid", SuccessUrl = "https://example.invalid/success", CancelUrl = "https://example.invalid/cancel"
        });
        public void Dispose() => _http.Dispose();
    }

    private sealed record CapturedRequest(string Method, string Path, Dictionary<string, string> Form,
        string? IdempotencyKey, string? Authorization, string? ApiVersion);

    private sealed class OfflineStripeHandler(Order order) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];
        public HashSet<string> CreatedPaymentIds { get; } = [];
        public string Status = "requires_payment_method";
        public string? ReceiptEmail = "old@example.invalid";
        public string Currency = "sek";
        public long Amount = 10000;
        public string? StatusAfterUpdate;
        public string? LatestChargeId;
        public bool FailUpdate, FailLookup, RetainOnUpdate, RetainOnReadback, ChangeAmountOnReadback;
        public bool ThrowNetworkOnUpdate, FailReadback;
        public string SessionStatus = "open", SessionPaymentStatus = "unpaid";
        public string? SessionIntentId = "pi_existing";
        private bool _cleared;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var form = new Dictionary<string, string>();
            if (request.Content is not null)
                foreach (var field in (await request.Content.ReadAsStringAsync(cancellationToken)).Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = field.Split('=', 2);
                    form[WebUtility.UrlDecode(parts[0])] = parts.Length == 2 ? WebUtility.UrlDecode(parts[1]) : "";
                }
            Requests.Add(new(request.Method.Method, path, form,
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Stripe-Version", out var versions) ? versions.Single() : null));
            if (request.Method == HttpMethod.Get && (FailLookup || (_cleared && FailReadback))) return Error();
            if (path == "/v1/payment_intents" && request.Method == HttpMethod.Post)
            {
                CreatedPaymentIds.Add("pi_created"); ReceiptEmail = null;
                return Json(Intent("pi_created"));
            }
            if (path.StartsWith("/v1/payment_intents/"))
            {
                if (request.Method == HttpMethod.Post)
                {
                    if (ThrowNetworkOnUpdate) throw new HttpRequestException("Offline network failure");
                    if (FailUpdate) return Error();
                    form.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("receipt_email", ""));
                    _cleared = true;
                    if (!RetainOnUpdate) ReceiptEmail = null;
                    Status = StatusAfterUpdate ?? Status;
                }
                var id = path.Split('/').Last();
                return Json(Intent(id, request.Method == HttpMethod.Get && _cleared));
            }
            if (path == "/v1/checkout/sessions" || path == "/v1/checkout/sessions/cs_existing")
                return Json(new
                {
                    id = "cs_existing", @object = "checkout.session", status = SessionStatus, payment_status = SessionPaymentStatus,
                    amount_total = Amount, currency = Currency, url = "https://checkout.stripe.test/local",
                    client_reference_id = order.Id.ToString(), metadata = new { orderId = order.Id.ToString() }, payment_intent = SessionIntentId
                });
            throw new InvalidOperationException("Unexpected offline Stripe request.");
        }

        private object Intent(string id, bool readback = false) => new
        {
            id, @object = "payment_intent", status = Status, amount = readback && ChangeAmountOnReadback ? Amount + 1 : Amount,
            currency = Currency, receipt_email = readback && RetainOnReadback ? "retained@example.invalid" : ReceiptEmail,
            latest_charge = LatestChargeId,
            client_secret = id + "_secret_test", payment_method_types = new[] { "card" }, metadata = new { orderId = order.Id.ToString() }
        };
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
        private static HttpResponseMessage Error() => new(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"Offline verification failure\"}}", Encoding.UTF8, "application/json")
        };
    }
}
