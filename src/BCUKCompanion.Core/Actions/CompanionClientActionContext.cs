namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Gives the built-in bot actions the logged-in <see cref="CompanionClient"/>. The tray app shell adds it for
/// <c>CreateEventActionDispatcher</c> mappings and the mappings window's Test button; an app running its own
/// dispatch combines it with its context (see <see cref="CompositeEventActionContext"/>).
/// </summary>
/// <param name="getClient">Returns the current client, or null when there isn't one.</param>
public sealed class CompanionClientActionContext(Func<CompanionClient?> getClient) : IEventActionContext
{
    /// <summary>Returns the current client when asked for a <see cref="CompanionClient"/>.</summary>
    /// <param name="serviceType">The type of service an action is asking for.</param>
    /// <returns>The client, or null for any other service or when there's no client.</returns>
    public object? GetService(Type serviceType) => serviceType == typeof(CompanionClient) ? getClient() : null;
}
