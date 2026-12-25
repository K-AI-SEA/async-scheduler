using StackExchange.Redis;

namespace AsyncScheduler;

/// <summary>
/// Runs a startup step that needs Redis, retrying while Redis is unreachable. With <c>abortConnect=false</c> the
/// multiplexer is returned before it has connected, so a short network delay would otherwise crash the process.
/// </summary>
public static class StartupRetry
{
    public static void Run(Action step, ILogger logger, TimeSpan timeout, TimeSpan delay)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                step();
                return;
            }
            catch (Exception e) when (e is RedisConnectionException or RedisTimeoutException
                                      && TimeProvider.System.GetElapsedTime(started) < timeout)
            {
                logger.LogWarning("Redis is not reachable yet, retrying: {Error}", e.Message);
                Thread.Sleep(delay);
            }
        }
    }
}
