using System.ComponentModel;
using System.Diagnostics;

namespace FosRest.Generator.Cli;

/// <summary>
/// <c>fosrest test</c> and <c>fosrest install</c>: the PowerShell scripts that ship beside the tool (scripts/), run with
/// pwsh, so a module repository needs no copy of its own.
/// </summary>
internal static class ScriptCommands
{
    public const string Usage = """
          fosrest test <out> [--module <a,b>] [--name <*x*,...>] [--verb All|Get|Write] [--verbose]
                                                     call every cmdlet of a build's modules against a fake API on localhost
          fosrest install <modules> [--destination <dir>]  install built modules (e.g. out/modules) into your PowerShell module folder
        """;

    public static int Test(IReadOnlyList<string> args)
    {
        var (path, options) = Parse(args, ["--module", "--name", "--verb"], ["--verbose"]);
        var outDir = Path.GetFullPath(path);
        var modulesDir = Path.Combine(outDir, "modules");
        if (!Directory.Exists(modulesDir)) throw new ArgumentException($"No modules in '{modulesDir}' - build first.");

        // Every module of the build with cmdlets drafted - not the engine, nor a module of Connect alone - or the ones named.
        var modules = options.TryGetValue("--module", out var named)
            ? Split(named)
            : Directory.GetDirectories(modulesDir).Select(Path.GetFileName).OfType<string>()
                .Where(m => m != "FosRest.Engine" && File.Exists(Path.Combine(modulesDir, m, m + ".psd1")) && File.Exists(Path.Combine(outDir, "ResourceConfig", m + ".json")))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (modules.Count == 0) throw new ArgumentException($"No modules in '{modulesDir}' - build first.");

        var failed = new List<string>();
        foreach (var module in modules)
        {
            var arguments = new List<string> { "-Path", outDir, "-Module", module };
            if (options.TryGetValue("--name", out var name)) arguments.AddRange(["-Name", string.Join(',', Split(name))]);
            if (options.TryGetValue("--verb", out var verb)) arguments.AddRange(["-Verb", verb]);
            if (options.ContainsKey("--verbose")) arguments.Add("-Verbose");
            if (Run("Test-FosRestModule.ps1", arguments) != 0) failed.Add(module);
        }
        if (failed.Count > 0) Console.Error.WriteLine($"Failed: {string.Join(", ", failed)}");
        return failed.Count == 0 ? 0 : 4;
    }

    public static int Install(IReadOnlyList<string> args)
    {
        var (path, options) = Parse(args, ["--destination"], []);
        var arguments = new List<string> { "-Path", Path.GetFullPath(path) };
        if (options.TryGetValue("--destination", out var destination)) arguments.AddRange(["-Destination", Path.GetFullPath(destination)]);
        return Run("Install-FosModules.ps1", arguments) == 0 ? 0 : 5;
    }

    /// <summary>Runs a script that ships with the tool in pwsh, its output straight to this console.</summary>
    private static int Run(string script, IEnumerable<string> arguments)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "scripts", script);
        if (!File.Exists(file)) throw new IOException($"'{file}' is missing from the fosrest tool.");
        var start = new ProcessStartInfo("pwsh") { UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-NoLogo", "-File", file }.Concat(arguments)) start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException("PowerShell 7 (pwsh) wasn't found on the PATH; the modules need it too (7.6 or later).");
        }
    }

    private static (string Path, Dictionary<string, string> Options) Parse(IReadOnlyList<string> args, string[] valued, string[] flags)
    {
        string? path = null;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            if (valued.Contains(args[i]))
            {
                if (i + 1 >= args.Count) throw new ArgumentException($"{args[i]} needs a value.");
                options[args[i]] = args[++i];
            }
            else if (flags.Contains(args[i])) options[args[i]] = "";
            else if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option '{args[i]}'.");
            else if (path is null) path = args[i];
            else throw new ArgumentException($"Unexpected argument '{args[i]}'.");
        }
        return (path ?? throw new ArgumentException("Name the folder."), options);
    }

    private static List<string> Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
