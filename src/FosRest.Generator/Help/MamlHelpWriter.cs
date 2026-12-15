using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FosRest.Generator.Help;

/// <summary>
/// Writes the MAML help file (<c>&lt;assembly&gt;.dll-Help.xml</c>) that makes <c>Get-Help</c> work for a binary module's
/// cmdlets. The structure - parameter sets, types, mandatory flags, positions, pipeline input, aliases, validation -
/// comes from the cmdlets' attributes, read without loading the assembly; the text comes from its XML doc comments
/// (and those of the assemblies its cmdlets inherit parameters from):
/// <c>&lt;para type="synopsis"&gt;</c> and <c>&lt;para type="description"&gt;</c> in a class's summary (or the plain
/// summary), <c>&lt;example&gt;&lt;code&gt;</c> with a remark, <c>&lt;seealso href&gt;</c> as the online link, and a property's
/// summary as its parameter's description.
/// </summary>
public static partial class MamlHelpWriter
{
    private static readonly XNamespace Msh = "http://msh";
    private static readonly XNamespace Maml = "http://schemas.microsoft.com/maml/2004/10";
    private static readonly XNamespace Command = "http://schemas.microsoft.com/maml/dev/command/2004/10";
    private static readonly XNamespace Dev = "http://schemas.microsoft.com/maml/dev/2004/10";
    private const string AllSets = "__AllParameterSets";

