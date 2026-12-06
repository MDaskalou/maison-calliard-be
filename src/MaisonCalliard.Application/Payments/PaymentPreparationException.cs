namespace MaisonCalliard.Application.Payments;

// A retry must keep the existing order/payment, not automatically replace it.
public sealed class PaymentPreparationException : Exception
{
    public const string RetryMessage = "Payment preparation could not be verified. Please retry the existing checkout.";

    public PaymentPreparationException(Exception? innerException = null) : base(RetryMessage, innerException) { }
}
