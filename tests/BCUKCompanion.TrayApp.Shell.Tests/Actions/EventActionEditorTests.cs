using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class EventActionEditorTests
{
    /// <summary>An editor that overrides only what it must.</summary>
    private sealed class PlainEditor : EventActionEditor
    {
        public override string DisplayName => "Plain";

        public override UIElement View { get; } = new TextBlock();

        public override bool CanEdit(IEventAction action) => false;

        public override void Load(IEventAction action)
        {
        }

        public override IEventAction? TryBuild(out string? error)
        {
            error = null;
            return null;
        }
    }

    [SkippableFact]
    public void ByDefault_AnEditorMayBePreselected_AndIsListedByItsName()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new PlainEditor();

            Assert.True(editor.IsPreferredForNewAction);
            Assert.Equal("Plain", editor.ToString());
            return Task.CompletedTask;
        });
    }
}
