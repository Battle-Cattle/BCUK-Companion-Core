using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Updates;

namespace BCUKCompanion.TrayApp;

/// <summary>
/// Per-host customization for <see cref="CompanionTrayApplication"/>. Hosts that install
/// alongside other companion apps on the same Windows account should set
/// <see cref="DataFolderName"/> to a unique value to avoid colliding on settings/token
/// storage, the single-instance lock, and the Windows startup registry entry.
/// </summary>
public sealed class CompanionTrayAppOptions
{
    /// <summary>The folder name for this app's settings and token, also used for its single-instance lock and startup registry entry. Must be unique to the app.</summary>
    public string DataFolderName { get; init; } = "BCUKCompanion";

    /// <summary>
    /// The app's name as shown to the user: the tray icon's tooltip, window titles, the
    /// "already running" message and the shell's own balloons. Set it to tell apart several
    /// companion apps running on the same Windows account.
    /// </summary>
    public string DisplayName { get; init; } = "BCUK Companion";

    /// <summary>
    /// What the app asks to be allowed to do when the user logs in (see <see cref="ApiPermissions"/>);
    /// the user can untick any on the bot's consent page. The default is events only. Without
    /// <see cref="ApiPermissions.CompanionEvents"/> the shell never opens the event stream; an empty
    /// list counts as events only, as the bot reads it. Someone already logged in with less is asked
    /// to log in again.
    /// </summary>
    public IReadOnlyList<string> Permissions { get; init; } = [ApiPermissions.CompanionEvents];

    /// <summary>
    /// The app's tray icon, shown with a red dot while it isn't connected to the bot. The shell
    /// takes its own copy. Null (the default) uses the generic Windows application icon.
    /// </summary>
    public System.Drawing.Icon? TrayIcon { get; init; }

    /// <summary>
    /// Turns on self-updating from the app's GitHub Releases: a silent check-and-install at launch
    /// (for release builds only) and a "Check for updates..." tray menu item. Null (the default)
    /// leaves updating off.
    /// </summary>
    public CompanionUpdateOptions? Updates { get; init; }

    /// <summary>
    /// Builds the dispatcher that runs a bot event's mapped actions. When set, the shell itself
    /// handles every redemption and advanced command the same way: it runs the matched actions,
    /// shows a balloon for any that fail, and acknowledges advanced commands from the result. The
    /// companion app only contributes its own action kinds (see <see cref="EventActionTypeRegistry"/>)
    /// and whatever context they need. Called once per event, on a background thread, so it can
    /// load the latest saved mappings and devices each time; events arriving close together call it
    /// concurrently.
    /// <para>
    /// Redemptions' and advanced commands' actions run as soon as they arrive, except that events
    /// whose actions use the same device run one at a time, in arrival order, so two mappings can't
    /// interleave on it. Actions declare their devices by implementing
    /// <see cref="IDeviceEventAction"/>; an event whose actions declare none never waits for
    /// another event's devices. An event holds its devices until all its actions, Delay actions
    /// included, have finished, and its <see cref="OnBotEventAsync"/> waits with them. An event
    /// waiting for a device keeps reporting progress, and is skipped if the bot stops waiting for it.
    /// For redemptions and commands, the factory and its mappings are read when the event
    /// arrives, before <see cref="OnBotEventAsync"/> is called, so that callback can't set them
    /// up. It mustn't change the event's actions or their devices either: the event runs the same
    /// objects. Devices the callback uses itself are never reserved.
    /// </para>
    /// </summary>
    public Func<EventActionDispatcher>? CreateEventActionDispatcher { get; init; }

    /// <summary>
    /// Invoked on the UI thread for every bot event (redemption, activity or advanced command),
    /// so a companion app can react to it without owning any bot-connection logic itself.
    /// </summary>
    public Action<BotEventArgs>? OnBotEvent { get; init; }

    /// <summary>
    /// Invoked on the UI thread for every bot event (redemption, activity or advanced command),
    /// after <see cref="OnBotEvent"/>, and awaited. Most apps should set
    /// <see cref="CreateEventActionDispatcher"/> instead and leave this unset. Without a
    /// dispatcher, the shell acknowledges an advanced command (<c>command.triggered</c>) from
    /// the result returned here: anything but every mapped action succeeding refunds the viewer,
    /// and so does leaving both unset, since then nothing ran the command. With a dispatcher, the
    /// acknowledgement comes from the dispatcher's result instead. It isn't invoked for a queued
    /// event that's skipped, because the bot stopped waiting for it, or because creating the
    /// dispatcher or resolving the event's actions took too long (whether or not it has any
    /// devices): use <see cref="OnBotEvent"/> for work that must happen for every event as it
    /// arrives.
    /// </summary>
    public Func<BotEventArgs, Task<EventDispatchResult?>>? OnBotEventAsync { get; init; }

    /// <summary>
    /// Loads the user's keyboard shortcuts, which then work whichever app has focus. Called on the UI thread at startup,
    /// and again each time the Shortcuts tab saves, so it must read what was saved every time. If it throws, it is tried twice more before giving up. Their actions run through <see cref="CreateEventActionDispatcher"/>, which must be set, and share
    /// the events' device queues, so a long one (e.g. with a Delay action) can make an event waiting for the same device
    /// be skipped and refunded. A shortcut that can't be used, e.g. because another program has its keys, is
    /// reported in a balloon. Windows may not deliver shortcuts while an app running as administrator has focus,
    /// unless the companion does too, and some games and anti-cheat tools block them. Null (the default) for none.
    /// </summary>
    public Func<IReadOnlyList<ActionShortcut>>? LoadShortcuts { get; init; }

    /// <summary>
    /// Invoked once at startup, on the UI thread, with a callback the host can call as <c>run(name, actions)</c> to
    /// run actions for an input of its own, such as a foot pedal. It behaves as a keyboard shortcut does: the actions
    /// run through <see cref="CreateEventActionDispatcher"/>, wait for their devices, and failures show a balloon
    /// under <c>name</c>. It can be called from any thread. Don't change an action after passing it in: its devices
    /// are reserved as they were when it was looked up.
    /// </summary>
    public Action<Func<string, IReadOnlyList<IEventAction>, Task>>? OnInputRunnerReady { get; init; }

    /// <summary>
    /// Extra entries shown in the tray icon's context menu, letting a companion app surface
    /// its own settings UI (or any other action) from the shared tray icon.
    /// </summary>
    public IReadOnlyList<TrayMenuItem>? AdditionalMenuItems { get; init; }

    /// <summary>
    /// Invoked on the UI thread whenever the shell's <see cref="CompanionClient"/> instance is
    /// created or replaced (e.g. after a bot-host change in Settings), so a companion app can
    /// make its own on-demand calls against it — such as <see cref="CompanionClient.GetRewardsAsync"/>
    /// to populate a reward picker — without owning any login/connection lifecycle itself.
    /// </summary>
    public Action<CompanionClient>? OnClientReady { get; init; }

    /// <summary>
    /// Invoked once at startup with a callback the host can call as
    /// <c>showBalloon(title, text)</c> to display a tray balloon notification of its own,
    /// alongside the shell's built-in redemption/activity balloons. The callback is safe to
    /// call from any thread — it marshals onto the UI thread internally.
    /// </summary>
    public Action<Action<string, string>>? OnTrayIconReady { get; init; }
}
