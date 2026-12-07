using System.Collections;
using System.Text;
using System.Text.Json;
using System.Web;
using FosRest.CompareModules;

// FosRest.CompareModules --old-engine <FosRest.Engine.psd1> --old-modules <dir> --new-modules <dir> --engines Graph[,Azure]
//                        [--report out.md] [--details out.tsv]
// A JSON-RPC engine (FortiManager): --jsonrpc true. The old modules sign in with a session key of their own, the new ones
// with their engine's JSON-RPC sign-in, and commands are paired by the requests they send (see JsonRpcCompare).
var opts = Options.Parse(args);
var oldEngine = Path.GetFullPath(opts.Required("old-engine"));
var oldModulesDir = Path.GetFullPath(opts.Required("old-modules"));
var newModulesDir = Path.GetFullPath(opts.Required("new-modules"));
var engines = opts.Required("engines").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

var oldManifests = Directory.GetFiles(oldModulesDir, "*.psd1", SearchOption.AllDirectories)
    .Where(p => !p.Contains(".bundle", StringComparison.OrdinalIgnoreCase)).Order().ToList();
var newManifests = Directory.GetDirectories(newModulesDir).Where(d => Path.GetFileName(d) != "FosRest.Engine")
    .Select(d => Path.Combine(d, Path.GetFileName(d) + ".psd1")).Where(File.Exists).Order().ToList();
var moduleNames = oldManifests.Concat(newManifests).Select(p => Path.GetFileNameWithoutExtension(p)!).Distinct().ToList();

await using var recorder = await Recorder.StartAsync();
string Quote(string s) => "'" + s.Replace("'", "''") + "'";

var jsonRpc = string.Equals(opts.Get("jsonrpc"), "true", StringComparison.OrdinalIgnoreCase);
if (jsonRpc)
{
    // The old engine knew nothing of JSON-RPC: its cmdlets put the session key in the envelope themselves.
    var rpcOld = new StringBuilder($"Import-Module {Quote(oldEngine)}\n");
    foreach (var e in engines)
        rpcOld.AppendLine($"Register-FosRestEngine -Name {e} -BaseUrl {Quote(recorder.BaseUrl)} -ApiVersionMode None -AuthScheme ApiKey -SuppressAuthHeader; Connect-FosRestSession -Engine {e} -AuthScheme ApiKey -ApiKey 'test-key'");
    foreach (var m in oldManifests) rpcOld.AppendLine($"Import-Module {Quote(m)}");
    var rpcNew = new StringBuilder($"Import-Module {Quote(Path.Combine(newModulesDir, "FosRest.Engine", "FosRest.Engine.psd1"))}\n");
    foreach (var m in newManifests) rpcNew.AppendLine($"Import-Module {Quote(m)}");
    foreach (var e in engines)
    {
        rpcNew.AppendLine($"$c = (Get-FosRestEngineConfig -Engine {e}).ToJson() | ConvertFrom-Json; $c.baseUrl = {Quote(recorder.BaseUrl)}");
        rpcNew.AppendLine("Register-FosRestEngine -Config ([FosRest.Engine.EngineConfig]::FromJson(($c | ConvertTo-Json -Depth 5)))");
        rpcNew.AppendLine($"Connect-FosRestSession -Engine {e} -AuthScheme JsonRpcLogin -Credential ([pscredential]::new('test', (ConvertTo-SecureString 'not-a-password' -AsPlainText -Force)))");
    }
    recorder.JsonRpc = true;
    recorder.Response = (200, null);
    using var rpcOldSide = new Side("old", rpcOld.ToString());
    using var rpcNewSide = new Side("new", rpcNew.ToString());
    return JsonRpcCompare.Run(recorder, rpcOldSide, rpcNewSide, rpcOldSide.Commands(moduleNames), rpcNewSide.Commands(moduleNames),
        opts.Get("title"), opts.Get("report"), opts.Get("details"));
}

// The old engine's registry hands back its hashtable itself, so changing BaseUrl on it re-points the engine.
var oldSetup = new StringBuilder($"Import-Module {Quote(oldEngine)}\n");
foreach (var e in engines)
    oldSetup.AppendLine($"(Get-FosRestEngineConfig -Engine {e}).BaseUrl = {Quote(recorder.BaseUrl)}; Connect-FosRestSession -Engine {e} -AuthScheme ApiKey -ApiKey 'test-key'");
