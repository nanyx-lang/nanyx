namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// The root module a host builds a WASI 0.3 component from, beside the root it runs core modules from, and the world it
/// is written against (see the Components page of the docs).
type HostComponent =
    { /// The component root, which exports `run` as the core root does: `cli.host.wasi`.
      Root: string
      /// The world, as WIT names it: `wasi:cli/command@0.3.0`. Its WIT is the package in the host's `wit` directory, with
      /// the packages it uses under `wit/deps`.
      World: string
      /// The world a library component, a package with `@component` defs and no `@entry`, is built in, if the host
      /// has one: `nanyx:console/library`, which imports what `World` does and exports nothing.
      Library: string option
      /// The host's core root, beside which the component root is built: its `run` provides every context the
      /// component root's does, and may provide more (see `Hosts.componentRootErrors`).
      CoreRoot: string }

/// An attribute a host marks a program's entry points with, as its manifest's `entries` names it: `(model = #one,
/// subscriptions = #optional)`.
type EntryAttribute =
    { /// The attribute, without its `@`: `model`.
      Name: string
      /// Whether a program may leave it out, `#optional`; one that is `#one` marks exactly one def.
      Optional: bool }

/// A host: a package whose manifest declares that it is one (see `HostPackages`), with the module that runs the
/// program's entry point, under `use`s of the contexts it provides, and the prelude that brings what it provides into
/// scope in every module of the program (see the Hosts page of the docs). The program's entry point, or the record of
/// its parts (see `Entries`), is passed to the host's `run`, which is the module's start.
type Host =
    { /// The package a manifest's `host` names it by: `nanyx.cli.host`.
      Package: string
      /// The host's root module, which exports `run`: `cli.host`.
      Module: string
      /// The host's prelude, if it has one: a module of the package whose exports every module of the program sees
      /// without importing them, as `println` and `Console`.
      Prelude: string option
      /// The directory of the host's package: beside the compiler for one it ships (see `ShippedPackages`).
      Directory: string
      /// The settings it takes, each with its default: a program's manifest may set them in its `host`'s `settings`,
      /// and may set no others. The HTTP host's `port` is one.
      Settings: Parser.Program.DataValues.DataField list
      /// The root it builds a component from, if it has one. A host whose `Module` is this root is the host as a
      /// component build sees it (see `asComponent`).
      Component: HostComponent option
      /// The root whose `run` runs the entry point with its files in memory, over the real ones, if it has one: what
      /// `nanyx run --files-in-memory` builds a program from (see `InMemory`).
      FilesInMemory: string option
      /// The directory of files that run a program built for the host, if it has one: what `nanyx build` writes beside
      /// the module, such as the page and the scripts that run it in a browser. A full path, in `Directory`.
      Runner: string option
      /// Whether a core module built under it exports its start as `__nanyx_start`, for whatever runs it to call once
      /// it has the instance, rather than running it when the module is instantiated: the browser host's page has to
      /// read the module's memory while the program runs (`start = #exported` in its manifest).
      ExportsStart: bool
      /// The attributes that mark a program's entry points, in the order its manifest names them: `@entry` alone, unless
      /// it names others in `entries`. The def one alone marks is passed to `run` as it is; the defs several mark are the
      /// parts of one program, passed as a record with a field for each (see `EntryRoots`).
      Entries: EntryAttribute list }

    /// The host's root module as an import names it: `nanyx.cli.host/cli.host`.
    member host.Import = $"{host.Package}/{host.Module}"

    /// The host's prelude as an import names it, if it has one: `nanyx.cli.host/cli.prelude`.
    member host.PreludeImport = host.Prelude |> Option.map (fun prelude -> $"{host.Package}/{prelude}")

    /// The host as a component build sees it, if it has a component root: its `run` is the component root's.
    member host.AsComponent = host.Component |> Option.map (fun built -> { host with Module = built.Root })

    /// The host as `nanyx run --files-in-memory` sees it, if it has a root for that: its `run` is that root's, which keeps
    /// what the program writes in memory. A program built without it is built from the host's own root, unchanged.
    member host.InMemory = host.FilesInMemory |> Option.map (fun root -> { host with Module = root })

    /// Whether this is the host as a component build sees it (see `AsComponent`).
    member host.IsComponent = host.Component |> Option.exists (fun built -> built.Root = host.Module)

    /// Whether a program under the host is made of parts, each marked by an attribute of its own, which `run` takes as a
    /// record: not under a host with one attribute, whose def is passed as it is.
    member host.TakesParts = host.Entries.Length > 1

    /// The directory of the WIT the host's component root is written against.
    member host.WitDirectory = System.IO.Path.Combine(host.Directory, "wit")

    /// Whether a program built for the host runs in a web page: its runner has an `index.html`, the page, as the browser
    /// host's has. `nanyx run` builds such a program and serves the directory it wrote, rather than running it.
    member host.RunsInPage = host.Runner |> Option.exists (fun runner -> System.IO.File.Exists(System.IO.Path.Combine(runner, "index.html")))

