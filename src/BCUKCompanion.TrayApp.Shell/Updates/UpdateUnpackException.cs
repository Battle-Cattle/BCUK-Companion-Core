namespace BCUKCompanion.TrayApp.Updates;

/// <summary>
/// A downloaded release couldn't be unpacked: the zip is broken, or something passing (a full disk,
/// an antivirus lock) got in the way. The two can't be told apart.
/// </summary>
/// <param name="message">What to tell the user.</param>
/// <param name="innerException">Why unpacking failed.</param>
internal sealed class UpdateUnpackException(string message, Exception innerException) : Exception(message, innerException);