foreach (var m in oldManifests) oldSetup.AppendLine($"Import-Module {Quote(m)}");

var newSetup = new StringBuilder($"Import-Module {Quote(Path.Combine(newModulesDir, "FosRest.Engine", "FosRest.Engine.psd1"))}\n");
foreach (var m in newManifests) newSetup.AppendLine($"Import-Module {Quote(m)}");
foreach (var e in engines)
{
    newSetup.AppendLine($"$c = (Get-FosRestEngineConfig -Engine {e}).ToJson() | ConvertFrom-Json; $c.baseUrl = {Quote(recorder.BaseUrl)}");
    newSetup.AppendLine("Register-FosRestEngine -Config ([FosRest.Engine.EngineConfig]::FromJson(($c | ConvertTo-Json -Depth 5)))");
    newSetup.AppendLine($"Connect-FosRestSession -Engine {e} -AuthScheme ApiKey -ApiKey 'test-key'");
}

using var oldSide = new Side("old", oldSetup.ToString());
using var newSide = new Side("new", newSetup.ToString());

var diffs = new List<(string Category, string Subject, string Detail)>();
void Diff(string category, string subject, string detail = "") { diffs.Add((category, subject, detail)); }

// --- Surface: every command's parameter sets and parameters.
var oldCommands = oldSide.Commands(moduleNames).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
var newCommands = newSide.Commands(moduleNames).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
foreach (var name in oldCommands.Keys.Except(newCommands.Keys, StringComparer.OrdinalIgnoreCase).Order()) Diff("command only in old", name);
foreach (var name in newCommands.Keys.Except(oldCommands.Keys, StringComparer.OrdinalIgnoreCase).Order()) Diff("command only in new", name);

