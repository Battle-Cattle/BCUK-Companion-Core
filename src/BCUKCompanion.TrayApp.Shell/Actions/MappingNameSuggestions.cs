using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>
/// Works out the reward title / command name suggestions <see cref="EventActionMappingsWindow{TConfig}"/>
/// offers: the names already mapped straight away, then the bot's live rewards or commands once
/// they arrive, dropping a fetch that a newer refresh has superseded. Kept free of WPF so it can be
/// tested; the window only shows the lists it's handed.
/// </summary>
internal sealed class MappingNameSuggestions
{
    /// <summary>What the bot currently offers for one trigger kind.</summary>
    /// <param name="Usable">The names that can trigger events: enabled rewards, or companion-enabled commands.</param>
    /// <param name="Unavailable">The names that can't: paused rewards, or commands that aren't companion-enabled.</param>
    /// <param name="Rewards">Every reward, paused ones included; empty for commands.</param>
    internal sealed record LiveNames(IReadOnlyList<string> Usable, IReadOnlyList<string> Unavailable, IReadOnlyList<Reward> Rewards);

    private readonly EventActionMappingsEditor _editor;
    private readonly Func<CompanionClient?>? _getCompanionClient;

    // Bumped on every Refresh() call so an in-flight server fetch can tell it's been superseded
    // and skip applying its (possibly stale) result out of order.
    private int _sequence;

    // The client whose logout is being listened for, and whether listening has been stopped for good.
    private CompanionClient? _followed;
    private bool _stopped;

    /// <summary>
    /// Called when a logout has made <see cref="LabelFor"/>'s results out of date, on whichever thread logged out.
    /// </summary>
    public Action? LabelsStale { get; set; }

    /// <summary>Creates the suggestion source over the mappings in <paramref name="editor"/>.</summary>
    /// <param name="editor">The mappings being edited, whose names are always suggested.</param>
    /// <param name="getCompanionClient">Returns the current client, for live suggestions; null for local suggestions only.</param>
    public MappingNameSuggestions(EventActionMappingsEditor editor, Func<CompanionClient?>? getCompanionClient)
    {
        _editor = editor;
        _getCompanionClient = getCompanionClient;
    }

    // The ids by title, and titles by id, from the last rewards fetch, with the client that made it
    // and its logout count then.
    private (CompanionClient Client, int Login, IReadOnlyDictionary<string, string> Ids, IReadOnlyDictionary<string, string> Titles)? _rewardIds;

    /// <summary>
    /// The bot's reward ids by title, ignoring case, as of the last rewards fetch; null before one
    /// succeeds, while another is in flight, after one fails, and once the client that fetched them
    /// has been replaced or logged out (even if it has since logged in again).
    /// </summary>
    public IReadOnlyDictionary<string, string>? LiveRewardIds => CurrentRewards?.Ids;

    /// <summary>The last rewards fetch, or null when <see cref="LiveRewardIds"/> would be.</summary>
    private (CompanionClient Client, int Login, IReadOnlyDictionary<string, string> Ids, IReadOnlyDictionary<string, string> Titles)? CurrentRewards =>
        _rewardIds is { } fetched && ReferenceEquals(fetched.Client, _getCompanionClient?.Invoke()) && fetched.Client.LogoutCount == fetched.Login
            ? fetched
            : null;

    /// <summary>
    /// The mapping's row in the mappings list. When reward mappings share a title, one bound to a reward
    /// that has since been renamed or deleted says so, which tells the rows apart. A deleted reward's row also shows
    /// its id, since several deleted rewards can have had the same title.
    /// </summary>
    /// <param name="mapping">The mapping to label.</param>
    /// <returns>The mapping's own label, followed by what happened to its reward when that's needed.</returns>
    public string LabelFor(EventActionMapping mapping)
    {
        string label = mapping.ToString();
        if (mapping.RewardId is not { } rewardId || CurrentRewards is not { } rewards || !SharesTitle(mapping))
        {
            return label;
        }

        if (!rewards.Titles.TryGetValue(rewardId, out string? title))
        {
            return $"{label} - reward no longer exists (ID {rewardId})";
        }

        return string.Equals(title, mapping.RewardTitle, StringComparison.OrdinalIgnoreCase)
            ? label
            : $"{label} - reward now called \"{title}\"";
    }

    /// <summary>Whether another mapping of the same kind has this mapping's title, ignoring case.</summary>
    /// <param name="mapping">The mapping to compare the others with.</param>
    /// <returns>True when the title alone doesn't identify the mapping.</returns>
    private bool SharesTitle(EventActionMapping mapping) =>
        _editor.Mappings.Count(m => m.TriggerKind == mapping.TriggerKind
            && string.Equals(m.RewardTitle, mapping.RewardTitle, StringComparison.OrdinalIgnoreCase)) > 1;

