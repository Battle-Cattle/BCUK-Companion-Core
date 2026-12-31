using System.Text.Json.Serialization;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core.Actions;

/// <summary>Plays a video on the shared overlays. It fails unless an overlay was actually sent the video.</summary>
public sealed class PlaySharedVideoAction : BotAction
{
    /// <summary>The <c>kind</c> this action is stored under in action configs.</summary>
    public const string ActionKind = "bot.playSharedVideo";

    /// <summary>The video's ID on the bot.</summary>
    public int VideoId { get; set; }

    /// <summary>The video's name when it was chosen, for display.</summary>
    public string VideoName { get; set; } = string.Empty;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string RequiredPermission => ApiPermissions.VideosPlay;

    /// <inheritdoc/>
    public override string Describe(IEventActionContext context) => $"Play shared video {VideoName}";

    /// <inheritdoc/>
    private protected override string? FindProblem() => VideoId <= 0 ? "Choose a video." : null;

    /// <inheritdoc/>
    private protected override async Task RunAsync(CompanionClient client, CancellationToken cancellationToken)
    {
        SharedVideoPlayResult result = await client.PlaySharedVideoAsync(VideoId, cancellationToken).ConfigureAwait(false);
        if (!result.Triggered)
        {
            throw new InvalidOperationException($"The video wasn't played: {result.Reason ?? "the bot gave no reason"}.");
        }

        if (result.Reached <= 0)
        {
            throw new InvalidOperationException("The video wasn't played: no overlay is connected.");
        }
    }
}
