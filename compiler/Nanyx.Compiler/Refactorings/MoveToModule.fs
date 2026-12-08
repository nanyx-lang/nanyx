/// Move to module: on the name of a top-level def or type of a package's file, move it, with its doc comment and
/// attributes, to another module of the package, and a type with the definitions attached to it, mending the imports of
/// every file it touches. Positions are character offsets into the source as the parser saw it, with line endings
/// normalised to `\n`, as for `Hover`.
module NyxCompiler.Refactorings.MoveToModule

open System.IO
open System.Text.RegularExpressions
open Parser.Program
open NyxCompiler
open Nanyx.Formatter
open NyxCompiler.Refactorings.RefactoringText

/// What an import a move needs brings in: names, as `import shapes as (Point, origin)` selects them, or everything
/// under an alias, as `import nanyx/string as t`.
type private Brings =
    | Names of string list
    | Aliased of string

/// A change a move makes to a file's imports of one module or file: `Matches` finds its imports, `Source` is how a new
/// import writes it, `Remove` are names no longer to select from it, and `Add` is what it must bring in, if anything.
type private ImportChange =
    { Matches: ImportItem -> bool
      Source: string
      Remove: string list
      Add: Brings option }

/// A move being planned: the file it moves from, by its path, normalised text and compile, the module that file
/// declares, its package's name, the name at the request, the spans of the items that move, each from its doc comment
/// or attributes, and the top-level symbols they declare.
type private Move =
    { File: string
      Source: string
      Syntax: Module
      Typed: TypedModule
      Result: CompileResult
      Home: string
      Package: string
      Name: string
      Ranges: (int * int) list
      Moved: Symbol list }

    /// Whether `span` is in the code that moves.
    member this.Within(span: SourceSpan) =
        this.Ranges |> List.exists (fun (start, finish) -> start <= span.Start && span.End <= finish)

/// The top-level def or type whose name is written at `offset`, with its name.
let private definitionAt (source: string) (syntax: Module) (offset: int) : (TopLevelItem * string) option =
    syntax
    |> List.tryPick (fun item ->
        let named (keyword: string) (name: string) =
            let found = Regex.Match(SourceSpan.textIn source item.Span, $@"\b{keyword}\s+(?<name>{Regex.Escape name})(?![\w.])")
            let start = item.Span.Start + found.Groups["name"].Index
            if found.Success && start <= offset && offset <= start + name.Length then Some (item, name) else None
        if SourceSpan.isNone item.Span then None
        else
            match item.Kind with
            | Def (ValueDef(_, name, _, _)) -> named "def" name
            | Def (TypeDef(name, _, _, _)) -> named "type" name
            | _ -> None)

/// The name an import selects to bring in what `name` names: a type for a definition attached to it, `Point` for
/// `Point.show`, or else the name itself.
let private selectable (name: string) =
    match name.IndexOf '.' with
    | -1 -> name
    | dot -> name.Substring(0, dot)

/// What an import selects to bring in each of `symbols`, sorted.
let private selectionOf (symbols: Symbol list) = symbols |> List.map (fun symbol -> selectable symbol.Name) |> List.distinct |> List.sort

/// Whether `symbol` is a top-level def or type.
let private isTopLevel (symbol: Symbol) = symbol.Kind = TopLevelValue || symbol.Kind = TypeDefinition

/// Whether `item` imports the module `name` of the package `package`, as `import shapes` or `import app/shapes` does.
let private importsModule (package: string) (name: string) (item: ImportItem) =
    match item.Source with
    | ModuleImport imported -> imported = name || imported = $"{package}/{name}"
    | PathImport _ -> false

/// The change that makes a file import `names` from the module `name` of the package `package`.
let private importing (package: string) (name: string) (names: string list) =
    { Matches = importsModule package name; Source = name; Remove = []; Add = Some (Names names) }

/// The top-level import statements of `syntax`, written before its first definition, each with its items.
let private importStatements (syntax: Module) =
    let firstDefinition =
        syntax |> List.tryPick (fun item -> match item.Kind with Def _ when not (SourceSpan.isNone item.Span) -> Some item.Span.Start | _ -> None)
    syntax
    |> List.choose (fun item ->
        match item.Kind with
        | Import items when not (SourceSpan.isNone item.Span) && firstDefinition |> Option.forall (fun start -> item.Span.Start < start) -> Some (item, items)
        | _ -> None)

