using System.Diagnostics;
using System.Text;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Emit;

/// <summary>The files generation wrote, and what it had to leave out.</summary>
public sealed class GenerateResult
{
    public List<ModuleModel> Modules { get; } = [];
    public string SolutionPath { get; set; } = "";
    public int FilesWritten { get; set; }
    /// <summary>The product's notices file, copied into <c>src/</c>: each module gets it too.</summary>
    public string? NoticesFile { get; set; }
    public IEnumerable<string> Warnings => Modules.SelectMany(m => m.Warnings);
}

/// <summary>
/// Writes a product's generated source - per module, a client library project and a PowerShell module project - and
/// builds it with the .NET SDK into <c>modules/</c> (importable PowerShell modules) and <c>packages/</c> (NuGet).
/// </summary>
public static class ModuleGenerator
{
    /// <summary>Writes every module's projects under <paramref name="outDir"/>/src. Unchanged files are left untouched, so builds stay incremental.</summary>
    public static GenerateResult Generate(ProductDefinition product, IReadOnlyDictionary<string, List<ResourceConfig>> modules, string outDir, EngineReferenceMode engine,
        IReadOnlyDictionary<string, List<ModelConfig>>? models = null)
    {
        var result = new GenerateResult();
        var src = Path.Combine(outDir, "src");
        var projects = new List<string>();
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Write(string path, string content)
        {
            live.Add(Path.GetFullPath(path));
            if (File.Exists(path) && File.ReadAllText(path) == content) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            result.FilesWritten++;
        }

        Write(Path.Combine(outDir, "Directory.Build.props"), ProjectEmitter.DirectoryBuildProps(product, engine));
        Write(Path.Combine(outDir, "Directory.Build.targets"), ProjectEmitter.DirectoryBuildTargets());

        // The modules other modules leave their engines' Connect to, with those engines: generated whenever one of those
        // is, resources of their own or not (fosrest build --only Fos.Azure.Web builds Fos.Azure too).
        var connectFor = modules.Values.SelectMany(c => c).Where(c => c.ConnectModule is not null)
            .GroupBy(c => c.ConnectModule!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(c => c.Engine).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);
        var all = modules.Concat(connectFor.Keys.Where(k => !modules.ContainsKey(k)).Select(k => KeyValuePair.Create(k, new List<ResourceConfig>())))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var (moduleName, configs) in all)
        {
            if (configs.Count == 0 && !connectFor.ContainsKey(moduleName)) continue;
            var m = ModuleModel.Create(product, moduleName, configs, models?.GetValueOrDefault(moduleName), connectFor.GetValueOrDefault(moduleName));
            result.Modules.Add(m);

            var clientDir = Path.Combine(src, m.ModuleName, m.ClientProject);
            var psDir = Path.Combine(src, m.ModuleName, m.PowerShellAssembly);
            Write(Path.Combine(clientDir, m.ClientProject + ".csproj"), ProjectEmitter.ClientProject(m));
            Write(Path.Combine(clientDir, m.ClientClass + ".cs"), ClientEmitter.Client(m));
            Write(Path.Combine(psDir, m.PowerShellAssembly + ".csproj"), ProjectEmitter.PowerShellProject(m));
            Write(Path.Combine(psDir, m.ModuleName + ".psd1"), ProjectEmitter.Manifest(m, engine.Version));
            Write(Path.Combine(psDir, "Engines.cs"), CmdletEmitter.Engines(m));
            if (m.HasOutputTypes) Write(Path.Combine(psDir, m.TypesFile), TypesEmitter.Types(m));
            if (m.PascalCase) Write(Path.Combine(psDir, "Objects.cs"), ModelEmitter.Objects(m));
            foreach (var r in m.Resources)
            {
                var area = SafeArea(r.Config.Area);
                Write(Path.Combine(clientDir, area, r.OperationsClass + ".cs"), ClientEmitter.Resource(m, r));
                Write(Path.Combine(psDir, area, Naming.Identifier(r.Config.Noun) + ".Commands.cs"), CmdletEmitter.Resource(m, r));
            }
            if (m.Operations.Count > 0) Write(Path.Combine(clientDir, m.OperationsClass + ".cs"), ClientEmitter.OperationsRoot(m));
            if (m.Models.Count > 0)
            {
                Write(Path.Combine(clientDir, "Models", m.JsonContextClass + ".cs"), ModelEmitter.Context(m));
                foreach (var model in m.Models) Write(Path.Combine(clientDir, "Models", model.Name + ".cs"), ModelEmitter.Model(m, model));
            }
            foreach (var o in m.Operations)
            {
                var area = SafeArea(o.Config.Area);
                var file = Naming.Identifier(o.Operation.Verb + o.Config.Noun);
                Write(Path.Combine(clientDir, area, "Operations", file + ".cs"), ClientEmitter.Operation(m, o));
                Write(Path.Combine(psDir, area, "Operations", file + ".Command.cs"), CmdletEmitter.Operation(m, o));
            }
            projects.Add(Path.GetRelativePath(outDir, Path.Combine(clientDir, m.ClientProject + ".csproj")));
            projects.Add(Path.GetRelativePath(outDir, Path.Combine(psDir, m.PowerShellAssembly + ".csproj")));
        }

