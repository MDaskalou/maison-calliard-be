using MaisonCalliard.Application.Orders;
using MaisonCalliard.Application.Payments;
using MaisonCalliard.Application.Payments.Dtos;
using MaisonCalliard.Application.Receipts;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Enums;
using MaisonCalliard.Domain.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Stripe;
using Stripe.Checkout;
using DomainOrder = MaisonCalliard.Domain.Entities.Order;

namespace MaisonCalliard.Infrastructure.Services;

internal sealed class StripePaymentService : IPaymentService
{
    private readonly string _stripeSecretKey;
    private readonly string _webhookSecret;
    private readonly IReadOnlyDictionary<string, StripeLocationSettings> _locationSettings;
    private readonly IOrderRepository _orderRepository;
    private readonly IOrderReceiptService _orderReceiptService;
    private readonly ILogger<StripePaymentService> _logger;
    private readonly Lazy<IStripeClient> _stripeClient;

    public StripePaymentService(
        IConfiguration configuration,
        IOrderRepository orderRepository,
        IOrderReceiptService orderReceiptService,
        ILogger<StripePaymentService> logger,
        IStripeClient? stripeClient = null)
    {
        _stripeSecretKey = configuration["Stripe:SecretKey"] ?? string.Empty;
        _webhookSecret = configuration["Stripe:WebhookSecret"] ?? string.Empty;
        _locationSettings = LoadLocationSettings(configuration);
        _orderRepository = orderRepository;
        _orderReceiptService = orderReceiptService;
        _logger = logger;
        // Read-only order requests must work even when Stripe is not configured.
        _stripeClient = new Lazy<IStripeClient>(() => stripeClient ?? StripeConfiguration.StripeClient);
    }

    public async Task<CreatePaymentSessionResponse> CreateSessionAsync(
        CreatePaymentSessionRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateCreateSessionRequest(request);
        EnsureStripeSecretKeyConfigured();

        var order = await _orderRepository.GetByIdAsync(request.OrderId!.Value, cancellationToken)
            ?? throw new ArgumentException($"Order {request.OrderId.Value} was not found.");

        if (order.Status == OrderStatus.Paid)
        {
            throw new InvalidOperationException($"Order {order.Id} is already paid.");
        }

        if (!string.IsNullOrWhiteSpace(order.StripeSessionId))
        {
            var existingSession = await GetReusableCheckoutSessionAsync(order, cancellationToken);
            return new CreatePaymentSessionResponse
            {
                SessionId = existingSession.Id,
                Url = existingSession.Url
            };
        }

        if (!string.IsNullOrWhiteSpace(order.StripePaymentIntentId))
        {
            // Never open a second payment channel for an existing intent.
            throw new PaymentPreparationException();
        }

        var lineItems = order.Items.Select(item => new SessionLineItemOptions
        {
            PriceData = new SessionLineItemPriceDataOptions
            {
                Currency = "sek",
                UnitAmount = ToOre(item.Price),
                ProductData = new SessionLineItemPriceDataProductDataOptions
                {
                    Name = string.Join(" · ", new[] { item.Name,
                        string.IsNullOrWhiteSpace(item.DesignNameSe) ? item.DesignName : item.DesignNameSe,
                        item.OptionLabel }.Where(value => !string.IsNullOrWhiteSpace(value)))
                }
            },
            Quantity = item.Quantity
        }).ToList();

        var options = new SessionCreateOptions
        {
            PaymentMethodTypes = ["card"],
            LineItems = lineItems,
            Mode = "payment",
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            CustomerEmail = request.CustomerEmail,
            ClientReferenceId = order.Id.ToString(),
            Metadata = CreateCheckoutMetadata(request)
        };

        var service = new SessionService(_stripeClient.Value);
        Session session;
        try
        {
            session = await service.CreateAsync(options,
                requestOptions: CreatePaymentCreationOptions(order), cancellationToken: cancellationToken);
            // Read current state rather than a potentially old idempotency replay.
            session = await service.GetAsync(session.Id,
                requestOptions: CreateStripeRequestOptions(order), cancellationToken: cancellationToken);
            await VerifyReusableSessionAsync(session, order, cancellationToken);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new PaymentPreparationException(ex);
        }

        try
        {
            order.StripeSessionId = session.Id;
            await _orderRepository.UpdateAsync(order, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Stripe Checkout session {SessionId} was created for order {OrderId}, but StripeSessionId could not be saved. Webhook metadata will still be used as fallback.",
                session.Id,
                order.Id);
        }

        return new CreatePaymentSessionResponse
        {
            SessionId = session.Id,
            Url = session.Url
        };
    }

