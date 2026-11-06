namespace FosRest.Generator.Drafting;

/// <summary>Where drafting reports what it skipped or guessed.</summary>
public interface IDraftLog
{
    void Info(string message);
    void Warn(string message);
}

public sealed class ConsoleDraftLog : IDraftLog
{
    public static ConsoleDraftLog Instance { get; } = new();
    public bool Verbose { get; init; }
    public void Info(string message) { if (Verbose) Console.WriteLine(message); }
    public void Warn(string message) => Console.Error.WriteLine("WARNING: " + message);
}

/// <summary>Keeps messages, for tests and reports.</summary>
public sealed class CollectingDraftLog : IDraftLog
{
    public List<string> Infos { get; } = [];
    public List<string> Warnings { get; } = [];
    public void Info(string message) { lock (Infos) Infos.Add(message); }
    public void Warn(string message) { lock (Warnings) Warnings.Add(message); }
}
