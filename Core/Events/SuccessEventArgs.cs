namespace Ekom.Payments;

/// <summary>
/// Event to run on success
/// </summary>
/// <param name="o"></param>
public class SuccessEventArgs : EventArgs
{
    /// <summary>
    /// The provider invokes CheckoutCompletionAsync separately. Success subscribers
    /// should record payment acceptance without completing checkout in this event.
    /// </summary>
    public bool CompletionHandledSeparately { get; set; }

    public OrderStatus OrderStatus { get; set; }
}
