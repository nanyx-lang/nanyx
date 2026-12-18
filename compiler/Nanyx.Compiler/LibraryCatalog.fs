/// The standard library as an editor's library browser lists it: each module with its doc comment, and what each
/// exports, with its kind, whether a type is protected or private, its signature as hover writes it, its doc comment and the import it needs. It is read from
/// the same compile of each module as the library's reference (see `StandardLibraryDocs`), made once per process.
module NyxCompiler.LibraryCatalog

open System
open System.Collections.Concurrent
open Parser.Program

/// What kind of name a module exports.
type ExportKind =
    /// A def whose type is a function's.
    | Function
    /// A def of any other type.
    | Value
    /// A type that is not a context.
    | Type
    | Context
    /// A def attached to the type `attachedTo` (`string.trim` to `string`).
    | Attached of attachedTo: string

/// A name a module exports.
type LibraryExport =
    { /// As source writes it: `string.trim`.
      Name: string
      Kind: ExportKind
      /// For a nominal type or context, whether it is protected or private (see `Definition.nominalKindOf`).
      Nominal: Definition.NominalKind option
      /// As hover writes the declaration: `def trim: string -> string`, or the type's definition.
      Signature: string
      /// The doc comment, as Markdown with its links written out.
      Doc: string option
      /// The import that brings the name in, `import nanyx/string`; `None` for the prelude's, which need none.
      Import: string option
      /// Where it is declared, in the library's file named by its import path (`nanyx/string.nyx`).
      Declaration: SourceSpan }

/// A module of the standard library: its import path, `nanyx/string`, and its doc comment.
type LibraryModule = { Name: string; Doc: string option }

/// The compile of each module, by its name, made the first time it is asked for.
let private compiled = ConcurrentDictionary<string, Lazy<CompileResult>>()

let private compileOf (moduleName: string) =
    compiled.GetOrAdd(moduleName, fun name -> lazy (StandardLibraryDocs.compile name)).Value

/// Every module's name, the prelude first: the public ones and those they re-export, whose exports a search reads.
let internal moduleNames () = StandardLibrary.preludeModuleName :: StandardLibrary.moduleNames

/// The modules a program imports, the prelude first, then the public ones (see `StandardLibrary.isPublic`): those the
/// browser lists. The others are reached through the public modules that re-export them.
let internal listedModuleNames () = StandardLibrary.preludeModuleName :: StandardLibrary.publicModuleNames

/// The reader of the doc comments of the module `moduleName`, with each link's target as `linkTo` gives it.
let internal readerOf (moduleName: string) (linkTo: Func<SourceSpan, string>) =
    let result = compileOf moduleName
    Documentation.Reader(StandardLibrary.resourceName moduleName, result, 0, linkTo)

/// Every module of the library a program imports, the prelude first, with its doc comment, whose links lead where
/// `linkTo` says (see `listedModuleNames`).
let modules (linkTo: Func<SourceSpan, string>) : LibraryModule list =
    listedModuleNames ()
    |> List.map (fun moduleName ->
        { Name = StandardLibrary.importPrefix + moduleName
          Doc = (readerOf moduleName linkTo).ForModule(StandardLibrary.resourceName moduleName) })

/// The kind of `symbol`, an export of the module compiled as `typed`.
let private kindOf (typed: TypedModule) (symbol: Symbol) =
    let at = symbol.Name.LastIndexOf '.'
    match Definition.typeDefinitionOf typed symbol with
    | Some info when symbol.Kind = TypeDefinition -> if info.IsContext then Context else Type
    | _ when at > 0 -> Attached(symbol.Name.Substring(0, at))
    | _ ->
        match Hover.declaredType typed symbol with
        | Some (ty, _) when (match Unifier.unalias ty with TyFunc _ -> true | _ -> false) -> Function
        | _ -> Value

/// `export`, a name of the module compiled as `typed`, as the browser lists it, brought in by `import`, without its doc
/// comment.
let internal exportOf (typed: TypedModule) (import: string option) (export: StandardLibraryDocs.Export) : LibraryExport =
    { Name = export.Symbol.Name
      Kind = kindOf typed export.Symbol
      Nominal =
        match export.Symbol.Kind with
        | TypeDefinition -> Definition.typeDefinitionOf typed export.Symbol |> Option.bind Definition.nominalKindOf
        | _ -> None
      Signature = export.Written
      Doc = None
      Import = import
      Declaration = export.Symbol.Declaration }

/// A module's exports as `exports` lists them, each with its symbol but without its doc comment, together with the
/// module's name and compile, for searching them (see `LibrarySearch`). Made once per process (see `moduleExports`),
/// since nothing in them can change while it runs; the doc comments, whose links depend on who reads them, are read
/// with `readerOf`.
type internal ModuleExports =
    { ModuleName: string
      Typed: TypedModule
      Exports: (LibraryExport * Symbol) list }

/// The module name of the import path `importPath` (`nanyx/string`), when it is one the browser lists.
let private moduleNameOf (importPath: string) =
    if importPath.StartsWith(StandardLibrary.importPrefix, StringComparison.Ordinal) then
        Some (importPath.Substring StandardLibrary.importPrefix.Length) |> Option.filter (fun name -> List.contains name (listedModuleNames ()))
    else
        None

/// The exports of each module, by its name, made the first time they are asked for.
let private indexed = ConcurrentDictionary<string, Lazy<ModuleExports>>()

/// The exports of the module `moduleName` (see `ModuleExports`).
let internal moduleExports (moduleName: string) : ModuleExports =
    indexed.GetOrAdd(moduleName, fun moduleName ->
        lazy
            (let typed = (compileOf moduleName).Typed.Value
             let byFile = StandardLibraryDocs.exportsOf moduleName typed (fun _ -> None)
             // Imported through its public module, `nanyx/collections` for `stack`'s exports.
             let import = StandardLibrary.publicModuleOf moduleName |> Option.map (fun publicModule -> $"import {StandardLibrary.importPrefix}{publicModule}")
             let exports =
                 StandardLibrary.moduleFiles moduleName
                 |> List.collect (fun file -> byFile |> Map.tryFind file |> Option.defaultValue [])
                 |> List.map (fun export -> exportOf typed import export, export.Symbol)
             { ModuleName = moduleName; Typed = typed; Exports = exports })).Value

/// What the module at `importPath` (`nanyx/string`) exports, without the names it reserves, with doc comments whose links
/// lead where `linkTo` says: its own, in the order its files declare them, then what it re-exports, in the order it
/// re-exports them, each where the module it comes from declares it (`nanyx/collections` lists `Stack.push`, declared
/// in `nanyx/stack.nyx`). `None` when the browser lists no module of that path (see `listedModuleNames`).
let exports (linkTo: Func<SourceSpan, string>) (importPath: string) : LibraryExport list option =
    let rec exportsOf (seen: Set<string>) (moduleName: string) (selection: string list option) =
        let reader = readerOf moduleName linkTo
        let own =
            (moduleExports moduleName).Exports
            |> List.filter (fun (export, _) -> selection |> Option.forall (List.contains export.Name))
            |> List.map (fun (export, symbol) -> { export with Doc = reader.ForSymbol symbol })
        let seen = seen.Add moduleName
        let reExported =
            match selection with
            | Some _ -> []
            | None ->
                StandardLibrary.reExportsOf moduleName
                |> List.filter (fun (reExported, _) -> not (seen.Contains reExported))
                |> List.collect (fun (reExported, selection) -> exportsOf seen reExported selection)
        own @ reExported
    moduleNameOf importPath |> Option.map (fun moduleName -> exportsOf Set.empty moduleName None)