        // The specs' licenses' notices: packed into each client package from here (ProjectEmitter.ClientProject), and laid
        // beside each module by Build.
        if (product.Notices is { } notices)
        {
            if (!File.Exists(notices)) throw new FileNotFoundException($"The notices file product.json names isn't there: {notices}", notices);
            result.NoticesFile = Path.Combine(src, Path.GetFileName(notices));
            Write(result.NoticesFile, File.ReadAllText(notices).ReplaceLineEndings("\n"));
        }

        // Source left over from resources or modules that are gone would otherwise still compile.
        if (Directory.Exists(src))
        {
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(src, file).Replace('\\', '/');
                if (rel.Contains("/bin/") || rel.Contains("/obj/")) continue;
                if (!live.Contains(Path.GetFullPath(file))) File.Delete(file);
            }
        }

        result.SolutionPath = Path.Combine(outDir, product.Name + ".slnx");
        Write(result.SolutionPath, ProjectEmitter.Solution(projects));
        return result;
    }

    /// <summary>
    /// Builds the generated solution (Release), lays the modules out under <c>modules/</c> with FosRest.Engine beside them,
    /// and with <paramref name="pack"/> writes the client packages to <c>packages/</c>.
    /// </summary>
    public static int Build(GenerateResult generated, string outDir, EngineReferenceMode engine, bool pack, Action<string> log)
    {
        var code = Dotnet(outDir, log, "build", generated.SolutionPath, "-c", "Release", "-nologo", "-v", "q", "-clp:ErrorsOnly;Summary");
        if (code != 0) return code;

        if (engine.SourceDirectory is { } srcDir)
        {
            // The engine module the generated ones require, laid out by its own build beside FosRest's src.
            var engineModule = Path.GetFullPath(Path.Combine(srcDir, "..", "artifacts", "modules", "FosRest.Engine"));
            if (Directory.Exists(engineModule)) CopyDirectory(engineModule, Path.Combine(outDir, "modules", "FosRest.Engine"));
            else log($"FosRest.Engine module not found at {engineModule}; build FosRest first.");
        }
        else if (generated.Modules.Count > 0)
        {
            // Built against packages: the engine module ships in FosRest.Engine.PowerShell's (module/), where restore put it.
            var first = generated.Modules[0];
            var assets = Path.Combine(outDir, "src", first.ModuleName, first.PowerShellAssembly, "obj", "project.assets.json");
            if (EnginePackageModule(assets) is { } engineModule) CopyDirectory(engineModule, Path.Combine(outDir, "modules", "FosRest.Engine"));
            else log($"FosRest.Engine module not found in the FosRest.Engine.PowerShell package restored for {first.ModuleName}.");
        }

        if (generated.NoticesFile is { } notices)
            foreach (var m in generated.Modules)
                File.Copy(notices, Path.Combine(outDir, "modules", m.ModuleName, Path.GetFileName(notices)), overwrite: true);

        // Get-Help text: the help file beside each module, from its cmdlets and their doc comments.
        foreach (var m in generated.Modules)
        {
            var bin = Path.Combine(outDir, "src", m.ModuleName, m.PowerShellAssembly, "bin", "Release", ProjectEmitter.TargetFramework);
            // The engine module's folder too: built against packages, FosRest.Engine.PowerShell isn't copied into bin.
            var (helpFile, cmdlets) = Help.MamlHelpWriter.Write(Path.Combine(bin, m.PowerShellAssembly + ".dll"), Path.Combine(outDir, "modules", m.ModuleName, "en-US"),
                [Path.Combine(outDir, "modules", "FosRest.Engine")]);
            log($"Help for {cmdlets} cmdlet(s): {helpFile}");
        }

        if (pack)
        {
            // A module that is only the session cmdlets has no client worth a package.
            foreach (var m in generated.Modules.Where(m => m.Resources.Count > 0 || m.Operations.Count > 0))
            {
                var project = Path.Combine(outDir, "src", m.ModuleName, m.ClientProject, m.ClientProject + ".csproj");
                code = Dotnet(outDir, log, "pack", project, "-c", "Release", "-nologo", "-v", "q", "--no-build");
                if (code != 0) return code;
            }
        }
        return 0;
    }

    /// <summary>The module/ folder of the FosRest.Engine.PowerShell package a restore resolved: from its assets file.</summary>
    internal static string? EnginePackageModule(string assetsFile)
    {
        if (!File.Exists(assetsFile)) return null;
        var assets = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(assetsFile));
        var library = assets?["libraries"]?.AsObject().FirstOrDefault(l => l.Key.StartsWith("FosRest.Engine.PowerShell/", StringComparison.OrdinalIgnoreCase));
        var path = library?.Value?["path"]?.GetValue<string>();
        if (path is null) return null;
        foreach (var folder in assets?["packageFolders"]?.AsObject().Select(f => f.Key) ?? [])
        {
            var module = Path.Combine(folder, path, "module");
            if (File.Exists(Path.Combine(module, "FosRest.Engine.psd1"))) return module;
        }
        return null;
    }

    private static int Dotnet(string workingDirectory, Action<string> log, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        log($"dotnet {string.Join(' ', args)}");
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start dotnet.");
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var directory in Directory.GetDirectories(from)) CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }

    private static string SafeArea(string area)
    {
        var parts = area.Split('/', '\\').Select(p => new string(p.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.').ToArray())).Where(p => p.Length > 0 && p != "." && p != "..");
        return Path.Combine(parts.DefaultIfEmpty("API").ToArray());
    }
}