    /// <summary>
    /// Hands <paramref name="showMappedNames"/> the names already mapped for <paramref name="kind"/>
    /// straight away, then, when a logged-in client is available, fetches the live names and hands
    /// <paramref name="showLiveNames"/> them merged with the mapped ones — unless a later refresh has
    /// started by the time the fetch finishes. <paramref name="showNotice"/> explains what the lists
    /// leave out or why they're short: not logged in, fetch failed, or entries the bot has switched off.
    /// </summary>
    /// <param name="kind">Whether to suggest reward titles or command names.</param>
    /// <param name="showMappedNames">Shows the local-only suggestion list.</param>
    /// <param name="showLiveNames">Shows the merged live suggestion list; called on the thread that called this method when it has a synchronization context.</param>
    /// <param name="showNotice">Shows a note under the suggestions (empty to clear it).</param>
    /// <returns>The live fetch, which never faults, or null when there's no logged-in client to fetch with.</returns>
    public Task? Refresh(EventActionTriggerKind kind, Action<List<string>> showMappedNames, Action<List<string>> showLiveNames, Action<string> showNotice)
    {
        // Increment unconditionally, even when there's no logged-in client below: otherwise a
        // refresh that finds no client doesn't invalidate an earlier in-flight fetch, which can
        // then still pass the sequence check and overwrite these (correct) local-only
        // suggestions with its now-stale server result.
        int sequence = ++_sequence;
        showMappedNames(_editor.MappedNames(kind).ToList());

        if (_getCompanionClient is null)
        {
            showNotice(string.Empty);
            return null;
        }

        // Best-effort enhancement: if we have a logged-in companion client, replace the
        // local-only suggestion list above with the live reward (or command) catalog once it arrives.
        if (_getCompanionClient() is not { IsLoggedIn: true } client)
        {
            _rewardIds = null;
            showNotice($"Log in to load {NounFor(kind)}.");
            return null;
        }

        if (kind == EventActionTriggerKind.Reward)
        {
            // A reward may have been renamed since the last fetch: don't bind to its old ids meanwhile.
            _rewardIds = null;
        }

        showNotice(string.Empty);
        return ShowLiveNamesAsync(client, kind, sequence, showLiveNames, showNotice);
    }

    /// <summary>The plural noun for what <paramref name="kind"/> suggests.</summary>
    /// <param name="kind">Whether names are reward titles or command names.</param>
    /// <returns>"commands" or "rewards".</returns>
    private static string NounFor(EventActionTriggerKind kind) =>
        kind == EventActionTriggerKind.Command ? "commands" : "rewards";

    /// <summary>Fetches the live rewards or advanced commands for <paramref name="kind"/>.</summary>
    /// <param name="client">The logged-in client to query the bot with.</param>
    /// <param name="kind">Whether to fetch reward titles or command names.</param>
    /// <returns>A task that completes with what the bot offers; it faults if the bot can't be reached.</returns>
    internal static async Task<LiveNames> FetchNamesAsync(CompanionClient client, EventActionTriggerKind kind)
    {
        if (kind == EventActionTriggerKind.Command)
        {
            IReadOnlyList<AdvancedCommand> commands = await client.GetAdvancedCommandsAsync().ConfigureAwait(true);
            return new LiveNames(
                commands.Where(c => c.CompanionEnabled).Select(c => c.Name).ToList(),
                commands.Where(c => !c.CompanionEnabled).Select(c => c.Name).ToList(),
                []);
        }

        IReadOnlyList<Reward> rewards = await client.GetRewardsAsync().ConfigureAwait(true);
        return new LiveNames(
            rewards.Where(r => r.IsEnabled).Select(r => r.Title).ToList(),
            rewards.Where(r => !r.IsEnabled).Select(r => r.Title).ToList(),
            rewards);
    }

    /// <summary>The titles of reward mappings that redeeming none of <paramref name="rewards"/> would run.</summary>
    /// <param name="rewards">Every reward the bot has.</param>
    /// <returns>The unmatched mappings' titles, in mapping order.</returns>
    private List<string> UnmatchedRewardTitles(IReadOnlyList<Reward> rewards)
    {
        var selected = rewards
            .SelectMany(r => EventActionDispatcher.SelectMappings(_editor.Mappings, r.Title, EventActionTriggerKind.Reward, r.Id))
            .ToHashSet<EventActionMapping>(ReferenceEqualityComparer.Instance);
        return _editor.Mappings
            .Where(m => m.TriggerKind == EventActionTriggerKind.Reward && !selected.Contains(m))
            .Select(m => m.RewardTitle)
            .ToList();
    }

