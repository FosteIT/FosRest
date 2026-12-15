using System.Text.RegularExpressions;
using FosRest.Generator.Model;

namespace FosRest.Generator.Emit;

/// <summary>
/// The PowerShell module: binary cmdlets over the client, with the parameters, parameter sets and behaviour the
/// PowerShell generator's script templates had - Get in List/Get mode, New/Set taking each body property as a
/// parameter and sending only the bound ones, Remove writing $true or $false, and per-engine Connect, Disconnect
/// and Invoke-Request.
/// </summary>
internal static partial class CmdletEmitter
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
        // -WhatIf and -Confirm: what the cmdlet would change, and how.
        void ShouldProcess(IEnumerable<string> pathParams, string action) =>
            w.Line($"if (!base.ShouldProcess(TargetOf({Naming.Literal(c.Noun)}{string.Concat(pathParams.Select(p => $", this.{Naming.Identifier(p)}"))}), {Naming.Literal(action)})) return global::System.Threading.Tasks.Task.CompletedTask;");
        const string Tail = "base.APIVersion, base.CancellationToken";

        foreach (var verb in r.Verbs)
        {
            var noun = $"{m.Prefix}{c.Noun}";
            var cls = Naming.Identifier($"{verb}{noun}") + "Command";
            w.Line();

            switch (verb)
            {
                case "Get" when r.SpecQuery && r.IsListOnly:
                    Help(w, m, r, verb, noun);
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)})]");
                    OutputType(w, m, c, ("List", null));
                    w.Open($"public sealed class {cls} : FosRestQueryListCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null, r);
                    QueryParameters(w, r.ListQuery, null);
                    w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    var listOnlyQuery = BuildQuery(w, r.ListQueryClass, r.ListQuery, "query");
                    w.Line($"return base.WriteListAsync(operations.List{m.JsonInfix(c, "List")}Async({PathArgs(r.ListParams)}{listOnlyQuery}{Tail}){m.ShapeArgument(c, "List")});");
                    w.Close().Close();
                    break;

                case "Get" when r.SpecQuery:
                {
                    Help(w, m, r, verb, noun);
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)}, DefaultParameterSetName = \"List\")]");
                    OutputType(w, m, c, ("List", "List"), ("Get", "Get"));
                    w.Open($"public sealed class {cls} : FosRestQueryGetCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null, r);
                    PathParameters(w, r.ItemParams.Where(p => !r.ListParams.Contains(p)), "\"Get\"", r);
                    // A parameter both operations declare (TOPdesk's fields) is one parameter, in both modes.
                    var shared = r.ListQuery.Where(l => r.GetQuery.Any(g => g.Config.Param == l.Config.Param && g.Config.Type == l.Config.Type)).Select(q => q.Config.Param).ToHashSet();
                    QueryParameters(w, r.ListQuery.Where(q => shared.Contains(q.Config.Param)), null);
                    QueryParameters(w, r.ListQuery.Where(q => !shared.Contains(q.Config.Param)), "\"List\"");
                    QueryParameters(w, r.GetQuery.Where(q => !shared.Contains(q.Config.Param) && !r.ListQuery.Any(l => l.Config.Param == q.Config.Param)), "\"Get\"");
                    w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    w.Open("if (base.IsGetMode)");
                    // A get parameter named like a list one of another type has no property of its own; it is left out.
                    var getQuery = BuildQuery(w, r.GetQueryClass, r.GetQuery.Where(g => !r.ListQuery.Any(l => l.Config.Param == g.Config.Param && l.Config.Type != g.Config.Type)).ToList(), "query");
                    w.Line($"return base.WriteGetAsync(operations.Get{m.JsonInfix(c, "Get")}Async({PathArgs(r.ItemParams)}{getQuery}{Tail}){m.ShapeArgument(c, "Get")});");
                    w.Close();
                    var listQuery = BuildQuery(w, r.ListQueryClass, r.ListQuery, "listQuery");
                    w.Line($"return base.WriteListAsync(operations.List{m.JsonInfix(c, "List")}Async({PathArgs(r.ListParams)}{listQuery}{Tail}){m.ShapeArgument(c, "List")});");
                    w.Close().Close();
                    break;
                }

                case "Get" when r.IsListOnly:
                    Help(w, m, r, verb, noun);
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)})]");
                    OutputType(w, m, c, ("List", null));
                    w.Open($"public sealed class {cls} : FosRestListCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null, r);
                    w.Line().Line($"protected override global::System.Threading.Tasks.Task ProcessRecordAsync() => base.WriteListAsync({Client()}.List{m.JsonInfix(c, "List")}Async({PathArgs(r.ListParams)}base.Query, {Tail}){m.ShapeArgument(c, "List")});");
                    w.Close();
                    break;

                case "Get":
                    Help(w, m, r, verb, noun);
                    w.Line($"[Cmdlet(VerbsCommon.Get, {Naming.Literal(noun)}, DefaultParameterSetName = \"List\")]");
                    OutputType(w, m, c, ("List", "List"), ("Get", "Get"));
                    w.Open($"public sealed class {cls} : FosRestGetCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ListParams, null, r);
                    PathParameters(w, r.ItemParams.Where(p => !r.ListParams.Contains(p)), "\"Get\"", r);
                    w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
                    w.Line($"var operations = {Client()};");
                    w.Line("return base.IsGetMode");
                    w.Line($"    ? base.WriteGetAsync(operations.Get{m.JsonInfix(c, "Get")}Async({PathArgs(r.ItemParams)}base.Query, {Tail}){m.ShapeArgument(c, "Get")})");
                    w.Line($"    : base.WriteListAsync(operations.List{m.JsonInfix(c, "List")}Async({PathArgs(r.ListParams)}base.Query, {Tail}){m.ShapeArgument(c, "List")});");
                    w.Close().Close();
                    break;

                case "New":
                case "Set":
                    var isNew = verb == "New";
                    var pathParams = isNew ? r.CreateParams : r.ItemParams;
                    var props = isNew ? r.NewProperties : r.SetProperties;
                    Help(w, m, r, verb, noun);
                    w.Line($"[Cmdlet({(isNew ? "VerbsCommon.New" : "VerbsCommon.Set")}, {Naming.Literal(noun)}, SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]"); OutputType(w, m, c, (verb, null));
                    w.Open($"public sealed class {cls} : FosRestWriteCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, pathParams, null, r);
                    foreach (var p in props)
                    {
                        var mandatory = isNew && p.Config.RequiredForNew;
                        var id = Naming.Identifier(p.Config.Param);
                        w.Line();
                        w.Doc($"<para type=\"description\">{Naming.XmlDoc(Markdown.OneLine(p.Config.Description ?? $"The {p.Config.JsonName} field of the request body."))}</para>");
                        w.Line(mandatory ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                        if (id != p.Config.Param) w.Line($"[Alias({Naming.Literal(p.Config.Param)})]");
                        w.Line($"public {p.ParameterType} {id} {{ get; set; }}");
                    }
                    w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
                    ShouldProcess(pathParams, isNew ? "Create" : "Update");
                    w.Line($"var body = new {r.BodyClass}();");
                    foreach (var p in props)
                    {
                        var id = Naming.Identifier(p.Config.Param);
                        var value = p.IsJson ? $"base.ToJson(this.{id}{m.BodyShapeArgument(c, p.Config.JsonName)})" : $"this.{id}";
                        w.Line($"if (base.IsBound({Naming.Literal(id)})) body.{p.CSharpName} = {value};");
                    }
                    w.Line($"return base.WriteResultAsync({Client()}.{(isNew ? $"Create{m.JsonInfix(c, "New")}Async" : $"Update{m.JsonInfix(c, "Set")}Async")}({PathArgs(pathParams)}body, {Tail}){m.ShapeArgument(c, verb)});");
                    w.Close().Close();
                    break;

                case "Remove":
                    Help(w, m, r, verb, noun);
                    // Deleting asks first unless -Confirm:$false (or $ConfirmPreference = 'None').
                    w.Line($"[Cmdlet(VerbsCommon.Remove, {Naming.Literal(noun)}, SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.High)]").Line("[OutputType(typeof(bool))]");
                    w.Open($"public sealed class {cls} : FosRestRemoveCmdlet");
                    w.Line($"public {cls}() => base.APIVersion = {defaultVersion};");
                    PathParameters(w, r.ItemParams, null, r);
                    w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
                    ShouldProcess(r.ItemParams, "Remove");
                    w.Line($"return base.WriteRemoveAsync({Naming.Literal(c.Noun)}, {Client()}.DeleteAsync({PathArgs(r.ItemParams)}{Tail}));");
                    w.Close().Close();
                    break;
            }
        }
        return w.ToString();
    }

    /// <summary>
    /// The cmdlet's <c>[OutputType]</c>: the model's object class or PowerShell type each client method answers with
    /// (<see cref="ModuleModel.OutputTypeArgument"/>), else PSObject - one attribute when every parameter set writes the same.
    /// </summary>
    private static void OutputType(CodeWriter w, ModuleModel m, ResourceConfig c, params (string Key, string? Set)[] results)
    {
        var types = results.Select(r => (Type: m.OutputTypeArgument(c, r.Key), r.Set)).ToList();
        static string Attribute(string? type, string? set) =>
            $"[OutputType({type ?? "typeof(PSObject)"}{(set is null ? "" : $", ParameterSetName = new[] {{ {Naming.Literal(set)} }}")})]";
        if (types.All(t => t.Type == types[0].Type)) w.Line(Attribute(types[0].Type, null));
        else foreach (var (type, set) in types) w.Line(Attribute(type, set));
    }

    /// <summary>
    /// An operation cmdlet: its path parameters (mandatory), query parameters, and body - a parameter per property sent
    /// only when given, -Body, or file paths and form fields. -WhatIf and -Confirm name the request; a DELETE (or a
    /// Remove) asks by default. An answer that is a file is written to -OutFile, else output as a download; a GET of
    /// one changes nothing and so has no -WhatIf.
    /// </summary>
    public static string Operation(ModuleModel m, OperationModel o)
    {
        var c = o.Config;
        var op = o.Operation;
        var w = new CodeWriter();
        w.Line(CodeWriter.Header)
         .Line("using System.Management.Automation;").Line("using FosRest.Engine;").Line("using FosRest.Engine.PowerShell;").Line($"using {m.ClientNamespace};").Line()
         .Line($"namespace {m.PowerShellNamespace};").Line();

        OperationHelp(w, m, o);
        var impact = op.Method == "DELETE" || op.Verb == "Remove" ? "High" : "Medium";
        var reads = op.Method == "GET";
        w.Line(reads ? $"[Cmdlet({Naming.Literal(op.Verb)}, {Naming.Literal(o.Noun)})]" : $"[Cmdlet({Naming.Literal(op.Verb)}, {Naming.Literal(o.Noun)}, SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.{impact})]");
        if (op.AnswersFile) w.Line("[OutputType(typeof(FosRestDownload), typeof(global::System.IO.FileInfo))]");
        else OutputType(w, m, c, ("Operation", null));
        w.Open($"public sealed class {o.CommandClass} : FosRestOperationCmdlet");
        w.Line($"public {o.CommandClass}() => base.APIVersion = {Naming.Literal(string.IsNullOrEmpty(c.ApiVersion) ? null : c.ApiVersion)};");
        foreach (var name in o.PathParams)
        {
            if (c.OptionalPrefix is { } optional && optional.Param == name)
            {
                OptionalPathParameter(w, optional, op.PathTemplate, null);
                continue;
            }
            w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc($"The {{{name}}} in {op.PathTemplate}.")}</para>");
            w.Line("[Parameter(Mandatory = true)]");
            Alias(w, name);
            w.Line($"public string {Naming.Identifier(name)} {{ get; set; }} = null!;");
        }
        QueryParameters(w, o.Query, null);
        switch (op.Body)
        {
            case OperationBodies.Properties:
                foreach (var p in o.Properties)
                {
                    var id = Naming.Identifier(p.Config.Param);
                    w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc(Markdown.OneLine(p.Config.Description ?? $"The {p.Config.JsonName} field of the request body."))}</para>");
                    w.Line("[Parameter]");
                    if (id != p.Config.Param) w.Line($"[Alias({Naming.Literal(p.Config.Param)})]");
                    w.Line($"public {p.ParameterType} {id} {{ get; set; }}");
                }
                break;
            case OperationBodies.Json:
                w.Line().Doc("<para type=\"description\">The request body: a hashtable, an object or an array, sent as JSON - or JSON text as it is.</para>");
                w.Line(op.BodyRequired ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                w.Line("public object? Body { get; set; }");
                break;
            case OperationBodies.Text:
                w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc($"The request body, as it is: sent as {op.ContentType}.")}</para>");
                w.Line(op.BodyRequired ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                w.Line("public string? Body { get; set; }");
                break;
            case OperationBodies.Binary:
                w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc($"The file whose bytes are the request body (its path), sent as {op.ContentType}.")}</para>");
                w.Line(op.BodyRequired ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                w.Line("public string? InFile { get; set; }");
                break;
            case OperationBodies.Multipart:
                foreach (var f in o.FormFields)
                {
                    var what = f.Config.Description is { } d ? Markdown.OneLine(d).TrimEnd('.') : f.Config.File ? "The file to upload" : $"The {f.Config.Name} form field";
                    if (f.Config.File) what += f.Config.Multiple ? " (their paths)" : " (its path)";
                    w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc(what + ".")}</para>");
                    w.Line(f.Config.Required ? "[Parameter(Mandatory = true)]" : "[Parameter]");
                    w.Line($"public {f.ParameterType} {f.ParameterName} {{ get; set; }}");
                }
                break;
        }
        if (op.AnswersFile)
        {
            w.Line().Doc("<para type=\"description\">Where to write the answer, a file: a path, or a folder to write it into by the name the API suggests. Without it, the download is output - its bytes, content type and name.</para>");
            w.Line("[Parameter]");
            w.Line("public string? OutFile { get; set; }");
        }

        w.Line().Open("protected override global::System.Threading.Tasks.Task ProcessRecordAsync()");
        // -WhatIf: What if: Performing the operation "PUT" on target "TOPdesk /tas/api/incidents/id/x1/archive".
        var target = CodeWriter.PathExpression(op.PathTemplate, p => "this." + Naming.Identifier(p));
        // Without the optional prefix's parameter, the path the request goes to instead (FortiManager's global database).
        if (c.OptionalPrefix is { } prefix && prefix.PathWithout(op.PathTemplate) is { } without)
            target = $"(string.IsNullOrEmpty(this.{Naming.Identifier(prefix.Param)}) ? {CodeWriter.PathExpression(without, p => "this." + Naming.Identifier(p))} : {target})";
        if (!reads) w.Line($"if (!base.ShouldProcess({Naming.Literal(c.Engine + " ")} + {target}, {Naming.Literal(op.Method)})) return global::System.Threading.Tasks.Task.CompletedTask;");
        var bodyArg = "";
        switch (op.Body)
        {
            case OperationBodies.Properties:
                w.Line($"var body = new {o.BodyClass}();");
                foreach (var p in o.Properties)
                {
                    var id = Naming.Identifier(p.Config.Param);
                    w.Line($"if (base.IsBound({Naming.Literal(id)})) body.{p.CSharpName} = {(p.IsJson ? $"base.ToJson(this.{id})" : $"this.{id}")};");
                }
                bodyArg = "body, ";
                break;
            case OperationBodies.Json:
                bodyArg = op.BodyRequired ? "base.ToJsonBody(this.Body)!, " : "base.ToJsonBody(this.Body), ";
                break;
            case OperationBodies.Text:
                bodyArg = op.BodyRequired ? "this.Body!, " : "this.Body, ";
                break;
            case OperationBodies.Binary:
                // Read whole, as the engine sends it: nothing left open.
                w.Line("var body = this.InFile is { } inFile ? new global::System.IO.MemoryStream(global::System.IO.File.ReadAllBytes(base.ResolvePath(inFile))) : null;");
                bodyArg = op.BodyRequired ? "body!, " : "body, ";
                break;
            case OperationBodies.Multipart:
                w.Line("var body = new FosRestMultipartBody();");
                foreach (var f in o.FormFields)
                {
                    var name = Naming.Literal(f.Config.Name);
                    var value = $"this.{f.ParameterName}";
                    if (f.Config.File && f.Config.Multiple)
                        w.Line($"foreach (var path in {value} ?? []) body.Add({name}, FosRestFile.FromPath(base.ResolvePath(path)));");
                    else if (f.Config.File)
                        w.Line($"if ({value} is {{ }} {Naming.CamelIdentifier(f.ParameterName)}Path) body.Add({name}, FosRestFile.FromPath(base.ResolvePath({Naming.CamelIdentifier(f.ParameterName)}Path)));");
                    else
                        w.Line($"if (base.IsBound({Naming.Literal(f.ParameterName)})) body.Add({name}, {f.ValueFrom(value)});");
                }
                bodyArg = "body, ";
                break;
        }
        var query = BuildQuery(w, o.QueryClass, o.Query, "query");
        var pathArgs = string.Concat(o.PathParams.Select(p => $"this.{Naming.Identifier(p)}, "));
        var call = $"new {m.ClientClass}(base.FosRest, base.EngineHost).Operations.{m.JsonMethodName(o)}({pathArgs}{bodyArg}{query}base.APIVersion, base.CancellationToken)";
        w.Line(op.AnswersFile ? $"return base.WriteDownloadAsync({call}, this.OutFile);" : $"return base.WriteResultAsync({call}{m.ShapeArgument(c, "Operation")});");
        w.Close().Close();
        return w.ToString();
    }

    /// <summary>An operation cmdlet's help: the spec's words for it, the request it sends, and an example.</summary>
    private static void OperationHelp(CodeWriter w, ModuleModel m, OperationModel o)
    {
        var c = o.Config;
        var op = o.Operation;
        var spec = c.Docs?.GetValueOrDefault("Operation");
        var synopsis = (spec is null ? null : Markdown.FirstSentence(spec)) ?? $"Sends {op.Method} {op.PathTemplate}.";
        var sends = op.Body switch
        {
            OperationBodies.Properties => " Only the parameters given go into the request body.",
            OperationBodies.Json => " -Body is the request body.",
            OperationBodies.Multipart => " Files are uploaded as multipart/form-data.",
            OperationBodies.Text => $" -Body is the request body, sent as {op.ContentType}.",
            OperationBodies.Binary => $" -InFile's bytes are the request body, sent as {op.ContentType}.",
            _ => "",
        };
        var confirm = op.Method == "DELETE" || op.Verb == "Remove" ? " It asks first unless -Confirm:$false." : "";
        var answer = op.AnswersFile ? " The answer is a file: written to -OutFile, else output as a download (Content, ContentType, FileName, SaveAsync);" : " Writes the answer;";
        var whatIf = op.Method == "GET" ? "" : " -WhatIf shows the request without sending it.";
        var example = o.CmdletName + string.Concat(o.PathParams.Select(p => $" -{p} <{p}>"))
            + (op.Body == OperationBodies.Json && op.BodyRequired ? " -Body @{ ... }" : "")
            + (op.Body == OperationBodies.Text && op.BodyRequired ? " -Body '...'" : "")
            + (op.Body == OperationBodies.Binary && op.BodyRequired ? " -InFile ./file" : "")
            + string.Concat(o.FormFields.Where(f => f.Config.Required).Select(f => $" -{f.ParameterName} {(f.Config.File ? "./file.pdf" : $"<{f.ParameterName}>")}"))
            + (op.AnswersFile ? " -OutFile ./" : "");
        w.CmdletDoc(synopsis,
            [spec, $"{op.Method} {op.PathTemplate}.{sends}{answer} a failure is an error.{whatIf}{confirm}"],
            [(example, synopsis)],
            c.DocsUrl,
            $"Generated by FosRest from {Possessive(c.Engine)} API description. Requests go through the Connect-{m.Prefix}{c.Engine} session.");
    }

    /// <summary>Declares the cmdlet's query parameters, in one parameter set or (null) all of them.</summary>
    private static void QueryParameters(CodeWriter w, IEnumerable<QueryModel> parameters, string? parameterSet)
    {
        foreach (var q in parameters)
        {
            var id = Naming.Identifier(q.Config.Param);
            w.Line();
            w.Doc($"<para type=\"description\">{Naming.XmlDoc(Markdown.OneLine(q.Config.Description ?? $"The {q.Config.Name} query parameter."))}</para>");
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

    /// <summary>A resource cmdlet's help: what it does, the spec's own words for the operation, and examples.</summary>
    private static void Help(CodeWriter w, ModuleModel m, ResourceModel r, string verb, string noun)
    {
        var c = r.Config;
        var cmdlet = $"{verb}-{noun}";
        string? Spec(string key) => c.Docs?.GetValueOrDefault(key);
        string Args(IEnumerable<string> pathParams) => string.Concat(pathParams.Select(p => $" -{p} <{p}>"));
        var notes = $"Generated by FosRest from {Possessive(c.Engine)} API description. Requests go through the Connect-{m.Prefix}{c.Engine} session.";

        // "TOPdesk operator changes" / "a TOPdesk operator change", not the PascalCase noun.
        var single = SingleWords(c);
        var plural = Plural(single);
        var aSingle = $"{Article(single)} {single}";
        // A nested resource says whose: "TOPdesk incident actions for -IncidentId".
        var parents = r.ListParams.Count > 0 ? $" for -{string.Join(" and -", r.ListParams)}" : "";

        switch (verb)
        {
            case "Get" when r.IsListOnly:
                // /persons/{id}/contract and /emails/id/{id} answer with one thing, /persongroups/{id}/persons with a list.
                var lastName = r.ListPath.TrimEnd('/').Split('/').LastOrDefault(s => s.Length > 0 && !s.StartsWith('{'));
                var byKey = r.ListPath.TrimEnd('/').EndsWith('}');
                if (byKey || (lastName is not null && Naming.Singular(lastName, english: true) == lastName))
                {
                    w.CmdletDoc(byKey ? $"Gets {aSingle} by -{string.Join(" and -", r.ListParams)}." : $"Gets the {single}{parents}.",
                        [Spec("List"), $"GET {r.ListPath}. A failed call is a warning."],
                        [($"{cmdlet}{Args(r.ListParams)}", "Gets it.")],
                        c.DocsUrl, notes);
                    break;
                }
                w.CmdletDoc($"Lists {plural}{parents}.",
                    [Spec("List"), $"GET {r.ListPath}, every page. There is no get-by-id operation for this resource. A failed call is a warning."],
                    [($"{cmdlet}{Args(r.ListParams)}", "Lists them all."),
                     ($"{cmdlet}{Args(r.ListParams)} | Select-Object -First 10", "Reads only the first ten - later pages are never requested.")],
                    c.DocsUrl, notes);
                break;
            case "Get":
                w.CmdletDoc($"Gets {plural}{parents}: all of them, or one by -{c.IdParam}.",
                    [Labelled("List mode", Spec("List")), Labelled($"Get mode (-{c.IdParam})", Spec("Get")),
                     $"GET {r.ListPath} (every page) or {r.ItemPath}. A failed call is a warning."],
                    [($"{cmdlet}{Args(r.ListParams)}", "Lists them all."),
                     ($"{cmdlet}{Args(r.ListParams)} | Select-Object -First 10", "Reads only the first ten - later pages are never requested."),
                     ($"{cmdlet}{Args(r.ItemParams)}", $"Gets one by its {c.IdParam}.")],
                    c.DocsUrl, notes);
                break;
            case "New":
                var required = r.NewProperties.Where(p => p.Config.RequiredForNew).Select(p => $" -{p.Config.Param} <{p.Config.Param}>");
                w.CmdletDoc($"Creates {aSingle}.",
                    [Spec("New"), $"{(r.CreatesWithPut ? "PUT" : "POST")} {r.CreatePath}. Only the parameters given go into the request body."],
                    [($"{cmdlet}{Args(r.CreateParams)}{string.Concat(required)}", $"Creates {aSingle}.")],
                    c.DocsUrl, notes);
                break;
            case "Set":
                w.CmdletDoc($"Updates {aSingle}.",
                    [Spec("Set"), $"{r.UpdateMethod.ToUpperInvariant()} {r.ItemPath}. Only the parameters given go into the request body; anything not given is left as it is."],
                    [($"{cmdlet}{Args(r.ItemParams)}" + (r.SetProperties.FirstOrDefault() is { } p ? $" -{p.Config.Param} <{p.Config.Param}>" : ""), $"Changes one property of {aSingle}.")],
                    c.DocsUrl, notes);
                break;
            case "Remove":
                w.CmdletDoc($"Deletes {aSingle}.",
                    [Spec("Remove"), $"DELETE {r.ItemPath}. Writes $true, or a warning and $false when the delete fails."],
                    [($"{cmdlet}{Args(r.ItemParams)}", $"Deletes one {single}.")],
                    c.DocsUrl, notes);
                break;
        }
    }

    /// <summary>"List mode: " before a spec text's first paragraph - or as its own line when the text starts with a table or code.</summary>
    private static string? Labelled(string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.TrimStart();
        return start.StartsWith('|') || start.StartsWith("```", StringComparison.Ordinal) || start.StartsWith('<') ? $"{label}:\n\n{text}" : $"{label}: {text}";
    }

    /// <summary>A name as words: <c>operatorChanges</c> → "operator changes", <c>call_types</c> → "call types". Acronyms stay as written.</summary>
    internal static string Words(string name)
    {
        var words = WordRegex().Matches(name).Select(m => m.Value).Where(w => w.Length > 0);
        return string.Join(" ", words.Select(w => w.Length > 1 && w.All(char.IsUpper) ? w : w.ToLowerInvariant()));
    }

    /// <summary>"TOPdesk operator change" for TOPdeskOperatorChange: the engine as written, the rest as words.</summary>
    private static string SingleWords(ResourceConfig c) =>
        $"{c.Engine} {Words(c.Noun.StartsWith(c.Engine, StringComparison.Ordinal) && c.Noun.Length > c.Engine.Length ? c.Noun[c.Engine.Length..] : c.Noun)}";

    /// <summary>The last word in the plural: changes, categories, statuses, series, SLAs.</summary>
    internal static string Plural(string phrase)
    {
        var space = phrase.LastIndexOf(' ');
        var (head, word) = (phrase[..(space + 1)], phrase[(space + 1)..]);
        if (word.Length == 0) return phrase;
        string plural;
        if (word.Length > 1 && word.All(char.IsUpper)) plural = word + "s";
        else if (word.EndsWith("series", StringComparison.OrdinalIgnoreCase)) plural = word;
        else if (word.Length > 1 && word.EndsWith('y') && !"aeiou".Contains(word[^2])) plural = word[..^1] + "ies";
        else if (word.EndsWith('s') || word.EndsWith('x') || word.EndsWith('z') || word.EndsWith("ch", StringComparison.Ordinal) || word.EndsWith("sh", StringComparison.Ordinal)) plural = word + "es";
        else plural = word + "s";
        return head + plural;
    }

    private static string Article(string phrase) => "aeiouAEIOU".Contains(phrase[0]) ? "an" : "a";

    private static string Possessive(string name) => name.EndsWith('s') ? name + "'" : name + "'s";

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")] private static partial Regex WordRegex();

    private static void PathParameters(CodeWriter w, IEnumerable<string> names, string? parameterSet, ResourceModel r)
    {
        foreach (var name in names)
        {
            var isId = name == r.Config.IdParam;
            if (r.Config.OptionalPrefix is { } optional && optional.Param == name)
            {
                OptionalPathParameter(w, optional, r.ItemPath ?? r.ListPath, parameterSet);
                continue;
            }
            w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc(isId ? $"The identifier of the {SingleWords(r.Config)}: the {{{name}}} in {r.ItemPath}." : $"The {{{name}}} in {r.ItemPath ?? r.ListPath}.")}</para>");
            w.Line(parameterSet is null ? "[Parameter(Mandatory = true)]" : $"[Parameter(Mandatory = true, ParameterSetName = {parameterSet})]");
            Alias(w, name);
            w.Line($"public string {Naming.Identifier(name)} {{ get; set; }} = null!;");
        }
    }

    /// <summary>
    /// A path parameter whose name isn't an identifier (FortiManager's <c>{802-1X}</c>, -_8021X) answers to it too: the
    /// name the spec gives, splatted from a hashtable.
    /// </summary>
    private static void Alias(CodeWriter w, string name)
    {
        if (Naming.Identifier(name) != name) w.Line($"[Alias({Naming.Literal(name)})]");
    }

    /// <summary>A path parameter an optional prefix lets be left out: the request then goes to the path without it.</summary>
    private static void OptionalPathParameter(CodeWriter w, OptionalPrefixConfig optional, string path, string? parameterSet)
    {
        var without = optional.PathWithout(path) ?? optional.Without;
        w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc($"The {{{optional.Param}}} in {path}. Left out: {without}.")}</para>");
        w.Line(parameterSet is null ? "[Parameter]" : $"[Parameter(ParameterSetName = {parameterSet})]");
        w.Line($"public string? {Naming.Identifier(optional.Param)} {{ get; set; }}");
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

        // Whose cmdlets a session serves: the module's, or every module that requires it for its Connect.
        var served = m.IsConnectModule ? $"{m.ModuleName} and every module requiring it" : m.ModuleName;
        foreach (var engine in m.SessionEngines)
        {
            var literal = Naming.Literal(engine);
            var noun = Naming.Literal($"{m.Prefix}{engine}");
            var id = Naming.Identifier($"{m.Prefix}{engine}");
            var connect = $"Connect-{m.Prefix}{engine}";
            var config = m.EngineDefinitions.FirstOrDefault(d => string.Equals(d.Name, engine, StringComparison.OrdinalIgnoreCase))
                ?? FosRest.Engine.BuiltInEngines.All.FirstOrDefault(d => string.Equals(d.Name, engine, StringComparison.OrdinalIgnoreCase));
            var hostless = config is not null && Hostless(config.BaseUrl);
            var baseUrl = hostless ? " -BaseUrl https://yourcompany.example.com" : "";
            // Microsoft's sign-in (Entra ID) for a person: the browser, a device code or an app's secret, as parameter sets.
            var entra = config is not null && IsEntra(config);
            var environment = config?.BaseUrl.Contains("{Environment}", StringComparison.OrdinalIgnoreCase) == true ? " -Environment Production" : "";
            var disconnect = $"Disconnect-{m.Prefix}{engine}";
            (string, string) SignIn(FosRest.Engine.AuthScheme? scheme) => scheme switch
            {
                FosRest.Engine.AuthScheme.Basic => ($"{connect}{baseUrl} -Credential (Get-Credential)", "Signs in with a user name and password (or an application password)."),
                FosRest.Engine.AuthScheme.JsonRpcLogin => ($"{connect}{baseUrl} -Credential (Get-Credential)", $"Signs in with a user name and password; {disconnect} logs out."),
                FosRest.Engine.AuthScheme.OAuth2Password => ($"{connect}{baseUrl} -Credential (Get-Credential) -ClientId <client id>", "Signs in with an API user's name and password."),
                FosRest.Engine.AuthScheme.ApiKey => ($"{connect}{baseUrl} -ApiKey $env:API_KEY", "Signs in with an API key."),
                FosRest.Engine.AuthScheme.OAuth2ClientCredentials => ($"{connect}{baseUrl} -TenantId <tenant> -ClientId <app id> -ClientSecret (Read-Host -AsSecureString)", "Signs in as an app registration."),
                _ when entra => ($"{connect}{environment}", $"Signs you in in the browser - with no app registration of your own - and remembers the sign-in until {disconnect}."),
                FosRest.Engine.AuthScheme.OAuth2RefreshToken or FosRest.Engine.AuthScheme.OAuth2DeviceCode or FosRest.Engine.AuthScheme.OAuth2Interactive =>
                    ($"{connect}{baseUrl} -ClientId <app id>", "Signs in in the browser, or with a device code where there is none."),
                _ => ($"{connect}{baseUrl}", "Connects."),
            };
            // The parameters the engine's sign-in methods take, or null: the full set (ConnectSessionCmdletBase) for the rest.
            var parameters = entra || config is null ? null : ConnectParameters(config);
            var schemes = config is null ? [] : new[] { config.AuthScheme }.Concat(config.OtherAuthSchemes).Distinct().ToList();
            List<(string, string)> connectExamples = entra
                ? [SignIn(config?.AuthScheme),
                   ($"{connect}{environment} -UseDeviceCode", "Signs in with a device code: a code to enter in a browser anywhere, for SSH sessions and other places without one."),
                   ($"{connect}{environment} -TenantId <tenant> -ClientId <app id> -ClientSecret (Read-Host -AsSecureString)", "Signs in as an app registration, with no person: for scripts that run unattended.")]
                : parameters is null ? [SignIn(config?.AuthScheme)]
                : [.. schemes.Select(s => SignIn(s))];
            if (!entra) connectExamples.Add((SignIn(config?.AuthScheme).Item1 + (hostless ? " -SkipCertificateCheck" : "") + " -PassThru",
                hostless ? "Connects to a device on a self-signed certificate, and shows the session (without secrets)." : "Connects and shows the session (without secrets)."));
            w.Line().CmdletDoc($"Signs in to {engine}, so this module's cmdlets need no credentials of their own.",
                [$"Keeps one {engine} session for this process; every cmdlet of {served} uses it until {disconnect}. OAuth2 sessions refresh their token silently before it expires." +
                 (hostless ? $" {engine} has no fixed host, so -BaseUrl names yours." : "") +
                 (parameters is null || entra ? "" : $" For a sign-in this cmdlet doesn't take, Connect-FosRestSession -Engine {engine} takes every one.")],
                connectExamples);
            var defaultSet = entra ? "Interactive" : parameters is not null && schemes.Count > 1 ? schemes[0].ToString() : null;
            w.Line($"[Cmdlet(VerbsCommunications.Connect, {noun}{(defaultSet is null ? "" : $", DefaultParameterSetName = {Naming.Literal(defaultSet)}")})]").Line("[OutputType(typeof(SessionInfo))]");
            if (parameters is null)
            {
                w.Line($"public sealed class Connect{id}Command : {(entra ? "EntraConnectCmdletBase" : "ConnectSessionCmdletBase")} {{ protected override string TargetEngine => {literal}; }}");
            }
            else
            {
                w.Open($"public sealed class Connect{id}Command : ConnectCmdletBase");
                w.Line($"protected override string TargetEngine => {literal};");
                foreach (var p in parameters)
                {
                    w.Line().Doc($"<para type=\"description\">{Naming.XmlDoc(p.Description)}</para>");
                    var sets = schemes.Count == 1 || p.Sets.Count == schemes.Count && p.Sets.Values.Distinct().Count() == 1
                        ? [(Set: (string?)null, Mandatory: p.Sets.Values.First())]
                        : schemes.Where(p.Sets.ContainsKey).Select(s => (Set: (string?)s.ToString(), Mandatory: p.Sets[s])).ToList();
                    foreach (var (set, mandatory) in sets)
                    {
                        var arguments = new[] { mandatory ? "Mandatory = true" : null, set is null ? null : $"ParameterSetName = {Naming.Literal(set)}" }.OfType<string>().ToList();
                        w.Line(arguments.Count == 0 ? "[Parameter]" : $"[Parameter({string.Join(", ", arguments)})]");
                    }
                    if (p.Type == "PSCredential") w.Line("[Credential]");
                    w.Line($"public {p.Type}{(p.Type == "SwitchParameter" ? "" : "?")} {p.Name} {{ get; set; }}");
                }
                var scheme = schemes.Count == 1
                    ? $"global::FosRest.Engine.AuthScheme.{schemes[0]}"
                    : "ParameterSetName switch { " + string.Join(", ", schemes.Skip(1).Select(s => $"{Naming.Literal(s.ToString())} => global::FosRest.Engine.AuthScheme.{s}"))
                      + $", _ => global::FosRest.Engine.AuthScheme.{schemes[0]} }}";
                w.Line().Line("protected override ConnectOptions Options() => new()").Line("{");
                w.Line($"    AuthScheme = {scheme},");
                foreach (var p in parameters) w.Line($"    {p.Option},");
                w.Line("};");
                w.Close();
            }

            w.Line().CmdletDoc($"Ends the {engine} session.", [$"Forgets the session {connect} made; the cmdlets of {served} need a new one after this."],
                [($"Disconnect-{m.Prefix}{engine}", "Ends the session.")]);
            w.Line($"[Cmdlet(VerbsCommunications.Disconnect, {noun})]");
            w.Line($"public sealed class Disconnect{id}Command : DisconnectSessionCmdletBase {{ protected override string TargetEngine => {literal}; }}");

            w.Line().CmdletDoc($"Calls any {engine} path - for whatever the generated cmdlets don't cover.",
                [$"Sends one request through the {engine} session: its base URL, credential, paging and error handling. A failed GET is a warning; any other failed method is an error."],
                [($"Invoke-{m.Prefix}{engine}Request -Get -Resource '<path>'", "Gets a path under the base URL, following every page.")]);
            w.Line($"[Cmdlet(VerbsLifecycle.Invoke, {Naming.Literal($"{m.Prefix}{engine}Request")}, DefaultParameterSetName = \"GET\", SupportsShouldProcess = true)]").Line("[OutputType(typeof(PSObject))]");
            w.Line($"public sealed class Invoke{id}RequestCommand : InvokeRequestCmdletBase {{ protected override string TargetEngine => {literal}; }}");
        }
        return w.ToString();
    }

    /// <summary>A parameter of a generated Connect: the sign-in methods (parameter sets) taking it, and whether each needs it.</summary>
    internal sealed record ConnectParameter(string Name, string Type, string Description, Dictionary<FosRest.Engine.AuthScheme, bool> Sets, string Option);

    /// <summary>
    /// What a Connect takes for its engine's sign-in methods - <see cref="FosRest.Engine.EngineConfig.AuthScheme"/> and
    /// <see cref="FosRest.Engine.EngineConfig.OtherAuthSchemes"/>, a parameter set each - and its base URL: -BaseUrl, mandatory
    /// when the host is a placeholder (with -SkipCertificateCheck, for a device's self-signed certificate) and optional
    /// otherwise (another region's host, Meraki's api.meraki.cn), -TenantId and -Environment for theirs. Null when a method is one a person signs in to without Entra ID, or a plugin: the full set then.
    /// </summary>
    internal static List<ConnectParameter>? ConnectParameters(FosRest.Engine.EngineConfig config)
    {
        var schemes = new[] { config.AuthScheme }.Concat(config.OtherAuthSchemes).Distinct().ToList();
        var parameters = new List<ConnectParameter>();
        void Add(FosRest.Engine.AuthScheme? scheme, bool mandatory, string name, string type, string description, string option)
        {
            var p = parameters.Find(p => p.Name == name);
            if (p is null) parameters.Add(p = new ConnectParameter(name, type, description, new(), option));
            foreach (var s in scheme is { } one ? new List<FosRest.Engine.AuthScheme> { one } : schemes) p.Sets[s] = mandatory || p.Sets.GetValueOrDefault(s);
        }

        var credential = "Username = Credential?.UserName, Password = Credential?.GetNetworkCredential().Password";
        foreach (var scheme in schemes)
        {
            switch (scheme)
            {
                case FosRest.Engine.AuthScheme.None:
                    break;
                case FosRest.Engine.AuthScheme.ApiKey:
                    Add(scheme, true, "ApiKey", "string", $"The {config.Name} API key.", "ApiKey = ApiKey");
                    break;
                case FosRest.Engine.AuthScheme.Basic:
                case FosRest.Engine.AuthScheme.JsonRpcLogin:
                case FosRest.Engine.AuthScheme.OAuth2Password:
                    Add(scheme, true, "Credential", "PSCredential", "The user name and password to sign in with: -Credential <name> asks for the password.", credential);
                    if (scheme == FosRest.Engine.AuthScheme.OAuth2Password)
                        Add(scheme, config.DefaultClientId is null, "ClientId", "string", config.DefaultClientId is { } fixedClient ? $"The OAuth2 client ID the API user signs in to; {fixedClient} when not given." : "The OAuth2 client ID the API user signs in to.", "ClientId = ClientId");
                    break;
                case FosRest.Engine.AuthScheme.OAuth2ClientCredentials:
                    if (config.TokenUrl?.Contains("{TenantId}", StringComparison.OrdinalIgnoreCase) == true)
                        Add(scheme, true, "TenantId", "string", "The tenant the app registration is in.", "TenantId = TenantId");
                    Add(scheme, true, "ClientId", "string", "The app registration (client) ID.", "ClientId = ClientId");
                    Add(scheme, true, "ClientSecret", "global::System.Security.SecureString", "The app registration's client secret.", "ClientSecret = Plain(ClientSecret)");
                    Add(scheme, false, "Scope", "string", "The permissions to ask for, instead of the engine's default.", "Scope = Scope");
                    break;
                default:
                    return null;
            }
        }

        // Two methods taking the same parameters couldn't be told apart.
        var signatures = schemes.Select(s => string.Join(",", parameters.Where(p => p.Sets.GetValueOrDefault(s)).Select(p => p.Name))).ToList();
        if (signatures.Distinct().Count() < signatures.Count)
            throw new InvalidOperationException($"Engine '{config.Name}': auth schemes {string.Join(", ", schemes)} need different parameters to be told apart, and two take the same.");

        if (Hostless(config.BaseUrl))
        {
            Add(null, true, "BaseUrl", "string", $"The {config.Name} URL, e.g. https://{config.Name.ToLowerInvariant()}.example.com.", "BaseUrl = BaseUrl");
            Add(null, false, "SkipCertificateCheck", "SwitchParameter", "Don't validate the TLS certificate, for a device on a self-signed one, e.g. reached on its local address.", "SkipCertificateCheck = SkipCertificateCheck");
        }
        else
        {
            Add(null, false, "BaseUrl", "string", $"Another URL than {config.BaseUrl}, e.g. another region's.", "BaseUrl = BaseUrl");
        }
        if (config.BaseUrl.Contains("{TenantId}", StringComparison.OrdinalIgnoreCase))
            Add(null, true, "TenantId", "string", "Your tenant: fills {TenantId} in the base URL.", "TenantId = TenantId");
        if (config.BaseUrl.Contains("{Environment}", StringComparison.OrdinalIgnoreCase))
            Add(null, true, "Environment", "string", "Fills {Environment} in the base URL.", "Environment = Environment");
        return parameters;
    }

    /// <summary>The base URL's host is a placeholder - <c>https://{fortimanager}</c>: every session names its own.</summary>
    internal static bool Hostless(string baseUrl)
    {
        var start = baseUrl.IndexOf("://", StringComparison.Ordinal);
        var host = start < 0 ? baseUrl : baseUrl[(start + 3)..];
        var slash = host.IndexOf('/');
        return (slash < 0 ? host : host[..slash]).Contains('{');
    }

    /// <summary>
    /// An engine a person signs in to with Microsoft's identity platform (Entra ID): its token URL is Microsoft's, and its
    /// auth scheme a person's sign-in. Its Connect gets <c>EntraConnectCmdletBase</c>'s parameter sets.
    /// </summary>
    internal static bool IsEntra(FosRest.Engine.EngineConfig config) =>
        config.AuthScheme is FosRest.Engine.AuthScheme.OAuth2RefreshToken or FosRest.Engine.AuthScheme.OAuth2Interactive or FosRest.Engine.AuthScheme.OAuth2DeviceCode
        && Uri.TryCreate(config.TokenUrl?.Replace("{TenantId}", "x", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out var token)
        && (token.Host.StartsWith("login.microsoftonline.", StringComparison.OrdinalIgnoreCase) || token.Host.Equals("login.chinacloudapi.cn", StringComparison.OrdinalIgnoreCase));
}
