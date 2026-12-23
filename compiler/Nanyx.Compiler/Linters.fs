namespace NyxCompiler

open System
open Parser.Program

/// Where `@allow` suppresses linter rules: before a def, a local one too, or a top-level type, it suppresses the
/// diagnostics of the rules it names within the def (see `Attributes.allowAttribute`). The host applies it to every linter's
/// diagnostics, and its own check, `lint/unusedAllows`, reports a rule an `@allow` names that suppressed nothing.
module Allows =
    let rule =
        { Id = "unusedAllows"
          Title = "`@allow` that suppresses nothing"
          DefaultSeverity = Severity.Warning
          Unnecessary = false
          Description =
            "An `@allow` names a linter rule that reports nothing in the definition after it, or a linter or rule there is none of. Remove it." }

    /// An `@allow`: the attribute, the rules it names (each as its code and where it is written), and the def it is
    /// before.
    type Allow =
        { Attribute: SourceSpan
          Rules: (Identifier * Identifier * SourceSpan) list
          Def: SourceSpan }

    let private allowOf (span: SourceSpan) (name: Identifier) (argument: Expression option) (def: SourceSpan option) =
        match def, Attributes.allowedRules argument with
        | Some def, Some rules when name = Attributes.allowAttribute -> Some { Attribute = span; Rules = rules; Def = def }
        | _ -> None

    /// The `@allow`s of `model`, at the top level, in module blocks and in blocks. Attributes may stand between one and
    /// its def.
    let collect (model: SemanticModel) : Allow list =
        let rec ofItems (items: TopLevelItem list) =
            match items with
            | [] -> []
            | Kind (Attribute(name, argument)) as attribute :: rest ->
                let def =
                    rest
                    |> List.skipWhile (function Kind (Attribute _) -> true | _ -> false)
                    |> List.tryHead
                    |> Option.bind (function Kind (Def _) as def -> Some def.Span | _ -> None)
                Option.toList (allowOf attribute.Span name argument def) @ ofItems rest
            | Kind (ModuleBlock(_, blockItems)) :: rest -> ofItems blockItems @ ofItems rest
            | _ :: rest -> ofItems rest
        let rec ofBlock (statements: Statement list) =
            match statements with
            | [] -> []
            | ({ Kind = AttributeStatement(name, argument) } as attribute) :: rest ->
                let def =
                    rest
                    |> List.skipWhile (fun statement -> match statement.Kind with AttributeStatement _ -> true | _ -> false)
                    |> List.tryHead
                    |> Option.bind (fun statement -> match statement.Kind with DefStatement _ -> Some statement.Span | _ -> None)
                Option.toList (allowOf attribute.Span name argument def) @ ofBlock rest
            | _ :: rest -> ofBlock rest
        let local = model.Syntax |> List.collect SyntaxTree.ofItem |> List.collect SyntaxTree.blocksWithin |> List.collect ofBlock
        ofItems model.Syntax @ local

    /// Whether `allow` suppresses `diagnostic` by the rule it names at `ruleSpan`.
    let suppresses (allow: Allow) (linter: Identifier, rule: Identifier, _: SourceSpan) (diagnostic: Diagnostic) =
        diagnostic.Code = $"{linter}/{rule}"
        && diagnostic.Span |> Option.exists (fun span -> SourceSpan.contains allow.Def span)

    /// What `unusedAllows` says of a rule an `@allow` names that suppressed nothing, from the linters that run.
    let message (linters: Linter list) (linter: Identifier, rule: Identifier, _: SourceSpan) =
        match linters |> List.tryFind (fun known -> known.Name = linter) with
        | None -> $"No linter '{linter}' runs here, so `@allow({linter}/{rule})` suppresses nothing: remove it"
        | Some known when not (known.Rules |> List.exists (fun r -> r.Id = rule)) ->
            $"The linter '{linter}' has no rule '{rule}', so `@allow({linter}/{rule})` suppresses nothing: remove it"
        | Some _ -> $"`{linter}/{rule}` reports nothing in this definition, so `@allow({linter}/{rule})` suppresses nothing: remove it"

    /// The fix for a rule an `@allow` names that suppressed nothing: when it is the only one it names, removing the
    /// attribute.
    let fixes (model: SemanticModel) (allow: Allow) =
        match allow.Rules with
        | [ _ ] -> [ { Title = "Remove the `@allow`"; Edits = [ SourceEdits.removal model.Source allow.Attribute ] } ]
        | _ -> []

