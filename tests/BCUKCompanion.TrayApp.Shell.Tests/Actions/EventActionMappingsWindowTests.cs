using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

// Runs alone: a test here takes real keyboard focus, which is process-wide, and running it beside
// another window's thread hung every WPF test in CI.
[Collection(SharedShellState.Name)]
public sealed class EventActionMappingsWindowTests : IDisposable
{
    private readonly string folderName = $"BCUKCompanion.TrayApp.Shell.Tests.{Guid.NewGuid():N}";
    private readonly TestStore store;

    public EventActionMappingsWindowTests()
    {
        store = new TestStore(folderName);
    }

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath) ?? throw new InvalidOperationException("The config file has no folder.");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public sealed class TestConfig : IEventActionMappingsConfig
    {
        public List<EventActionMapping> Mappings { get; init; } = [];
    }

    private sealed class TestStore(string folderName)
        : EventActionConfigStore<TestConfig>(folderName, "mappings.json", new EventActionTypeRegistry());

    /// <summary>A minimal app window: the footer and the mappings tab, with its protected parts opened up.</summary>
    private sealed class TestWindow : EventActionMappingsWindow<TestConfig>
    {
        public TestWindow(TestStore store, TestConfig config, Func<CompanionClient?>? getCompanionClient = null)
            : base(store, config, getCompanionClient)
        {
            var footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            Content = new DockPanel { Children = { footer, BuildMappingsTab() } };
            RefreshRewardTitleSuggestions();
            ShowTestResults = (report, caption) => Results.Add((report, caption));
        }

        public Func<IEventActionContext> Context { get; set; } = () => new EmptyContext();

        public List<(string Report, string Caption)> Results { get; } = [];

        public ListBox MappingList => MappingsList;

        public ListBox ActionList => ActionsList;

        public ComboBox TitleCombo => RewardTitleCombo;

        public ComboBox KindCombo => TriggerKindCombo;

        public string Status => StatusText.Text;

        public string Notice => SuggestionNotice.Text;

        public bool NoticeVisible => SuggestionNotice.Visibility == Visibility.Visible;

        public void ClickRefresh() => RefreshSuggestionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        public IReadOnlyList<EventActionMapping> CurrentMappings => Mappings;

        public int Remove(Func<IEventAction, bool> shouldRemove) => RemoveActions(shouldRemove);

        public void Replace(EventActionMapping mapping, List<IEventAction> actions) => ReplaceMappingActions(mapping, actions);

        public void Click(string button) => WpfTest.Click(this, button);

        public void Select(int mapping) => MappingList.SelectedIndex = mapping;

        /// <summary>Answers the next Add/Edit Action dialog by typing a delay and clicking OK (or closing it, for null).</summary>
        public void AnswerDialogWithDelay(string? seconds) => ShowDialogWindow = dialog => WpfTest.ShowDialog(dialog, window =>
        {
            if (seconds is not null)
            {
                // Each editor's controls are in the dialog; only the selected category's panel is visible.
                WpfTest.All<TextBox>(window).Single(box => ((FrameworkElement)box.Parent).Visibility == Visibility.Visible).Text = seconds;
                WpfTest.Click(window, "OK");
            }
        });

        protected override TestConfig BuildConfig() => new() { Mappings = Mappings.ToList() };

        protected override IEventActionContext BuildContext() => Context();
    }

    private static TestConfig Config(params EventActionMapping[] mappings) => new() { Mappings = [.. mappings] };

    private static EventActionMapping Mapping(string title, params IEventAction[] actions) => new(title, actions);

    // A row's text comes from a template, which is only in the visual tree.
    private static string? RowText(System.Windows.DependencyObject element) =>
        element is TextBlock text
            ? text.Text
            : Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(element))
                .Select(i => RowText(System.Windows.Media.VisualTreeHelper.GetChild(element, i)))
                .FirstOrDefault(found => found is not null);

    [SkippableFact]
    public void LongListsScrollAndLeaveTheButtonsInView()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var actions = Enumerable.Range(0, 100).Select(_ => (IEventAction)new DelayAction { DelaySeconds = 0 }).ToArray();
            var config = Config([.. Enumerable.Range(0, 100).Select(i => Mapping($"Reward {i}", actions))]);
            var window = new TestWindow(store, config) { Width = 800, Height = 600 };
            window.Show();
            window.Select(0);
            window.UpdateLayout();

            Assert.True(window.MappingList.ActualHeight < window.ActualHeight);
            Assert.True(window.ActionList.ActualHeight < window.ActualHeight);
            var test = WpfTest.Button(window, "Test");
            Assert.True(test.TransformToAncestor(window).Transform(new System.Windows.Point(0, test.ActualHeight)).Y <= window.ActualHeight);
            window.Close();
            return Task.CompletedTask;
        });
    }

    [SkippableFact]
    public void MappingRows_AreLabelled_AndRefreshingKeepsTheSelectedAction()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new DelayAction { DelaySeconds = 1 })));
            window.Show();
            window.Select(0);
            window.ActionList.SelectedIndex = 0;

            window.ClickRefresh();
            window.UpdateLayout();

            var row = (ListBoxItem)window.MappingList.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.Equal("Hydrate (1 action(s))", RowText(row));
            Assert.Equal(0, window.MappingList.SelectedIndex);
            Assert.Equal(0, window.ActionList.SelectedIndex);
            window.Close();
        });
    }

    [SkippableFact]
    public void BotActions_AreFlaggedWhileUnavailable_AndTestedWithTheTrayAppsLogin()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var http = new RecordingHttpHandler();
            using var client = new CompanionClient(new Uri("https://bot.example.com"), new MemoryTokenStore("token"), new HttpClient(http));
            BotUnavailability? refusal = new("not allowed", true);
            var window = new TestWindow(store, Config(Mapping("Party", new PlaySfxAction { Command = "horn" })))
            {
                BotAccess = new BotActionAccess(() => client, _ => refusal, () => true),
            };
            window.Show();
            window.Select(0);
            window.ActionList.SelectedIndex = 0;
            Assert.Equal("Play SFX horn - unavailable: not allowed", window.ActionList.Items[0]?.ToString());

            refusal = null;
            window.RefreshActionWarnings();
            Assert.Equal("Play SFX horn", window.ActionList.Items[0]?.ToString());
            Assert.Equal(0, window.ActionList.SelectedIndex);

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Results.Count == 1);

            Assert.Equal("Play SFX horn: OK", window.Results[0].Report);
            Assert.Equal("/api/streamdeck/sfx", Assert.Single(http.Requests).Path);
            window.Close();
        });
    }

    [SkippableFact]
    public void ReturningToTheWindow_RedrawsTheMappingRows()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var actions = new List<IEventAction>();
            var window = new TestWindow(store, Config(new EventActionMapping("Hydrate", actions)));
            window.Show();
            window.UpdateLayout();
            var rowContainer = () => (ListBoxItem)window.MappingList.ItemContainerGenerator.ContainerFromIndex(0);
            actions.Add(new DelayAction { DelaySeconds = 1 });

            window.RefreshMappingRows();
            window.UpdateLayout();

            Assert.Equal("Hydrate (1 action(s))", RowText(rowContainer()));
            window.Close();
        });
    }

    [SkippableFact]
    public void AddMapping_AddsAndSelectsIt_OrExplainsWhatsMissing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate")));

            window.Click("Add Mapping");
            Assert.Equal("Enter a reward title or command name first.", window.Status);

            window.TitleCombo.Text = "Stretch";
            window.Click("Add Mapping");
            Assert.Equal(["Hydrate", "Stretch"], window.CurrentMappings.Select(m => m.RewardTitle));
            Assert.Equal("Stretch", ((EventActionMapping)window.MappingList.SelectedItem).RewardTitle);
            Assert.Contains("Stretch", (IEnumerable<string>)window.TitleCombo.ItemsSource);

            window.TitleCombo.Text = "hydrate";
            window.Click("Add Mapping");
            Assert.Equal(2, window.CurrentMappings.Count);
            Assert.Equal("Hydrate", ((EventActionMapping)window.MappingList.SelectedItem).RewardTitle);
        });
    }

    [SkippableFact]
    public void RemoveMapping_RemovesTheSelectedOne()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate"), Mapping("Stretch")));

            window.Click("Remove Mapping");
            Assert.Equal("Select a mapping to remove.", window.Status);

            window.Select(0);
            window.Click("Remove Mapping");
            Assert.Equal(["Stretch"], window.CurrentMappings.Select(m => m.RewardTitle));
            Assert.Null(window.ActionList.ItemsSource);
        });
    }

    [SkippableFact]
    public void ActionButtons_NeedAMappingAndAnAction()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new DelayAction())));
            var statuses = new List<string>();

            foreach (var button in new[] { "Add Action", "Edit Action", "Remove Action", "Duplicate", "Move Up", "Test" })
            {
                window.Click(button);
                statuses.Add(window.Status);
            }

            window.Select(0);
            window.Click("Edit Action");
            statuses.Add(window.Status);
            window.Click("Remove Action");
            statuses.Add(window.Status);

            Assert.Equal(
                [
                    "Select a mapping first.", "Select a mapping first.", "Select a mapping first.",
                    "Select a mapping first.", "Select a mapping first.", "Select a mapping to test.",
                    "Select an action to edit.", "Select an action to remove.",
                ],
                statuses);
        });
    }

    [SkippableFact]
    public void AddEditAndRemoveAction_ChangeTheSelectedMappingsActions()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            // The dialog's Owner must be a window that has been shown.
            var window = new TestWindow(store, Config(Mapping("Hydrate"))) { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            window.Select(0);

            window.AnswerDialogWithDelay("3");
            window.Click("Add Action");
            window.AnswerDialogWithDelay("4");
            window.Click("Add Action");
            Assert.Equal(["Delay 3s", "Delay 4s"], window.ActionList.Items.Cast<object>().Select(i => i.ToString()));

            window.ActionList.SelectedIndex = 0;
            window.AnswerDialogWithDelay("7");
            window.Click("Edit Action");
            Assert.Equal(["Delay 7s", "Delay 4s"], window.ActionList.Items.Cast<object>().Select(i => i.ToString()));

            window.ActionList.SelectedIndex = 1;
            window.AnswerDialogWithDelay(null);
            window.Click("Edit Action");
            window.Click("Add Action");
            Assert.Equal(2, window.ActionList.Items.Count);

            window.ActionList.SelectedIndex = 1;
            window.Click("Remove Action");
            Assert.Equal(["Delay 7s"], window.ActionList.Items.Cast<object>().Select(i => i.ToString()));
            Assert.Equal("Hydrate", ((EventActionMapping)window.MappingList.SelectedItem).RewardTitle);
            window.Close();
        });
    }

    private static DelayAction Delay(double seconds) => new() { DelaySeconds = seconds };

    private static string[] Rows(TestWindow window) => [.. window.ActionList.Items.Cast<object>().Select(i => i.ToString() ?? string.Empty)];

    private static int[] Selection(TestWindow window) =>
        [.. window.ActionList.SelectedItems.Cast<object>().Select(window.ActionList.Items.IndexOf).Order()];

    private static void SelectActions(TestWindow window, params int[] indices)
    {
        window.ActionList.SelectedItems.Clear();
        foreach (var index in indices)
        {
            window.ActionList.SelectedItems.Add(window.ActionList.Items[index]);
        }
    }

    private static bool Press(TestWindow window, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        window.HeldModifiers = () => modifiers;
        var source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("The window isn't shown.");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            MarkSystem(args);
        }

        window.ActionList.RaiseEvent(args);
        return args.Handled;
    }

    // With Alt held, WPF reports Key.System and puts the real key in SystemKey; only WPF can do that publicly.
    private static void MarkSystem(KeyEventArgs args)
    {
        var mark = typeof(KeyEventArgs).GetMethod("MarkSystem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("KeyEventArgs.MarkSystem is gone.");
        mark.Invoke(args, null);
        Assert.Equal(Key.System, args.Key);
    }

    // As WPF does it: the event is raised on the list itself, its source the element clicked.
    private static void DoubleClick(TestWindow window, UIElement clicked, MouseButton button = MouseButton.Left) =>
        window.ActionList.RaiseEvent(
            new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button) { RoutedEvent = Control.MouseDoubleClickEvent, Source = clicked });

    private static ListBoxItem ActionRow(TestWindow window, int index) =>
        (ListBoxItem)window.ActionList.ItemContainerGenerator.ContainerFromIndex(index);

    private static TestWindow Shown(TestWindow window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        window.Select(0);
        return window;
    }

    [SkippableFact]
    public void MoveAndDuplicate_ActOnTheSelectionAndKeepItSelected()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", Delay(1), Delay(2), Delay(3)))));

            foreach (var button in new[] { "Duplicate", "Move Up" })
            {
                window.Click(button);
            }

            Assert.Equal("Select an action to move.", window.Status);

            SelectActions(window, 1, 2);
            window.Click("Move Up");
            Assert.Equal(["Delay 2s", "Delay 3s", "Delay 1s"], Rows(window));
            Assert.Equal([0, 1], Selection(window));
            window.Click("Move Up");
            Assert.Equal(["Delay 2s", "Delay 3s", "Delay 1s"], Rows(window));
            window.Click("Move Down");
            Assert.Equal(["Delay 1s", "Delay 2s", "Delay 3s"], Rows(window));

            SelectActions(window, 2, 0);
            window.Click("Duplicate");
            Assert.Equal(["Delay 1s", "Delay 2s", "Delay 3s", "Delay 1s", "Delay 3s"], Rows(window));
            Assert.Equal([3, 4], Selection(window));
            var actions = window.CurrentMappings[0].Actions;
            Assert.NotSame(actions[0], actions[3]);
            window.Close();
        });
    }

    [SkippableFact]
    public void Duplicate_OfAnActionThatCantBeCopied_SaysSo()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", new StubAction()))));
            SelectActions(window, 0);

            window.Click("Duplicate");

            Assert.StartsWith("Couldn't duplicate: ", window.Status);
            Assert.Single(Rows(window));
            window.Close();
        });
    }

    [SkippableFact]
    public void AddAction_InsertsBelowTheSelection_AndEditNeedsExactlyOne()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", Delay(1), Delay(2)))));
            var edit = WpfTest.Button(window, "Edit Action");

            SelectActions(window, 0);
            Assert.True(edit.IsEnabled);
            window.AnswerDialogWithDelay("5");
            window.Click("Add Action");
            Assert.Equal(["Delay 1s", "Delay 5s", "Delay 2s"], Rows(window));
            Assert.Equal([1], Selection(window));

            SelectActions(window, 0, 2);
            Assert.False(edit.IsEnabled);
            window.Click("Remove Action");
            Assert.Equal(["Delay 5s"], Rows(window));
            window.Close();
        });
    }

    [SkippableFact]
    public void Shortcuts_DuplicateMoveAndRemove()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", Delay(1), Delay(2)))));
            SelectActions(window, 0);

            Assert.True(Press(window, Key.D, ModifierKeys.Control));
            Assert.Equal(["Delay 1s", "Delay 1s", "Delay 2s"], Rows(window));
            Assert.True(Press(window, Key.Down, ModifierKeys.Alt));
            Assert.Equal(["Delay 1s", "Delay 2s", "Delay 1s"], Rows(window));
            Assert.True(Press(window, Key.Up, ModifierKeys.Alt));
            Assert.Equal([1], Selection(window));
            Assert.False(Press(window, Key.Down));
            Assert.True(Press(window, Key.Delete));
            Assert.Equal(["Delay 1s", "Delay 2s"], Rows(window));
            window.Close();
        });
    }

    [SkippableFact]
    public void AShortcut_LeavesKeyboardFocusInTheList()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", Delay(1), Delay(2)))) { ShowInTaskbar = false };
            window.Show();
            window.Activate();
            window.Select(0);
            window.UpdateLayout();
            SelectActions(window, 0);
            ((ListBoxItem)window.ActionList.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
            Assert.True(window.ActionList.IsKeyboardFocusWithin);

            Press(window, Key.Down, ModifierKeys.Alt);
            Assert.Same(window.ActionList.ItemContainerGenerator.ContainerFromIndex(1), Keyboard.FocusedElement);

            Press(window, Key.Delete);
            Assert.True(window.ActionList.IsKeyboardFocusWithin);

            // Restoring focus mustn't cut a multi-selection down to the focused row.
            window.AnswerDialogWithDelay("3");
            window.Click("Add Action");
            window.AnswerDialogWithDelay("4");
            window.Click("Add Action");
            window.UpdateLayout();
            SelectActions(window, 0, 1);
            ActionRow(window, 0).Focus();
            Press(window, Key.Down, ModifierKeys.Alt);
            Assert.Equal([1, 2], Selection(window));
            Assert.True(window.ActionList.IsKeyboardFocusWithin);
            window.Close();
        });
    }

    [SkippableFact]
    public void DoubleClick_OnARowEditsIt_ButNotElsewhere()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", Delay(1)))));
            window.UpdateLayout();
            SelectActions(window, 0);
            window.AnswerDialogWithDelay("8");

            DoubleClick(window, window.ActionList);
            Assert.Equal(["Delay 1s"], Rows(window));

            var row = ActionRow(window, 0);
            DoubleClick(window, row, MouseButton.Right);
            Assert.Equal(["Delay 1s"], Rows(window));
            DoubleClick(window, row);
            Assert.Equal(["Delay 8s"], Rows(window));
            window.Close();
        });
    }

    [SkippableFact]
    public void Test_RunsTheMappingAndReportsEachAction()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new StubAction(), new StubAction(succeeds: false, kind: "broken"))));
            window.Select(0);

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Results.Count > 0);

            var (report, caption) = Assert.Single(window.Results);
            Assert.Equal("Test results: Hydrate", caption);
            Assert.StartsWith("stub: OK\nbroken: ", report);
            Assert.Equal("Test completed with errors.", window.Status);
        });
    }

    [SkippableFact]
    public void Test_ReportsSuccess()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new StubAction())));
            window.Select(0);

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Status == "Test succeeded.");
        });
    }

    [SkippableFact]
    public void Test_WithNoActions_SaysNothingRan()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate")));
            window.Select(0);

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Status == "Test did not dispatch any actions.");
            Assert.Empty(window.Results);
        });
    }

    [SkippableFact]
    public void Test_ThatThrows_IsReportedInTheStatusLine()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new StubAction())));
            window.Select(0);
            window.Context = () => throw new InvalidOperationException("no context");

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Test failed:"));
            Assert.Equal("Test failed: no context", window.Status);
        });
    }

    [SkippableFact]
    public void Test_RunsOneAtATime_AndClosingTheWindowCancelsIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var first = new StubAction();
            var window = Shown(new TestWindow(store, Config(Mapping("Hydrate", first, new DelayAction { DelaySeconds = 3600 }))));
            window.UpdateLayout();
            window.Click("Test");

            window.Click("Test");
            // The run is on a worker thread, so give it time to reach the first action.
            await WpfTest.WaitUntil(() => first.Runs > 0);
            Assert.Equal(1, first.Runs);
            foreach (var label in new[] { "Test", "Save", "Add Mapping", "Remove Mapping", "Add Action", "Edit Action", "Remove Action", "Duplicate", "Move Up", "Move Down" })
            {
                Assert.False(WpfTest.All<Button>(window).Single(b => Equals(b.Content, label)).IsEnabled, label);
            }

            SelectActions(window, 1);
            window.AnswerDialogWithDelay("8");
            var rows = Rows(window);
            Assert.False(Press(window, Key.Delete));
            Assert.False(Press(window, Key.D, ModifierKeys.Control));
            Assert.False(Press(window, Key.Up, ModifierKeys.Alt));
            DoubleClick(window, ActionRow(window, 1));
            Assert.Equal(rows, Rows(window));

            window.Close();
            await WpfTest.WaitUntil(() => window.Status == "Test cancelled.");
            Assert.True(WpfTest.All<Button>(window).Single(b => Equals(b.Content, "Save")).IsEnabled);
            Assert.Empty(window.Results);
        });
    }

    [SkippableFact]
    public void Save_WritesTheMappings_OrSaysWhyItCouldnt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new DelayAction { DelaySeconds = 2 })));

            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Saved to"));
            Assert.True(window.IsEnabled);
            Assert.Equal("Hydrate", Assert.Single(store.Load().Mappings).RewardTitle);

            File.Delete(store.ConfigFilePath);
            Directory.CreateDirectory(store.ConfigFilePath); // a folder where the file should go
            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Save failed:"));
            Assert.True(window.IsEnabled);
        });
    }

    [SkippableFact]
    public void RemoveActions_DropsMatchingActionsAndKeepsTheSelection()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate", new StubAction(), new DelayAction { DelaySeconds = 5 }), Mapping("Stretch", new StubAction())));
            window.Select(0);

            Assert.Equal(0, window.Remove(a => a.Kind == "nothing"));
            Assert.Equal(2, window.Remove(a => a is StubAction));

            Assert.Equal(0, window.MappingList.SelectedIndex);
            Assert.Equal(["Delay 5s"], window.ActionList.Items.Cast<object>().Select(i => i.ToString()));
        });
    }

    [SkippableFact]
    public void ReplaceMappingActions_KeepsTheMappingSelected()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(Mapping("Hydrate"), Mapping("Stretch")));
            window.Select(0);

            window.Replace(window.CurrentMappings[0], [new DelayAction()]);
            Assert.Equal(0, window.MappingList.SelectedIndex);

            window.Replace(window.CurrentMappings[1], [new DelayAction()]);
            Assert.Equal(0, window.MappingList.SelectedIndex);
            Assert.Single(window.CurrentMappings[1].Actions);
        });
    }

    [SkippableFact]
    public void Suggestions_ComeFromTheBotOnceLoggedIn()
    {
        WindowsOnly.Skip();
        var handler = new RouteHttpHandler(request => request.RequestUri?.AbsolutePath switch
        {
            "/api/companion/rewards" => RouteHttpHandler.Json(
                """{"ok":true,"rewards":[{"id":"1","title":"Hydrate","isEnabled":true},{"id":"2","title":"Paused","isEnabled":false}]}"""),
            "/api/companion/commands" => RouteHttpHandler.Json(
                """{"ok":true,"commands":[{"id":1,"name":"hug","trigger":"!hug","companionEnabled":true},{"id":2,"name":"quiet","trigger":"!quiet","companionEnabled":false}]}"""),
            _ => RouteHttpHandler.Json("{}", System.Net.HttpStatusCode.NotFound),
        });
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Mapped")), () => client);
            IEnumerable<string> Suggestions() => (IEnumerable<string>)window.TitleCombo.ItemsSource;

            await WpfTest.WaitUntil(() => Suggestions().Contains("Hydrate"));
            Assert.DoesNotContain("Paused", Suggestions());
            Assert.Contains("Mapped", Suggestions());

            window.TitleCombo.Text = "typed";
            window.KindCombo.SelectedItem = EventActionTriggerKind.Command;
            await WpfTest.WaitUntil(() => Suggestions().Contains("hug"));
            Assert.DoesNotContain("quiet", Suggestions());
            Assert.Equal("typed", window.TitleCombo.Text);
        });
    }

    [SkippableFact]
    public void Suggestions_StayLocalWhenTheBotFails()
    {
        WindowsOnly.Skip();
        var handler = new RouteHttpHandler(_ => RouteHttpHandler.Json("{}", System.Net.HttpStatusCode.InternalServerError));
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Mapped")), () => client);

            await window.PendingServerRefresh;

            Assert.Single(handler.Paths);
            Assert.Equal(["Mapped"], (IEnumerable<string>)window.TitleCombo.ItemsSource);
        });
    }

    [SkippableFact]
    public void Suggestions_ExplainALoggedOutStateAndAFailedLoad_AndRefreshRetries()
    {
        WindowsOnly.Skip();
        var fail = true;
        var handler = new RouteHttpHandler(_ => fail
            ? RouteHttpHandler.Json("{}", System.Net.HttpStatusCode.InternalServerError)
            : RouteHttpHandler.Json("""{"ok":true,"rewards":[{"id":"1","title":"Hydrate","isEnabled":true},{"id":"2","title":"Paused","isEnabled":false}]}"""));
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));
        CompanionClient? current = null;
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(), () => current);
            Assert.True(window.NoticeVisible);
            Assert.Equal("Log in to load rewards.", window.Notice);

            current = client;
            window.ClickRefresh();
            await window.PendingServerRefresh;
            Assert.StartsWith("Couldn't load rewards: ", window.Notice);

            fail = false;
            window.ClickRefresh();
            await window.PendingServerRefresh;
            Assert.Contains("Paused (can't trigger events): Paused", window.Notice);
            Assert.Contains("Hydrate", (IEnumerable<string>)window.TitleCombo.ItemsSource);

            window.TitleCombo.Text = "Hydrate";
            window.ClickRefresh();
            Assert.Equal("Hydrate", window.TitleCombo.Text); // a live-only name survives the local-only update
            await window.PendingServerRefresh;
            Assert.Equal("Hydrate", window.TitleCombo.Text);
        });
    }

    [SkippableFact]
    public void Suggestions_FromAnOlderRefreshAreDropped()
    {
        WindowsOnly.Skip();
        var release = new TaskCompletionSource();
        var handler = new RouteHttpHandler(_ =>
        {
            release.Task.Wait(TimeSpan.FromSeconds(10));
            return RouteHttpHandler.Json("""{"ok":true,"rewards":[{"id":"1","title":"Late","isEnabled":true}]}""");
        });
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));
        var loggedIn = true;
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(Mapping("Mapped")), () => loggedIn ? client : null);
            var staleFetch = window.PendingServerRefresh;

            loggedIn = false;
            window.KindCombo.SelectedItem = EventActionTriggerKind.Command; // a newer, local-only refresh
            release.SetResult();
            await staleFetch;

            Assert.Single(handler.Paths);
            Assert.Empty((IEnumerable<string>)window.TitleCombo.ItemsSource);
        });
    }

    [SkippableFact]
    public void Logout_RedrawsTheRowsWithoutTheWindowBeingActivated()
    {
        WindowsOnly.Skip();
        var handler = new RouteHttpHandler(_ => RouteHttpHandler.Json("""{"ok":true,"rewards":[]}"""));
        using var client = new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore("token"), new HttpClient(handler));
        var shared = new[] { Mapping("Hydrate") with { RewardId = "9" }, Mapping("Hydrate") with { RewardId = "8" } };
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(shared), () => client);
            window.Show();
            await window.PendingServerRefresh;
            window.UpdateLayout();
            var row = () => RowText((ListBoxItem)window.MappingList.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Contains("no longer exists", row());

            client.Logout();

            await WpfTest.WaitUntil(() => !row().Contains("no longer exists", StringComparison.Ordinal));
            window.Close();
        });
    }
}
