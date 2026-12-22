using System.Collections.Concurrent;
using BCUKCompanion.TrayApp.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class DeviceEventSchedulerTests
{
    /// <summary>Stands in for the UI thread, running posted work only when the test asks.</summary>
    private sealed class ManualContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> posted = [];

        public override void Post(SendOrPostCallback d, object? state) => posted.Add((d, state));

        public (SendOrPostCallback Callback, object? State) Next()
        {
            Assert.True(posted.TryTake(out var work, TimeSpan.FromSeconds(5)));
            return work;
        }

        public void RunNext()
        {
            var (callback, state) = Next();
            callback(state);
        }
    }

    private static Task<IReadOnlySet<string>> Lamp() => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "lamp" });

    [Fact]
    public void AnEventThatExpiresOnItsWayBackToTheUiThread_IsSkipped()
    {
        var previous = SynchronizationContext.Current;
        var ui = new ManualContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var clock = new FakeTimeProvider();
            var scheduler = new DeviceEventScheduler();
            var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = scheduler.RunAsync(Lamp, null, () => release.Task, () => Task.FromResult("skipped"));
            Task<string> second = scheduler.RunAsync(
                Lamp, new AckExpiry(clock), () => Task.FromResult("ran"), () => Task.FromResult("skipped"));

            release.SetResult("ran");
            ui.RunNext(); // The first event finishes and frees the lamp.
            ui.RunNext(); // The second sees that its turn has come.
            var (callback, state) = ui.Next(); // It is about to resume, not yet expired.
            clock.Advance(TimeSpan.FromMinutes(3));
            callback(state);

            Assert.True(second.IsCompletedSuccessfully);
            Assert.Equal("skipped", second.Result);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
