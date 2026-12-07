using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace FosRest.CompareModules;

/// <summary>A cmdlet parameter as Get-Command reports it.</summary>
public sealed record ParameterInfo(string Name, string Type, bool Mandatory, IReadOnlyList<string> Aliases, string Validation);

public sealed record CommandShape(string Module, string Name, IReadOnlyDictionary<string, IReadOnlyList<ParameterInfo>> Sets, string DefaultSet);

/// <summary>What one cmdlet call did.</summary>
public sealed record CallResult(List<Recorded> Requests, string Output, List<string> Warnings, string? Error);

/// <summary>One generator's modules, imported into their own runspace.</summary>
public sealed class Side : IDisposable
{
    private readonly Runspace _runspace;

    public Side(string label, string setupScript)
    {
        Label = label;
        var iss = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows()) iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
        _runspace = RunspaceFactory.CreateRunspace(iss);
        _runspace.Open();
        using var ps = PowerShell.Create(_runspace);
        // No prompts: the new Remove cmdlets ask for confirmation by default (ConfirmImpact High), and there is no one to answer.
        ps.AddScript("$ErrorActionPreference = 'Stop'; $WarningPreference = 'Continue'; $ConfirmPreference = 'None'\n" + setupScript);
        ps.Invoke();
        if (ps.HadErrors) throw new InvalidOperationException($"{label} setup failed: {string.Join("; ", ps.Streams.Error)}");
    }

    public string Label { get; }

    /// <summary>Commands <see cref="Commands"/> left out because PowerShell can't read their parameters, and why.</summary>
    public List<(string Command, string Reason)> Unusable { get; } = [];

    public List<CommandShape> Commands(IEnumerable<string> modules)
    {
        using var ps = PowerShell.Create(_runspace);
        ps.AddCommand("Get-Command").AddParameter("Module", modules.ToArray());
        var common = new HashSet<string>(System.Management.Automation.Cmdlet.CommonParameters.Concat(System.Management.Automation.Cmdlet.OptionalCommonParameters), StringComparer.OrdinalIgnoreCase);
        var result = new List<CommandShape>();
        foreach (var o in ps.Invoke())
        {
            var info = (CommandInfo)o.BaseObject;
            var sets = new Dictionary<string, IReadOnlyList<ParameterInfo>>(StringComparer.OrdinalIgnoreCase);
            var defaultSet = "";
            IEnumerable<CommandParameterSetInfo> parameterSets;
            // A command PowerShell can't bind at all (a function declaring -Debug itself) can't be called either.
            try { parameterSets = info.ParameterSets; }
            catch (MetadataException ex) { Unusable.Add((info.ModuleName + "\\" + info.Name, ex.Message)); continue; }
            foreach (var set in parameterSets)
            {
                if (set.IsDefault) defaultSet = set.Name;
                sets[set.Name] = set.Parameters.Where(p => !common.Contains(p.Name)).Select(p => new ParameterInfo(
                    p.Name, p.ParameterType.Name, p.IsMandatory, p.Aliases.Order().ToList(),
                    string.Join(";", p.Attributes.Select(Describe).Where(d => d.Length > 0).Order()))).ToList();
            }
            result.Add(new CommandShape(info.ModuleName, info.ModuleName + "\\" + info.Name, sets, defaultSet));
        }
        return result;
    }

    private static string Describe(Attribute a) => a switch
    {
        ValidateRangeAttribute r => $"Range({r.MinRange},{r.MaxRange})",
        ValidateSetAttribute s => $"Set({string.Join(",", s.ValidValues)})",
        _ => "",
    };

    public CallResult Invoke(Recorder recorder, string command, IDictionary parameters)
    {
        recorder.Take();
        using var ps = PowerShell.Create(_runspace);
        ps.AddCommand(command);
        foreach (DictionaryEntry p in parameters) ps.AddParameter((string)p.Key, p.Value);
        ps.AddCommand("ConvertTo-Json").AddParameter("Depth", 10).AddParameter("Compress");
        string output;
        string? error = null;
        try
        {
            output = string.Join("\n", ps.Invoke().Select(o => o?.ToString()));
            if (ps.Streams.Error.Count > 0) error = ps.Streams.Error[0].ToString();
        }
        catch (RuntimeException ex)
        {
            output = "";
            error = ex.Message;
        }
        var warnings = ps.Streams.Warning.Select(w => w.Message).ToList();
        return new CallResult(recorder.Take(), output, warnings, error);
    }

    public void Dispose() => _runspace.Dispose();
}
