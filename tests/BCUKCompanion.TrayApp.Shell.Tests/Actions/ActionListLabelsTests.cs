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

    [Fact]
    public void For_FlagsBotActionsThatCantRun()
    {
        IEventAction[] actions = [new TriggerCommandAction { CommandName = "hug" }, new LeaveVoiceAction(), new DelayAction { DelaySeconds = 1 }];

        Assert.Equal(
            [$"Trigger command hug - unavailable: {TriggerCommandAction.CommandLoopError}", "Leave voice - unavailable: no voice", "Delay 1s"],
            ActionListLabels.For(actions, new EmptyContext(), EventActionTriggerKind.Command, _ => "no voice"));
        Assert.Equal(
            ["Trigger command hug", "Leave voice", "Delay 1s"],
            ActionListLabels.For(actions, new EmptyContext()));
    }

    [Fact]
    public void For_WithNoTriggerKind_AppliesNoTriggerRestriction()
    {
        IEventAction[] actions = [new NeverInAMappingAction(), new LeaveVoiceAction()];

        Assert.Equal(
            ["restricted", "Leave voice - unavailable: no voice"],
            ActionListLabels.For(actions, new EmptyContext(), null, _ => "no voice"));
    }
}
