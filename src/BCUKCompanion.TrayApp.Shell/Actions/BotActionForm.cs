using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>One entry of a bot action's dropdown: a sound effect, voice channel, command or video.</summary>
/// <param name="Id">What the action stores to identify it.</param>
/// <param name="Name">Its name, stored for display.</param>
/// <param name="Display">How the dropdown shows it.</param>
/// <param name="GuildId">A voice channel's server; empty otherwise.</param>
internal sealed record BotChoice(string Id, string Name, string Display, string GuildId = "")
{
    /// <summary>The dropdown's text.</summary>
    /// <returns><see cref="Display"/>.</returns>
    public override string ToString() => Display;
}

/// <summary>What the editor's controls hold.</summary>
/// <param name="Choice">The dropdown's selection, or null.</param>
/// <param name="Mode">The enable, disable or toggle selection.</param>
/// <param name="Amount">The raffle prize.</param>
internal sealed record BotActionInput(BotChoice? Choice = null, CommandSwitch Mode = CommandSwitch.Toggle, int Amount = 0);

/// <summary>How the "BCUK bot" editor handles one kind of bot action.</summary>
internal sealed class BotActionForm
{
    /// <summary>The action's name in the editor's list.</summary>
    public required string Label { get; init; }

    /// <summary>The permission the action needs.</summary>
    public required string Permission { get; init; }

    /// <summary>The action class the form builds.</summary>
    public required Type ActionType { get; init; }

    /// <summary>Makes the action from the controls.</summary>
    public required Func<BotActionInput, BotAction> Build { get; init; }

    /// <summary>The dropdown's label; null when the action has no dropdown.</summary>
    public string? ChoiceLabel { get; init; }

    /// <summary>Fetches the dropdown's entries from the bot; null when the action has no dropdown.</summary>
    public Func<CompanionClient, Task<IReadOnlyList<BotChoice>>>? Fetch { get; init; }

    /// <summary>The controls' values for a saved action of <see cref="ActionType"/>.</summary>
    public Func<IEventAction, BotActionInput> Load { get; init; } = _ => new BotActionInput();

    /// <summary>Whether the form shows the enable, disable or toggle selection.</summary>
    public bool HasMode { get; init; }

    /// <summary>Whether the form shows the raffle prize.</summary>
    public bool HasAmount { get; init; }

    /// <summary>The kinds of bot action, in the order the editor lists them.</summary>
    public static IReadOnlyList<BotActionForm> All { get; } =
    [
        new()
        {
            Label = "Play SFX",
            Permission = ApiPermissions.SfxPlay,
            ActionType = typeof(PlaySfxAction),
            ChoiceLabel = "Sound effect",
            Fetch = async client => (await client.GetSfxTriggersAsync().ConfigureAwait(true)).Select(SfxChoice).ToList(),
            Load = action => Saved(((PlaySfxAction)action).Command, ((PlaySfxAction)action).Command),
            Build = input => new PlaySfxAction { Command = input.Choice?.Id ?? string.Empty },
        },
        new()
        {
            Label = "Join voice",
            Permission = ApiPermissions.VoiceControl,
            ActionType = typeof(JoinVoiceAction),
            ChoiceLabel = "Voice channel",
            Fetch = async client => VoiceChoices(await client.GetVoiceChannelsAsync().ConfigureAwait(true)),
            Load = action => LoadJoin((JoinVoiceAction)action),
            Build = input => new JoinVoiceAction
            {
                ChannelId = input.Choice?.Id ?? string.Empty,
                ChannelName = input.Choice?.Name ?? string.Empty,
                GuildId = input.Choice?.GuildId ?? string.Empty,
            },
        },
        new()
        {
            Label = "Leave voice",
            Permission = ApiPermissions.VoiceControl,
            ActionType = typeof(LeaveVoiceAction),
            Build = _ => new LeaveVoiceAction(),
        },
        new()
        {
            Label = "Trigger command",
            Permission = ApiPermissions.CommandsTrigger,
            ActionType = typeof(TriggerCommandAction),
            ChoiceLabel = "Command",
            Fetch = FetchCommandsAsync,
            Load = action => Saved(((TriggerCommandAction)action).CommandId, ((TriggerCommandAction)action).CommandName),
            Build = input => new TriggerCommandAction { CommandId = Number(input.Choice), CommandName = input.Choice?.Name ?? string.Empty },
        },
        new()
        {
            Label = "Set command",
            Permission = ApiPermissions.CommandsManage,
            ActionType = typeof(SetCommandAction),
            ChoiceLabel = "Command",
            HasMode = true,
            Fetch = FetchCommandsAsync,
            Load = action => LoadSet((SetCommandAction)action),
            Build = input => new SetCommandAction
            {
                CommandId = Number(input.Choice),
                CommandName = input.Choice?.Name ?? string.Empty,
                Mode = input.Mode,
            },
        },
        new()
        {
            Label = "Start raffle",
            Permission = ApiPermissions.RaffleStart,
            ActionType = typeof(StartRaffleAction),
            HasAmount = true,
            Load = action => new BotActionInput(Amount: ((StartRaffleAction)action).Amount),
            Build = input => new StartRaffleAction { Amount = input.Amount },
        },
        new()
        {
            Label = "Play shared video",
            Permission = ApiPermissions.VideosPlay,
            ActionType = typeof(PlaySharedVideoAction),
            ChoiceLabel = "Video",
            Fetch = async client => (await client.GetSharedVideosAsync().ConfigureAwait(true))
                .Select(v => new BotChoice(Id(v.Id), v.Name, v.Name)).ToList(),
            Load = action => Saved(((PlaySharedVideoAction)action).VideoId, ((PlaySharedVideoAction)action).VideoName),
            Build = input => new PlaySharedVideoAction { VideoId = Number(input.Choice), VideoName = input.Choice?.Name ?? string.Empty },
        },
        new()
        {
            Label = "Make a clip",
            Permission = ApiPermissions.ClipsCreate,
            ActionType = typeof(CreateClipAction),
            Build = _ => new CreateClipAction(),
        },
    ];