var shared = oldCommands.Keys.Intersect(newCommands.Keys, StringComparer.OrdinalIgnoreCase).Order().ToList();
var surfaceIdentical = 0;
foreach (var name in shared)
{
    var (o, n) = (oldCommands[name], newCommands[name]);
    var before = diffs.Count;
    var kind = Verb(name) is "Connect" or "Disconnect" or "Invoke" ? "engine cmdlet: " : "";
    if (!o.Sets.Keys.Order().SequenceEqual(n.Sets.Keys.Order(), StringComparer.OrdinalIgnoreCase))
        Diff(kind + "parameter sets differ", name, $"old {string.Join(",", o.Sets.Keys)} / new {string.Join(",", n.Sets.Keys)}");
    else if (o.Sets.Count > 1 && !string.Equals(o.DefaultSet, n.DefaultSet, StringComparison.OrdinalIgnoreCase))
        Diff(kind + "default parameter set differs", name, $"old {o.DefaultSet} / new {n.DefaultSet}");

    foreach (var set in o.Sets.Keys.Intersect(n.Sets.Keys, StringComparer.OrdinalIgnoreCase))
    {
        var op = o.Sets[set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var np = n.Sets[set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in op.Keys.Except(np.Keys, StringComparer.OrdinalIgnoreCase)) Diff(kind + "parameter only in old", $"{name} [{set}]", p);
        foreach (var p in np.Keys.Except(op.Keys, StringComparer.OrdinalIgnoreCase)) Diff(kind + "parameter only in new", $"{name} [{set}]", p);
        foreach (var p in op.Keys.Intersect(np.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var (a, b) = (op[p], np[p]);
            if (a.Type != b.Type) Diff($"{kind}parameter type {a.Type} -> {b.Type}", $"{name} [{set}]", p);
            if (a.Mandatory != b.Mandatory) Diff(kind + "parameter mandatory differs", $"{name} [{set}]", $"{p}: old {a.Mandatory} / new {b.Mandatory}");
            if (a.Validation != b.Validation) Diff(kind + "parameter validation differs", $"{name} [{set}]", $"{p}: old '{a.Validation}' / new '{b.Validation}'");
        }
    }
    if (diffs.Count == before) surfaceIdentical++;
}

// --- Requests: call every resource cmdlet both sides, with the same arguments, and compare what reached the server.
static string Verb(string qualifiedName) => qualifiedName.Split('\\')[^1].Split('-')[0];
var resourceCommands = shared.Where(n => Verb(n) is "Get" or "New" or "Set" or "Remove").ToList();
int calls = 0, callsIdentical = 0, errorCalls = 0, errorCallsIdentical = 0, skippedParameters = 0, newOnlyChecked = 0, newOnlyPassed = 0;
var skippedTypes = new Dictionary<string, int>();

foreach (var name in resourceCommands)
{
    var verb = Verb(name);
    var (o, n) = (oldCommands[name], newCommands[name]);
    foreach (var set in o.Sets.Keys.Intersect(n.Sets.Keys, StringComparer.OrdinalIgnoreCase))
    {
        var op = o.Sets[set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var np = n.Sets[set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var arguments = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var p in op.Keys.Intersect(np.Keys, StringComparer.OrdinalIgnoreCase))
        {
            if (p.Equals("APIVersion", StringComparison.OrdinalIgnoreCase)) continue;
            var value = SampleValue(p, op[p].Type, np[p].Type);
            if (value is null)
            {
                skippedParameters++;
                var key = $"{op[p].Type} -> {np[p].Type}";
                skippedTypes[key] = skippedTypes.GetValueOrDefault(key) + 1;
                continue;
            }
            arguments[p] = value;
        }

        var isList = verb == "Get" && !set.Equals("Get", StringComparison.OrdinalIgnoreCase);
        recorder.Response = verb switch
        {
            "Get" when isList => (200, """{"value":[{"id":"a","n":1},{"id":"b","n":2}]}"""),
            "Get" => (200, """{"id":"x","name":"single"}"""),
            "Remove" => (204, null),
            _ => (200, """{"id":"created","ok":true}"""),
        };

        var subject = $"{name} [{set}]";
        var a = oldSide.Invoke(recorder, name, arguments);
        var b = newSide.Invoke(recorder, name, arguments);
        calls++;
        var before = diffs.Count;
        CompareCalls(subject, a, b);
        if (diffs.Count == before) callsIdentical++;

        // The same call against a failing API: a warning or an error, and what reaches the output, must match too.
        recorder.Response = (400, """{"error":{"code":"BadRequest","message":"Nope"},"errors":[{"code":1,"message":"Nope"}],"description":"Nope"}""");
        var ea = oldSide.Invoke(recorder, name, arguments);
        var eb = newSide.Invoke(recorder, name, arguments);
        errorCalls++;
        var beforeErrors = diffs.Count;
        CompareCalls(subject + " (400)", ea, eb);
        if (diffs.Count == beforeErrors) errorCallsIdentical++;

        // The parameters no shared value fits: call the new side alone with a value of its own type, and check each
        // lands in the body as the JSON its type promises.
        var newOnly = np.Keys.Where(p => !arguments.ContainsKey(p) && !p.Equals("APIVersion", StringComparison.OrdinalIgnoreCase)
            && np[p].Type is "Hashtable" or "Object[]" && op.ContainsKey(p)).ToList();
        if (verb is "New" or "Set" && newOnly.Count > 0)
        {
            recorder.Response = (200, """{"id":"created","ok":true}""");
            var full = new Hashtable(arguments, StringComparer.OrdinalIgnoreCase);
            foreach (var p in newOnly) full[p] = np[p].Type == "Hashtable" ? new Hashtable { ["k"] = "v", ["n"] = 1 } : new object[] { "a", 2 };
            var c = newSide.Invoke(recorder, name, full);
            newOnlyChecked += newOnly.Count;
            if (c.Error is not null || c.Requests.Count != 1) { Diff("new-only check: call failed", subject, c.Error ?? $"{c.Requests.Count} requests"); continue; }
            var body = JsonDocument.Parse(c.Requests[0].Body).RootElement;
            foreach (var p in newOnly)
            {
                var field = body.EnumerateObject().FirstOrDefault(f => f.Name.Equals(p, StringComparison.OrdinalIgnoreCase)
                    || f.Name.Replace("@", "").Replace(".", "").Equals(p, StringComparison.OrdinalIgnoreCase));
                var expected = np[p].Type == "Hashtable" ? """{"k":"v","n":1}""" : """["a",2]""";
                if (field.Value.ValueKind == JsonValueKind.Undefined) Diff("new-only check: field missing from body", subject, p);
                // Hashtable keys come out in no fixed order, so compare as JSON, not as text.
                else if (!JsonEqual(field.Value, JsonDocument.Parse(expected).RootElement)) Diff("new-only check: field has wrong JSON", subject, $"{p}: {field.Value.GetRawText()}");
                else newOnlyPassed++;
            }
        }
    }
}

void CompareCalls(string subject, CallResult a, CallResult b)
{
    if ((a.Error is null) != (b.Error is null)) Diff("call: error on one side only", subject, $"old: {a.Error} / new: {b.Error}");
    if (a.Requests.Count != b.Requests.Count) { Diff("call: request count differs", subject, $"old {a.Requests.Count} / new {b.Requests.Count}"); return; }
    for (var i = 0; i < a.Requests.Count; i++)
    {
        var (x, y) = (a.Requests[i], b.Requests[i]);
        if (x.Method != y.Method) Diff("request: method differs", subject, $"old {x.Method} / new {y.Method}");
        var (xp, xq) = Split(x.RawTarget);
        var (yp, yq) = Split(y.RawTarget);
        if (xp != yp) Diff("request: path differs", subject, $"old {xp} / new {yp}");
        if (!xq.SequenceEqual(yq))
            Diff(xq.Order().SequenceEqual(yq.Order()) ? "request: query order differs" : "request: query differs", subject, $"old ?{string.Join("&", xq)} / new ?{string.Join("&", yq)}");
        if (x.Authorization != y.Authorization) Diff("request: Authorization differs", subject, $"old {x.Authorization} / new {y.Authorization}");
        if (x.ConsistencyLevel != y.ConsistencyLevel) Diff("request: ConsistencyLevel differs", subject, $"old {x.ConsistencyLevel} / new {y.ConsistencyLevel}");
        if (MediaType(x.ContentType) != MediaType(y.ContentType)) Diff("request: content type differs", subject, $"old {x.ContentType} / new {y.ContentType}");
        CompareBodies(subject, x.Body, y.Body);
    }
    if (Normalize(a.Output) != Normalize(b.Output)) Diff("call: output differs", subject, $"old {Truncate(a.Output)} / new {Truncate(b.Output)}");
    if (a.Warnings.Count != b.Warnings.Count) Diff("call: warning count differs", subject, $"old [{string.Join(" | ", a.Warnings)}] / new [{string.Join(" | ", b.Warnings)}]");
    else if (!a.Warnings.SequenceEqual(b.Warnings)) Diff("call: warning text differs", subject, $"old [{string.Join(" | ", a.Warnings)}] / new [{string.Join(" | ", b.Warnings)}]");
    if (a.Error is not null && b.Error is not null && a.Error != b.Error) Diff("call: error text differs", subject, $"old [{a.Error}] / new [{b.Error}]");
}

void CompareBodies(string subject, string a, string b)
{
    if (string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b)) return;
    JsonElement x, y;
    try { x = JsonDocument.Parse(a).RootElement; y = JsonDocument.Parse(b).RootElement; }
    catch (JsonException) { if (a != b) Diff("request: body differs (not JSON)", subject, $"old {Truncate(a)} / new {Truncate(b)}"); return; }
    if (x.ValueKind != JsonValueKind.Object || y.ValueKind != JsonValueKind.Object)
    {
        if (x.GetRawText() != y.GetRawText()) Diff("request: body differs", subject, $"old {Truncate(a)} / new {Truncate(b)}");
        return;
    }
    var xs = x.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
    var ys = y.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
    foreach (var k in xs.Keys.Except(ys.Keys)) Diff("request: body field only in old", subject, k);
    foreach (var k in ys.Keys.Except(xs.Keys)) Diff("request: body field only in new", subject, k);
    foreach (var k in xs.Keys.Intersect(ys.Keys))
    {
        var (vx, vy) = (xs[k], ys[k]);
        if (JsonEqual(vx, vy)) continue;
        Diff(vx.ValueKind == vy.ValueKind ? "request: body value differs" : $"request: body value {vx.ValueKind} -> {vy.ValueKind}", subject, $"{k}: old {Truncate(vx.GetRawText())} / new {Truncate(vy.GetRawText())}");
    }
}

static bool JsonEqual(JsonElement a, JsonElement b)
{
    if (a.ValueKind != b.ValueKind) return false;
    switch (a.ValueKind)
    {
        case JsonValueKind.Object:
            var ap = a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            var bp = b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            return ap.Count == bp.Count && ap.All(kv => bp.TryGetValue(kv.Key, out var v) && JsonEqual(kv.Value, v));
        case JsonValueKind.Array:
            return a.GetArrayLength() == b.GetArrayLength() && a.EnumerateArray().Zip(b.EnumerateArray()).All(t => JsonEqual(t.First, t.Second));
        case JsonValueKind.Number:
            return a.GetDecimal() == b.GetDecimal();
        default:
            return a.GetRawText() == b.GetRawText();
    }
}

static object? SampleValue(string name, string oldType, string newType)
{
    var numeric = new[] { "Int32", "Int64", "Decimal" };
    return (oldType, newType) switch
    {
        ("String", "String") => (object)$"v-{name}",
        ("String", _) when numeric.Contains(newType) => 7,
        (_, "String") when numeric.Contains(oldType) => 7,
        ("Boolean", "Boolean") => true,
        _ when oldType == newType && numeric.Contains(oldType) => oldType == "Decimal" ? 1.5m : 7,
        ("Hashtable", "Hashtable") => new Hashtable { ["k"] = "v", ["n"] = 1 },
        ("Object[]", "Object[]") => new object[] { "a", "b" },
        ("String[]", "String[]") => name switch { "Select" => new[] { "id", "name" }, "Expand" => new[] { "owner" }, _ => new[] { "a" } },
        _ => null,
    } is { } v ? (name switch { "Filter" => "name eq 'x'", "OrderBy" => "name", "PageSize" => 5, _ => v }) : null;
}

static (string Path, List<string> Query) Split(string rawTarget)
{
    var q = rawTarget.IndexOf('?');
    var path = HttpUtility.UrlDecode(q < 0 ? rawTarget : rawTarget[..q]);
    var query = q < 0 ? [] : rawTarget[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(s => HttpUtility.UrlDecode(s)).ToList();
    return (path, query);
}

static string? MediaType(string? contentType) => contentType?.Split(';')[0].Trim().ToLowerInvariant();
static string Normalize(string json) { try { return JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement); } catch (JsonException) { return json; } }
static string Truncate(string s) => s.Length > 160 ? s[..160] + "..." : s;

// --- Report.
var report = new StringBuilder();
report.AppendLine($"## {opts.Get("title") ?? "Modules: " + string.Join(", ", engines)}").AppendLine();
report.AppendLine($"Commands: old {oldCommands.Count}, new {newCommands.Count}, in both {shared.Count}, identical parameters {surfaceIdentical}.  ");
report.AppendLine($"Calls compared: {calls} (each resource cmdlet, each parameter set), identical {callsIdentical}; against a failing API (400): {errorCalls}, identical {errorCallsIdentical}.  ");
report.AppendLine($"Parameters left out of calls because no one value binds to both types: {skippedParameters}" +
    (skippedTypes.Count > 0 ? $" ({string.Join(", ", skippedTypes.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}: {kv.Value}"))})." : "."));
report.AppendLine($"Of those, {newOnlyChecked} were then passed to the new cmdlets alone with a value of their own type; {newOnlyPassed} reached the body as that JSON.  ");
report.AppendLine();
if (diffs.Count == 0) report.AppendLine("No differences.");
else
{
    report.AppendLine("| Difference | Count | Examples |").AppendLine("|---|---|---|");
    foreach (var g in diffs.GroupBy(d => d.Category).OrderByDescending(g => g.Count()))
        report.AppendLine($"| {g.Key} | {g.Count()} | {string.Join("; ", g.Take(3).Select(d => $"`{d.Subject}` {d.Detail}".Replace("|", "\\|")))} |");
}
Console.WriteLine(report);
if (opts.Get("report") is { } reportPath) File.WriteAllText(reportPath, report.ToString());
if (opts.Get("details") is { } detailsPath) File.WriteAllLines(detailsPath, diffs.Select(d => $"{d.Category}\t{d.Subject}\t{d.Detail}"));
return 0;

internal sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i + 1 < args.Length; i += 2) o._values[args[i].TrimStart('-')] = args[i + 1];
        return o;
    }
    public string? Get(string name) => _values.GetValueOrDefault(name);
    public string Required(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");
}
