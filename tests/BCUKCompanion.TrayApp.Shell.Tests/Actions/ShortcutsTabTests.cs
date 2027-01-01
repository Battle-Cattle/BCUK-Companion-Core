using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

[Collection(SharedShellState.Name)]
public sealed class ShortcutsTabTests : IDisposable
{
    private readonly TestStore store = new($"BCUKCompanion.TrayApp.Shell.Tests.{Guid.NewGuid():N}");
    private readonly List<string> calls = [];

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath);
        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public sealed class TestConfig : IEventActionMappingsConfig, IActionShortcutsConfig
    {
        public List<EventActionMapping> Mappings { get; init; } = [];
        public List<ActionShortcut> Shortcuts { get; init; } = [];
    }

    public sealed class MappingsOnlyConfig : IEventActionMappingsConfig
    {
        public List<EventActionMapping> Mappings { get; init; } = [];
    }

    private sealed class TestStore(string folderName)
        : EventActionConfigStore<TestConfig>(folderName, "mappings.json", new EventActionTypeRegistry());

    private sealed class MappingsOnlyStore(string folderName)
        : EventActionConfigStore<MappingsOnlyConfig>(folderName, "other.json", new EventActionTypeRegistry());

    private sealed class MappingsOnlyWindow(MappingsOnlyStore store) : EventActionMappingsWindow<MappingsOnlyConfig>(store, new MappingsOnlyConfig())
    {
        public void Build() => BuildShortcutsTab();
        protected override MappingsOnlyConfig BuildConfig() => new();
        protected override IEventActionContext BuildContext() => new EmptyContext();
    }

    private sealed class TestWindow : EventActionMappingsWindow<TestConfig>
    {
        private readonly TestConfig _config;

        public TestWindow(TestStore store, TestConfig config, ShortcutAccess access, bool withTab = true)
            : base(store, config)
        {
            _config = config;
            Shortcuts = access;
            var footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            Content = new DockPanel { Children = { footer, withTab ? BuildShortcutsTab() : new Grid() } };
            ShowTestResults = (report, caption) => Results.Add(caption);
        }

        public List<string> Results { get; } = [];

        public Action<IEventAction>? EditInPlace { get; set; }

        // Stands in for an app's editor that changes the action it's given.
        protected override IEventAction? ShowEditActionDialog(IEventAction existing)
        {
            EditInPlace?.Invoke(existing);
            return existing;
        }

        public string Status => StatusText.Text;

        public int Remove(Func<IEventAction, bool> shouldRemove) => RemoveActions(shouldRemove);

        public ListBox List => WpfTest.All<ListBox>(this).First();

        public ListBox Actions => WpfTest.All<ListBox>(this).Last();

        public TextBox NameBox => WpfTest.All<TextBox>(this).Single();

        public CheckBox EnabledBox => WpfTest.All<CheckBox>(this).Single();

        public bool Says(string text) => WpfTest.Texts(this).Any(t => t.Contains(text, StringComparison.Ordinal));

        public void Click(string button) => WpfTest.Click(this, button);

        public void Key(System.Windows.Input.Key key, ModifierKeys modifiers, RoutedEvent? routed = null)
        {
            ShortcutsPanel!.HeldModifiers = () => modifiers;
            var source = PresentationSource.FromVisual(this)!;
            WpfTest.Button(this, "Cancel").RaiseEvent(
                new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routed ?? Keyboard.PreviewKeyDownEvent });
        }

        protected override TestConfig BuildConfig() => new() { Mappings = Mappings.ToList(), Shortcuts = [.. _config.Shortcuts] };

        protected override IEventActionContext BuildContext() => new EmptyContext();
    }

    private ShortcutAccess Access(string? reloadProblem = null, string? windowsProblem = null) => new(
        () =>
        {
            calls.Add("reload");
            return reloadProblem;
        },
        () => calls.Add("suspend"),
        () => calls.Add("resume"),
        _ => windowsProblem);

    private static TestConfig Config() => new() { Shortcuts = [new ActionShortcut("Lights", "F13", [new DelayAction { DelaySeconds = 0 }])] };

    [SkippableFact]
    public void AShortcutIsAddedNamedRecordedAndSaved()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(), Access(windowsProblem: "Another program already uses it."));
            window.Show();

            window.Click("Add Shortcut");
            window.NameBox.Text = "Fan";
            window.Click("Record keys");
            Assert.Equal(["suspend"], calls);

            window.Key(System.Windows.Input.Key.A, ModifierKeys.None);
            Assert.True(window.Says("Add Ctrl, Alt or Win"));
            window.Key(System.Windows.Input.Key.F2, ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows);

            Assert.Equal(["suspend", "resume"], calls);
            Assert.Equal("Fan (Ctrl+Alt+Shift+Win+F2)", window.List.SelectedItem!.ToString());
            Assert.True(window.Says("Another program already uses it."));

            window.EnabledBox.IsChecked = false;
            window.EnabledBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.False(window.Says("Another program already uses it."));

            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Saved", StringComparison.Ordinal));

            Assert.Contains("reload", calls);
            var saved = store.Load().Shortcuts;
            Assert.Equal(["Lights", "Fan"], saved.Select(s => s.Name));
            Assert.False(saved[1].Enabled);
            window.Close();
        });
    }

    [SkippableFact]
    public void RecordingEndsWithoutAChange_ForEscapeCancelAndClosing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store, Config(), Access());
            window.Show();
            window.List.SelectedIndex = 0;

            window.Click("Record keys");
            window.Key(System.Windows.Input.Key.Escape, ModifierKeys.None);
            window.Click("Record keys");
            window.Click("Cancel");
            window.Click("Record keys");
            window.Key(System.Windows.Input.Key.Snapshot, ModifierKeys.Control, Keyboard.PreviewKeyUpEvent);
            Assert.Contains("+", window.List.SelectedItem!.ToString());

            window.Click("Record keys");
            window.Close();

            Assert.Equal(["suspend", "resume", "suspend", "resume", "suspend", "resume", "suspend", "resume"], calls);
        });
    }

    [SkippableFact]
    public void EditingWithoutSavingLeavesTheLoadedActionsAlone()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var config = Config();
            var loaded = config.Shortcuts[0].Actions.ToList();
            var window = new TestWindow(store, config, Access());
            window.Show();
            window.List.SelectedIndex = 0;
            window.Actions.SelectedIndex = 0;

            window.Click("Duplicate");
            window.Click("Remove Action");
            Assert.Equal(1, window.Remove(a => a is DelayAction));

            Assert.Equal(loaded, config.Shortcuts[0].Actions);
            Assert.Empty(calls);
            window.Close();
        });
    }

    [SkippableFact]
    public void AnUnsavedInPlaceEditDoesNotReachWhatWasRegisteredOnSave()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            // Holds what a reload registers, as the tray app and any waiting run do.
            List<ActionShortcut> registered = [];
            var access = new ShortcutAccess(
                () =>
                {
                    registered = store.Load().Shortcuts;
                    return null;
                },
                () => { },
                () => { },
                _ => null);
            var window = new TestWindow(store, Config(), access) { EditInPlace = a => ((DelayAction)a).DelaySeconds = 9 };
            window.Show();
            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Saved", StringComparison.Ordinal));
            window.List.SelectedIndex = 0;
            window.Actions.SelectedIndex = 0;

            window.Click("Edit Action");

            Assert.Equal(0, ((DelayAction)registered[0].Actions[0]).DelaySeconds);
            window.Close();
        });
    }

    [SkippableFact]
    public void AnActionThatCannotBeCopiedIsNotEdited()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var edited = false;
            var config = new TestConfig { Shortcuts = [new ActionShortcut("Lights", "F13", [new StubAction()])] };
            var window = new TestWindow(store, config, Access()) { EditInPlace = _ => edited = true };
            window.Show();
            window.List.SelectedIndex = 0;
            window.Actions.SelectedIndex = 0;

            window.Click("Edit Action");

            Assert.False(edited);
            Assert.StartsWith("Couldn't edit:", window.Status);
            window.Close();
        });
    }

    [SkippableFact]
    public void SaveIsDisabledWhileAShortcutIsTested()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var config = new TestConfig { Shortcuts = [new ActionShortcut("Lights", "F13", [new DelayAction { DelaySeconds = 30 }])] };
            var window = new TestWindow(store, config, Access());
            window.Show();
            window.List.SelectedIndex = 0;

            window.Click("Test");

            Assert.False(WpfTest.Button(window, "Save").IsEnabled);
            window.Close(); // Cancels the run.
        });
    }

    [SkippableFact]
    public void WithoutTheTab_TheAppsOwnShortcutsAreSaved()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var config = Config();
            var window = new TestWindow(store, config, Access(), withTab: false);
            window.Show();
            config.Shortcuts.Add(new ActionShortcut("Added by the app", "F14", []));
            Assert.Equal(0, window.Remove(a => a is DelayAction));

            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.StartsWith("Saved", StringComparison.Ordinal));

            Assert.Equal(["Lights", "Added by the app"], store.Load().Shortcuts.Select(s => s.Name));
            Assert.Empty(calls);
            window.Close();
        });
    }

    [SkippableFact]
    public void Test_RunsTheSelectedShortcut_AndRemoveShortcutRemovesIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store, Config(), Access(reloadProblem: "no luck"));
            window.Show();

            window.Click("Test");
            Assert.Equal("Select a shortcut to test.", window.Status);
            window.Click("Remove Shortcut");
            Assert.Equal("Select a shortcut to remove.", window.Status);

            window.List.SelectedIndex = 0;
            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Results.Count == 1);
            Assert.Equal(["Test results: Lights"], window.Results);

            window.Click("Remove Shortcut");
            Assert.Empty(window.List.Items);
            window.Click("Save");
            await WpfTest.WaitUntil(() => window.Status.EndsWith("but no luck", StringComparison.Ordinal));
            Assert.Empty(store.Load().Shortcuts);
            window.Close();
        });
    }

    [SkippableFact]
    public void AWindowCreatedBeforeTheShortcutsAreSetUpStillReachesThem()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new MappingsOnlyWindow(new MappingsOnlyStore($"BCUKCompanion.TrayApp.Shell.Tests.{Guid.NewGuid():N}"));
            var access = Access();

            ShortcutAccess.Current = access;
            try
            {
                Assert.Same(access, window.Shortcuts);
            }
            finally
            {
                ShortcutAccess.Current = null;
            }
        });
    }

    [SkippableFact]
    public void Test_AndTheList_ApplyNoMappingRestriction()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var config = new TestConfig { Shortcuts = [new ActionShortcut("Lights", "F13", [new NeverInAMappingAction()])] };
            var window = new TestWindow(store, config, Access());
            window.Show();
            window.List.SelectedIndex = 0;

            window.Click("Test");
            await WpfTest.WaitUntil(() => window.Results.Count > 0);

            Assert.False(window.Says("unavailable"));
            Assert.Equal("Test succeeded.", window.Status);
        });
    }

    [SkippableFact]
    public void LongListsScrollAndLeaveTheButtonsInView()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var actions = Enumerable.Range(0, 100).Select(_ => (IEventAction)new DelayAction { DelaySeconds = 0 }).ToList();
            var config = new TestConfig
            {
                Shortcuts = [.. Enumerable.Range(0, 100).Select(i => new ActionShortcut($"Shortcut {i}", "F13", actions))],
            };
            var window = new TestWindow(store, config, Access()) { Width = 800, Height = 600 };
            window.Show();
            window.List.SelectedIndex = 0;
            window.UpdateLayout();

            Assert.True(window.List.ActualHeight < window.ActualHeight);
            var test = WpfTest.Button(window, "Test");
            Assert.True(test.TransformToAncestor(window).Transform(new System.Windows.Point(0, test.ActualHeight)).Y <= window.ActualHeight);
            window.Close();
            return Task.CompletedTask;
        });
    }

    [SkippableFact]
    public void AConfigWithoutShortcutsCannotHaveTheTab()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new MappingsOnlyWindow(new MappingsOnlyStore($"BCUKCompanion.TrayApp.Shell.Tests.{Guid.NewGuid():N}"));

            Assert.Throws<InvalidOperationException>(window.Build);
        });
    }
}
