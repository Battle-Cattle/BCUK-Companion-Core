namespace BCUKCompanion.Core;

/// <summary>Says why a rejected login couldn't be discarded.</summary>
/// <param name="error">Why the token couldn't be discarded.</param>
/// <param name="isStillSaved">Says whether the rejected login is still the current one.</param>
public sealed class RejectedLoginNotDiscardedEventArgs(Exception error, Func<bool> isStillSaved) : EventArgs
{
    /// <summary>Why the token couldn't be discarded.</summary>
    public Exception Error { get; } = error;

    /// <summary>
    /// Checks, when the event is handled, that the client hasn't saved a newer login or logged out
    /// since the rejected request was sent. The token file isn't read.
    /// </summary>
    /// <returns>False once a newer login is saved, or the client logged out.</returns>
    public bool IsStillSaved() => isStillSaved();
}
