namespace BCUKCompanion.Core.Actions;

/// <summary>
/// An action that uses one or more devices (a light, a treadmill). Events whose actions share a
/// device run one at a time, in arrival order; an action that doesn't implement this declares no
/// device, so it never waits for another event and never makes one wait.
/// </summary>
public interface IDeviceEventAction : IEventAction
{
    /// <summary>
    /// The devices running this action will use. Return quickly, from what <paramref name="context"/> already
    /// holds, without network or device I/O: a settings window's Test button calls this on the UI thread.
    /// </summary>
    /// <param name="context">Provides the services needed to identify a device, such as the configured device list.</param>
    /// <returns>A key per device, compared exactly (case-sensitively); use one that stays the same across runs, such as a device id rather than an IP address. Empty when it uses none.</returns>
    IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context);
}
