using System.Diagnostics;
using BCUKCompanion.Core.Events;
using Xunit;

namespace BCUKCompanion.Core.Tests.Events;

public sealed class SubscriberInvokerTests
{
    [Fact]
    public void Raise_WithNoSubscribers_DoesNothing()
    {
        SubscriberInvoker.Raise<int>(null, this, 1, _ => throw new InvalidOperationException("not expected"));
    }

    [Fact]
    public void Raise_RunsEverySubscriberAndReportsEachFailure()
    {
        var calls = new List<string>();
        var failures = new List<string>();
        EventHandler<int>? handler = null;
        handler += (_, value) => calls.Add($"first {value}");
        handler += (_, _) => throw new InvalidOperationException("boom");
        handler += (_, value) => calls.Add($"third {value}");

        SubscriberInvoker.Raise(handler, this, 7, ex => failures.Add(ex.Message));

        Assert.Equal(["first 7", "third 7"], calls);
        Assert.Equal(["boom"], failures);
    }

    [Fact]
    public void Raise_SwallowsAFailureCallbackThatThrows()
    {
        var calls = 0;
        EventHandler<int>? handler = null;
        handler += (_, _) => throw new InvalidOperationException("boom");
        handler += (_, _) => calls++;

        SubscriberInvoker.Raise(handler, this, 1, _ => throw new InvalidOperationException("callback"));

        Assert.Equal(1, calls);
    }

    /// <summary>Fails on this test's own trace only, since listeners are shared by the whole process.</summary>
    private sealed class FailingListener(string marker) : TraceListener
    {
        public override void Write(string? message) => FailOnMarker(message);

        public override void WriteLine(string? message) => FailOnMarker(message);

        public override void TraceEvent(
            TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
            => FailOnMarker(string.Join(" ", args ?? []));

        private void FailOnMarker(string? message)
        {
            if (message?.Contains(marker) == true)
            {
                throw new IOException("trace failed");
            }
        }
    }

    [Fact]
    public void Raise_CarriesOnWhenTracingAnUnreportedFailureAlsoFails()
    {
        var marker = Guid.NewGuid().ToString();
        var listener = new FailingListener(marker);
        Trace.Listeners.Add(listener);
        try
        {
            var reached = false;
            EventHandler<int>? handler = (_, _) => throw new InvalidOperationException(marker);
            handler += (_, _) => reached = true;

            SubscriberInvoker.Raise(handler, this, 1, _ => throw new InvalidOperationException("reporting"));

            Assert.True(reached);
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }
}
