# BCUK-Companion-Core

Shared .NET implementation of the BCUK Bot "companion app" protocol (see
[`companionappsetupguide.md`](companionappsetupguide.md) for the full
protocol spec). Each Discord user's companion app is its own, separately
built Windows app — this repo publishes the building blocks those
per-user apps depend on as NuGet packages, rather than something each
per-user app forks and edits.

## Solution layout

| Project | What it is |
|---|---|
| `src/BCUKCompanion.Core` | Platform-agnostic library: loopback OAuth login, manual-token support, encrypted token storage, and the reconnecting SSE event client. No UI. Published as the `BCUKCompanion.Core` package. |
| `src/BCUKCompanion.TrayApp.Shell` | Windows tray-app shell built on `Core`: system tray icon, login window (browser OAuth or paste-a-token), settings window (server URL, start-with-Windows), and balloon notifications on redemption. Exposes `CompanionTrayApplication.Run()` as its entry point. Published as the `BCUKCompanion.TrayApp.Shell` package. |
| `samples/BCUKCompanion.TrayApp.Sample` | Minimal reference host showing how a per-user app consumes the two packages above — just a `.csproj`, an `appsettings.json`, and a one-line `Program.cs`. |
| `tests/BCUKCompanion.Core.Tests` | xUnit tests for `Core`. |

Packages are published to a private GitHub Packages NuGet feed on every
push to `main` (see `.github/workflows/dotnet.yml`).

## Building a per-user app

A per-user companion app is its own small repo that depends on the
packages published from here — it does not fork or copy any source from
this repo.