/// The edit to the import `item`, one of the import statements `statements` of `source`, that makes it select
/// `selection`: it is written anew, or removed, with its statement if it is the statement's only item, when it would
/// bring in nothing.
let private reselected (source: string) (statements: (TopLevelItem * ImportItem list) list) (item: ImportItem) (selection: (Identifier * SourceSpan) list) =
    if selection.IsEmpty && item.Alias.IsNone then
        match statements |> List.tryFind (fun (_, items) -> items = [ item ]) with
        | Some (statement, _) -> let start, finish = OrganiseImports.wholeLines source statement.Span.Start statement.Span.End in start, finish, ""
        | None -> item.Span.Start, item.Span.End, ""
    else
        item.Span.Start, item.Span.End, OrganiseImports.written { item with Selection = (if selection.IsEmpty then None else Some selection) }

/// The edits to `source`, whose syntax is `syntax`, that make `change` to its imports, with the import it needs written
/// anew, if none of them brings in what it adds: the import item that selects names written with the names it adds and
/// without those it removes, and an import that brings everything in left as it is.
let private changeEdits (source: string) (statements: (TopLevelItem * ImportItem list) list) (change: ImportChange) =
    let matching = statements |> List.collect snd |> List.filter change.Matches
    let bringsAll = matching |> List.exists (fun item -> item.Alias.IsNone && item.Selection.IsNone)
    let extended =
        match change.Add with
        | Some (Names names) when not bringsAll ->
            matching |> List.tryFind (fun item -> item.Alias.IsNone && item.Selection.IsSome) |> Option.map (fun item -> item.Span, names)
        | _ -> None
    let edits =
        matching
        |> List.choose (fun item ->
            item.Selection
            |> Option.bind (fun selection ->
                let kept = selection |> List.filter (fun (name, _) -> not (List.contains name change.Remove))
                let added =
                    match extended with
                    | Some (span, names) when span = item.Span -> names |> List.filter (fun name -> not (kept |> List.exists (fst >> (=) name)))
                    | _ -> []
                if kept.Length = selection.Length && added.IsEmpty then None
                else Some (reselected source statements item (kept @ (added |> List.map (fun name -> name, SourceSpan.none))))))
    let needed =
        match change.Add with
        | Some (Aliased alias) when not (matching |> List.exists (fun item -> item.Alias = Some alias)) -> Some $"{change.Source} as {alias}"
        | Some (Names names) when not bringsAll && extended.IsNone -> Some $"""{change.Source} as ({String.concat ", " names})"""
        | _ -> None
    edits, needed

/// The edits to `source`, whose syntax is `syntax`, that make each of `changes` to its imports, with a new import
/// statement for the imports none of them could add to, after the last import, or after the module's line.
let private importEdits (source: string) (syntax: Module) (changes: ImportChange list) : (int * int * string) list =
    let statements = importStatements syntax
    // Two changes to the imports of one module would each write its import anew, so they are made as one.
    let merged =
        changes
        |> List.groupBy _.Source
        |> List.map (fun (_, changes) ->
            let names = changes |> List.collect (fun change -> match change.Add with Some (Names names) -> names | _ -> []) |> List.distinct |> List.sort
            let aliased = changes |> List.tryPick (fun change -> match change.Add with Some (Aliased alias) -> Some alias | _ -> None)
            { changes.Head with
                Remove = changes |> List.collect _.Remove
                Add =
                    match aliased, names with
                    | Some alias, _ -> Some (Aliased alias)
                    | None, [] -> None
                    | None, names -> Some (Names names) })
    let made = merged |> List.map (changeEdits source statements)
    let additions = made |> List.choose snd
    let added =
        match additions, statements with
        | [], _ -> []
        | _, _ :: _ ->
            let last, _ = List.last statements
            [ last.Span.End, last.Span.End, additions |> List.map (fun addition -> $"\nimport {addition}") |> String.concat "" ]
        | _, [] ->
            let text = additions |> List.map (fun addition -> $"import {addition}") |> String.concat "\n"
            match syntax |> List.tryFind (fun item -> match item.Kind with ModuleDecl _ -> not (SourceSpan.isNone item.Span) | _ -> false) with
            | Some declaration -> [ declaration.Span.End, declaration.Span.End, "\n\n" + text ]
            | None -> [ 0, 0, text + "\n\n" ]
    (made |> List.collect fst) @ added