    /// <summary>Keeps the ids and titles of <paramref name="rewards"/> for <see cref="LiveRewardIds"/> and <see cref="LabelFor"/>.</summary>
    /// <param name="client">The client that fetched them.</param>
    /// <param name="login">The client's <see cref="CompanionClient.LogoutCount"/> from before the fetch.</param>
    /// <param name="rewards">Every reward the bot has.</param>
    private void RememberRewardIds(CompanionClient client, int login, IReadOnlyList<Reward> rewards)
    {
        Follow(client);
        _rewardIds = (client, login, rewards
            .Where(r => r.Id.Length > 0 && r.Title.Length > 0)
            .DistinctBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.Title, r => r.Id, StringComparer.OrdinalIgnoreCase),
            rewards
            .Where(r => r.Id.Length > 0)
            .DistinctBy(r => r.Id)
            .ToDictionary(r => r.Id, r => r.Title));
    }

    /// <summary>Stops following the client's logout; call it when the window closes. Later fetches aren't followed either.</summary>
    public void StopFollowing()
    {
        _stopped = true;
        Unfollow();
    }

    /// <summary>Raises <see cref="LabelsStale"/> when <paramref name="client"/>, whose rewards are being remembered, logs out.</summary>
    /// <param name="client">The client the rewards came from.</param>
    private void Follow(CompanionClient client)
    {
        Unfollow();
        if (_stopped)
        {
            return;
        }

        _followed = client;
        client.LoggedOut += OnLoggedOut;
    }

    /// <summary>Stops listening to the followed client, if any.</summary>
    private void Unfollow()
    {
        if (_followed is { } client)
        {
            client.LoggedOut -= OnLoggedOut;
            _followed = null;
        }
    }

    /// <summary>Passes a logout on as <see cref="LabelsStale"/>.</summary>
    /// <param name="sender">The client that logged out.</param>
    /// <param name="e">Unused.</param>
    private void OnLoggedOut(object? sender, EventArgs e) => LabelsStale?.Invoke();

    /// <summary>
    /// Builds the note shown once names have loaded: how to get missing entries to appear, and
    /// which ones are currently left out.
    /// </summary>
    /// <param name="kind">Whether the names are reward titles or command names.</param>
    /// <param name="unavailable">Names the bot returned but that can't trigger events.</param>
    /// <returns>The note text.</returns>
    internal static string BuildNotice(EventActionTriggerKind kind, IReadOnlyList<string> unavailable)
    {
        bool commands = kind == EventActionTriggerKind.Command;
        string hint = commands
            ? "Commands appear here once 'companion enabled' is ticked for them on the bot's web panel."
            : "Rewards appear here once they're enabled on the bot's web panel.";
        if (unavailable.Count == 0)
        {
            return hint;
        }

        string reason = commands ? "Not companion-enabled" : "Paused";
        return $"{reason} (can't trigger events): {string.Join(", ", unavailable)}\n{hint}";
    }

    /// <summary>
    /// Shows the server's rewards or commands (per <paramref name="kind"/>) plus the already-mapped
    /// names and a note on what's left out, or the failure reason, unless a newer refresh
    /// (<paramref name="sequence"/>) has started.
    /// </summary>
    /// <param name="client">The logged-in client to query the bot with.</param>
    /// <param name="kind">Whether to fetch reward titles or command names.</param>
    /// <param name="sequence">The refresh number this fetch belongs to; its result is dropped if a later refresh has started.</param>
    /// <param name="showLiveNames">Shows the merged suggestion list.</param>
    /// <param name="showNotice">Shows the note under the suggestions.</param>
    /// <returns>A task that completes once the suggestions are shown or skipped; it never faults.</returns>
    private async Task ShowLiveNamesAsync(CompanionClient client, EventActionTriggerKind kind, int sequence, Action<List<string>> showLiveNames, Action<string> showNotice)
    {
        // Read before the fetch, so a logout while it's in flight drops its result too.
        int login = client.LogoutCount;
        LiveNames names;
        string? failure = null;
        try
        {
            names = await FetchNamesAsync(client, kind).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Server unreachable, token expired, etc. — the local-only suggestions shown by
            // Refresh() stand, and the user can always type a title that isn't in the list.
            names = new LiveNames([], [], []);
            failure = ex.Message;
        }

        if (sequence != _sequence)
        {
            // A newer refresh was started while this fetch was in flight — its result will
            // apply instead, so don't overwrite it with this now-stale one.
            return;
        }

        if (failure is not null)
        {
            showNotice($"Couldn't load {NounFor(kind)}: {failure}");
            return;
        }

        // Names already mapped stay selectable even when the bot now holds them back.
        showLiveNames(_editor.MergeSuggestions(names.Usable, kind));
        string notice = BuildNotice(kind, names.Unavailable);
        if (kind == EventActionTriggerKind.Reward)
        {
            RememberRewardIds(client, login, names.Rewards);
            if (UnmatchedRewardTitles(names.Rewards) is { Count: > 0 } unmatched)
            {
                notice = $"No live reward runs these mappings (renamed or deleted?): {string.Join(", ", unmatched)}\n{notice}";
            }
        }

        showNotice(notice);
    }
}