    /// <summary>Writes the help file for every cmdlet in <paramref name="assemblyPath"/> into <paramref name="outputDirectory"/>.</summary>
    /// <param name="searchDirectories">Where the assembly's references (and their XML docs) are, besides its own folder.</param>
    /// <returns>The help file's path and how many cmdlets it documents.</returns>
    public static (string Path, int Cmdlets) Write(string assemblyPath, string outputDirectory, IEnumerable<string>? searchDirectories = null)
    {
        var commands = InAssembly(assemblyPath, searchDirectories, (types, docs) => types.Select(t => CommandElement(Describe(t.Type, t.Cmdlet, docs))).ToList());
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement(Msh + "helpItems", new XAttribute("schema", "maml"), commands));
        Directory.CreateDirectory(outputDirectory);
        var path = Path.Combine(outputDirectory, Path.GetFileName(Path.GetFullPath(assemblyPath)) + "-Help.xml");
        document.Save(path);
        return (path, commands.Count);
    }

    /// <summary>
    /// Every cmdlet in <paramref name="assemblyPath"/> as Get-Help shows it: name, synopsis, parameters with their types and
    /// sets, links - for reference docs, and for comparing two builds' cmdlets.
    /// </summary>
    public static IReadOnlyList<CmdletDoc> Read(string assemblyPath, IEnumerable<string>? searchDirectories = null) =>
        InAssembly(assemblyPath, searchDirectories, (types, docs) => types.Select(t =>
        {
            var c = Describe(t.Type, t.Cmdlet, docs);
            return new CmdletDoc(c.Name, string.Join(" ", c.Doc.Synopsis), c.Doc.Description, c.Sets.Where(s => s != AllSets).ToList(),
                c.Parameters.Select(p => new CmdletParameterDoc(p.Name, p.TypeName, p.Description, p.ValidValues,
                    p.Sets.ToDictionary(kv => kv.Key == AllSets ? "*" : kv.Key, kv => kv.Value.Mandatory))).ToList(),
                c.Doc.Links, c.ShouldProcess);
        }).ToList());

    private static T InAssembly<T>(string assemblyPath, IEnumerable<string>? searchDirectories, Func<IEnumerable<(Type Type, CustomAttributeData Cmdlet)>, XmlDocs, T> read)
    {
        assemblyPath = Path.GetFullPath(assemblyPath);
        var directories = new[] { Path.GetDirectoryName(assemblyPath)! }.Concat(searchDirectories ?? []).Where(Directory.Exists).Distinct().ToList();

        var references = directories.SelectMany(d => Directory.GetFiles(d, "*.dll"))
            .Concat(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"))
            .Append(FindPowerShellReference())
            .GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Prepend(assemblyPath)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        using var context = new MetadataLoadContext(new PathAssemblyResolver(references));
        var assembly = context.LoadFromAssemblyPath(assemblyPath);
        var docs = XmlDocs.Load(directories);
        var types = assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true }).OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (Type: t, Cmdlet: Attribute(t, "System.Management.Automation.CmdletAttribute")!)).Where(t => t.Cmdlet is not null);
        // Read while the load context is open: its types are gone once it is disposed.
        return read(types, docs);
    }

    private sealed record Cmdlet(string Name, string Verb, string Noun, XmlDocs.TypeDoc Doc, List<ParameterDoc> Parameters, List<string> Sets, bool ShouldProcess, Type Type);

    private static Cmdlet Describe(Type type, CustomAttributeData cmdletAttribute, XmlDocs docs)
    {
        var verb = (string)cmdletAttribute.ConstructorArguments[0].Value!;
        var noun = (string)cmdletAttribute.ConstructorArguments[1].Value!;
        var defaultSet = Named<string>(cmdletAttribute, "DefaultParameterSetName");
        var parameters = Parameters(type, docs);
        var shouldProcess = Named<bool>(cmdletAttribute, "SupportsShouldProcess");
        if (shouldProcess)
        {
            // Common parameters PowerShell adds itself, so no property declares them; help lists them as platyPS does.
            Dictionary<string, Usage> All() => new() { [AllSets] = new Usage(false, null, "False") };
            parameters.Add(new ParameterDoc("WhatIf", "SwitchParameter", true, false, "Shows what the cmdlet would do - the request it would send - without doing it.", ["wi"], [], null, All()));
            parameters.Add(new ParameterDoc("Confirm", "SwitchParameter", true, false, "Asks for confirmation before doing it.", ["cf"], [], null, All()));
        }
        var sets = parameters.SelectMany(p => p.Sets.Keys).Where(s => s != AllSets).Distinct().ToList();
        if (sets.Count == 0) sets.Add(AllSets);
        sets = sets.OrderBy(s => s == defaultSet ? 0 : 1).ThenBy(s => s, StringComparer.Ordinal).ToList();
        return new Cmdlet($"{verb}-{noun}", verb, noun, docs.ForType(type), parameters, sets, shouldProcess, type);
    }

    private static XElement CommandElement(Cmdlet command)
    {
        var (name, verb, noun, typeDoc, parameters, sets, type) = (command.Name, command.Verb, command.Noun, command.Doc, command.Parameters, command.Sets, command.Type);

        var syntax = sets.Select(set =>
        {
            var inSet = parameters.Where(p => p.Sets.ContainsKey(set) || p.Sets.ContainsKey(AllSets))
                .Select(p => (Parameter: p, Usage: p.Sets.GetValueOrDefault(set) ?? p.Sets[AllSets]))
                .OrderBy(x => x.Usage.Position ?? int.MaxValue).ThenBy(x => x.Usage.Mandatory ? 0 : 1).ToList();
            return new XElement(Command + "syntaxItem",
                new XElement(Maml + "name", name),
                inSet.Select(x => ParameterElement(x.Parameter, x.Usage, inSyntax: true)));
        });

        return new XElement(Command + "command",
            new XAttribute(XNamespace.Xmlns + "maml", Maml), new XAttribute(XNamespace.Xmlns + "command", Command), new XAttribute(XNamespace.Xmlns + "dev", Dev),
            new XElement(Command + "details",
                new XElement(Command + "name", name),
                new XElement(Command + "verb", verb),
                new XElement(Command + "noun", noun),
                Description(typeDoc.Synopsis)),
            Description(typeDoc.Description),
            new XElement(Command + "syntax", syntax),
            new XElement(Command + "parameters", parameters.Select(p => ParameterElement(p, p.Sets.Values.OrderByDescending(u => u.Mandatory).First(), inSyntax: false))),
            new XElement(Command + "inputTypes"),
            new XElement(Command + "returnValues", OutputTypes(type).Select(t =>
                new XElement(Command + "returnValue", new XElement(Dev + "type", new XElement(Maml + "name", t))))),
            typeDoc.Notes.Count > 0 ? new XElement(Maml + "alertSet", new XElement(Maml + "alert", Paragraphs(typeDoc.Notes))) : null,
            new XElement(Command + "examples", typeDoc.Examples.Select((e, i) =>
                new XElement(Command + "example",
                    new XElement(Maml + "title", $"-------------------------- Example {i + 1} --------------------------"),
                    new XElement(Dev + "code", e.Code),
                    new XElement(Dev + "remarks", Paragraphs([e.Remarks]))))),
            new XElement(Command + "relatedLinks", typeDoc.Links.Select(l =>
                new XElement(Maml + "navigationLink", new XElement(Maml + "linkText", "Online documentation:"), new XElement(Maml + "uri", l)))));
    }

    private static XElement ParameterElement(ParameterDoc p, Usage usage, bool inSyntax)
    {
        var element = new XElement(Command + "parameter",
            new XAttribute("required", usage.Mandatory ? "true" : "false"),
            new XAttribute("variableLength", p.IsArray ? "true" : "false"),
            new XAttribute("globbing", "false"),
            new XAttribute("pipelineInput", usage.Pipeline),
            new XAttribute("position", usage.Position?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "named"),
            new XAttribute("aliases", p.Aliases.Count == 0 ? "none" : string.Join(", ", p.Aliases)),
            new XElement(Maml + "name", p.Name),
            Description([p.Description, p.Range is { } range ? $"Valid range: {range}." : null]));
        if (p.ValidValues.Count > 0 && inSyntax)
            element.Add(new XElement(Command + "parameterValueGroup", p.ValidValues.Select(v =>
                new XElement(Command + "parameterValue", new XAttribute("required", "false"), new XAttribute("variableLength", "false"), v))));
        else if (!p.IsSwitch || !inSyntax)
            element.Add(new XElement(Command + "parameterValue", new XAttribute("required", p.IsSwitch ? "false" : "true"), new XAttribute("variableLength", p.IsArray ? "true" : "false"), p.TypeName));
        element.Add(new XElement(Dev + "type", new XElement(Maml + "name", p.TypeName)));
        return element;
    }

    private sealed record Usage(bool Mandatory, int? Position, string Pipeline);

    /// <summary>One cmdlet as Get-Help shows it.</summary>
    /// <param name="Sets">Its parameter sets, the default first; none when it has just one.</param>
    public sealed record CmdletDoc(string Name, string Synopsis, IReadOnlyList<string> Description, IReadOnlyList<string> Sets,
        IReadOnlyList<CmdletParameterDoc> Parameters, IReadOnlyList<string> Links, bool ShouldProcess);

    /// <param name="Mandatory">By parameter set (<c>*</c>: every set): whether it is mandatory there.</param>
    public sealed record CmdletParameterDoc(string Name, string Type, string? Description, IReadOnlyList<string> ValidValues, IReadOnlyDictionary<string, bool> Mandatory);

    private sealed record ParameterDoc(string Name, string TypeName, bool IsSwitch, bool IsArray, string? Description, IReadOnlyList<string> Aliases,
        IReadOnlyList<string> ValidValues, string? Range, Dictionary<string, Usage> Sets);

    private static List<ParameterDoc> Parameters(Type type, XmlDocs docs)
    {
        var result = new List<ParameterDoc>();
        // A property hiding an inherited one of the same name wins, as it does for PowerShell.
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .GroupBy(p => p.Name).Select(g => g.OrderByDescending(p => Depth(p.DeclaringType!)).First()))
        {
            var parameterAttributes = property.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.Management.Automation.ParameterAttribute").ToList();
            if (parameterAttributes.Count == 0) continue;

            var sets = new Dictionary<string, Usage>();
            foreach (var a in parameterAttributes)
            {
                var pipeline = Named<bool>(a, "ValueFromPipeline") ? "True (ByValue)" : Named<bool>(a, "ValueFromPipelineByPropertyName") ? "True (ByPropertyName)" : "False";
                var position = Named<int?>(a, "Position") is { } pos && pos >= 0 ? pos : (int?)null;
                sets[Named<string>(a, "ParameterSetName") ?? AllSets] = new Usage(Named<bool>(a, "Mandatory"), position, pipeline);
            }

            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var isSwitch = propertyType.FullName == "System.Management.Automation.SwitchParameter";
            var aliases = property.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.Management.Automation.AliasAttribute")
                .SelectMany(a => Strings(a.ConstructorArguments)).ToList();
            var validValues = property.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.Management.Automation.ValidateSetAttribute")
                .SelectMany(a => Strings(a.ConstructorArguments)).ToList();
            var range = property.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "System.Management.Automation.ValidateRangeAttribute") is { } r && r.ConstructorArguments.Count == 2
                ? $"{r.ConstructorArguments[0].Value} to {r.ConstructorArguments[1].Value}"
                : null;
            if (validValues.Count == 0 && propertyType.IsEnum) validValues = propertyType.GetEnumNames().ToList();

            result.Add(new ParameterDoc(property.Name, TypeName(propertyType), isSwitch, propertyType.IsArray, docs.ForProperty(property), aliases, validValues, range, sets));
        }
        return result.OrderBy(p => p.Sets.Values.Min(u => u.Position ?? int.MaxValue)).ThenBy(p => p.Sets.Values.Any(u => u.Mandatory) ? 0 : 1).ToList();
    }

    private static IEnumerable<string> OutputTypes(Type type) =>
        type.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.Management.Automation.OutputTypeAttribute")
            .SelectMany(a => a.ConstructorArguments)
            .SelectMany(arg => arg.Value is IEnumerable<CustomAttributeTypedArgument> items ? items.Select(i => i.Value) : [arg.Value])
            .Select(v => v switch { Type t => t.FullName ?? t.Name, string s => s, _ => null })
            .Where(n => n is not null)!;

    private static string TypeName(Type type)
    {
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[]";
        return type.FullName switch
        {
            "System.Management.Automation.SwitchParameter" => "SwitchParameter",
            "System.Management.Automation.PSCredential" => "PSCredential",
            "System.Security.SecureString" => "SecureString",
            "System.Collections.Hashtable" => "Hashtable",
            _ => type.Name,
        };
    }

    private static int Depth(Type type)
    {
        var depth = 0;
        for (var t = type; t is not null; t = t.BaseType) depth++;
        return depth;
    }

    private static CustomAttributeData? Attribute(Type type, string fullName) =>
        type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == fullName);

    private static T? Named<T>(CustomAttributeData attribute, string name)
    {
        // A loop, not FirstOrDefault: a default CustomAttributeNamedArgument throws on MemberName.
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.MemberName == name) return argument.TypedValue.Value is T value ? value : default;
        }
        return default;
    }

    private static IEnumerable<string> Strings(IEnumerable<CustomAttributeTypedArgument> arguments) =>
        arguments.SelectMany(a => a.Value is IEnumerable<CustomAttributeTypedArgument> items ? items.Select(i => i.Value as string) : [a.Value as string])
            .Where(s => !string.IsNullOrEmpty(s))!;

    private static XElement Description(IEnumerable<string?> paragraphs) => new(Maml + "description", Paragraphs(paragraphs));

    private static IEnumerable<XElement> Paragraphs(IEnumerable<string?> paragraphs) =>
        paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new XElement(Maml + "para", p));

    /// <summary>System.Management.Automation to read the cmdlet attributes with: PowerShellStandard's reference assembly, or PowerShell's own.</summary>
    private static string FindPowerShellReference()
    {
        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var candidates = new[]
        {
            Path.Combine(packages, "powershellstandard.library", "5.1.1", "lib", "netstandard2.0", "System.Management.Automation.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "System.Management.Automation.dll"),
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("System.Management.Automation not found (restore PowerShellStandard.Library 5.1.1, or install PowerShell 7).");
    }

    /// <summary>Doc comment text for types and properties, from every XML doc file in the given folders.</summary>
    private sealed partial class XmlDocs
    {
        private readonly Dictionary<string, XElement> _members = new(StringComparer.Ordinal);

        public static XmlDocs Load(IEnumerable<string> directories)
        {
            var docs = new XmlDocs();
            foreach (var file in directories.SelectMany(d => Directory.GetFiles(d, "*.xml")))
            {
                XDocument xml;
                try { xml = XDocument.Load(file); }
                catch (System.Xml.XmlException) { continue; }
                if (xml.Root?.Name != "doc") continue;
                foreach (var member in xml.Root.Element("members")?.Elements("member") ?? [])
                {
                    if (member.Attribute("name")?.Value is { } id) docs._members.TryAdd(id, member);
                }
            }
            return docs;
        }

        public sealed record TypeDoc(IReadOnlyList<string> Synopsis, IReadOnlyList<string> Description, IReadOnlyList<string> Notes,
            IReadOnlyList<(string Code, string? Remarks)> Examples, IReadOnlyList<string> Links);

        public TypeDoc ForType(Type type)
        {
            var member = _members.GetValueOrDefault("T:" + Id(type));
            if (member is null) return new TypeDoc([], [], [], [], []);
            var summary = member.Element("summary");
            var synopsis = Typed(summary, "synopsis");
            var description = Typed(summary, "description");
            if (synopsis.Count == 0 && summary is not null)
            {
                var text = Text(summary);
                synopsis = [FirstSentence(text)];
                if (description.Count == 0) description = [text];
            }
            var examples = member.Elements("example").Select(e =>
                (Code: Text(e.Element("code")), Remarks: (string?)string.Join(" ", e.Elements().Where(x => x.Name != "code").Select(Text)).Trim()))
                .Where(e => e.Code.Length > 0).ToList();
            var notes = member.Elements("remarks").Select(Text).Where(t => t.Length > 0).ToList();
            var links = member.Elements("seealso").Select(s => s.Attribute("href")?.Value).Where(h => !string.IsNullOrEmpty(h)).ToList();
            return new TypeDoc(synopsis, description, notes, examples, links!);
        }

        public string? ForProperty(PropertyInfo property)
        {
            var member = _members.GetValueOrDefault("P:" + Id(property.DeclaringType!) + "." + property.Name);
            // <inheritdoc cref="EngineConfig.NextLinkPath"/>: the referenced member's text (the compiler leaves it unexpanded).
            if (member?.Element("summary") is null && member?.Element("inheritdoc")?.Attribute("cref")?.Value is { } cref)
                member = _members.GetValueOrDefault(cref);
            var summary = member?.Element("summary");
            if (summary is null) return null;
            var typed = Typed(summary, "description");
            return typed.Count > 0 ? string.Join(" ", typed) : Text(summary);
        }

        private static List<string> Typed(XElement? summary, string kind) =>
            summary?.Elements("para").Where(p => p.Attribute("type")?.Value == kind).Select(Text).Where(t => t.Length > 0).ToList() ?? [];

        /// <summary>An element's text with <c>see</c> references as their names and whitespace collapsed.</summary>
        private static string Text(XElement? element)
        {
            if (element is null) return "";
            var copy = new XElement(element);
            foreach (var see in copy.Descendants().Where(d => d.Name == "see" || d.Name == "paramref" || d.Name == "typeparamref").ToList())
            {
                var reference = see.Attribute("cref")?.Value ?? see.Attribute("name")?.Value ?? see.Attribute("langword")?.Value ?? "";
                see.ReplaceWith(see.Value.Length > 0 ? see.Value : reference[(reference.LastIndexOf('.') + 1)..]);
            }
            return WhitespaceRegex().Replace(copy.Value, " ").Trim();
        }

        private static string FirstSentence(string text)
        {
            var end = text.IndexOf(". ", StringComparison.Ordinal);
            return end < 0 ? text : text[..(end + 1)];
        }

        private static string Id(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespaceRegex();
    }
}