/// Each import of the old module the moved code uses, with what the module `target` must import to have it too: an
/// aliased import whole, and otherwise the names used through it. Imports of `target` itself are left out, since what
/// they bring in is the target's own.
let private importsUsed (move: Move) (target: string) : ImportChange list =
    let imports = SyntaxTree.allImports move.Syntax
    let expressions = Hover.allExpressions move.Syntax
    let named =
        (expressions
         |> List.filter (fun expr -> move.Within expr.Span)
         |> List.choose (fun expr ->
             match expr.Kind with
             | IdentifierExpr name
             | FunctionCall(name, _, _)
             | Pipe(_, name, _, _) -> Some (expr.Id, name)
             | _ -> None))
        @ ((move.Syntax |> List.collect SyntaxTree.topLevelTypes) @ (expressions |> List.collect SyntaxTree.expressionTypes)
           |> List.collect TypeExpr.within
           |> List.filter (fun typeExpr -> move.Within typeExpr.Span)
           |> List.choose (fun typeExpr ->
               match typeExpr.Kind with
               | TypeName name
               | TypeApply(name, _) -> Some (typeExpr.Id, name)
               | _ -> None))
    named
    |> List.choose (fun (id, name) ->
        move.Typed.ImportReferences
        |> Map.tryFind id
        |> Option.bind move.Typed.Symbols.TryFind
        |> Option.bind (fun symbol -> imports |> List.tryFind (fun item -> item.Span = symbol.Declaration))
        |> Option.filter (fun item -> not (importsModule move.Package target item))
        |> Option.map (fun item -> item, name))
    |> List.groupBy (fun (item, _) -> item.Span)
    |> List.map (fun (_, uses) ->
        let item = fst uses.Head
        let sameSource (other: ImportItem) = other.Source = item.Source
        let source = OrganiseImports.written { item with Alias = None; Selection = None }
        match item.Alias with
        | Some alias -> { Matches = sameSource; Source = source; Remove = []; Add = Some (Aliased alias) }
        | None -> { Matches = sameSource; Source = source; Remove = []; Add = Some (Names (uses |> List.map (snd >> selectable) |> List.distinct |> List.sort)) })

/// The top-level symbols of `moduleFile`'s compile.
let private symbolsOf (moduleFile: Rename.ModuleFile) =
    moduleFile.Result.Typed |> Option.map (fun typed -> typed.Symbols |> Map.values |> List.ofSeq) |> Option.defaultValue []

/// What a move uses and is used by: the old module's own names the moved code uses, those of what moves that the old
/// module still uses, and each other file of the package with what moves that it uses.
type private Uses =
    { FromHome: Symbol list
      StillUsed: Symbol list
      Others: (Rename.ModuleFile * Symbol list) list }

/// What `move` uses and is used by, in `files`, every source file of the package.
let private usesIn (move: Move) (files: Rename.ModuleFile list) : Uses =
    let referenced =
        Definition.referenceSites move.Result |> List.choose (fun (span, id) -> move.Typed.Symbols.TryFind id |> Option.map (fun symbol -> span, symbol))
    let fromHome =
        referenced
        |> List.filter (fun (span, symbol) -> move.Within span && symbol.Declaration.File = move.File && isTopLevel symbol && not (move.Within symbol.Declaration))
        |> List.map snd
        |> List.distinctBy _.Name
    let stillUsed =
        referenced
        |> List.filter (fun (span, symbol) -> not (move.Within span) && move.Moved |> List.exists (fun moved -> moved.Id = symbol.Id))
        |> List.map snd
        |> List.distinctBy _.Name
    let usesOf (moduleFile: Rename.ModuleFile) =
        symbolsOf moduleFile
        |> List.filter (fun symbol -> move.Moved |> List.exists (Definition.sameSymbol symbol) && not (Definition.referencesTo moduleFile.Result symbol).IsEmpty)
    { FromHome = fromHome
      StillUsed = stillUsed
      Others = files |> List.filter (fun moduleFile -> not (PackageModules.samePath moduleFile.Path move.File)) |> List.map (fun moduleFile -> moduleFile, usesOf moduleFile) }

