using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.CompareModules;

/// <summary>
/// Two JSON-RPC modules (FortiManager), compared by the requests their cmdlets send rather than by name: the generators
/// name things differently, so each command is called with every mandatory string as <c>x</c> (and, for the old
/// generator's -Scope, once per scope), and commands sending the same method to the same URL are paired. Each pair is then
/// called again with the parameters both have, and their envelopes, output and errors compared.
/// </summary>
internal static class JsonRpcCompare
{
    private sealed record Probe(string Command, string Set, Hashtable Arguments, string Method, string Url, string Scope);

    public static int Run(Recorder recorder, Side oldSide, Side newSide, IReadOnlyList<CommandShape> oldCommands, IReadOnlyList<CommandShape> newCommands,
        string? title, string? reportPath, string? detailsPath)
    {
        recorder.JsonRpc = true;
        var diffs = new List<(string Category, string Subject, string Detail)>();
        void Diff(string category, string subject, string detail = "") => diffs.Add((category, subject, detail));

        foreach (var (command, reason) in oldSide.Unusable) Diff("command unusable in old", command, reason);
        foreach (var (command, reason) in newSide.Unusable) Diff("command unusable in new", command, reason);
        var oldProbes = Probes(recorder, oldSide, oldCommands, Diff);
        var newProbes = Probes(recorder, newSide, newCommands, Diff);
        var newByKey = newProbes.GroupBy(p => (p.Method, p.Url)).ToDictionary(g => g.Key, g => g.ToList());
        var oldKeys = oldProbes.Select(p => (p.Method, p.Url)).ToHashSet();

        int pairs = 0, identical = 0, errorIdentical = 0;
        var oldOnly = oldProbes.Where(p => !newByKey.ContainsKey((p.Method, p.Url))).ToList();
        var newOnly = newProbes.Where(p => !oldKeys.Contains((p.Method, p.Url))).ToList();
        foreach (var p in oldOnly) Diff("request only old sends", $"{p.Method} {p.Url}", $"{p.Command} [{p.Set}]");
        foreach (var p in newOnly) Diff("request only new sends", $"{p.Method} {p.Url}", $"{p.Command} [{p.Set}]");

        var oldShapes = oldCommands.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var newShapes = newCommands.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var o in oldProbes)
        {
            if (!newByKey.TryGetValue((o.Method, o.Url), out var matches)) continue;
            // Several new commands may send it (a Get's list and get-by-id sets are two probes, an optional -Adom left out and
            // given another two); the first giving the same parameters stands, else the first.
            var n = matches.FirstOrDefault(m => m.Arguments.Contains("Adom") == o.Arguments.Contains("Adom")) ?? matches[0];
            pairs++;
            var subject = $"{o.Method} {o.Url}: {o.Command} [{o.Set}] / {n.Command} [{n.Set}]";

            // The parameters both have beyond the probe's own, with the same value each side.
            var op = oldShapes[o.Command].Sets[o.Set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var np = newShapes[n.Command].Sets[n.Set].ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var a = new Hashtable(o.Arguments, StringComparer.OrdinalIgnoreCase);
            var b = new Hashtable(n.Arguments, StringComparer.OrdinalIgnoreCase);
            foreach (var name in op.Keys.Intersect(np.Keys, StringComparer.OrdinalIgnoreCase))
            {
                if (a.ContainsKey(name) || b.ContainsKey(name) || name is "Scope" or "Adom") continue;
                if (Sample(name, op[name].Type, np[name].Type) is not { } value) continue;
                a[name] = value;
                b[name] = value;
            }

            recorder.Response = (200, null);
            recorder.ListAnswer = o.Set.Equals("List", StringComparison.OrdinalIgnoreCase) || n.Set.Equals("List", StringComparison.OrdinalIgnoreCase);
            var x = oldSide.Invoke(recorder, o.Command, a);
            var y = newSide.Invoke(recorder, n.Command, b);
            var before = diffs.Count;
            Compare(subject, x, y, Diff);
            if (diffs.Count == before) identical++;

            recorder.RpcError = true;
            var ex = oldSide.Invoke(recorder, o.Command, a);
            var ey = newSide.Invoke(recorder, n.Command, b);
            recorder.RpcError = false;
            before = diffs.Count;
            Compare(subject + " (error status)", ex, ey, Diff);
            if (diffs.Count == before) errorIdentical++;
        }

        var report = new StringBuilder();
        report.AppendLine($"## {title ?? "JSON-RPC modules"}").AppendLine();
        report.AppendLine($"Commands: old {oldCommands.Count}, new {newCommands.Count}. Requests they send (method and URL, per parameter set and scope): " +
            $"old {oldProbes.Count} ({oldProbes.Select(p => (p.Method, p.Url)).Distinct().Count()} distinct), new {newProbes.Count} ({newProbes.Select(p => (p.Method, p.Url)).Distinct().Count()} distinct).  ");
        report.AppendLine($"Sent by both: {pairs} old calls paired with a new one; identical {identical}; against an error status, identical {errorIdentical}. " +
            $"Only old: {oldOnly.Count}, only new: {newOnly.Count}.  ");
        report.AppendLine();
        report.AppendLine("Methods only old sends: " + Counts(oldOnly) + "  ").AppendLine("Methods only new sends: " + Counts(newOnly) + "  ").AppendLine();
        if (diffs.Count == 0) report.AppendLine("No differences.");
        else
        {
            report.AppendLine("| Difference | Count | Examples |").AppendLine("|---|---|---|");
            foreach (var g in diffs.GroupBy(d => d.Category).OrderByDescending(g => g.Count()))
                report.AppendLine($"| {g.Key} | {g.Count()} | {string.Join("; ", g.Take(3).Select(d => $"`{d.Subject}` {d.Detail}".Replace("|", "\\|")))} |");
        }
        Console.WriteLine(report);
        if (reportPath is not null) File.WriteAllText(reportPath, report.ToString());
        if (detailsPath is not null) File.WriteAllLines(detailsPath, diffs.Select(d => $"{d.Category}\t{d.Subject}\t{d.Detail}"));
        return 0;

        static string Counts(IEnumerable<Probe> probes) =>
            string.Join(", ", probes.GroupBy(p => p.Method).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"));
    }

    /// <summary>Every command's request, per parameter set (and scope): mandatory strings as <c>x</c>.</summary>
    private static List<Probe> Probes(Recorder recorder, Side side, IReadOnlyList<CommandShape> commands, Action<string, string, string> diff)
    {
        var probes = new List<Probe>();
        foreach (var command in commands)
        {
            var verb = command.Name.Split('\\')[^1].Split('-')[0];
            if (verb is "Connect" or "Disconnect" || command.Name.EndsWith("Request", StringComparison.Ordinal)) continue;
            foreach (var (set, parameters) in command.Sets)
            {
                // The old generator's -Scope Global|Adom, each; the new one's optional -Adom, left out and given.
                var scope = parameters.FirstOrDefault(p => p.Name == "Scope");
                string[] scopes = scope is not null ? scope.Validation.Replace("Set(", "").TrimEnd(')').Split(',')
                    : parameters.Any(p => p.Name == "Adom" && !p.Mandatory) ? ["", "Adom"] : [""];
                foreach (var s in scopes)
                {
                    var arguments = new Hashtable(StringComparer.OrdinalIgnoreCase);
                    var skip = false;
                    var unfilled = "";
                    foreach (var p in parameters.Where(p => p.Mandatory || (p.Name == "Adom" && s == "Adom")))
                    {
                        if (p.Name == "Scope") arguments[p.Name] = s;
                        else if (p.Type == "String") arguments[p.Name] = "x";
                        else if (p.Type is "Int32" or "Int64") arguments[p.Name] = 7;
                        else if (p.Type == "SwitchParameter") arguments[p.Name] = true;
                        else if (p.Type is "Double" or "Decimal") arguments[p.Name] = 7.0;
                        else if (p.Type is "Object" or "Object[]" or "String[]") arguments[p.Name] = new object[] { "x" };
                        else if (p.Type is "Int32[]" or "Int64[]") arguments[p.Name] = new object[] { 7 };
                        else if (p.Type is "Hashtable" or "IDictionary") arguments[p.Name] = new Hashtable { ["x"] = "x" };
                        else { skip = true; unfilled = $"-{p.Name} {p.Type}"; break; }
                    }
                    if (skip) { diff("probe: mandatory parameter of another type", command.Name, $"{set}: {unfilled}"); continue; }
                    recorder.Response = (200, null);
                    var call = side.Invoke(recorder, command.Name, arguments);
                    if (call.Requests.Count != 1) { diff($"probe ({side.Label}): {call.Requests.Count} requests", $"{command.Name} [{set}] {s}", call.Error ?? ""); continue; }
                    var envelope = JsonNode.Parse(call.Requests[0].Body);
                    var method = envelope?["method"]?.GetValue<string>() ?? "?";
                    var url = envelope?["params"]?[0]?["url"]?.GetValue<string>() ?? "?";
                    probes.Add(new Probe(command.Name, set, arguments, method, url, s));
                }
            }
        }
        return probes;
    }

    private static void Compare(string subject, CallResult a, CallResult b, Action<string, string, string> diff)
    {
        if ((a.Error is null) != (b.Error is null)) diff("call: error on one side only", subject, $"old: {a.Error} / new: {b.Error}");
        if (a.Requests.Count != b.Requests.Count) { diff("call: request count differs", subject, $"old {a.Requests.Count} / new {b.Requests.Count}"); return; }
        for (var i = 0; i < a.Requests.Count; i++)
        {
            var (x, y) = (a.Requests[i], b.Requests[i]);
            if (x.Method != y.Method || x.RawTarget != y.RawTarget) diff("request: HTTP request differs", subject, $"old {x.Method} {x.RawTarget} / new {y.Method} {y.RawTarget}");
            if (x.Authorization != y.Authorization) diff("request: Authorization differs", subject, $"old {x.Authorization} / new {y.Authorization}");
            var (ex, ey) = (JsonNode.Parse(x.Body) as JsonObject, JsonNode.Parse(y.Body) as JsonObject);
            if (ex is null || ey is null) { diff("request: envelope not JSON", subject, ""); continue; }
            Fields("envelope", ex, ey, ["params"]);
            if (ex["params"]?[0] is JsonObject px && ey["params"]?[0] is JsonObject py)
            {
                Fields("params", px, py, ["data"]);
                if (px["data"] is JsonObject dx && py["data"] is JsonObject dy) Fields("data", dx, dy, []);
                else if (!JsonNode.DeepEquals(px["data"], py["data"])) diff("params: data differs", subject, $"old {Truncate(px["data"])} / new {Truncate(py["data"])}");
            }
        }
        if (Normalize(a.Output) != Normalize(b.Output)) diff("call: output differs", subject, $"old {Truncate(a.Output)} / new {Truncate(b.Output)}");
        if (!a.Warnings.SequenceEqual(b.Warnings)) diff("call: warnings differ", subject, $"old [{string.Join(" | ", a.Warnings)}] / new [{string.Join(" | ", b.Warnings)}]");
        if (a.Error is not null && b.Error is not null && a.Error != b.Error) diff("call: error text differs", subject, $"old [{a.Error}] / new [{b.Error}]");

        void Fields(string where, JsonObject x, JsonObject y, string[] skip)
        {
            foreach (var k in x.Select(p => p.Key).Except(y.Select(p => p.Key)).Except(skip)) diff($"{where}: field only in old", subject, k);
            foreach (var k in y.Select(p => p.Key).Except(x.Select(p => p.Key)).Except(skip)) diff($"{where}: field only in new", subject, k);
            foreach (var (k, v) in x)
            {
                if (skip.Contains(k) || !y.TryGetPropertyValue(k, out var w) || JsonNode.DeepEquals(v, w)) continue;
                diff($"{where}: value differs", subject, $"{k}: old {Truncate(v)} / new {Truncate(w)}");
            }
        }
    }

    private static object? Sample(string name, string oldType, string newType) => (oldType, newType) switch
    {
        ("String", "String") => $"v-{name}",
        ("Int32" or "Int64", "Int32" or "Int64") => 7,
        ("Boolean", "Boolean") => true,
        ("Decimal", "Decimal") => 1.5m,
        ("Hashtable", "Hashtable") => new Hashtable { ["k"] = "v" },
        ("Object[]", "Object[]") or ("Object[]", "Object") => new object[] { "a", "b" },
        _ => null,
    };

    private static string Normalize(string json) { try { return JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement); } catch (JsonException) { return json; } }
    private static string Truncate(object? value) => (value?.ToString() ?? "null") is var s && s.Length > 160 ? s[..160] + "..." : value?.ToString() ?? "null";
}