/// The linter host: it runs the linters a build turns on, each a linter package's lint build (see `LintBuilds`), over each
/// module the compiler checks, gives their reports the severities a manifest or a script sets, applies `@allow`, and
/// reports a linter that fails, and its own checks, `lint/unusedAllows`.
module Linters =
    /// The linter host's own checks, which it reports whenever any linter runs, under codes of their own: `lint/unusedAllows`.
    /// No linter has them, so a manifest sets their severities in its `lint`, `lint = (unusedAllows = #off)`, apart from
    /// any linter's rules, and a script with `::lint lint/unusedAllows #off`.
    let host = { Name = "lint"; Package = ""; Rules = [ Allows.rule ]; Lint = fun _ -> [] }

    /// No linters: what runs where nothing turns any on. Linters are opt-in, like a package's dependencies.
    let none = { Linters = []; Severities = Map.empty }

    /// The code of a rule of a linter.
    let code (linter: Linter) (ruleId: string) = $"{linter.Name}/{ruleId}"

    /// The rule the host reports under when a linter fails: it threw, or reported a rule it does not declare.
    /// Every linter has it, so a broken one can be turned off by its code (`default/linterFailed`) like any rule.
    let failedRule =
        { Id = "linterFailed"
          Title = "Linter failed"
          DefaultSeverity = Severity.Warning
          Unnecessary = false
          Description = "The linter could not check the module. Its other reports for the module are left out." }

    /// The severity of a rule of a linter under `options`, or `None` if it is turned off.
    let private severityOf (options: LinterOptions) (linter: Linter) (rule: Rule) =
        match options.Severities |> Map.tryFind (code linter rule.Id) with
        | Some configured -> configured
        | None -> Some rule.DefaultSeverity

    let private diagnostic (options: LinterOptions) (linter: Linter) (rule: Rule) (span: SourceSpan option) message related fixes =
        severityOf options linter rule
        |> Option.map (fun severity ->
            { Code = code linter rule.Id
              Severity = severity
              Title = rule.Title
              Subject = None
              Message = message
              Span = span |> Option.filter (SourceSpan.isNone >> not)
              Related = related |> List.filter (fst >> SourceSpan.isNone >> not)
              Suggestions = []
              Fixes = fixes
              Import = None
              Unnecessary = rule.Unnecessary })

    let private failed (options: LinterOptions) (linter: Linter) (reason: string) =
        diagnostic options linter failedRule None $"The linter '{linter.Name}' failed: {reason}" [] []
        |> Option.toList

    /// Runs one linter over `model`. If it throws, or reports a rule it does not declare, its reports are left out
    /// and the failure is reported instead, so that a broken linter never stops a compile.
    let private runOne (options: LinterOptions) (model: SemanticModel) (linter: Linter) : Diagnostic list =
        let rules = linter.Rules |> List.map (fun rule -> rule.Id, rule) |> Map.ofList
        match (try Ok (linter.Lint model) with ex -> Error ex.Message) with
        | Error reason -> failed options linter reason
        | Ok reports ->
            match reports |> List.tryFind (fun report -> not (rules.ContainsKey report.Rule)) with
            | Some unknown -> failed options linter $"it reported the rule '{unknown.Rule}', which it does not declare"
            | None ->
                reports
                |> List.choose (fun report ->
                    diagnostic options linter rules.[report.Rule] (Some report.Span) report.Message report.Related report.Fixes
                    |> Option.map (fun diagnostic -> { diagnostic with Subject = report.Subject }))

    /// `diagnostics` without those an `@allow` suppresses, and, when any linter runs, the host's `lint/unusedAllows`
    /// diagnostics for each rule an `@allow` names that suppressed nothing (see `Allows`).
    let private applyAllows (options: LinterOptions) (model: SemanticModel) (diagnostics: Diagnostic list) =
        let allows = Allows.collect model
        let suppressed (diagnostic: Diagnostic) =
            allows |> List.exists (fun allow -> allow.Rules |> List.exists (fun rule -> Allows.suppresses allow rule diagnostic))
        let unused =
            if options.Linters.IsEmpty then
                []
            else
                allows
                |> List.collect (fun allow ->
                    allow.Rules
                    |> List.filter (fun rule -> not (diagnostics |> List.exists (Allows.suppresses allow rule)))
                    |> List.choose (fun ((_, _, span) as rule) ->
                        diagnostic options host Allows.rule (Some span) (Allows.message options.Linters rule) [] (Allows.fixes model allow)))
        (diagnostics |> List.filter (suppressed >> not)) @ unused

    /// The diagnostics of every linter `options` names over `model`, at their configured severities, in the order
    /// the linters are given and then the order each reported them, without those an `@allow` suppresses.
    let run (options: LinterOptions) (model: SemanticModel) : Diagnostic list =
        Nanyx.Phases.time Nanyx.Phases.Linting <| fun () ->
        // A linter checks the code as it is written, not the defs a build adds to run its tests (#3555) or its program's parts.
        let written (item: TopLevelItem) =
            match item.Kind with
            | Def (ValueDef(_, name, _, _)) -> not (Attributes.isAdded name)
            | _ -> true
        let model =
            { model with
                Syntax = model.Syntax |> List.filter written
                Symbols = model.Symbols |> Map.filter (fun _ symbol -> not (Attributes.isAdded symbol.Name)) }
        options.Linters |> List.collect (runOne options model) |> applyAllows options model

    /// What `runKept` keeps of a run: the options and the source it ran with, and what it gave.
    type private Kept = { Options: LinterOptions; Source: string; Diagnostics: Diagnostic list }

    /// The runs `runKept` keeps, by the check each was of, for as long as that check is kept.
    let private kept = System.Runtime.CompilerServices.ConditionalWeakTable<obj, Kept>()

    /// Whether a run with `options` gives what one with `earlier` gave: the same linters, each the one the other ran,
    /// since a linter is a function, at the same severities.
    let sameOptions (earlier: LinterOptions) (options: LinterOptions) =
        earlier.Severities = options.Severities
        && earlier.Linters.Length = options.Linters.Length
        && List.forall2 (fun (one: Linter) (other: Linter) -> obj.ReferenceEquals(one, other)) earlier.Linters options.Linters

    /// `run` over the model `model` makes of the module whose check is `check` and whose text is `source`, kept with the
    /// check: a build that reuses a file's check, as a compile server's does for each file an edit didn't reach, is given
    /// what the linters said of it before, rather than running every linter over every file of the package again. A check
    /// is reused only while every file it read is as it was, so what the linters ask about the module's imports is as it
    /// was too. A linter found by a path is made again for each build, and so always runs.
    let runKept (check: obj) (options: LinterOptions) (source: string) (model: unit -> SemanticModel) : Diagnostic list =
        match kept.TryGetValue check with
        | true, earlier when sameOptions earlier.Options options && String.Equals(earlier.Source, source) -> earlier.Diagnostics
        | _ ->
            let diagnostics = run options (model ())
            kept.AddOrUpdate(check, { Options = options; Source = source; Diagnostics = diagnostics })
            diagnostics

    /// A run of the linters over a module, put off (see `puttingOff`).
    type Later = unit -> Diagnostic list

    /// The runs put off by the build this thread, or one that started it, is making; none when a build runs its linters
    /// as it compiles each module.
    let private putOff = System.Threading.AsyncLocal<ResizeArray<Later>>()

    /// Whether the build being made puts its linters' runs off.
    let puttingOffNow () = not (isNull putOff.Value)

    /// Puts `runs` off, in a build that puts its linters' runs off.
    let putOffToo (runs: Later list) =
        match putOff.Value with
        | null -> ()
        | queue -> lock queue (fun () -> queue.AddRange runs)

    /// What `work` gives, and the runs it put off while it ran, which stay put off.
    let puttingOffIn (work: unit -> 'T) : 'T * Later list =
        match putOff.Value with
        | null -> work (), []
        | outer ->
            let own = ResizeArray<Later>()
            putOff.Value <- own
            try
                let result = work ()
                let runs = lock own (fun () -> List.ofSeq own)
                lock outer (fun () -> outer.AddRange runs)
                result, runs
            finally
                putOff.Value <- outer

    /// What `build` gives, with its linters' runs put off, and those runs as one, which gives what they would have given
    /// the build's modules, in order: for a caller that has something to show before the linters have run, as
    /// `nanyx test --watch` has its tests' results. A linter's rule set as an error doesn't stop such a build.
    let puttingOff (build: unit -> 'T) : 'T * Later =
        let outer = putOff.Value
        let queue = ResizeArray<Later>()
        putOff.Value <- queue
        try
            let result = build ()
            result, fun () -> lock queue (fun () -> List.ofSeq queue) |> List.collect (fun run -> run ())
        finally
            putOff.Value <- outer

    /// `runKept`, now, or put off in a build that puts its linters' runs off, which is given nothing for now.
    let runKeptOrLater (check: obj) (options: LinterOptions) (source: string) (model: unit -> SemanticModel) : Diagnostic list =
        match putOff.Value with
        | null -> runKept check options source model
        | queue ->
            lock queue (fun () -> queue.Add(fun () -> runKept check options source model))
            []