/// The modules from `target` back to it, if the imports of `texts`, the text of each source file of the package of
/// `move` once it is made, by path, make a cycle through it. Compiling the package would report the cycle too, as
/// `NYX0004` at each import on it, but it is found here first so the refusal can name the modules on it in order.
let private cycle (move: Move) (target: string) (texts: (string * string) list) =
    let edges =
        texts
        |> List.collect (fun (path, text) ->
            match Api.parseModuleFile path text with
            | Ok syntax ->
                let name = syntax |> List.tryPick (fun item -> match item.Kind with ModuleDecl(_, name) -> Some name | _ -> None)
                SyntaxTree.allImports syntax
                |> List.choose (fun item ->
                    match name, item.Source with
                    | Some name, ModuleImport imported ->
                        Some (name, (if imported.StartsWith(move.Package + "/") then imported.Substring(move.Package.Length + 1) else imported))
                    | _ -> None)
            | Error _ -> [])
        |> List.filter (fun (from, imported) -> from <> imported)
    // Each import the move adds is to or from the target, so a cycle it makes goes through the target.
    let rec pathBack (seen: Set<string>) (path: string list) (from: string) =
        edges
        |> List.filter (fst >> (=) from)
        |> List.map snd
        |> List.tryPick (fun next ->
            if next = target then Some (List.rev (next :: path))
            elif seen.Contains next then None
            else pathBack (seen.Add next) (next :: path) next)
    pathBack Set.empty [ target ] target

/// Why `move` to the module `target`, whose file among `files` is `targetModule`, can't be made, if it can't, given what
/// it uses and is used by.
let private refusal (move: Move) (target: string) (targetModule: Rename.ModuleFile) (uses: Uses) =
    let hidden = uses.FromHome |> List.tryFind (fun symbol -> not symbol.IsExported)
    let clash =
        symbolsOf targetModule
        |> List.tryFind (fun symbol -> isTopLevel symbol && symbol.Declaration.File = targetModule.Path && move.Moved |> List.exists (fun moved -> moved.Name = symbol.Name))
    let unexported = uses.StillUsed |> List.tryFind (fun symbol -> not symbol.IsExported)
    let aliased =
        uses.Others
        |> List.tryPick (fun (moduleFile, used) ->
            moduleFile.Result.Syntax
            |> Option.map SyntaxTree.allImports
            |> Option.defaultValue []
            |> List.filter (importsModule move.Package move.Home)
            |> List.tryPick (fun imported ->
                match imported.Alias with
                | Some alias when not (used |> List.forall (fun symbol -> imported.Selection |> Option.exists (List.exists (fst >> (=) (selectable symbol.Name))))) ->
                    Some $"{Path.GetFileName moduleFile.Path} uses `{move.Name}` through the alias `{alias}` of `{move.Home}`: import it by name there first"
                | _ -> None))
    match hidden, clash, unexported with
    | Some hidden, _, _ -> Some $"`{move.Name}` uses `{hidden.Name}`, which `{move.Home}` doesn't export: export it, or move it first"
    | None, Some clash, _ -> Some $"`{target}` has a `{clash.Name}` already"
    | None, None, Some used -> Some $"`{move.Home}` still uses `{used.Name}`, which would have to be exported from `{target}`: export it first"
    | None, None, None -> aliased

