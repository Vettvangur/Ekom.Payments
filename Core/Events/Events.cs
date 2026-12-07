namespace Ekom.Payments;
public static class Events
{
    public static event Func<object, SuccessEventArgs, Task>? SuccessAsync;

    public static event Func<object, ErrorEventArgs, Task>? ErrorAsync;

    /// <summary>
    /// Retries checkout completion independently of one-time payment success notifications.
    /// Subscribers must guard completed and partially completed orders durably.
    /// </summary>
    public static event Func<object, SuccessEventArgs, Task>? CheckoutCompletionAsync;

    internal static void EnsureCheckoutCompletionHandler()
    {
        if (CheckoutCompletionAsync == null)
            throw new InvalidOperationException("No checkout completion handler is registered. Update the Ekom payment integration before accepting Straumur callbacks.");
    }

    internal static async Task OnCheckoutCompletionAsync(object sender, SuccessEventArgs args)
    {
        var handlers = CheckoutCompletionAsync;
        if (handlers == null)
            throw new InvalidOperationException("No checkout completion handler is registered. Update the Ekom payment integration before accepting Straumur callbacks.");
        foreach (var handler in handlers.GetInvocationList().Cast<Func<object, SuccessEventArgs, Task>>())
            await handler(sender, args).ConfigureAwait(false);
    }

    /// <summary>
    /// Raises the success event asynchronously
    /// </summary>
    internal static async Task OnSuccessAsync(object sender, SuccessEventArgs successEventArgs)
    {
        if (SuccessAsync != null)
        {
            foreach (var handler in SuccessAsync.GetInvocationList().Cast<Func<object, SuccessEventArgs, Task>>())
            {
                await handler(sender, successEventArgs).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Raises the error event asynchronously
    /// </summary>
    internal static async Task OnErrorAsync(object sender, ErrorEventArgs errorEventArgs)
    {
        if (ErrorAsync != null)
        {
            foreach (var handler in ErrorAsync.GetInvocationList().Cast<Func<object, ErrorEventArgs, Task>>())
            {
                await handler(sender, errorEventArgs).ConfigureAwait(false);
            }
        }
    }
}
