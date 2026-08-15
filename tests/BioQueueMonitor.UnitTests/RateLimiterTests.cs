using BioQueueMonitor.Alerts;
using Xunit;

namespace BioQueueMonitor.UnitTests;

/// <summary>RateLimiter: token bucket + min spacing, deterministic via fake clock/sleep. Ported 1:1 from tests/test_rate_limiter.py.</summary>
public sealed class RateLimiterTests
{
    private sealed class FakeClock
    {
        public double Now { get; set; }

        public double TotalSlept { get; private set; }

        public DateTimeOffset Clock() => DateTimeOffset.UnixEpoch.AddSeconds(Now);

        public Task Sleep(TimeSpan span, CancellationToken cancellationToken)
        {
            Now += span.TotalSeconds;
            TotalSlept += span.TotalSeconds;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AcquireWithinCapacityDoesNotWait()
    {
        var fake = new FakeClock();
        using var limiter = new RateLimiter(20, minSpacingSeconds: 0, clock: fake.Clock, sleep: fake.Sleep);
        await limiter.AcquireAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0.0, fake.TotalSlept);
    }

    [Fact]
    public async Task MinSpacingEnforcedBetweenAcquires()
    {
        var fake = new FakeClock();
        using var limiter = new RateLimiter(1000, minSpacingSeconds: 3.0, clock: fake.Clock, sleep: fake.Sleep);
        await limiter.AcquireAsync(TestContext.Current.CancellationToken);
        await limiter.AcquireAsync(TestContext.Current.CancellationToken);
        Assert.True(fake.TotalSlept >= 3.0);
    }

    [Fact]
    public async Task TwentyFiveSendsInAMinuteDelaysAtLeastOne()
    {
        var fake = new FakeClock();
        using var limiter = new RateLimiter(20, minSpacingSeconds: 0, clock: fake.Clock, sleep: fake.Sleep);
        for (var i = 0; i < 25; i++)
        {
            await limiter.AcquireAsync(TestContext.Current.CancellationToken);
        }

        Assert.True(fake.TotalSlept > 0.0);
    }

    [Fact]
    public async Task TokensRefillOverTime()
    {
        var fake = new FakeClock();
        using var limiter = new RateLimiter(60, minSpacingSeconds: 0, clock: fake.Clock, sleep: fake.Sleep);
        for (var i = 0; i < 60; i++)
        {
            await limiter.AcquireAsync(TestContext.Current.CancellationToken); // drain the initial full bucket
        }

        var sleptAfterDrain = fake.TotalSlept;
        fake.Now += 60; // simulate a minute passing without going through Sleep()
        await limiter.AcquireAsync(TestContext.Current.CancellationToken); // should proceed immediately, bucket refilled
        Assert.Equal(sleptAfterDrain, fake.TotalSlept);
    }
}
