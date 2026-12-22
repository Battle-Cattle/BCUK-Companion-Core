using BCUKCompanion.Core;
using BCUKCompanion.TrayApp.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Services;

public sealed class AckExpiryTests
{
    private readonly FakeTimeProvider clock = new();

    [Fact]
    public void ANewEvent_IsNotExpired()
    {
        Assert.False(new AckExpiry(clock).Expired);
    }

    [Fact]
    public async Task APingTheBotStillWaitsFor_KeepsItAliveBeyondTheLimit()
    {
        var expiry = new AckExpiry(clock);
        var ping = expiry.Watch(_ => Task.FromResult(true));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await ping(CancellationToken.None));
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.False(expiry.Expired);
    }

    [Fact]
    public async Task APingTheBotNoLongerWaitsFor_ExpiresItAtOnce()
    {
        var expiry = new AckExpiry(clock);

        Assert.False(await expiry.Watch(_ => Task.FromResult(false))(CancellationToken.None));

        Assert.True(expiry.Expired);
    }

    [Theory]
    [InlineData(404)] // A bot without progress pings: it doesn't extend, so its 3-minute timeout stands.
    [InlineData(503)]
    public async Task FailingPings_ExpireItOnceNothingHasBeenConfirmedForTheLimit(int status)
    {
        var expiry = new AckExpiry(clock);
        var ping = expiry.Watch(_ => throw new CompanionApiException("failed", status));

        clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<CompanionApiException>(() => ping(CancellationToken.None));
        Assert.False(expiry.Expired);

        clock.Advance(AckExpiry.UnconfirmedLimit - TimeSpan.FromMinutes(1));
        Assert.True(expiry.Expired);
    }

    [Fact]
    public async Task ASlowConfirmation_CountsFromWhenThePingWasSent()
    {
        var expiry = new AckExpiry(clock);
        var slowConfirm = expiry.Watch(_ =>
        {
            clock.Advance(TimeSpan.FromSeconds(40)); // The response takes 40s to arrive.
            return Task.FromResult(true);
        });
        var failing = expiry.Watch(_ => throw new CompanionApiException("down", 503));

        Assert.True(await slowConfirm(CancellationToken.None));
        await Assert.ThrowsAsync<CompanionApiException>(() => failing(CancellationToken.None));

        clock.Advance(AckExpiry.UnconfirmedLimit - TimeSpan.FromSeconds(40));
        Assert.True(expiry.Expired);
    }

    [Fact]
    public async Task ExpiresBefore_IsFalseWhenTheTurnComesFirst()
    {
        var expiry = new AckExpiry(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        Assert.False(await expiry.ExpiresBeforeAsync(Task.CompletedTask));
    }

    [Fact]
    public async Task ExpiresBefore_IsTrueOnceThePingIsRejected()
    {
        var expiry = new AckExpiry(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        Task<bool> waiting = expiry.ExpiresBeforeAsync(new TaskCompletionSource().Task);

        await expiry.Watch(_ => Task.FromResult(false))(CancellationToken.None);

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ExpiresBefore_MovesOnWithEachConfirmedPing()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var expiry = new AckExpiry(clock);
        Task<bool> waiting = expiry.ExpiresBeforeAsync(new TaskCompletionSource().Task);

        clock.Advance(TimeSpan.FromSeconds(100));
        await expiry.Watch(_ => Task.FromResult(true))(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(100));
        Assert.False(waiting.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(60));

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
