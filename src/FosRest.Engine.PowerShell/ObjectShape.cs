using System.Collections.Concurrent;
using System.Reflection;

namespace FosRest.Engine.PowerShell;

/// <summary>
/// On a property of a generated module's object class: its name in the API's JSON, when that isn't the property's own
/// (<c>created_on</c> for <c>CreatedOn</c>), and for a map of objects, the class of its values.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class FosRestJsonAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>For a JSON object whose keys are data (a map): the class each value has. The keys stay as sent.</summary>
    public Type? MapOf { get; init; }
}

/// <summary>
/// A generated module's object class, read once: which JSON name each property answers to, and the class of the objects
/// nested in it. The classes describe what cmdlets write - PSCustomObjects with the class's property names and its type
/// name - so tab completion knows them; nothing ever makes one. <see cref="PSJson"/> renames with it, both ways.
/// </summary>
internal sealed class ObjectShape
{
    private static readonly ConcurrentDictionary<Type, ObjectShape> ByType = new();
    private static readonly ConcurrentDictionary<string, ObjectShape> ByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A property: its PowerShell name, the class of an object (or of each array item) in it, and of a map's values.</summary>
    internal sealed record Member(string Name, string JsonName, Type? Nested, Type? MapOf);

    private readonly Dictionary<string, Member> _byJson = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Member> _byJsonIgnoreCase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Member> _byName = new(StringComparer.OrdinalIgnoreCase);

    public Type Type { get; }
    public string TypeName => Type.FullName!;

    private ObjectShape(Type type)
    {
        Type = type;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var json = property.GetCustomAttribute<FosRestJsonAttribute>();
            var nested = property.PropertyType;
            while (nested.IsArray) nested = nested.GetElementType()!;
            var member = new Member(property.Name, json?.Name ?? property.Name, IsShape(nested, type) ? nested : null, json?.MapOf);
            _byJson.TryAdd(member.JsonName, member);
            _byJsonIgnoreCase.TryAdd(member.JsonName, member);
            _byName.TryAdd(member.Name, member);
        }
    }

    /// <summary>Another class of the same module: one more object to rename, not a value.</summary>
    private static bool IsShape(Type type, Type owner) => type.IsClass && type.Assembly == owner.Assembly && type != typeof(string);

    public static ObjectShape For(Type type) => ByType.GetOrAdd(type, t =>
    {
        var shape = new ObjectShape(t);
        ByName[shape.TypeName] = shape;
        return shape;
    });

    /// <summary>The member a JSON property is: its exact name first, then ignoring case, as the client's models read it.</summary>
    public Member? FromJson(string jsonName) =>
        _byJson.TryGetValue(jsonName, out var member) || _byJsonIgnoreCase.TryGetValue(jsonName, out member) ? member : null;

    /// <summary>The member a property (or hashtable key) is, by its name in any case; null for one the class doesn't know (sent as it is).</summary>
    public Member? FromName(string name) => _byName.TryGetValue(name, out var member) ? member : null;

    /// <summary>
    /// The shape an object was written as, by its type name. Only classes this process has written objects of are known;
    /// anything else - a hashtable, or what <c>Select-Object</c> makes, which has no type name but its own - is sent with
    /// the names it has.
    /// </summary>
    public static ObjectShape? Of(IEnumerable<string> typeNames)
    {
        foreach (var name in typeNames)
        {
            if (ByName.TryGetValue(name, out var shape)) return shape;
        }
        return null;
    }
}
