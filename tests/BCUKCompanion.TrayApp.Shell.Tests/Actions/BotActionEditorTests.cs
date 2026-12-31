using System.Net;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

// The editor's logic that needs no window is in BotActionFormTests and BotActionAccessTests.
public sealed class BotActionEditorTests
{
    private static CompanionClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(
        new Uri("https://bot.example.com"), new MemoryTokenStore("token"), new HttpClient(new RouteHttpHandler(respond)));

    private static ComboBox[] Combos(EventActionEditor editor) => WpfTest.All<ComboBox>(editor.View).ToArray();

    private static string Notice(EventActionEditor editor) => WpfTest.All<TextBlock>(editor.View)
        .Where(t => t.Visibility == Visibility.Visible).Last().Text;

    private static void Show(EventActionEditor editor, IEventAction existing, Func<Window, Task> drive) =>
        WpfTest.ShowDialog(new EventActionEditDialog([editor], new EmptyContext(), existing), drive);

    [SkippableFact]
    public void ItListsTheBotsSounds_KeepingASavedOneItNoLongerHas()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var client = Client(_ => RouteHttpHandler.Json("""{"ok":true,"triggers":[{"triggerCommand":"horn"}]}"""));
            var editor = new BotActionEditor(new BotActionAccess(() => client, _ => null, () => true), EventActionTriggerKind.Reward);
            Assert.Equal("BCUK bot", editor.DisplayName);
            Assert.False(editor.IsPreferredForNewAction);
            Assert.True(editor.CanEdit(new LeaveVoiceAction()));
            Assert.False(editor.CanEdit(new DelayAction()));

            Show(editor, new PlaySfxAction { Command = "gone" }, async window =>
            {
                await editor.PendingFetch;
                var choice = Combos(editor)[1];

                Assert.Equal(["horn", "gone (not listed by the bot)"], choice.Items.Cast<object>().Select(i => i.ToString()));
                Assert.Equal("gone", Assert.IsType<PlaySfxAction>(editor.TryBuild(out _)).Command);
                choice.SelectedIndex = 0;
                Assert.Equal("horn", Assert.IsType<PlaySfxAction>(editor.TryBuild(out _)).Command);
            });
        });
    }

    [SkippableFact]
    public void WhenTheBotCantBeReached_TheSavedChoiceStays()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var client = Client(_ => RouteHttpHandler.Json("""{"ok":false,"error":"down"}""", HttpStatusCode.InternalServerError));
            var editor = new BotActionEditor(new BotActionAccess(() => client, _ => null, () => true), EventActionTriggerKind.Reward);

            Show(editor, new SetCommandAction { CommandId = 4, CommandName = "hug", Mode = CommandSwitch.Enable }, async window =>
            {
                await editor.PendingFetch;

                Assert.StartsWith("Couldn't load the list from the bot:", Notice(editor));
                var action = Assert.IsType<SetCommandAction>(editor.TryBuild(out _));
                Assert.Equal((4, "hug", CommandSwitch.Enable), (action.CommandId, action.CommandName, action.Mode));
            });
        });
    }

    [SkippableFact]
    public void AMissingPermission_IsExplained_WithAWayToLogInAgain()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            int requests = 0;
            using var client = Client(_ =>
            {
                requests++;
                throw new InvalidOperationException("Nothing should be fetched.");
            });
            int logins = 0;
            var access = new BotActionAccess(() => client, _ => new BotUnavailability("not allowed", true), () => ++logins > 0);
            var editor = new BotActionEditor(access, EventActionTriggerKind.Reward);

            Assert.Equal("Play SFX (unavailable)", Combos(editor)[0].SelectedItem?.ToString());
            Assert.Equal("not allowed", Notice(editor));
            WpfTest.Click(editor.View, "Log in again");
            WpfTest.Click(editor.View, "Refresh");

            Assert.Equal(1, logins);
            Assert.True(editor.PendingFetch.IsCompletedSuccessfully);
            Assert.Equal(0, requests);
        });
    }

    [SkippableFact]
    public void LogInAgain_WithTheLoginWindowAlreadyOpen_SaysHowToReachIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            using var client = Client(_ => throw new InvalidOperationException("Nothing should be fetched."));
            var access = new BotActionAccess(() => client, _ => new BotUnavailability("not allowed", true), () => false);
            var editor = new BotActionEditor(access, EventActionTriggerKind.Reward);

            WpfTest.Click(editor.View, "Log in again");

            Assert.Contains("already open", Notice(editor));
        });
    }

    [SkippableFact]
    public void RafflesNeedAWholeNumber_AndCommandMappingsCantTriggerCommands()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new BotActionEditor(null, EventActionTriggerKind.Command);
            var kinds = Combos(editor)[0];

            editor.Load(new TriggerCommandAction { CommandId = 4, CommandName = "hug" });
            Assert.Equal(TriggerCommandAction.CommandLoopError, Notice(editor));

            editor.Load(new StartRaffleAction { Amount = 500 });
            Assert.Equal("Start raffle (unavailable)", kinds.SelectedItem?.ToString());
            Assert.Equal(500, Assert.IsType<StartRaffleAction>(editor.TryBuild(out _)).Amount);
            WpfTest.All<TextBox>(editor.View).Single().Text = "lots";
            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Enter a whole number of points, e.g. 500.", error);
        });
    }
}
