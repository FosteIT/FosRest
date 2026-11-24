namespace FosRest.Generator.Emit;

/// <summary>
/// The PowerShell module: binary cmdlets over the client, with the parameters, parameter sets and behaviour the
/// PowerShell generator's script templates had - Get in List/Get mode, New/Set taking each body property as a
/// parameter and sending only the bound ones, Remove writing $true or $false, and per-engine Connect, Disconnect
/// and Invoke-Request.
/// </summary>
internal static class CmdletEmitter
{
    public static string Resource(ModuleModel m, ResourceModel r)
    {
        var c = r.Config;
        var w = new CodeWriter();
        w.Line(CodeWriter.Header)
         .Line("using System.Management.Automation;").Line("using FosRest.Engine.PowerShell;").Line($"using {m.ClientNamespace};").Line()
         .Line($"namespace {m.PowerShellNamespace};");

        var defaultVersion = $"{r.OperationsClass}.DefaultApiVersion";
        string Client() => $"new {m.ClientClass}(base.FosRest, base.EngineHost).{r.OperationsProperty}";
        string PathArgs(IEnumerable<string> pathParams) => string.Concat(pathParams.Select(p => $"this.{Naming.Identifier(p)}, "));
        const string Tail = "base.APIVersion, base.CancellationToken";

        foreach (var verb in r.Verbs)
        {
            var noun = $"{m.Prefix}{c.Noun}";
            var cls = Naming.Identifier($"{verb}{noun}") + "Command";
            w.Line();

            switch (verb)
            {
                case "Get" when r.SpecQuery && r.IsListOnly:
                    w.Doc($"Lists {Naming.XmlDoc(c.Noun)} resources from {Naming.XmlDoc(c.Engine)} - list only, there is no get-by-id operation.");
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)})]").Line("[OutputType(typeof(PSObject))]");
                    w.Open($"public sealed class {cls} : FosRestQueryListCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null);
                    QueryParameters(w, r.ListQuery, null);
                    w.Line().Open("protected override Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    var listOnlyQuery = BuildQuery(w, r.ListQueryClass, r.ListQuery, "query");
                    w.Line($"return base.WriteListAsync(operations.ListAsync({PathArgs(r.ListParams)}{listOnlyQuery}{Tail}));");
                    w.Close().Close();
                    break;

                case "Get" when r.SpecQuery:
                {
                    w.Doc($"Gets {Naming.XmlDoc(c.Noun)} resources from {Naming.XmlDoc(c.Engine)}: all of them (List mode), or one by -{Naming.XmlDoc(c.IdParam)} (Get mode).");
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)}, DefaultParameterSetName = \"List\")]").Line("[OutputType(typeof(PSObject))]");
                    w.Open($"public sealed class {cls} : FosRestQueryGetCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null);
                    PathParameters(w, r.ItemParams.Where(p => !r.ListParams.Contains(p)), "\"Get\"");
                    // A parameter both operations declare (TOPdesk's fields) is one parameter, in both modes.
                    var shared = r.ListQuery.Where(l => r.GetQuery.Any(g => g.Config.Param == l.Config.Param && g.Config.Type == l.Config.Type)).Select(q => q.Config.Param).ToHashSet();
                    QueryParameters(w, r.ListQuery.Where(q => shared.Contains(q.Config.Param)), null);
                    QueryParameters(w, r.ListQuery.Where(q => !shared.Contains(q.Config.Param)), "\"List\"");
                    QueryParameters(w, r.GetQuery.Where(q => !shared.Contains(q.Config.Param) && !r.ListQuery.Any(l => l.Config.Param == q.Config.Param)), "\"Get\"");
                    w.Line().Open("protected override Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    w.Open("if (base.IsGetMode)");
                    // A get parameter named like a list one of another type has no property of its own; it is left out.
                    var getQuery = BuildQuery(w, r.GetQueryClass, r.GetQuery.Where(g => !r.ListQuery.Any(l => l.Config.Param == g.Config.Param && l.Config.Type != g.Config.Type)).ToList(), "query");
                    w.Line($"return base.WriteGetAsync(operations.GetAsync({PathArgs(r.ItemParams)}{getQuery}{Tail}));");
                    w.Close();
                    var listQuery = BuildQuery(w, r.ListQueryClass, r.ListQuery, "listQuery");
                    w.Line($"return base.WriteListAsync(operations.ListAsync({PathArgs(r.ListParams)}{listQuery}{Tail}));");
                    w.Close().Close();
                    break;
                }

                case "Get" when r.IsListOnly:
                    w.Doc($"Lists {Naming.XmlDoc(c.Noun)} resources from {Naming.XmlDoc(c.Engine)} - list only, there is no get-by-id operation.");
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)})]").Line("[OutputType(typeof(PSObject))]");
                    w.Open($"public sealed class {cls} : FosRestListCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null);
                    w.Line().Line($"protected override Task ProcessRecordAsync() => base.WriteListAsync({Client()}.ListAsync({PathArgs(r.ListParams)}base.Query, {Tail}));");
                    w.Close();
                    break;

                case "Get":
                    w.Doc($"Gets {Naming.XmlDoc(c.Noun)} resources from {Naming.XmlDoc(c.Engine)}: all of them (List mode), or one by -{Naming.XmlDoc(c.IdParam)} (Get mode).");
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)}, DefaultParameterSetName = \"List\")]").Line("[OutputType(typeof(PSObject))]");
                    w.Open($"public sealed class {cls} : FosRestGetCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null);
                    PathParameters(w, r.ItemParams.Where(p => !r.ListParams.Contains(p)), "\"Get\"");
                    w.Line().Open("protected override Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    w.Line("return base.IsGetMode");
                    w.Line($"    ? base.WriteGetAsync(operations.GetAsync({PathArgs(r.ItemParams)}base.Query, {Tail}))");
                    w.Line($"    : base.WriteListAsync(operations.ListAsync({PathArgs(r.ListParams)}base.Query, {Tail}));");
                    w.Close().Close();
                    break;

                case "New":
                case "Set":
                    var isNew = verb == "New";
                    var pathParams = isNew ? r.CreateParams : r.ItemParams;
                    var props = isNew ? r.NewProperties : r.SetProperties;
                    w.Doc(isNew
                        ? $"Creates a {Naming.XmlDoc(c.Noun)} in {Naming.XmlDoc(c.Engine)}. Only the parameters given are sent."
                        : $"Updates a {Naming.XmlDoc(c.Noun)} in {Naming.XmlDoc(c.Engine)}. Only the parameters given are sent.");
                    w.Line($"[Cmdlet({(isNew ? "VerbsCommon.New" : "VerbsCommon.Set")}, {Naming.Literal(noun)})]").Line("[OutputType(typeof(PSObject))]");
                    w.Open($"public sealed class {cls} : FosRestWriteCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, pathParams, null);
                    foreach (var p in props)
                    {
                        var mandatory = isNew && p.Config.RequiredForNew;
                        var id = Naming.Identifier(p.Config.Param);
                        w.Line();
                        if (p.Config.Description is { } d) w.Doc($"<para type=\"description\">{Naming.XmlDoc(d)}</para>");
                        w.Line(mandatory ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                        if (id != p.Config.Param) w.Line($"[Alias({Naming.Literal(p.Config.Param)})]");
                        w.Line($"public {p.ParameterType} {id} {{ get; set; }}");
                    }
                    w.Line().Open("protected override Task ProcessRecordAsync()");
                    w.Line($"var body = new {r.BodyClass}();");
                    foreach (var p in props)
                    {
                        var id = Naming.Identifier(p.Config.Param);
                        var value = p.IsJson ? $"base.ToJson(this.{id})" : $"this.{id}";
                        w.Line($"if (base.IsBound({Naming.Literal(id)})) body.{p.CSharpName} = {value};");
                    }
                    w.Line($"return base.WriteResultAsync({Client()}.{(isNew ? "CreateAsync" : "UpdateAsync")}({PathArgs(pathParams)}body, {Tail}));");
                    w.Close().Close();
                    break;

                case "Remove":
                    w.Doc($"Deletes a {Naming.XmlDoc(c.Noun)} from {Naming.XmlDoc(c.Engine)}. Writes $true, or a warning and $false when the delete fails.");
                    w.Line($"[Cmdlet(VerbsCommon.Remove, {Naming.Literal(noun)})]").Line("[OutputType(typeof(bool))]");
                    w.Open($"public sealed class {cls} : FosRestRemoveCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ItemParams, null);
                    w.Line().Line($"protected override Task ProcessRecordAsync() => base.WriteRemoveAsync({Naming.Literal(c.Noun)}, {Client()}.DeleteAsync({PathArgs(r.ItemParams)}{Tail}));");
                    w.Close();
                    break;
            }
        }
        return w.ToString();
    }

    /// <summary>Declares the cmdlet's query parameters, in one parameter set or (null) all of them.</summary>
    private static void QueryParameters(CodeWriter w, IEnumerable<QueryModel> parameters, string? parameterSet)
    {
        foreach (var q in parameters)
        {
            var id = Naming.Identifier(q.Config.Param);
            w.Line();
            if (q.Config.Description is { } d) w.Doc($"<para type=\"description\">{Naming.XmlDoc(d)}</para>");
            w.Line(parameterSet is null ? "[Parameter]" : $"[Parameter(ParameterSetName = {parameterSet})]");
            if (id != q.Config.Param) w.Line($"[Alias({Naming.Literal(q.Config.Param)})]");
            w.Line($"public {q.ParameterType} {id} {{ get; set; }}");
        }
    }

    /// <summary>Writes the lines filling a query object from the bound parameters; returns the argument to pass ("" when the call takes none).</summary>
    private static string BuildQuery(CodeWriter w, string? queryClass, IReadOnlyList<QueryModel> parameters, string variable)
    {
        if (queryClass is null) return "";
        w.Line($"var {variable} = new {queryClass}();");
        foreach (var q in parameters)
        {
            var id = Naming.Identifier(q.Config.Param);
            w.Line($"if (base.IsBound({Naming.Literal(id)})) {variable}.{q.CSharpName} = {q.ValueFrom("this." + id)};");
        }
        return variable + ", ";
    }

    private static void PathParameters(CodeWriter w, IEnumerable<string> names, string? parameterSet)
    {
        foreach (var name in names)
        {
            w.Line().Line(parameterSet is null ? "[Parameter(Mandatory = true)]" : $"[Parameter(Mandatory = true, ParameterSetName = {parameterSet})]");
            w.Line($"public string {Naming.Identifier(name)} {{ get; set; }} = null!;");
        }
    }

    /// <summary>Connect, Disconnect and Invoke-Request per engine, and the import hook registering custom engines.</summary>
    public static string Engines(ModuleModel m)
    {
        var w = new CodeWriter();
        w.Line(CodeWriter.Header)
         .Line("using System.Management.Automation;").Line("using FosRest.Engine;").Line("using FosRest.Engine.PowerShell.Cmdlets;").Line($"using {m.ClientNamespace};").Line()
         .Line($"namespace {m.PowerShellNamespace};").Line();

        w.Doc("Registers the module's custom engines when it is imported, replacing an older registration of the same name.");
        w.Open("public sealed class ModuleInitializer : IModuleAssemblyInitializer");
        w.Line($"public void OnImport() => {m.ClientClass}.RegisterEngines(FosRestContext.Default, replace: true);");
        w.Close();

        foreach (var engine in m.Engines)
        {
            var literal = Naming.Literal(engine);
            var noun = Naming.Literal($"{m.Prefix}{engine}");
            var id = Naming.Identifier($"{m.Prefix}{engine}");
            w.Line().Doc($"Signs in to {Naming.XmlDoc(engine)}, so this module's cmdlets need no credentials of their own.");
            w.Line($"[Cmdlet(VerbsCommunications.Connect, {noun})]").Line("[OutputType(typeof(SessionInfo))]");
            w.Line($"public sealed class Connect{id}Command : ConnectSessionCmdletBase {{ protected override string TargetEngine => {literal}; }}");

            w.Line().Doc($"Ends the {Naming.XmlDoc(engine)} session.");
            w.Line($"[Cmdlet(VerbsCommunications.Disconnect, {noun})]");
            w.Line($"public sealed class Disconnect{id}Command : DisconnectSessionCmdletBase {{ protected override string TargetEngine => {literal}; }}");

            w.Line().Doc($"Calls any {Naming.XmlDoc(engine)} path - for whatever the generated cmdlets don't cover.");
            w.Line($"[Cmdlet(VerbsLifecycle.Invoke, {Naming.Literal($"{m.Prefix}{engine}Request")}, DefaultParameterSetName = \"GET\")]").Line("[OutputType(typeof(PSObject))]");
            w.Line($"public sealed class Invoke{id}RequestCommand : InvokeRequestCmdletBase {{ protected override string TargetEngine => {literal}; }}");
        }
        return w.ToString();
    }
}
