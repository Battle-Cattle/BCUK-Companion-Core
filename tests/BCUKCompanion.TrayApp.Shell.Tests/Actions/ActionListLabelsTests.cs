using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class ActionListLabelsTests
{
    [Fact]
    public void For_IndentsLoopContentsAndFlagsUnpairedMarkers()
    {
        var labels = ActionListLabels.For(
            [
                new LoopEndAction(),
                new LoopStartAction { Count = 2 },
                new DelayAction { DelaySeconds = 1 },
                new LoopEndAction(),
                new LoopStartAction { Count = 3 },
            ],
            new EmptyContext());

        Assert.Equal(
            ["End loop - no Start loop", "Start loop (2 times)", "    Delay 1s", "End loop", "Start loop (3 times) - no End loop"],
            labels);
    }
}
