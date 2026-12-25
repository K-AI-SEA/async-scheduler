using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace AsyncScheduler.Tests;

public class StartupRetryTests
{
    private static RedisConnectionException Unreachable() => new(ConnectionFailureType.UnableToConnect, "down");

    private static void Run(Action step, TimeSpan timeout) =>
        StartupRetry.Run(step, NullLogger.Instance, timeout, TimeSpan.FromMilliseconds(1));

    [Fact]
    public void A_step_is_retried_until_redis_is_reachable()
    {
        var calls = 0;
        Run(() => { if (++calls < 3) throw Unreachable(); }, TimeSpan.FromSeconds(10));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void The_redis_error_surfaces_once_the_timeout_has_passed() =>
        Assert.Throws<RedisConnectionException>(() => Run(() => throw Unreachable(), TimeSpan.Zero));

    [Fact]
    public void Other_errors_are_not_retried()
    {
        var calls = 0;
        Assert.Throws<InvalidOperationException>(() =>
            Run(() => { calls++; throw new InvalidOperationException(); }, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, calls);
    }
}
