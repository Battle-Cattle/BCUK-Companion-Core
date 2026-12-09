using System.Diagnostics;
using BCUKCompanion.Core.Actions;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

public class DelayActionTests
{
    private static readonly IEventActionContext Context = new NoServiceEventActionContext();

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.05)]
    [InlineData(0.5)]
    [InlineData(5)]
    [InlineData(3600)]
    public void Validate_WithinBounds_ReturnsNoErrors(double delaySeconds)
    {
        var action = new DelayAction { DelaySeconds = delaySeconds };
        Assert.Empty(action.Validate(Context));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.005)]
    [InlineData(3600.5)]
    [InlineData(3601)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Validate_OutOfBounds_ReturnsError(double delaySeconds)
    {
        var action = new DelayAction { DelaySeconds = delaySeconds };
        Assert.NotEmpty(action.Validate(Context));
    }

    [Fact]
    public async Task ExecuteAsync_DelaysApproximatelyRequestedDuration()
    {
        var action = new DelayAction { DelaySeconds = 1 };
        var sw = Stopwatch.StartNew();

        var success = await action.ExecuteAsync(Context, CancellationToken.None);

        Assert.True(success);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(900));
    }

    [Fact]
    public async Task ExecuteAsync_SupportsFractionalSeconds()
    {
        var action = new DelayAction { DelaySeconds = 0.05 };
        var sw = Stopwatch.StartNew();

        Assert.True(await action.ExecuteAsync(Context, CancellationToken.None));

        // Lower bound only: catches truncation to zero without depending on scheduler latency.
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(40));
    }

    [Theory]
    [InlineData(0.05, "Delay 0.05s")]
    [InlineData(5, "Delay 5s")]
    [InlineData(0.5, "Delay 0.5s")]
    public void Describe_FormatsWithoutTrailingZeros(double delaySeconds, string expected)
    {
        Assert.Equal(expected, new DelayAction { DelaySeconds = delaySeconds }.Describe(Context));
    }

    [Fact]
    public async Task ExecuteAsync_RespectsCancellation()
    {
        var action = new DelayAction { DelaySeconds = 60 };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action.ExecuteAsync(Context, cts.Token));
    }
}