/// The text of each of `files` once `move` to the module `target`, in `targetFile`, is made, laid out with `options`:
/// the moved code at the end of the target's file, which imports what it uses, taken from the old module's file, which
/// imports what it still uses of it, and each other file that uses it importing it from the target.
let private moved (options: Formatter.Options) (move: Move) (target: string) (targetFile: string) (uses: Uses) (files: Rename.ModuleFile list) =
    let homeEdits =
        let removals = move.Ranges |> List.map (fun (start, finish) -> let start, finish = removal move.Source start finish in start, finish, "")
        let imports = if uses.StillUsed.IsEmpty then [] else importEdits move.Source move.Syntax [ importing move.Package target (selectionOf uses.StillUsed) ]
        removals @ imports
    let movedText = move.Ranges |> List.map (fun (start, finish) -> move.Source.Substring(start, finish - start)) |> String.concat "\n\n"
    let editsOf (moduleFile: Rename.ModuleFile) (used: Symbol list) =
        match moduleFile.Result.Syntax with
        | None -> []
        | Some syntax ->
            // Each import of the old module stops selecting what moves.
            let fromHome = if used.IsEmpty then [] else [ { Matches = importsModule move.Package move.Home; Source = move.Home; Remove = selectionOf used; Add = None } ]
            if PackageModules.samePath moduleFile.Path targetFile then
                let needed = if uses.FromHome.IsEmpty then [] else [ importing move.Package move.Home (selectionOf uses.FromHome) ]
                let ending = moduleFile.Source.TrimEnd().Length
                (ending, moduleFile.Source.Length, $"\n\n{movedText}\n") :: importEdits moduleFile.Source syntax (fromHome @ needed @ importsUsed move target)
            elif used.IsEmpty then []
            else importEdits moduleFile.Source syntax (fromHome @ [ importing move.Package target (selectionOf used) ])
    // What the old module's file had last may have moved, leaving the blank lines before it.
    let ended (text: string) = text.TrimEnd() + "\n"
    files
    |> List.map (fun moduleFile ->
        if PackageModules.samePath moduleFile.Path move.File then moduleFile.Path, ended (appliedAndFormatted options moduleFile.Path move.Source homeEdits)
        else
            let used = uses.Others |> List.tryPick (fun (other, used) -> if other.Path = moduleFile.Path then Some used else None) |> Option.defaultValue []
            match editsOf moduleFile used with
            | [] -> moduleFile.Path, moduleFile.Source
            | edits -> moduleFile.Path, appliedAndFormatted options moduleFile.Path moduleFile.Source edits)

/// The offer titled `title` that makes `move` to the module `target`, given `texts`, the text of each of `files` once it
/// is made: refused if the imports would make a cycle, or if `recompile` finds a new error in them, and otherwise the
/// edits to each file that changes.
let private checkedMove
    (title: string)
    (move: Move)
    (target: string)
    (files: Rename.ModuleFile list)
    (texts: (string * string) list)
    (recompile: (string * string) list -> CompileResult list)
    =
    let refused reason = Refused(title, RefactoringKind.Move, reason)
    let isHome (moduleFile: Rename.ModuleFile) = PackageModules.samePath moduleFile.Path move.File
    let before (moduleFile: Rename.ModuleFile) = if isHome moduleFile then move.Source else moduleFile.Source
    let newError () =
        List.zip3 files texts (recompile texts)
        |> List.tryPick (fun (file, (path, _), after) ->
            newError file.Result after
            |> Option.map (fun reason -> if isHome file || reason = "" then reason else $"{reason} (in {Path.GetFileName path})"))
    match cycle move target texts with
    | Some path -> refused $"""The imports would make a cycle: {path |> List.map (fun name -> $"`{name}`") |> String.concat " imports "}"""
    | None ->
        match newError () with
        | Some reason -> refused $"The result would not compile{reason}"
        | None ->
            let changes =
                List.zip files texts
                |> List.filter (fun (file, (_, text)) -> before file <> text)
                |> List.map (fun (file, (path, text)) -> difference path (before file) text)
            Available { Title = title; Kind = RefactoringKind.Move; Edits = changes; Rename = None }

