using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

[Collection(SharedShellState.Name)]
public sealed class ActionListViewTests : IDisposable
{
    private readonly TestStore store = new($"BCUKCompanion.TrayApp.Shell.Tests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath);
        if (directory is not null && Directory.Exists(directory))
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

    // A window with two app lists, "tap" and "hold", over the selected pedal.
    private sealed class TestWindow : EventActionMappingsWindow<TestConfig>
    {
        public TestWindow(TestStore store)
            : base(store, new TestConfig())
        {
            Tap = BuildActionList(() => Selected?.Tap, () => Pedals.Select(p => p.Tap), "Select a pedal first.", () => "tap");
            Hold = BuildActionList(() => Selected?.Hold, () => Pedals.Select(p => p.Hold), "Select a pedal first.", () => "hold");
            var footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            Content = new DockPanel { Children = { footer, new StackPanel { Children = { Tap.View, Hold.View } } } };
            ShowTestResults = (_, caption) => Results.Add(caption);
        }

        public List<(List<IEventAction> Tap, List<IEventAction> Hold)> Pedals { get; } = [([], []), ([], [])];

        public int? Index { get; set; } = 0;

        private (List<IEventAction> Tap, List<IEventAction> Hold)? Selected => Index is { } i ? Pedals[i] : null;

        public ActionListView Tap { get; }

        public ActionListView Hold { get; }

        public List<string> Results { get; } = [];

        public string Status => StatusText.Text;

        public ListBox TapList => WpfTest.All<ListBox>((DependencyObject)Tap.View).Single();

        public ListBox HoldList => WpfTest.All<ListBox>((DependencyObject)Hold.View).Single();

        public int Remove(Func<IEventAction, bool> shouldRemove) => RemoveActions(shouldRemove);

        public void Click(ActionListView view, string button) =>
            view.LockedByTest.Single(b => (string)b.Content == button)
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        public Action? WhileDialogOpen { get; set; }

        public ActionListView BuildAnotherTap() =>
            BuildActionList(() => Selected?.Tap, () => Pedals.Select(p => p.Tap), "Select a pedal first.", () => "tap");

        protected override IEventAction? ShowAddActionDialog()
        {
            WhileDialogOpen?.Invoke();
            return new DelayAction { DelaySeconds = 0 };
        }

        protected override IEventAction? ShowEditActionDialog(IEventAction existing)
        {
            WhileDialogOpen?.Invoke();
            ((DelayAction)existing).DelaySeconds = 5;
            return existing;
        }

        protected override TestConfig BuildConfig() => new();

        protected override IEventActionContext BuildContext() => new EmptyContext();
    }

    [SkippableFact]
    public void EachListEditsOnlyItsOwnersActionsInPlace()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store);
            window.Show();
            var tap = window.Pedals[0].Tap;

            window.Click(window.Tap, "Add Action");
            var added = Assert.Single(tap);
            Assert.Empty(window.Pedals[0].Hold);
            Assert.Empty(window.Pedals[1].Tap);
            Assert.Single(window.TapList.Items);
            Assert.Empty(window.HoldList.Items);

            window.TapList.SelectedIndex = 0;
            window.Click(window.Tap, "Edit Action");
            // Edited on a copy.
            Assert.Equal(0, ((DelayAction)added).DelaySeconds);
            Assert.Equal(5, ((DelayAction)tap[0]).DelaySeconds);

            window.Index = 1;
            window.Tap.Refresh();
            Assert.Empty(window.TapList.Items);

            window.Index = null;
            window.Tap.Refresh();
            window.Click(window.Tap, "Add Action");
            Assert.Equal("Select a pedal first.", window.Status);
            window.Close();
        });
    }

    [SkippableFact]
    public void ADialogResultIsDroppedWhenTheSelectionChangedUnderIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store);
            window.Show();
            var other = new DelayAction { DelaySeconds = 2 };
            window.Pedals[1].Tap.Add(other);
            window.WhileDialogOpen = () => window.Index = 1;

            window.Click(window.Tap, "Add Action");
            Assert.Empty(window.Pedals[0].Tap);
            Assert.Same(other, Assert.Single(window.Pedals[1].Tap));
            Assert.Contains("nothing was changed", window.Status, StringComparison.Ordinal);

            var original = new DelayAction { DelaySeconds = 1 };
            window.Pedals[0].Tap.Add(original);
            window.Index = 0;
            window.Tap.Refresh();
            window.TapList.SelectedIndex = 0;
            window.Click(window.Tap, "Edit Action");
            Assert.Same(original, Assert.Single(window.Pedals[0].Tap));
            Assert.Same(other, Assert.Single(window.Pedals[1].Tap));

            // The edited action goes while its dialog is open.
            window.Index = 0;
            window.Tap.Refresh();
            window.TapList.SelectedIndex = 0;
            window.WhileDialogOpen = () => window.Pedals[0].Tap.Clear();
            window.Click(window.Tap, "Edit Action");
            Assert.Empty(window.Pedals[0].Tap);
            window.Close();
        });
    }

    [SkippableFact]
    public void AnEditRedrawsAnotherViewOfTheSameList()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store);
            var other = window.BuildAnotherTap();
            window.Show();

            window.Click(window.Tap, "Add Action");

            var list = WpfTest.All<ListBox>((DependencyObject)other.View).Single();
            Assert.Single(list.Items);
            window.Close();
        });
    }

    [SkippableFact]
    public void AListBuiltDuringATestRunIsLockedUntilItEnds()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store);
            window.Show();
            window.Pedals[0].Hold.Add(new DelayAction { DelaySeconds = 1 });
            window.Click(window.Hold, "Test");

            var late = window.BuildAnotherTap();
            Assert.All(late.LockedByTest, button => Assert.False(button.IsEnabled));

            await WpfTest.WaitUntil(() => window.Results.Count == 1);
            Assert.True(late.LockedByTest[0].IsEnabled);
            window.Close();
        });
    }

    [SkippableFact]
    public void RemoveActionsReachesListsThatAreNotShown()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var window = new TestWindow(store);
            window.Show();
            window.Pedals[0].Tap.Add(new DelayAction());
            window.Pedals[1].Hold.Add(new DelayAction());
            window.Tap.Refresh();

            var tried = 0;
            Assert.Equal(0, window.Remove(_ =>
            {
                tried++;
                return false;
            }));
            Assert.Equal(2, tried);

            Assert.Equal(2, window.Remove(action => action is DelayAction));
            Assert.Empty(window.Pedals[0].Tap);
            Assert.Empty(window.Pedals[1].Hold);
            Assert.Empty(window.TapList.Items);
            window.Close();
        });
    }

    [SkippableFact]
    public void TestRunsTheSelectedListAndLocksTheButtons()
    {
        WindowsOnly.Skip();
        WpfTest.Run(async () =>
        {
            var window = new TestWindow(store);
            window.Show();
            window.Pedals[0].Hold.Add(new DelayAction { DelaySeconds = 1 });
            window.Hold.Refresh();

            window.Click(window.Hold, "Test");
            Assert.All(window.Tap.LockedByTest.Concat(window.Hold.LockedByTest), button => Assert.False(button.IsEnabled));

            await WpfTest.WaitUntil(() => window.Results.Count == 1);
            Assert.Equal(["Test results: hold"], window.Results);
            Assert.True(window.Tap.LockedByTest[0].IsEnabled);

            window.Index = null;
            window.Click(window.Tap, "Test");
            Assert.Equal("Select a pedal first.", window.Status);
            window.Close();
        });
    }
}