    /// <summary>
    /// The dropdown's entries: the bot's, plus the selected one when the bot doesn't list it, so a saved choice
    /// stays visible.
    /// </summary>
    /// <param name="listed">What the bot listed; null when it couldn't be asked.</param>
    /// <param name="selected">The selected entry, or null.</param>
    /// <returns>The entries, and the one to select.</returns>
    public static (IReadOnlyList<BotChoice> Choices, BotChoice? Selected) Merge(IReadOnlyList<BotChoice>? listed, BotChoice? selected)
    {
        if (selected is null)
        {
            return (listed ?? [], null);
        }

        if (listed?.FirstOrDefault(c => c.Id == selected.Id) is { } match)
        {
            return (listed, match);
        }

        string note = listed is null ? "saved" : "not listed by the bot";
        var kept = selected with { Display = $"{(string.IsNullOrEmpty(selected.Name) ? selected.Id : selected.Name)} ({note})" };
        return ([.. listed ?? [], kept], kept);
    }

    /// <summary>A numeric ID as the text a <see cref="BotChoice"/> holds.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The ID in the invariant culture.</returns>
    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The numeric ID of a choice.</summary>
    /// <param name="choice">The selection, or null.</param>
    /// <returns>The ID, or 0 (which the action rejects) when there's none.</returns>
    private static int Number(BotChoice? choice) =>
        int.TryParse(choice?.Id, System.Globalization.CultureInfo.InvariantCulture, out int id) ? id : 0;

    /// <summary>The input for a saved choice, or none when nothing was chosen.</summary>
    /// <param name="id">The saved ID.</param>
    /// <param name="name">The saved name.</param>
    /// <returns>The input.</returns>
    private static BotActionInput Saved(string? id, string? name) =>
        string.IsNullOrEmpty(id)
            ? new BotActionInput()
            : new BotActionInput(new BotChoice(id, name ?? string.Empty, name ?? id));

    /// <summary>The input for a saved numeric choice, or none when its ID is 0.</summary>
    /// <param name="id">The saved ID.</param>
    /// <param name="name">The saved name.</param>
    /// <returns>The input.</returns>
    private static BotActionInput Saved(int id, string? name) => Saved(id == 0 ? null : Id(id), name);

    /// <summary>A saved Join voice action's input, keeping its server.</summary>
    /// <param name="action">The saved action.</param>
    /// <returns>The input.</returns>
    private static BotActionInput LoadJoin(JoinVoiceAction action)
    {
        BotActionInput input = Saved(action.ChannelId, action.ChannelName);
        return input with { Choice = input.Choice is { } choice ? choice with { GuildId = action.GuildId } : null };
    }

    /// <summary>A saved Set command action's input.</summary>
    /// <param name="action">The saved action.</param>
    /// <returns>The input.</returns>
    private static BotActionInput LoadSet(SetCommandAction action) =>
        Saved(action.CommandId, action.CommandName) with { Mode = action.Mode };

    /// <summary>A sound effect's entry.</summary>
    /// <param name="sfx">The sound effect.</param>
    /// <returns>The entry, shown with its category.</returns>
    private static BotChoice SfxChoice(SfxTrigger sfx) => new(
        sfx.Command, sfx.Command, string.IsNullOrEmpty(sfx.Category) ? sfx.Command : $"{sfx.Command} ({sfx.Category})");

    /// <summary>Every server's voice channels.</summary>
    /// <param name="guilds">The servers.</param>
    /// <returns>An entry per channel, shown with its server's name.</returns>
    private static List<BotChoice> VoiceChoices(IReadOnlyList<VoiceGuild> guilds) => guilds
        .SelectMany(g => g.Channels.Select(c => new BotChoice(c.Id, c.Name, $"{g.GuildName ?? g.GuildId}: {c.Name}", g.GuildId)))
        .ToList();

    /// <summary>The commands' entries.</summary>
    /// <param name="client">The client to ask.</param>
    /// <returns>A task whose result is an entry per command.</returns>
    private static async Task<IReadOnlyList<BotChoice>> FetchCommandsAsync(CompanionClient client) =>
        (await client.GetTriggerableCommandsAsync().ConfigureAwait(true))
            .Select(c => new BotChoice(Id(c.Id), c.Name, c.Name)).ToList();
}
