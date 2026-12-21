namespace NyxCompiler

open System.IO
open Nanyx
open Parser.Program

/// The one name of each definition (see Names, in The compiler's architecture): its package, its module and the
/// definition as the module writes it. A name is found from the file the definition is in and nothing else, so it is
/// the same in every module that imports it, however it is imported.
///
/// Nothing is named by these yet: the backend still knows a definition by a name that depends on how it was imported
/// (see `ModuleLinking`).
module internal DefinitionNames =
    /// The package of a file that is in none.
    [<Literal>]
    let scriptPackage = "script"

    /// The module of source that is in no file and declares no name.
    [<Literal>]
    let private unnamedModule = "main"

    /// A file's part of its definitions' names.
    type File =
        { Package: string
          /// The module the file's definitions are in, but for those of its blocks.
          Module: string
          /// The module each `module name =` block of the file is, by the name the compiler puts before the block's
          /// definitions: `shop.money` by itself in a file that declares `shop`, and `main.money` by `money` in a
          /// script `main.nyx`, which declares nothing. The longest is first.
          Blocks: (string * string) list }

    /// A definition's name as its module writes it, from the name the compiler knows it by: each part that is an
    /// operator in backticks, as ``Deque.`==` `` from `Deque.==`.
    let written (definition: string) : string =
        definition.Split '.' |> Array.map (fun part -> if Names.isIdentifier part then part else $"`{part}`") |> String.concat "."

    /// The package and module of the file from `origin`, of `package` if it is a file of one, that declares the module
    /// name `declared`. A package's file declares its module. A script that declares none is the module of its file's
    /// name.
    let private moduleOf (package: string option) (origin: ModuleOrigin) (declared: string option) : string * string =
        match origin with
        | StandardLibraryModule name -> StandardLibrary.packageName, name
        | SourceFile path ->
            package |> Option.defaultValue scriptPackage, declared |> Option.defaultWith (fun () -> Path.GetFileNameWithoutExtension path)
        | InMemory -> scriptPackage, declared |> Option.defaultValue unnamedModule

    /// The part of its definitions' names of the file from `origin`, of `package` if it is a file of one, whose syntax
    /// is `syntax`, as parsed, and which declares the module name `declared`.
    let ofFile (package: string option) (origin: ModuleOrigin) (declared: string option) (syntax: Module) : File =
        let package, moduleName = moduleOf package origin declared
        let blocks =
            syntax
            |> List.choose (function
                | Kind (ModuleDecl(_, block)) when Some block <> declared ->
                    // The parser puts the declared name before a block's; a file that declares none has none to put.
                    Some (block, (if declared.IsSome then block else $"{moduleName}.{block}"))
                | _ -> None)
            |> List.distinct
            |> List.sortByDescending (fun (block, _) -> block.Length)
        { Package = package; Module = moduleName; Blocks = blocks }

    /// The name of the definition of `file` that the compiler knows as `definition`.
    let nameOf (file: File) (definition: string) : Name =
        match file.Blocks |> List.tryFind (fun (block, _) -> definition.StartsWith(block + ".")) with
        | Some (block, moduleName) -> Name.ofDefinition file.Package moduleName (written (definition.Substring(block.Length + 1)))
        | None -> Name.ofDefinition file.Package file.Module (written definition)