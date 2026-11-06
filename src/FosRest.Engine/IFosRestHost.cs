namespace FosRest.Engine;

/// <summary>
/// Where the engine sends what a PowerShell user would see as verbose, warning and host output - request URLs,
/// throttling waits, the device code sign-in prompt. The PowerShell module routes these to the pipeline;
/// a .NET app can route them to its logger.
/// </summary>
public interface IFosRestHost
{
    void WriteVerbose(string message);
    void WriteWarning(string message);
    /// <summary>Something the user must see and act on, such as a device code sign-in prompt.</summary>
    void WriteInformation(string message);
}

/// <summary>Drops verbose output; writes warnings and prompts to standard error.</summary>
public sealed class ConsoleFosRestHost : IFosRestHost
{
    public static ConsoleFosRestHost Instance { get; } = new();
    public void WriteVerbose(string message) { }
    public void WriteWarning(string message) => Console.Error.WriteLine("WARNING: " + message);
    public void WriteInformation(string message) => Console.Error.WriteLine(message);
}

/// <summary>Discards everything.</summary>
public sealed class NullFosRestHost : IFosRestHost
{
    public static NullFosRestHost Instance { get; } = new();
    public void WriteVerbose(string message) { }
    public void WriteWarning(string message) { }
    public void WriteInformation(string message) { }
}
