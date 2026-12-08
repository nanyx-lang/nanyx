/// What a file's text links to, for an editor's document links: an import, to the file of the module it brings in, and a
/// manifest's dependency, to its package's manifest or its page on the package index.
module NyxCompiler.DocumentLinks

open System.IO
open Parser.Program

/// Where a link goes: a file, by its full path or, for the standard library's, its import path (`nanyx/string.nyx`); or
/// a web page.
type LinkTarget =
    | ToFile of string
    | ToPage of System.Uri

/// The length of an import's source written at `start` in `source`: a string, `"./util.nyx"`, to its closing quote, or
/// a module's path, `app/shapes`, to the space, bracket or line break after it.
let private sourceLength (source: string) (start: int) =
    if start < source.Length && source[start] = '"' then
        let close = source.IndexOf('"', start + 1)
        if close < 0 then source.Length - start else close + 1 - start
    else
        let mutable index = start
        while index < source.Length && not (System.Char.IsWhiteSpace source[index]) && source[index] <> '(' && source[index] <> ')' && source[index] <> ',' do
            index <- index + 1
        index - start

/// Each import written in the compiled root module, compiled as `file` from `source` (with line endings normalised to
/// `\n`), with the span of its source as written (`app/shapes` in `import app/shapes as s`) and the file of the module it
/// brings in, as `TypedModule.ImportedFiles` names it: a module of the package, a dependency's in the package cache, or
/// the standard library's. In the order they are written; empty when the module did not type-check.
let importsIn (file: string) (source: string) (result: CompileResult) : (SourceSpan * LinkTarget) list =
    match result.Typed with
    | Some typed ->
        typed.ImportedFiles
        |> Map.toList
        |> List.choose (fun (id, imported) ->
            match typed.Symbols |> Map.tryFind id with
            | Some symbol when symbol.Declaration.File = file && not (SourceSpan.isNone symbol.Declaration) ->
                let start = symbol.Declaration.Start
                Some ({ symbol.Declaration with End = start + sourceLength source start }, ToFile imported.File)
            | _ -> None)
        |> List.sortBy (fun (span, _) -> span.Start)
    | None -> []

/// The page of the package `name` on the package index nanyx-lang publishes.
let packagePage (name: string) = System.Uri(PackageStore.defaultIndex + "packages/" + name)

/// Each dependency the manifest at `path`, whose text is `text`, lists that has somewhere to link to: one in a directory,
/// `from = #path("../lib")`, from its path to that package's manifest, when the directory has one; and one from the
/// package index, from its name to its page there. A package on GitHub has none. Empty when the manifest has errors.
let manifestLinks (path: string) (text: string) : (SourceSpan * LinkTarget) list =
    match Manifest.check path text with
    | Ok manifest ->
        manifest.Dependencies
        |> List.choose (fun dependency ->
            match dependency.Source with
            | DependencySource.AtPath directory ->
                match Manifest.manifestIn directory with
                | Ok found -> Some (dependency.SourceSpan, ToFile found)
                | Error _ -> None
            | DependencySource.FromIndex _ -> Some (dependency.NameSpan, ToPage (packagePage dependency.Name))
            | DependencySource.OnGitHub _ -> None)
        |> List.filter (fst >> SourceSpan.isNone >> not)
    | Error _ -> []
