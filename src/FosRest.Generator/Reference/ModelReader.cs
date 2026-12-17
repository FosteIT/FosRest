using System.Reflection;
using System.Runtime.InteropServices;

namespace FosRest.Generator.Reference;

/// <summary>
/// A built client's typed models as .NET callers see them: each public class in a <c>*.Models</c> namespace, and each
/// of its public properties with its type. Read by reflection over metadata only, so nothing is loaded or run.
/// </summary>
public static class ModelReader
{
    /// <summary>
    /// The models of a module folder's client assembly (the DLL beside <c>&lt;Module&gt;.PowerShell.dll</c>), or null when it
    /// has none - a product without <c>models</c>.
    /// </summary>
    public static SortedDictionary<string, SurfaceModel>? ReadModule(string moduleDir, IEnumerable<string>? searchDirectories = null)
    {
        var clients = Directory.GetFiles(moduleDir, "*.dll")
            .Where(f => !f.EndsWith(".PowerShell.dll", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(f).StartsWith("FosRest.", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        SortedDictionary<string, SurfaceModel>? models = null;
        foreach (var client in clients)
        {
            var found = ReadAssembly(client, searchDirectories);
            if (found.Count == 0) continue;
            models ??= new(StringComparer.Ordinal);
            foreach (var (name, model) in found) models[name] = model;
        }
        return models;
    }

    /// <summary>Every public class in a namespace ending in <c>.Models</c>, by name, with its public properties' types.</summary>
    public static SortedDictionary<string, SurfaceModel> ReadAssembly(string assemblyPath, IEnumerable<string>? searchDirectories = null)
    {
        assemblyPath = Path.GetFullPath(assemblyPath);
        var references = new[] { Path.GetDirectoryName(assemblyPath)! }.Concat(searchDirectories ?? []).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.dll"))
            .Concat(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"))
            .GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Prepend(assemblyPath).Distinct(StringComparer.OrdinalIgnoreCase);
        using var context = new MetadataLoadContext(new PathAssemblyResolver(references));
        var assembly = context.LoadFromAssemblyPath(assemblyPath);

        var models = new SortedDictionary<string, SurfaceModel>(StringComparer.Ordinal);
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || !type.IsPublic || type.Namespace is not { } ns || !ns.EndsWith(".Models", StringComparison.Ordinal)) continue;
            var model = new SurfaceModel();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.GetMethod is { IsPublic: true }) model.Properties[property.Name] = TypeName(property.PropertyType);
            models[type.Name] = model;
        }
        return models;
    }

    /// <summary>C#'s short spelling: <c>String</c>, <c>Int32?</c>, <c>List&lt;Caller&gt;</c>, <c>Dictionary&lt;String, JsonElement&gt;</c>.</summary>
    internal static string TypeName(Type type)
    {
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[]";
        if (!type.IsGenericType) return type.Name;
        var arguments = type.GetGenericArguments().Select(TypeName).ToList();
        if (type.GetGenericTypeDefinition().FullName == "System.Nullable`1") return arguments[0] + "?";
        var name = type.Name[..type.Name.IndexOf('`')];
        return $"{name}<{string.Join(", ", arguments)}>";
    }
}