/// The offer that makes `move` to the module `target`, in `targetFile`, decided when it is picked.
let private offer
    (options: Formatter.Options)
    (move: Move)
    (package: unit -> Rename.ModuleFile list option)
    (recompile: (string * string) list -> CompileResult list)
    (target: string, targetFile: string)
    =
    let title = $"Move `{move.Name}` to `{target}`"
    let refused reason = Refused(title, RefactoringKind.Move, reason)
    Deferred(title, RefactoringKind.Move, fun () ->
        match package () with
        | None -> refused "The files of the package can't be read"
        | Some files ->
            let files = files |> List.map (fun moduleFile -> { moduleFile with Source = normalised moduleFile.Source })
            let uses = usesIn move files
            match files |> List.tryFind (fun moduleFile -> PackageModules.samePath moduleFile.Path targetFile) with
            | None -> refused $"No file of the package declares the module `{target}`"
            | Some targetModule ->
                match refusal move target targetModule uses with
                | Some reason -> refused reason
                | None -> checkedMove title move target files (moved options move target targetFile uses files) recompile)

/// The offers at `offset` in `source`, the text of the root module of `result` compiled as `file`, laid out with
/// `options`: on the name of a top-level def or type of a package's file, one for each other module of the package,
/// each of `modules` but the file's own, by its name and the file it is in. Each moves the def, with the comments and
/// attributes above it, or the type with the definitions attached to it, to the end of the other module's file. The
/// moved code imports there what it used from its old module, which must export it, and the imports of its old module
/// it used; every file that used it imports it from its new module, its old module among them if it still uses it,
/// which only an exported def allows, and a name is taken out of an import of the old module that selected it.
/// `package` gives every source file of the package, compiled, and `recompile` compiles them again, given each one's
/// path and text, in the order given. Refused for a file in no package, for a definition attached to a type of its
/// module, which moves only with the type, where the other module has the name already, where a file uses it through
/// an alias of its old module, and where the result would not compile, with the first new error, as an import cycle.
/// Empty elsewhere, and where the module did not type-check.
let at
    (options: Formatter.Options)
    (file: string)
    (source: string)
    (result: CompileResult)
    (offset: int)
    (modules: unit -> (string * string) list)
    (package: unit -> Rename.ModuleFile list option)
    (recompile: (string * string) list -> CompileResult list)
    : Offer list =
    let source = normalised source
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        match definitionAt source syntax offset with
        | None -> []
        | Some (item, name) ->
            let generic = $"Move `{name}` to another module"
            let attachedToOwnType =
                selectable name <> name
                && typed.Symbols |> Map.exists (fun _ symbol -> symbol.Kind = TypeDefinition && symbol.Name = selectable name && symbol.Declaration.File = file)
            match (if file = "" then None else NyxCompiler.Package.nameFor file), result.ModuleName with
            | None, _ -> [ Refused(generic, RefactoringKind.Move, "The file is in no package, so there is no other module to move it to") ]
            | Some _, None -> []
            | Some _, Some _ when attachedToOwnType ->
                [ Refused(generic, RefactoringKind.Move, $"`{name}` is attached to `{selectable name}`, and moves only with it: move the type") ]
            | Some packageName, Some home ->
                // A type moves with the definitions attached to it.
                let attached =
                    match item.Kind with
                    | Def (TypeDef _) ->
                        syntax
                        |> List.filter (fun other ->
                            not (SourceSpan.isNone other.Span)
                            && match other.Kind with
                               | Def (ValueDef(_, attached, _, _)) -> attached.StartsWith(name + ".")
                               | _ -> false)
                    | _ -> []
                let ranges = item :: attached |> List.sortBy (fun item -> item.Span.Start) |> List.map (fun item -> insertionPoint source syntax item.Span.Start, item.Span.End)
                let move =
                    { File = file
                      Source = source
                      Syntax = syntax
                      Typed = typed
                      Result = result
                      Home = home
                      Package = packageName
                      Name = name
                      Ranges = ranges
                      Moved = [] }
                let move =
                    { move with
                        Moved = typed.Symbols |> Map.values |> Seq.filter (fun symbol -> isTopLevel symbol && symbol.Declaration.File = file && move.Within symbol.Declaration) |> List.ofSeq }
                match modules () |> List.filter (fun (other, _) -> other <> home) with
                | [] -> [ Refused(generic, RefactoringKind.Move, "The package has no other module to move it to") ]
                | targets -> targets |> List.map (offer options move package recompile)
    | _ -> []