/// A def that is a part of its program, under a host that takes several (see `Host.TakesParts`).
type EntryPart =
    { /// The attribute that marks it, without its `@`, which names its field in the record `run` takes: `model`.
      Attribute: string
      /// The name of the def, or of what a root imports it as, which `EntryRoots.placed` replaces.
      Name: string }

/// A definition marked `@entry`, or with the attribute its host names in its place, and the call of its host's `run`
/// with it that `Attributes.applyAttributes` made up.
type EntryPoint =
    { /// The node of the attribute.
      Attribute: NodeId
      /// The name of the definition.
      Name: string
      Host: Host
      /// Where the entry point is passed to `run`: the attribute's span, which nothing else is checked at.
      Argument: SourceSpan
      /// The nodes of the call.
      Call: NodeId list
      /// The defs that are the fields of the entry point, where it is the record of a program's parts, which the compiler
      /// made up (see `EntryRoots` and `Attributes.recordOf`); none for one the program wrote. What is reported of a
      /// root's is at their places in its text, for `EntryRoots.placed` to move.
      Parts: EntryPart list }

module Hosts =
    /// The attribute that marks a program's entry point under a host whose manifest names no attributes of its own:
    /// `@entry def main = { ... }`.
    let entryAttribute = "entry"

    /// The attributes of a host whose manifest names none: `@entry`.
    let defaultEntries = [ { EntryAttribute.Name = entryAttribute; Optional = false } ]

    /// The attributes that mark an entry point under `host`; those of a library, which has no host, are `@entry` too, so
    /// that one in it is told it needs a host.
    let entriesOf (host: Host option) = host |> Option.map _.Entries |> Option.defaultValue defaultEntries

    /// The attributes of `host` as a message lists them: "`@entry`", or "`@model`, `@update` or `@view`".
    let shownEntries (host: Host option) = entriesOf host |> List.map (fun entry -> $"`@{entry.Name}`") |> Diagnostics.listedOr

    /// The function each host exports that takes the entry point and runs it.
    let runFunction = "run"

    /// Why `host` can't run a program, or a test build, with its files in memory: it has no root for it (see
    /// `Host.InMemory`).
    let noFilesInMemory (host: Host) =
        $"the host '{host.Package}' has no root that runs a program with its files in memory, which a host declares with `filesInMemory` in its manifest"

    /// The function each host's root may export that calls a function under the contexts it provides, and gives back
    /// what it returns: a component's export that requires contexts is called through it (see `providedExportName`).
    let provideFunction = "provide"

    /// The def `Attributes.applyAttributes` makes up for the export marked `@component` named `name` whose type
    /// requires contexts, which calls it through the host's `provide`, and which the component exports in its place.
    let providedExportName (name: string) = $"__component_{name}"

    /// The alias the module that declares the entry point imports the host under, which no name written in Nanyx can
    /// clash with.
    let importAlias = "__host"

    /// Whether `callee` is the host's `run`, as a module that declares an entry point calls it: as it writes the call,
    /// `__host.run`, or by the definition's name, which the call is written as once the module is checked
    /// (`nanyx.cli.host/cli.host:run`, see `DefinitionNames`).
    let isRun (callee: string) =
        callee = $"{importAlias}.{runFunction}"
        || Nanyx.Name.tryOfText callee |> Option.exists (fun name -> name.Definition = runFunction && name.Arguments = "" && name.Made.IsEmpty)

    /// The standard-library modules a host is written on, whose functions all require `HostRuntime`: the one that
    /// declares it, `nanyx/host.memory` and `nanyx/host.async`.
    let private runtimeModules = [ ModuleOrigin.hostRuntimeName; "host.memory"; "host.async" ]

    /// What the name of every host package ends in, `nanyx.cli.host`: the library a host runs programs against takes the
    /// name without it, `nanyx.cli`. A manifest is checked for it (`NYX0053`).
    let nameSuffix = ".host"

    /// The package of the console host the compiler ships: what a script runs under, unless it names another, and what
    /// `nanyx new` names.
    let consolePackage = "nanyx.cli.host"

    /// The package of the HTTP host the compiler ships, whose entry point answers a request: what `nanyx new --host`
    /// can name in place of the console host.
    let httpPackage = "nanyx.http.host"

    /// The package of the browser host the compiler ships, whose entry point is an app's `init`, `update` and `view`: what
    /// `nanyx new --host` can name in place of the console host.
    let browserPackage = "nanyx.browser.host"

    /// The package of the playground host the compiler ships, a stand-in for the console host in a web page: what a
    /// script runs under in the compiler built for the browser (`Nanyx.Browser`), unless it names another.
    let playgroundPackage = "nanyx.playground.host"

    /// The package of the test host the compiler ships, which a test build runs one test of a program's under (see
    /// `Package.testBuild`).
    let testPackage = "nanyx.test.host"

    /// The package of the linter host the compiler ships, which a lint build runs a linter's `lint` under (see
    /// `LintBuilds`).
    let lintPackage = "nanyx.analysis.host"

    /// The contexts the test host provides a test, by name: what its `run` passes a test build's entry point. A test
    /// may require only these (see `TestChecks`). `Async` is the host's own, so a test waits as a program does, and can
    /// call code that reads files through a `FileSystem` it loads itself.
    let testContexts = [ "Async"; "Console"; "Random" ]

    /// The contexts the test host provides a test marked `@test(#io)`: the console host's real `Console`, `Env` and
    /// `FileSystem`, with `Async` and the seeded `Random`, as every test has them (see `Attributes.ioTestArgument`).
    let ioTestContexts = [ "Async"; "Console"; "Env"; "FileSystem"; "Random" ]

    /// The module of the foreign functions a component's core module defines itself for its host's component root,
    /// reserved for it: `argument` and `result`, through which a `wasi:http/service` component's root takes the request
    /// it answers and gives the response (see the Components page of the docs). Only a host's package, or a host library
    /// it depends on, may declare one (see `reservedExternErrors`).
    let componentModule = "nanyx:component"

    /// The context a host is written on: raw reads and writes, which only a host may require.
    let runtimeContext = "HostRuntime"

    /// Whether the module `origin` may require `HostRuntime`: a module of the build host's own package, or of a host
    /// library it depends on, whose files `isHost` tells apart, or a module of the standard library a host is written on
    /// (see `runtimeModules`).
    let mayRequireRuntime (isHost: string -> bool) (origin: ModuleOrigin) =
        match origin with
        | StandardLibraryModule name -> List.contains name runtimeModules
        | SourceFile path -> isHost path
        | InMemory -> false

    /// The names of the contexts `contexts`, as the module names them, with the type variables among them left out.
    let private contextNames (contexts: Ty list) =
        contexts |> List.filter (function TyVar _ -> false | _ -> true) |> Unifier.tysToDisplayStrings Source

    /// `names`, each in quotes, joined by commas: `'Console', 'Random'`.
    let private quoted (names: string list) = names |> List.map (fun name -> $"'{name}'") |> String.concat ", "

    /// The contexts of the functions in `ty`, a function's or, for an entry that is a record, as the browser host's
    /// `init`, `update` and `view` are, those of its fields'.
    let rec private contextsOf (ty: Ty option) =
        match ty |> Option.map Unifier.unalias with
        | Some(TyFunc(_, _, contexts)) -> contexts
        | Some(TyRecord(fields, _)) -> fields.Values |> Seq.collect (Some >> contextsOf) |> List.ofSeq
        | _ -> []

    /// The lines that name each context of `found`, or of `required`, that `expected` doesn't provide, under `host`,
    /// if there are any.
    let private missingContextLines (host: Host) (expected: Ty option) (found: Ty option) (required: Ty list) =
        let provided = contextNames (contextsOf expected) |> Set.ofList
        let missing = contextNames (contextsOf found @ required) |> List.distinct |> List.filter (provided.Contains >> not)
        if missing.IsEmpty then ""
        // A component root may provide fewer contexts than its core root (see `componentRootErrors`): the program
        // may run under `nanyx run` all the same.
        elif host.IsComponent then
            let them = if missing.Length = 1 then "it" else "them"
            $"\n  it doesn't provide {quoted missing}: a component build of '{host.Package}' can't provide {them} yet, though `nanyx run` may"
        else $"\n  it doesn't provide {quoted missing}"

    /// The error for the field `field` of `entry`, an entry point that is a record, whose value, at `span`, is of type
    /// `found` where its host's `run` expects `expected` (see `EntryRecords`). It names each context the field requires
    /// that `run` doesn't provide. Where the field would fit the host but for `conflicts`, other fields that `run`'s type
    /// gives a type in common with it (see `EntryRecords.conflicts`), it is said not to fit those, and points to them.
    let fieldMismatch (entry: EntryPoint) (span: SourceSpan) (field: string) (conflicts: (string * SourceSpan) list) (found: Ty) (expected: Ty) =
        // An `#optional` part is passed in `#some`, which its program doesn't write.
        let expected, found =
            match Unifier.unalias expected, Unifier.unalias found with
            | TyUnion members, (TyTag("some", Some given) | TyUnion [ TyTag("some", Some given) ]) when not entry.Parts.IsEmpty ->
                members |> List.tryPick (function TyTag("some", Some taken) -> Some(taken, given) | _ -> None) |> Option.defaultValue (expected, found)
            | _ -> expected, found
        let shown = Unifier.tysToDisplayStrings Source [ expected; found ]
        // A part of a program is reported as the def it is (see `EntryRoots.placed`), not as a field.
        let part = entry.Parts |> List.tryFind (fun part -> part.Attribute = field)
        let isPart = part.IsSome
        let what = if isPart then "It" else $"Its field '{field}'"
        let headline =
            match conflicts with
            | [] -> $"{what} doesn't fit the host '{entry.Host.Import}'"
            | _ when isPart ->
                let others = conflicts |> List.map (fun (other, _) -> $"`@{other}`") |> Diagnostics.listed
                $"""It doesn't fit the {(if conflicts.Length = 1 then "def" else "defs")} marked {others}, which the host '{entry.Host.Import}' runs it with"""
            | _ ->
                let others = conflicts |> List.map (fun (other, _) -> $"'{other}'") |> Diagnostics.listed
                $"""{what} doesn't fit its {(if conflicts.Length = 1 then "field" else "fields")} {others}, which the host '{entry.Host.Import}' runs it with"""
        let error =
            Diagnostics.at
                DiagnosticCodes.EntryDoesNotFitHost
                span
                $"{headline}\n  expected: {shown.[0]}\n  found:    {shown.[1]}{Namesakes.lines expected found}{missingContextLines entry.Host (Some expected) (Some found) []}"
            |> Diagnostics.about (part |> Option.map _.Name |> Option.defaultValue entry.Name)
        conflicts
        |> List.fold (fun error (other, at) -> Diagnostics.withRelated at (if isPart then $"`@{other}` is here" else $"'{other}' is given here") error) error

    /// The error for an entry point that does not fit its host's `run`: `found` is the entry point's type, `required`
    /// the contexts it requires, and `expected` the type of `run`'s parameter, where they are known. It names each context
    /// the entry point requires that `run` doesn't provide.
    let entryMismatch (entry: EntryPoint) (found: Ty option) (required: Ty list) (expected: Ty option) =
        let unknown = TyPrimitive "?error"
        // The entry point's type with the contexts it requires, which its type in the module leaves to the requirements
        // recorded beside it: a context the host doesn't provide is why it doesn't fit (#2163).
        let withRequired =
            found
            |> Option.map (fun ty ->
                match Unifier.unalias ty with
                | TyFunc(input, output, contexts) -> TyFunc(input, output, contexts @ required |> List.distinct)
                | _ -> ty)
        // Shown together, so that the variables are named alike in both.
        let shown = Unifier.tysToDisplayStrings Source [ defaultArg expected unknown; defaultArg withRequired unknown ]
        // A program's parts together don't fit only where the host's `run` takes other fields than its manifest names.
        let what =
            match entry.Parts with
            | [] -> "It doesn't"
            | parts -> $"""With the defs marked {parts |> List.map (fun part -> $"`@{part.Attribute}`") |> Diagnostics.listed}, it doesn't"""
        Diagnostics.at
            DiagnosticCodes.EntryDoesNotFitHost
            entry.Argument
            $"{what} fit the host '{entry.Host.Import}'\n  expected: {shown.[0]}\n  found:    {shown.[1]}{missingContextLines entry.Host expected found required}"
        |> Diagnostics.about (entry.Parts |> List.tryHead |> Option.map _.Name |> Option.defaultValue entry.Name)

    /// The errors for `entry`, whose def writes no type, at each call in its body that needs a context its host doesn't
    /// provide it (see `InferState.ContextNeeds`), as a def whose type is written is told at each call that needs one
    /// it doesn't declare: the host fixes the contexts an entry point has, as such a type does. `found` is the entry
    /// point's type, `required` the contexts it requires, and `expected` the type of `run`'s parameter. None where the
    /// entry point has another shape than `expected`, or requires a context no call is known to need, which the error at
    /// `@entry` then says (see `entryMismatch`).
    let unprovidedAtCalls (state: InferState) (entry: EntryPoint) (found: Ty option) (required: Ty list) (expected: Ty option) =
        match found |> Option.map Unifier.unalias, expected |> Option.map Unifier.unalias with
        | Some(TyFunc(input, output, contexts)), Some(TyFunc(_, _, providedContexts) as expected) ->
            let provided = providedContexts |> List.choose ContextNeeds.contextName
            let isProvided name = provided |> List.exists (ContextNeeds.sameContext state name)
            let needs = ContextNeeds.unprovided state entry.Name isProvided
            let shapeFits = Solving.unify [ TyFunc(input, output, providedContexts), expected, Assignable, entry.Argument ] |> Result.isOk
            if needs.IsEmpty || not shapeFits || not (ContextNeeds.covers state needs isProvided (contexts @ required)) then None
            else
                let providedText = Unifier.tysToDisplayStrings Source providedContexts |> String.concat ", "
                needs
                |> List.collect (fun (context, calls) ->
                    // A context the host's core root provides, as `Tcp` is, may only be missing from a component build.
                    let advice =
                        if entry.Host.IsComponent && state.HostContexts |> Set.exists (ContextNeeds.sameContext state context) then
                            $"a component build of '{entry.Host.Package}' can't provide it yet, though `nanyx run` may"
                        else ContextNeeds.howToSupply state context
                    calls
                    |> List.map (fun (what, span) ->
                        Diagnostics.at
                            DiagnosticCodes.EntryDoesNotFitHost
                            span
                            $"{what} the context '{context}', which the host '{entry.Host.Import}' doesn't provide to the entry point '{entry.Name}': {advice}"
                        |> Diagnostics.about entry.Name
                        |> Diagnostics.withRelated entry.Argument $"'{entry.Name}' is the entry point, which the host runs with [{providedText}]"))
                |> Some
        | _ -> None

    /// `errors` with the error that an entry point among `entries` doesn't fit its host replaced by what `atCalls` says
    /// of it: the errors at the calls in its body that need contexts the host doesn't provide, where it fits but for
    /// those (see `unprovidedAtCalls`).
    let withUnprovidedAtCalls (entries: EntryPoint list) (atCalls: EntryPoint -> Diagnostic list option) (errors: Diagnostic list) =
        errors
        |> List.collect (fun diagnostic ->
            let unfit (entry: EntryPoint) = diagnostic.Code = DiagnosticCodes.EntryDoesNotFitHost.Code && diagnostic.Span = Some entry.Argument
            match entries |> List.tryFind unfit |> Option.bind atCalls with
            | Some calls -> calls
            | None -> [ diagnostic ])

    /// `errors` without a `Typed` said to be missing where an entry point doesn't fit its host, as `mismatches` says: the
    /// variables of the host's `run` are then unsettled, and the browser host's `run` requires the `Typed` of its model
    /// and its message, which only a settled type has.
    let withoutUnsettledTyped (mismatches: Diagnostic list) (errors: Diagnostic list) =
        let unfitting = mismatches |> List.exists (fun diagnostic -> diagnostic.Code = DiagnosticCodes.EntryDoesNotFitHost.Code)
        // Said of the call of `run` the entry point is passed to, which is named as the module imports it.
        let unsettled (diagnostic: Diagnostic) =
            diagnostic.Code = DiagnosticCodes.MissingContextMembers.Code
            && diagnostic.Subject = Some TypeValues.typedContext
            && diagnostic.Message.StartsWith $"'{importAlias}.{runFunction}'"
        if unfitting then errors |> List.filter (unsettled >> not) else errors

    /// The error for an export marked `@component`, `export`, that requires contexts its host's root doesn't provide:
    /// `required` is the contexts it requires, and `provides` the type of the parameter of the root's `provide`, if it
    /// has one.
    let exportMismatch (export: EntryPoint) (required: Ty list) (provides: Ty option) =
        let provided =
            match provides |> Option.map Unifier.unalias with
            | Some(TyFunc(_, _, contexts)) -> contextNames contexts |> Set.ofList
            | _ -> Set.empty
        let missing = contextNames required |> List.distinct |> List.filter (provided.Contains >> not)
        let said = if missing.IsEmpty then "contexts" else quoted missing
        Diagnostics.at
            DiagnosticCodes.EntryDoesNotFitHost
            export.Argument
            $"'{export.Name}' requires {said}, which the host '{export.Host.Import}' doesn't provide: a component's export runs under the contexts its host's root provides"
        |> Diagnostics.about export.Name

    /// The error for an export marked `@component`, `export`, that requires contexts, under `host`, whose root has no
    /// `provide` to run it under them.
    let unprovidedExport (host: Host) (export: EntryPoint) =
        Diagnostics.at
            DiagnosticCodes.EntryDoesNotFitHost
            export.Argument
            $"'{export.Name}' requires contexts, and the host '{host.Import}' provides none to a component's exports: its root has no '{provideFunction}'"
        |> Diagnostics.about export.Name

    /// The error for a host's component root whose `run`, of type `componentRun`, declared at `span`, provides a context
    /// its core root's `run`, of type `coreRun`, doesn't: a program written for the component would not run under
    /// `nanyx run`. It may provide fewer, one whose WASI interface no runtime yet serves (#3406): a program that requires
    /// one is then an error at its entry point in a component build alone (see `entryMismatch`).
    let componentRootErrors (host: Host) (span: SourceSpan) (componentRun: Ty) (coreRun: Ty) =
        let provided (run: Ty) =
            match Unifier.unalias run with
            | TyFunc(parameter, _, _) ->
                match Unifier.unalias parameter with
                | TyFunc(_, _, contexts) -> contextNames contexts
                | _ -> []
            | _ -> []
        let core = provided coreRun
        let root = host.Component |> Option.map _.CoreRoot |> Option.defaultValue host.Module
        match provided componentRun |> List.filter (fun name -> not (List.contains name core)) with
        | [] -> []
        | extra ->
            [ Diagnostics.at
                  DiagnosticCodes.ComponentRootContextsDiffer
                  span
                  $"The component root's '{runFunction}' provides {quoted extra}, which the core root '{host.Package}/{root}' doesn't: a component root provides no context its core root doesn't" ]

    /// The errors for each foreign function of `componentModule` that the module `origin` declares, unless it may require
    /// `HostRuntime` (see `mayRequireRuntime`, with `isHost`): the module is the compiler's own.
    let reservedExternErrors (isHost: string -> bool) (origin: ModuleOrigin) (module': Module) : Diagnostic list =
        if mayRequireRuntime isHost origin then
            []
        else
            let rec externs (items: TopLevelItem list) =
                items
                |> List.collect (fun item ->
                    match item.Kind with
                    | Def (ValueDef(_, name, _, Kind (ExternSyntax.Import(importModule, _)))) when importModule = componentModule -> [ name, item.Span ]
                    | ModuleBlock(_, blockItems) -> externs blockItems
                    | _ -> [])
            externs module'
            |> List.map (fun (name, span) ->
                Diagnostics.at
                    DiagnosticCodes.ReservedExternModule
                    span
                    $"'{name}' imports from \"{componentModule}\", which is the compiler's own, for a host's component root: only a host's package, and the host libraries it depends on, may")

    /// Whether `ty` is the context `HostRuntime`, as the module names it (`HostRuntime`, or `r.HostRuntime` under an
    /// alias).
    let private isRuntime (ty: Ty) =
        let named (name: string) = name = runtimeContext || name.EndsWith("." + runtimeContext)
        match ty with
        | TyAlias(name, _, _) when named name -> true
        | _ ->
            match Unifier.unalias ty with
            | TyApply(name, _) -> named name
            | TyNominal(id, _, _, _) -> named id.Name
            | _ -> false

    let private runtimeError (span: SourceSpan) (what: string) =
        Diagnostics.at
            DiagnosticCodes.HostRuntimeOutsideHost
            span
            $"{what} requires the context '{runtimeContext}', which only a host's package, and the host libraries it depends on, may require: use the contexts the host provides, such as 'Console'"

    /// The errors for each place a module that is not a host (see `mayRequireRuntime`, with `isHost`) requires `HostRuntime`: each of
    /// its top-level defs that requires it, as `contextTypes` (by symbol) has its contexts or a call in it does, other
    /// than its foreign functions, which any module may declare (see `ExternSyntax`), and each call at its top level that
    /// requires it, other than the calls of the host's `run` that its entry points make, and of its `provide` that the
    /// defs an export that requires contexts is called through make (`entries`), and those defs (`wrappers`). A call requires it
    /// when the runtime provides it there (`providers`, by the call's node), or when the def it calls requires it
    /// (`calleeContexts`, by the call's node): `HostRuntime` has no members, so nothing else records where it is needed.
    let runtimeErrors
        (isHost: string -> bool)
        (origin: ModuleOrigin)
        (entries: EntryPoint list)
        (wrappers: Set<string>)
        (symbols: Map<SymbolId, Symbol>)
        (contextTypes: Map<SymbolId, Ty list>)
        (providers: Map<NodeId, ProvidedContext list>)
        (calleeContexts: NodeId -> Ty list)
        (module': Module)
        : Diagnostic list =
        if mayRequireRuntime isHost origin then
            []
        else
            let startCalls = entries |> List.collect _.Call |> Set.ofList
            let needsRuntime (expr: Expression) =
                not (startCalls.Contains expr.Id)
                && (calleeContexts expr.Id |> List.exists isRuntime
                    || providers
                       |> Map.tryFind expr.Id
                       |> Option.exists (List.exists (fun provided -> provided.Provider = FromRuntime && isRuntime provided.Context)))
            let rec defs (items: TopLevelItem list) =
                items
                |> List.collect (fun item ->
                    match item.Kind with
                    | Def (ValueDef(_, _, _, Kind (ExternSyntax.Import _))) -> []
                    | Def (ValueDef(_, name, _, _)) when wrappers.Contains name -> []
                    | Def (ValueDef(_, name, _, value)) -> [ name, item, value ]
                    | ModuleBlock(_, blockItems) -> defs blockItems
                    | _ -> [])
            let declared = symbols |> Map.values |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue) |> List.ofSeq
            let defErrors =
                defs module'
                |> List.choose (fun (name, item, value) ->
                    declared
                    |> List.tryFind (fun symbol -> symbol.Name = name && SourceSpan.contains item.Span symbol.Declaration)
                    |> Option.filter (fun symbol ->
                        contextTypes |> Map.tryFind symbol.Id |> Option.exists (List.exists isRuntime)
                        || SyntaxTree.expressionsWithin value |> List.exists needsRuntime))
                |> List.sortBy _.Declaration.Start
                |> List.map (fun symbol -> runtimeError symbol.Declaration $"'{symbol.Name}'")
            let callErrors =
                module'
                |> List.choose (function
                    | Kind (Expr _) as item -> Some item
                    | _ -> None)
                |> List.collect SyntaxTree.ofItem
                |> List.collect SyntaxTree.expressionsWithin
                |> List.filter needsRuntime
                |> List.map (fun expr ->
                    match expr.Kind with
                    | FunctionCall(name, _, _)
                    | Pipe(_, name, _, _) -> runtimeError expr.Span $"'{name}'"
                    | _ -> runtimeError expr.Span "This call")
            defErrors @ callErrors

/// Host libraries: packages that hosts are written on, which may require `HostRuntime` (see `field`).
module HostLibraries =
    open Parser.Program.DataValues

    /// The field of a package's `package` that declares it a host library: `hostLibrary = true`. A host library's
    /// modules may require `HostRuntime`, as a host's own do, so that hosts share what they are written on: the build
    /// host's package and the host libraries it depends on are the code that reaches the outside world (see the Hosts
    /// page of the docs).
    let field = "hostLibrary"

    /// Whether the package whose manifest is `manifest` declares itself a host library.
    let declares (manifest: DataValue) : bool =
        match manifest.Data with
        | DataRecord top ->
            match DataValue.field "package" top with
            | Some { DataField.Value = { DataValue.Data = DataRecord package } } ->
                match DataValue.field field package with
                | Some { DataField.Value = { DataValue.Data = DataBool declared } } -> declared
                | _ -> false
            | _ -> false
        | _ -> false

