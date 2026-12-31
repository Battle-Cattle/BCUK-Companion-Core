namespace BCUKCompanion.Core;

/// <summary>Says why a rejected login couldn't be discarded.</summary>
/// <param name="error">Why the token couldn't be discarded.</param>
/// <param name="isStillSaved">Says whether the rejected token is still the saved one.</param>
public sealed class RejectedLoginNotDiscardedEventArgs(Exception error, Func<bool> isStillSaved) : EventArgs
{
    /// <summary>Why the token couldn't be discarded.</summary>
    public Exception Error { get; } = error;

    /// <summary>
    /// Checks, when the event is handled, that no newer login has replaced the rejected one since.
    /// Also true when the saved token can't be read.
    /// </summary>
    /// <returns>False once a different token is saved, or none.</returns>
    public bool IsStillSaved() => isStillSaved();
}