    public async Task<CreatePaymentIntentResponse> CreatePaymentIntentAsync(
        CreatePaymentIntentRequest request,
        CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdAsync(request.OrderId, cancellationToken)
            ?? throw new InvalidOperationException($"Order {request.OrderId} was not found.");

        if (order.Status == OrderStatus.Paid)
        {
            throw new InvalidOperationException($"Order {order.Id} is already paid.");
        }

        if (!string.IsNullOrWhiteSpace(order.StripePaymentIntentId))
        {
            var existingIntent = await GetReusablePaymentIntentAsync(order, cancellationToken);
            return new CreatePaymentIntentResponse
            {
                ClientSecret = existingIntent.ClientSecret,
                PaymentIntentId = existingIntent.Id
            };
        }

        if (!string.IsNullOrWhiteSpace(order.StripeSessionId))
        {
            // A hosted Session can create its intent lazily. Do not create a
            // competing standalone PaymentIntent while that Session is payable.
            throw new PaymentPreparationException();
        }

        var amountOre = GetExpectedAmountOre(order);
        if (amountOre < 1)
        {
            throw new InvalidOperationException("Order total must be greater than zero.");
        }

        var options = new PaymentIntentCreateOptions
        {
            Amount = amountOre,
            Currency = "sek",
            Metadata = new Dictionary<string, string> { ["orderId"] = order.Id.ToString() },
            PaymentMethodTypes = ["card"]
        };

        var service = new PaymentIntentService(_stripeClient.Value);
        PaymentIntent intent;
        try
        {
            intent = await service.CreateAsync(options,
                requestOptions: CreatePaymentCreationOptions(order), cancellationToken: cancellationToken);
            intent = await service.GetAsync(intent.Id,
                requestOptions: CreateStripeRequestOptions(order), cancellationToken: cancellationToken);
            ValidatePaymentIntentMatchesOrder(intent, order, requireSucceeded: false);
            intent = await EnsureReceiptDisabledAsync(intent, CreateStripeRequestOptions(order), cancellationToken);
            ValidatePaymentIntentMatchesOrder(intent, order, requireSucceeded: false);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new PaymentPreparationException(ex);
        }

        order.StripePaymentIntentId = intent.Id;
        await _orderRepository.UpdateAsync(order, cancellationToken);

        return new CreatePaymentIntentResponse
        {
            ClientSecret = intent.ClientSecret,
            PaymentIntentId = intent.Id
        };
    }

    public async Task HandleWebhookAsync(string payload, string stripeSignature, CancellationToken cancellationToken = default)
    {
        var stripeEvent = ConstructStripeEvent(payload, stripeSignature);

        if (stripeEvent.Type == EventTypes.CheckoutSessionCompleted)
        {
            var session = (Session)stripeEvent.Data.Object;
            var order = await ResolveOrderForCheckoutSessionAsync(session, cancellationToken);
            if (order is not null)
            {
                ValidateCheckoutSessionMatchesOrder(session, order);
                await ValidateCheckoutCardPaymentAsync(session, order, cancellationToken);

                await ActivateOrderAfterPaymentAsync(
                    order,
                    DateTime.UtcNow,
                    "Stripe kortbetalning",
                    session.PaymentIntentId,
                    session.Id,
                    cancellationToken);
            }

            return;
        }

        if (stripeEvent.Type == EventTypes.PaymentIntentSucceeded)
        {
            var paymentIntent = (PaymentIntent)stripeEvent.Data.Object;
            var order = await ResolveOrderForPaymentIntentAsync(paymentIntent, cancellationToken);
            if (order is not null)
            {
                ValidatePaymentIntentMatchesOrder(paymentIntent, order);
                await ValidateCardPaymentAsync(paymentIntent, order, cancellationToken);

                await ActivateOrderAfterPaymentAsync(
                    order,
                    DateTime.UtcNow,
                    "Stripe kortbetalning",
                    paymentIntent.Id,
                    null,
                    cancellationToken);
            }

            return;
        }

        if (stripeEvent.Type is EventTypes.PaymentIntentPaymentFailed or EventTypes.CheckoutSessionExpired)
        {
            _logger.LogInformation("Stripe event {EventType} received; no paid state change performed.", stripeEvent.Type);
        }
    }