1. Add a `nuget.config` pointing at this repo's GitHub Packages feed,
   with a PAT that has `read:packages` scope:

   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <configuration>
     <packageSources>
       <add key="bcuk-companion" value="https://nuget.pkg.github.com/Battle-Cattle/index.json" />
     </packageSources>
     <packageSourceCredentials>
       <bcuk-companion>
         <add key="Username" value="YOUR_GITHUB_USERNAME" />
         <add key="ClearTextPassword" value="YOUR_GITHUB_PAT" />
       </bcuk-companion>
     </packageSourceCredentials>
   </configuration>
   ```

2. Create a `WinExe`/`net10.0-windows` project (`UseWPF` and
   `UseWindowsForms` both `true`) that references the two packages:

   ```xml
   <ItemGroup>
     <PackageReference Include="BCUKCompanion.Core" Version="0.28.0" />
     <PackageReference Include="BCUKCompanion.TrayApp.Shell" Version="0.26.0" />
   </ItemGroup>
   ```

3. Add an `appsettings.json` next to the project with that user's
   `botHost`, and a one-line `Program.cs`:

   ```csharp
   using BCUKCompanion.TrayApp;

   internal static class Program
   {
       [STAThread]
       private static void Main() => CompanionTrayApplication.Run();
   }
   ```

4. Set the project's `AssemblyName`/`ApplicationIcon` to brand the build,
   and ship it as its own installer/exe.

### Reacting to bot events and adding your own settings UI

`CompanionTrayAppOptions` lets a companion app plug in its own actions and
settings UI without owning any bot-connection, dispatch or tray-icon code
itself:

```csharp
CompanionTrayApplication.Run(new CompanionTrayAppOptions
{
    CreateEventActionDispatcher = () =>
    {
        var config = myStore.Load();
        return new EventActionDispatcher(() => config.Mappings, () => new MyActionContext(config));
    },
    AdditionalMenuItems = new[]
    {
        new TrayMenuItem("My Settings...", () => ShowMySettingsWindow())
    }
});
```

- `CreateEventActionDispatcher` builds the dispatcher for each bot event (on
  a background thread, so it can load the latest saved config). The shell
  then handles every redemption and advanced command the same way: it runs
  the matched actions, shows a tray balloon for any that fail, and
  acknowledges advanced commands from the result. The app only registers its
  own action kinds (`EventActionTypeRegistry`) and supplies the context they
  need.
- `OnBotEvent` is invoked on the UI thread for every bot event, before any
  actions run. `BotEventArgs.EventName` is a stable identifier for the kind of
  event — branch on it rather than on any display text, since Core may add
  more event kinds over time. `Metadata` carries the event's details:
  - `"redemption.received"` (channel-point redemption): `rewardId`,
    `rewardTitle`, `userLogin`, `userName`, `userInput`, `redeemedAt`.
  - `"activity.received"` (follow/sub/...): `type`, `displayName`,
    `detail`, `occurredAt`.
  - `"command.triggered"` (advanced command): `eventId`, `commandId`,
    `commandName`, `source` (`chat`/`streamdeck`), `userLogin`, `userName`,
    `args`, `pointsSpent`, `triggeredAt`, plus `param.<key>` for each of the
    command's parameters.
- `OnBotEventAsync` is awaited after `OnBotEvent` for every bot event. It's
  only needed by apps that run their own dispatch instead of setting
  `CreateEventActionDispatcher`. In that case, return the result of running
  the event's actions, and the shell acknowledges advanced commands from it:
  anything but every mapped action succeeding (including no mapping, or
  leaving both unset) refunds the viewer.
- Redemptions' and advanced commands' actions run as soon as they arrive,
  except that events using the same device run one at a time, in arrival
  order, so two mappings can't interleave on it (balloons and `OnBotEvent`
  still fire as each event arrives). An action declares the devices it uses by
  implementing `IDeviceEventAction`; an event whose actions declare none never
  waits for another event's devices. An event holds its devices until all its
  actions, Delay actions included, have finished, and one waiting for a device
  is skipped if the bot stops waiting for it. One whose devices can't be found
  within 5 minutes is failed without running any actions, `OnBotEventAsync`
  included. **Upgrading from Shell 0.20:**
  `RunEventActionsConcurrently` is gone, and nothing is serialized until your
  actions declare their devices. Devices are only read from the actions of a
  `CreateEventActionDispatcher` mapping: an app that runs its own dispatch in
  `OnBotEventAsync` must switch to a dispatcher or serialize device use itself.
  Devices that callback uses itself are never reserved. For redemptions and
  commands, the dispatcher factory and mappings are read when the event arrives,
  before `OnBotEventAsync` is called, so don't use that callback to set them up.
  Don't change its event's actions or their devices from it either: the event
  runs the same action objects, not copies.
- A reward mapping made by picking a live reward stores its Twitch reward id
  (`EventActionMapping.RewardId`), so it keeps working when the reward is
  renamed. A redemption runs the mappings holding its reward id, plus any
  same-title mappings with no id. If no mapping holds the id, every mapping with
  the title runs, including one bound to another id (a deleted and recreated
  reward). The mappings window names any mapping that no live reward would run.
  A mapping added while the reward list is still loading is stored by title only.
  **Before going back to Shell 0.20 or Core 0.23**, back up the mappings file:
  saving it with an older version removes every stored reward id.
- `EventActionMapping.TriggerKind` decides whether a mapping matches a
  reward title (`Reward`, the default — configs saved before this field
  existed load as rewards) or an advanced command name (`Command`); the
  mappings window has a selector for it. Actions can read the event being
  dispatched with `context.GetService<BotEventArgs>()`.
- `AdditionalMenuItems` are appended to the shared tray icon's context
  menu (above "Exit"), so a companion app can surface its own settings
  window from the existing tray icon instead of a command-line flag.
- `TrayIcon` is the app's own tray icon (a `System.Drawing.Icon`); without
  it the generic Windows application icon is used. Either way it carries a red
  dot while the app isn't connected to the bot.
- "Start automatically when Windows starts" starts the app with
  `--minimized`: if it has no usable login then, it says so in a balloon
  instead of opening the Login window.
- `DisplayName` is the app's name in the tray tooltip, window titles and
  the shell's own balloons and messages (default `"BCUK Companion"`).

### Asking the bot to do things

`CompanionClient` can play sound effects, join and leave voice, trigger, enable
and disable advanced commands, start a raffle, play shared videos, make a Twitch clip
(`PlaySfxAsync`, `JoinVoiceAsync`, `TriggerCommandAsync` and so on) and ask
what its login may do (`GetApiKeyAsync`). Each needs a permission, which the
app asks for at login:

```csharp
Permissions = [ApiPermissions.CompanionEvents, ApiPermissions.SfxPlay],
```

The default is `companion.events` only. The login sends `DisplayName`, the
computer's name and these permissions, and the user can untick any of them.
Someone logged in with less is asked to log in again, and Settings shows what
the login can do. An app that leaves out `companion.events` never opens the
event stream (an empty list counts as events only). A missing permission (`CompanionPermissionException`) or an
unapproved server (`CompanionServerApprovalException`) leaves the user logged
in; only an expired or revoked key logs them out.

### Bot actions

The mappings window's **BCUK bot** category adds these actions to any mapping: Play SFX, Join voice, Leave voice,
Trigger command, Set command (enable, disable or toggle), Start raffle, Play shared video and Make a clip. They're registered by
`EventActionTypeRegistry`, so there's nothing to add, but each needs its permission in `Permissions` (see above).

- **Trigger command** isn't allowed in a command mapping, since commands could trigger each other forever. One
  written into the config by hand fails instead of running.
- **Leave voice** leaves the server this app last joined, or else the one the user is in voice in. The app only
  remembers that server while it's running, for the login that joined it.
- **Make a clip** clips your own live stream. It fails, saying why, while you're offline or a clip is cooling down.
  Success only means Twitch accepted the clip: if it never becomes available afterwards, the bot says so in chat, but a
  paid command or reward that used this action has already been reported as done and isn't refunded.
- **Play shared video** fails unless an overlay was sent the video, so a cooldown counts as a failure.

The shell gives these actions its logged-in client for `CreateEventActionDispatcher` mappings and the Test button.
Those runs are tied to the login saved when they start: an action not yet sent when the login is replaced fails.
Actions needing a permission that isn't in `Permissions` fail too.
An app running its own dispatch adds `CompanionClientActionContext.ForCurrentLogin(client, permissions)` to each
run's context, or `new CompanionClientActionContext(() => client)` to follow whichever login is saved.

### Loops

In the mappings tab, **Add Action** inserts below the selected action (at the
end when none is selected), **Duplicate**, **Move Up** and **Move Down** work
on the selection, and double-clicking an action edits it. Ctrl+click and
Shift+click select several; Delete, Ctrl+D and Alt+Up/Down are shortcuts.

A mapping can repeat part of its actions: add **Start loop** (1-100 times),
the actions to repeat, then **End loop**. Loops can be nested up to 10 deep. A marker with no
partner, or a count out of range, is reported as a failed action and the
actions inside run once. A loop can't span
two mappings, and one event stops with a failure after 10,000 steps (actions
run plus loop passes). There's nothing to register: Core's
`EventActionTypeRegistry` already knows both kinds. An app on an older version
shows them as unrecognized actions and runs the rest once.

### Settings window and action editors

Subclass `EventActionMappingsWindow<TConfig>` (in `BCUKCompanion.TrayApp.Actions`)
for the "Event Mappings" tab, the Test button and saving. For the Add/Edit
Action dialog, override `CreateActionEditors()` to return one
`EventActionEditor` per integration (a category with its own parameter
controls); the shell appends built-in editors for Core's `DelayAction`, the
bot actions,
`LoopStartAction` and `LoopEndAction`, and
validates each built action against `BuildContext()`. `BuildFooter()` gives
the standard status-text-plus-Save bar, and `RemoveActions(predicate)` strips
actions from every mapping (e.g. those targeting a deleted device).

For an actions list on your own tab, call
`BuildActionList(selected, all, selectFirst, testName)` and put its `View` in the
tab. `selected` returns the `List<IEventAction>` to edit now (or null), and `all`
returns every list it can return, so `RemoveActions` reaches them all. Call
`Refresh()` when your selection changes. The list edits your list in place, so
save it in `BuildConfig()`.

For keyboard shortcuts, set `LoadShortcuts` in `CompanionTrayAppOptions`
(e.g. `() => store.Load().Shortcuts`), make the config implement
`IActionShortcutsConfig` as well (`List<ActionShortcut> Shortcuts`), and add
`BuildShortcutsTab()` to the window. The window saves the list itself, so
`BuildConfig()` doesn't need to, and registers the shortcuts again on Save.
A combination another program holds is flagged on the shortcut after saving.
Shortcuts may not work while a game or other app running as administrator has
focus (unless the companion runs as administrator too), and some games and
anti-cheat tools block them.

Persist the config with a subclass of `EventActionConfigStore<TConfig>`;
override `CreateWhenMissing()` to seed a first run's config, and
`OnLoaded(config)` to drop entries a hand-edited file left invalid.

### Self-updating from GitHub Releases

```csharp
Updates = new CompanionUpdateOptions { RepoOwner = "Battle-Cattle", RepoName = "BCUK-Companion-MyApp" },
```

turns on a silent check-and-install at launch (release builds only — a
local build's `0.0.0` version never updates itself) and a "Check for
updates..." tray menu item. Installing downloads the release zip, verifies
it against the release's `.sha256` file when there is one, and swaps the
files in place via a PowerShell script once the app exits, then relaunches it.
The script records how it went, and the next launch shows a balloon saying
which version is now running, or why the install failed and where its logs are.
A download that fails on a network or file error, or times out, is tried again at the next launch.
A zip that can't be unpacked gets one more try at a later launch, since a full disk or an antivirus lock looks the same as a broken zip.
Other failures, such as a bad checksum, a release file that isn't there or a permission error, aren't retried
automatically; "Check for updates..." still offers that version.

Releases must have the shape `.github/workflows/companion-release.yml`
publishes, so call that reusable workflow from the app's own release
workflow (see the comment at the top of that file) rather than copying it.
The app's `.csproj` should set `<Version>0.0.0</Version>`; the workflow
stamps the real version from the tag.

See `samples/BCUKCompanion.TrayApp.Sample` in this repo for a working
example (it uses `ProjectReference` instead of `PackageReference` since
it builds against this repo's in-progress code).

## Building this repo

```bash
dotnet build src/BCUKCompanion.Core                    # cross-platform
dotnet test tests/BCUKCompanion.Core.Tests             # cross-platform
dotnet build src/BCUKCompanion.TrayApp.Shell           # Windows only
dotnet build samples/BCUKCompanion.TrayApp.Sample      # Windows only
```

See [`CLAUDE.md`](CLAUDE.md) for notes on installing the .NET SDK in a
Linux container/sandbox and why the Shell/Sample projects only build on
Windows.
