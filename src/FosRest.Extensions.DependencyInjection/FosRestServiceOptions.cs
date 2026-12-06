namespace FosRest.Extensions.DependencyInjection;

/// <summary>
/// How the contexts dependency injection makes behave - defaults for a server, where someone is waiting on a page:
/// shorter timeouts and retry waits than a script's.
/// </summary>
public sealed class FosRestServiceOptions
{
    /// <summary>Per-request timeout. Default 100 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(100);
    /// <summary>How many times a throttled (429) or gateway-timed-out (504) request is retried. Default 3.</summary>
    public int MaxRetries { get; set; } = 3;
    /// <summary>Wait after a 429 without a Retry-After header. Default 10 seconds.</summary>
    public TimeSpan DefaultThrottleDelay { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Wait after a 504. Default 5 seconds.</summary>
    public TimeSpan GatewayTimeoutDelay { get; set; } = TimeSpan.FromSeconds(5);
}