    public async Task<Guid> ConfirmPaymentIntentAsync(
        ConfirmPaymentIntentRequest request,
        CancellationToken cancellationToken = default)
    {
        DomainOrder? order = null;

        if (request.OrderId is Guid orderId && orderId != Guid.Empty)
        {
            order = await _orderRepository.GetByIdAsync(orderId, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(request.PaymentIntentId))
        {
            order = await _orderRepository.GetByStripePaymentIntentIdAsync(request.PaymentIntentId, cancellationToken)
                ?? await _orderRepository.GetByStripeSessionIdAsync(request.PaymentIntentId, cancellationToken);
        }

        if (order is null)
        {
            throw new InvalidOperationException("Order was not found for payment confirmation.");
        }

        if ((order.Status is OrderStatus.Pending or OrderStatus.Completed or OrderStatus.Paid)
            && !string.IsNullOrWhiteSpace(order.ReceiptNumber)
            && order.PaidAt is not null
            && order.StripeCardPaymentVerifiedAt is not null
            && !string.IsNullOrWhiteSpace(order.PaymentMethod))
        {
            await _orderReceiptService.TrySendReceiptAsync(order.Id, cancellationToken);
            return order.Id;
        }

        if (order.Status is not (OrderStatus.AwaitingPayment or OrderStatus.Pending or OrderStatus.Paid or OrderStatus.Completed))
        {
            throw new InvalidOperationException($"Order {order.Id} cannot be confirmed (status: {order.Status}).");
        }

        if (!string.IsNullOrWhiteSpace(request.PaymentIntentId)
            && !request.PaymentIntentId.StartsWith("cs_", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(order.StripePaymentIntentId)
            && !string.Equals(request.PaymentIntentId, order.StripePaymentIntentId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Payment intent does not match the order.");
        }

        if (!string.IsNullOrWhiteSpace(request.PaymentIntentId)
            && !string.IsNullOrWhiteSpace(order.StripeSessionId)
            && request.PaymentIntentId.StartsWith("cs_", StringComparison.Ordinal)
            && !string.Equals(request.PaymentIntentId, order.StripeSessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Checkout session does not match the order.");
        }

        if (!string.IsNullOrWhiteSpace(request.PaymentIntentId)
            && request.PaymentIntentId.StartsWith("cs_", StringComparison.Ordinal))
        {
            var sessionService = new SessionService(_stripeClient.Value);
            var session = await sessionService.GetAsync(
                request.PaymentIntentId,
                requestOptions: CreateStripeRequestOptions(order),
                cancellationToken: cancellationToken);
            ValidateCheckoutSessionMatchesOrder(session, order);
            await ValidateCheckoutCardPaymentAsync(session, order, cancellationToken);

            await ActivateOrderAfterPaymentAsync(
                order,
                DateTime.UtcNow,
                "Stripe kortbetalning",
                session.PaymentIntentId,
                session.Id,
                cancellationToken);

            return order.Id;
        }

        var paymentIntentId = !string.IsNullOrWhiteSpace(request.PaymentIntentId)
            ? request.PaymentIntentId
            : order.StripePaymentIntentId;

        if (string.IsNullOrWhiteSpace(paymentIntentId))
        {
            throw new InvalidOperationException($"Order {order.Id} has no payment intent.");
        }

        var intentService = new PaymentIntentService(_stripeClient.Value);
        var intent = await intentService.GetAsync(
            paymentIntentId,
            requestOptions: CreateStripeRequestOptions(order),
            cancellationToken: cancellationToken);

        if (!string.Equals(intent.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Payment has not succeeded yet.");
        }

        ValidatePaymentIntentMatchesOrder(intent, order);
        await ValidateCardPaymentAsync(intent, order, cancellationToken);

        await ActivateOrderAfterPaymentAsync(
            order,
            DateTime.UtcNow,
            "Stripe kortbetalning",
            intent.Id,
            order.StripeSessionId,
            cancellationToken);
        return order.Id;
    }

    public async Task EnsureUnpaidCheckoutReusableAsync(
        string? stripePaymentIntentId,
        string? stripeSessionId,
        string location,
        string email,
        bool updateReceiptEmail,
        CancellationToken cancellationToken = default)
    {
        var requestOptions = new RequestOptions { ApiKey = ResolveStripeSecretKey(location) };
        var paymentIntentId = stripePaymentIntentId;

        try
        {
            if (string.IsNullOrWhiteSpace(paymentIntentId))
            {
                paymentIntentId = await ResolveOpenSessionPaymentIntentIdAsync(
                    stripeSessionId,
                    requestOptions,
                    cancellationToken);
            }

            if (string.IsNullOrWhiteSpace(paymentIntentId))
            {
                throw new InvalidOperationException(CheckoutUpdateMessages.NotUpdatable);
            }

            var intentService = new PaymentIntentService(_stripeClient.Value);
            var intent = await intentService.GetAsync(
                paymentIntentId,
                requestOptions: requestOptions,
                cancellationToken: cancellationToken);

            // email/updateReceiptEmail remain in the interface for compatibility.
            // Receipt policy is independent of whether the customer address changed.
            await EnsureReceiptDisabledAsync(intent, requestOptions, cancellationToken);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new PaymentPreparationException(ex);
        }
    }

    private async Task<string?> ResolveOpenSessionPaymentIntentIdAsync(
        string? stripeSessionId,
        RequestOptions requestOptions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(stripeSessionId))
        {
            throw new InvalidOperationException(CheckoutUpdateMessages.NotUpdatable);
        }

        var sessionService = new SessionService(_stripeClient.Value);
        var session = await sessionService.GetAsync(
            stripeSessionId,
            requestOptions: requestOptions,
            cancellationToken: cancellationToken);

        if (string.Equals(session.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            throw new PaymentPreparationException();
        }

        if (!string.Equals(session.Status, "open", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(session.PaymentIntentId))
        {
            throw new PaymentPreparationException();
        }

        return session.PaymentIntentId;
    }

    private async Task ActivateOrderAfterPaymentAsync(
        DomainOrder order,
        DateTime paidAt,
        string paymentMethod,
        string? stripePaymentIntentId,
        string? stripeSessionId,
        CancellationToken cancellationToken)
    {
        if (order.Status is OrderStatus.AwaitingPayment or OrderStatus.Pending or OrderStatus.Paid or OrderStatus.Completed)
        {
            order.StripeCardPaymentVerifiedAt ??= paidAt;
            order.PaymentMethod = paymentMethod;
            var originalStatus = order.Status;
            await _orderRepository.MarkAsPaidAsync(
                order,
                paidAt,
                paymentMethod,
                stripePaymentIntentId,
                stripeSessionId,
                cancellationToken);
            if (originalStatus == OrderStatus.Completed)
            {
                order.Status = originalStatus;
                await _orderRepository.UpdateAsync(order, cancellationToken);
            }
        }

        await _orderReceiptService.TrySendReceiptAsync(order.Id, cancellationToken);
    }

    private async Task<DomainOrder?> ResolveOrderForPaymentIntentAsync(
        PaymentIntent paymentIntent,
        CancellationToken cancellationToken)
    {
        if (paymentIntent.Metadata.TryGetValue("orderId", out var orderIdStr)
            && Guid.TryParse(orderIdStr, out var orderId))
        {
            var byId = await _orderRepository.GetByIdAsync(orderId, cancellationToken);
            if (byId is not null)
            {
                return byId;
            }
        }

        return await _orderRepository.GetByStripePaymentIntentIdAsync(paymentIntent.Id, cancellationToken)
            ?? await _orderRepository.GetByStripeSessionIdAsync(paymentIntent.Id, cancellationToken);
    }

    private static void ValidateCreateSessionRequest(CreatePaymentSessionRequest request)
    {
        if (!request.OrderId.HasValue || request.OrderId.Value == Guid.Empty)
        {
            throw new ArgumentException("OrderId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.SuccessUrl))
        {
            throw new ArgumentException("SuccessUrl is required.");
        }

        if (string.IsNullOrWhiteSpace(request.CancelUrl))
        {
            throw new ArgumentException("CancelUrl is required.");
        }

    }

    private static Dictionary<string, string> CreateCheckoutMetadata(CreatePaymentSessionRequest request)
    {
        var metadata = new Dictionary<string, string>
        {
            ["orderId"] = request.OrderId!.Value.ToString()
        };

        if (!string.IsNullOrWhiteSpace(request.CustomerName))
        {
            metadata["customerName"] = request.CustomerName;
        }

        return metadata;
    }

    private void EnsureStripeSecretKeyConfigured()
    {
        if (string.IsNullOrWhiteSpace(_stripeSecretKey)
            && !_locationSettings.Values.Any(settings => !string.IsNullOrWhiteSpace(settings.SecretKey)))
        {
            throw new InvalidOperationException("Stripe secret key is not configured.");
        }
    }

    private Event ConstructStripeEvent(string payload, string stripeSignature)
    {
        var secrets = _locationSettings.Values
            .Select(settings => settings.WebhookSecret)
            .Append(_webhookSecret)
            .Where(secret => !string.IsNullOrWhiteSpace(secret))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (secrets.Count == 0)
        {
            throw new InvalidOperationException("Stripe webhook secret is not configured.");
        }

        StripeException? lastStripeException = null;

        foreach (var secret in secrets)
        {
            try
            {
                return EventUtility.ConstructEvent(payload, stripeSignature, secret);
            }
            catch (StripeException ex)
            {
                lastStripeException = ex;
            }
        }

        if (lastStripeException is not null)
        {
            throw lastStripeException;
        }

        throw new InvalidOperationException("Stripe webhook signature could not be verified.");
    }

    private async Task<DomainOrder?> ResolveOrderForCheckoutSessionAsync(
        Session session,
        CancellationToken cancellationToken)
    {
        var bySessionId = await _orderRepository.GetByStripeSessionIdAsync(session.Id, cancellationToken);
        if (bySessionId is not null)
        {
            return bySessionId;
        }

        if (session.Metadata.TryGetValue("orderId", out var orderIdStr)
            && Guid.TryParse(orderIdStr, out var orderId))
        {
            var byOrderId = await _orderRepository.GetByIdAsync(orderId, cancellationToken);
            if (byOrderId is not null)
            {
                byOrderId.StripeSessionId = session.Id;
                await _orderRepository.UpdateAsync(byOrderId, cancellationToken);
                return byOrderId;
            }
        }

        return null;
    }

    private async Task<Session> GetReusableCheckoutSessionAsync(DomainOrder order, CancellationToken cancellationToken)
    {
        try
        {
            var service = new SessionService(_stripeClient.Value);
            var session = await service.GetAsync(
                order.StripeSessionId,
                requestOptions: CreateStripeRequestOptions(order),
                cancellationToken: cancellationToken);
            await VerifyReusableSessionAsync(session, order, cancellationToken);
            return session;
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            // A lookup/cleanup failure does not prove that the old URL is unpayable.
            throw new PaymentPreparationException(ex);
        }
    }

    private async Task<PaymentIntent> GetReusablePaymentIntentAsync(DomainOrder order, CancellationToken cancellationToken)
    {
        try
        {
            var service = new PaymentIntentService(_stripeClient.Value);
            var intent = await service.GetAsync(
                order.StripePaymentIntentId,
                requestOptions: CreateStripeRequestOptions(order),
                cancellationToken: cancellationToken);
            ValidatePaymentIntentMatchesOrder(intent, order, requireSucceeded: false);
            intent = await EnsureReceiptDisabledAsync(intent, CreateStripeRequestOptions(order), cancellationToken);
            ValidatePaymentIntentMatchesOrder(intent, order, requireSucceeded: false);
            return intent;
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new PaymentPreparationException(ex);
        }
    }

    private async Task VerifyReusableSessionAsync(Session session, DomainOrder order, CancellationToken cancellationToken)
    {
        if (session.Status != "open" || session.PaymentStatus != "unpaid" || string.IsNullOrWhiteSpace(session.Url)
            || (!string.IsNullOrWhiteSpace(order.StripeSessionId) && session.Id != order.StripeSessionId))
            throw new PaymentPreparationException();
        ValidateCheckoutSessionAmountAndCurrency(session, order, requirePaid: false);
        if (session.Id != order.StripeSessionId && session.ClientReferenceId != order.Id.ToString()
            && (!session.Metadata.TryGetValue("orderId", out var id) || id != order.Id.ToString()))
            throw new PaymentPreparationException();

        if (string.IsNullOrWhiteSpace(session.PaymentIntentId))
        {
            // Stripe may create a Session's intent only later. New Sessions do
            // not specify payment_intent_data.receipt_email or enable invoices.
            if (!string.IsNullOrWhiteSpace(order.StripePaymentIntentId)) throw new PaymentPreparationException();
            return;
        }
        if (!string.IsNullOrWhiteSpace(order.StripePaymentIntentId) && order.StripePaymentIntentId != session.PaymentIntentId)
            throw new PaymentPreparationException();
        var intent = await new PaymentIntentService(_stripeClient.Value).GetAsync(session.PaymentIntentId,
            requestOptions: CreateStripeRequestOptions(order), cancellationToken: cancellationToken);
        if (intent.Id != session.PaymentIntentId || intent.Amount != GetExpectedAmountOre(order) || intent.Currency != "sek")
            throw new PaymentPreparationException();
        await EnsureReceiptDisabledAsync(intent, CreateStripeRequestOptions(order), cancellationToken);
    }

    private async Task<PaymentIntent> EnsureReceiptDisabledAsync(PaymentIntent intent, RequestOptions requestOptions,
        CancellationToken cancellationToken)
    {
        EnsureEditablePayment(intent);
        if (string.IsNullOrEmpty(intent.ReceiptEmail)) return intent;

        var service = new PaymentIntentService(_stripeClient.Value);
        var updated = await service.UpdateAsync(intent.Id,
            new PaymentIntentUpdateOptions { ReceiptEmail = string.Empty },
            requestOptions: requestOptions, cancellationToken: cancellationToken);
        VerifyReceiptCleared(intent, updated);
        // Verify persisted state as well as the update response. Never confirm,
        // cancel or replace a payment while attempting to suppress its receipt.
        var verified = await service.GetAsync(intent.Id, requestOptions: requestOptions, cancellationToken: cancellationToken);
        VerifyReceiptCleared(intent, verified);
        return verified;
    }

    private static void EnsureEditablePayment(PaymentIntent intent)
    {
        // processing/succeeded/requires_capture are not safe to edit or replace.
        if (intent.Status is not ("requires_payment_method" or "requires_confirmation" or "requires_action"))
            throw new PaymentPreparationException();
        // A legacy challenge/manual-confirmation may already have a pending
        // Charge with its own receipt address. Do not edit that in-flight attempt
        // or assume that clearing the intent can undo an already-created Charge.
        if (intent.Status is ("requires_action" or "requires_confirmation")
            && !string.IsNullOrEmpty(intent.LatestChargeId) && !string.IsNullOrEmpty(intent.ReceiptEmail))
            throw new PaymentPreparationException();
    }

    private static void VerifyReceiptCleared(PaymentIntent original, PaymentIntent actual)
    {
        EnsureEditablePayment(actual);
        if (actual.Id != original.Id || actual.Amount != original.Amount || actual.Currency != original.Currency
            || !string.IsNullOrEmpty(actual.ReceiptEmail))
            throw new PaymentPreparationException();
    }

    private static bool IsProviderFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is StripeException or HttpRequestException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private RequestOptions CreatePaymentCreationOptions(DomainOrder order)
    {
        var options = CreateStripeRequestOptions(order);
        // Shared by both creation endpoints: retry the same payment, including
        // after a network/DB failure; do not create competing payment channels.
        options.IdempotencyKey = $"order/{order.Id:N}/payment-v1";
        return options;
    }

    private static long GetExpectedAmountOre(DomainOrder order)
    {
        return ToOre(order.Total);
    }

    private static long ToOre(decimal amount)
    {
        return (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
    }

    private async Task ValidateCheckoutCardPaymentAsync(Session session, DomainOrder order, CancellationToken cancellationToken)
    {
        // Sessions created by this backend only permit card. For older/mixed sessions,
        // inspect the actual successful PaymentIntent instead of assuming its type.
        if (session.PaymentMethodTypes is { Count: 1 } && session.PaymentMethodTypes[0] == "card") return;
        if (string.IsNullOrWhiteSpace(session.PaymentIntentId))
            throw new InvalidOperationException("Checkout session has no verifiable card payment.");
        var intent = await new PaymentIntentService(_stripeClient.Value).GetAsync(session.PaymentIntentId,
            requestOptions: CreateStripeRequestOptions(order), cancellationToken: cancellationToken);
        ValidatePaymentIntentMatchesOrder(intent, order);
        await ValidateCardPaymentAsync(intent, order, cancellationToken);
    }

    private async Task ValidateCardPaymentAsync(PaymentIntent intent, DomainOrder order, CancellationToken cancellationToken)
    {
        // A succeeded, card-only intent proves the used type. Mixed-method legacy
        // intents require looking up their actual payment method.
        if (intent.PaymentMethodTypes is { Count: 1 } && intent.PaymentMethodTypes[0] == "card") return;
        var method = intent.PaymentMethod;
        if (method is null && !string.IsNullOrWhiteSpace(intent.PaymentMethodId))
        {
            method = await new PaymentMethodService(_stripeClient.Value).GetAsync(intent.PaymentMethodId,
                requestOptions: CreateStripeRequestOptions(order), cancellationToken: cancellationToken);
        }
        if (method?.Type != "card")
            throw new InvalidOperationException("Payment is not a verified card payment.");
    }

    private static void ValidateCheckoutSessionMatchesOrder(Session session, DomainOrder order)
    {
        ValidateCheckoutSessionAmountAndCurrency(session, order, requirePaid: true);

        if (!string.IsNullOrWhiteSpace(order.StripeSessionId)
            && string.Equals(session.Id, order.StripeSessionId, StringComparison.Ordinal))
        {
            return;
        }

        if (string.Equals(session.ClientReferenceId, order.Id.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (session.Metadata.TryGetValue("orderId", out var orderId)
            && string.Equals(orderId, order.Id.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException("Checkout session is not linked to the order.");
    }

    private static void ValidateCheckoutSessionAmountAndCurrency(Session session, DomainOrder order, bool requirePaid)
    {
        if (requirePaid && !string.Equals(session.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Checkout session is not paid.");
        }

        if (!string.Equals(session.Currency, "sek", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Checkout session currency does not match the order.");
        }

        if (session.AmountTotal != GetExpectedAmountOre(order))
        {
            throw new InvalidOperationException("Checkout session amount does not match the order.");
        }
    }

    private static void ValidatePaymentIntentMatchesOrder(PaymentIntent intent, DomainOrder order, bool requireSucceeded = true)
    {
        if (requireSucceeded && !string.Equals(intent.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Payment has not succeeded yet.");
        }

        if (!string.Equals(intent.Currency, "sek", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Payment currency does not match the order.");
        }

        if (intent.Amount != GetExpectedAmountOre(order))
        {
            throw new InvalidOperationException("Payment amount does not match the order.");
        }

        if (!string.IsNullOrWhiteSpace(order.StripePaymentIntentId)
            && string.Equals(intent.Id, order.StripePaymentIntentId, StringComparison.Ordinal))
        {
            return;
        }

        if (intent.Metadata.TryGetValue("orderId", out var orderId)
            && string.Equals(orderId, order.Id.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException("Payment intent is not linked to the order.");
    }

    private RequestOptions CreateStripeRequestOptions(DomainOrder order)
    {
        var secretKey = ResolveStripeSecretKey(order.Location);
        return new RequestOptions { ApiKey = secretKey };
    }

    private string ResolveStripeSecretKey(string location)
    {
        var locationKey = GetLocationKey(location);
        if (_locationSettings.TryGetValue(locationKey, out var settings)
            && !string.IsNullOrWhiteSpace(settings.SecretKey))
        {
            return settings.SecretKey;
        }

        if (!string.IsNullOrWhiteSpace(_stripeSecretKey))
        {
            return _stripeSecretKey;
        }

        throw new InvalidOperationException($"Stripe secret key is not configured for {locationKey}.");
    }

    private static IReadOnlyDictionary<string, StripeLocationSettings> LoadLocationSettings(IConfiguration configuration)
    {
        return configuration.GetSection("Stripe:Locations")
            .GetChildren()
            .ToDictionary(
                section => section.Key,
                section => new StripeLocationSettings(
                    section["SecretKey"] ?? string.Empty,
                    section["WebhookSecret"] ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string GetLocationKey(string location)
    {
        var normalized = location
            .Replace("ä", "a", StringComparison.OrdinalIgnoreCase)
            .Replace("ö", "o", StringComparison.OrdinalIgnoreCase);

        return normalized.Contains("jarntorget", StringComparison.OrdinalIgnoreCase)
            ? "Jarntorget"
            : "Molndal";
    }

    private sealed record StripeLocationSettings(string SecretKey, string WebhookSecret);
}
