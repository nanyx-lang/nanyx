/// Move a file: the edits that keep every import of a moved file by its path finding it, and the moved file's own
/// imports by path finding theirs from its new folder. Only a script, a file that declares no module, is imported by
/// path: a package's own files import each other by module name, which finds a module wherever its file is, so moving
/// one needs no edit. The files searched are those an editor gives, every `.nyx` file under its workspace folders.
/// Positions are character offsets into each file's text with line endings normalised to `\n`.
module NyxCompiler.Refactorings.MoveFile

open System.IO
open Parser.Program
open NyxCompiler

/// The full path of the file an import by path, `written` in a file in `directory`, names, as the compiler finds it
/// (see `FileImports.resolvePath`): with `.nyx` added to a path written without an extension.
let private targetOf (directory: string) (written: string) =
    let raw = if Path.IsPathRooted written then written else Path.Combine(directory, written)
    Path.GetFullPath(if Path.GetExtension raw = "" then raw + ".nyx" else raw)

/// How an import by path in a file in `directory` writes the file at `target`, as `like` wrote it before: rooted if it
/// was, with the file's extension only if it had one, and after `./` if it started with it.
let private writtenFor (directory: string) (target: string) (like: string) =
    let withoutExtension (path: string) = path.Substring(0, path.Length - Path.GetExtension(path).Length)
    if Path.IsPathRooted like then
        if Path.GetExtension like = "" then withoutExtension target else target
    else
        let relative = Path.GetRelativePath(directory, target).Replace('\\', '/')
        let relative = if Path.GetExtension like = "" then withoutExtension relative else relative
        if relative.StartsWith "../" || not (like.StartsWith "./") then relative else "./" + relative

/// Where the file at `path` is once `moves` (each a full path and its new one) are made.
let private movedTo (moves: (string * string) list) (path: string) =
    moves |> List.tryPick (fun (old, renamed) -> if PackageModules.samePath old path then Some renamed else None) |> Option.defaultValue path

/// The edits in the file at `path`, whose text is `source`, that keep its imports by path finding their files once
/// `moves` are made: each import of a moved file, and, if the file is moved itself, each of its own. Refused, with the
/// reason, where an import written for the new places wouldn't find its file again.
let private editsIn (moves: (string * string) list) (path: string) (source: string) : Result<TextEdit list, string> =
    let directory = Path.GetDirectoryName path
    let newDirectory = Path.GetDirectoryName(movedTo moves path)
    let fileMoved = not (PackageModules.samePath path (movedTo moves path))
    match Compiler.parse source with
    // A file that doesn't parse has no imports to read: its own errors say so.
    | Error _ -> Ok []
    | Ok syntax ->
        let edits =
            SyntaxTree.allImports syntax
            |> List.filter (fun item -> not (SourceSpan.isNone item.Span))
            |> List.choose (fun item ->
                match item.Source with
                | PathImport written ->
                    let target = targetOf directory written
                    let newTarget = movedTo moves target
                    if not fileMoved && PackageModules.samePath target newTarget then None
                    else
                        let rewritten = writtenFor newDirectory newTarget written
                        let at = (SourceSpan.textIn source item.Span).IndexOf written
                        if not (PackageModules.samePath (targetOf newDirectory rewritten) newTarget) then
                            Some (Error $"""The import of "{written}" in {Path.GetFileName path} can't be written to find {Path.GetFileName newTarget} from its new place""")
                        elif rewritten = written || at < 0 then None
                        else
                            let start = item.Span.Start + at
                            Some (Ok { Span = { item.Span with Start = start; End = start + written.Length; StartColumn = item.Span.StartColumn + at }; NewText = rewritten })
                | ModuleImport _ -> None)
        match edits |> List.tryPick (function Error reason -> Some reason | Ok _ -> None) with
        | Some reason -> Error reason
        | None -> Ok (edits |> List.choose (function Ok edit -> Some edit | Error _ -> None))

/// Why `moves` can't be made, if they can't: two files would move to one place, or a file would move onto a file that
/// is there and isn't moved away, which would leave its importers' paths naming two files.
let private refusal (moves: (string * string) list) =
    let collision =
        moves
        |> List.groupBy (snd >> Path.GetFullPath >> fun path -> path.ToLowerInvariant())
        |> List.tryFind (snd >> List.length >> (<) 1)
    match collision with
    | Some (_, (first, renamed) :: (second, _) :: _) ->
        Some $"{Path.GetFileName first} and {Path.GetFileName second} would both move to {renamed}"
    | _ ->
        moves
        |> List.tryFind (fun (old, renamed) ->
            not (PackageModules.samePath old renamed)
            && File.Exists renamed
            && not (moves |> List.exists (fun (other, _) -> PackageModules.samePath other renamed)))
        |> Option.map (fun (_, renamed) -> $"There is a file at {renamed} already")

/// The edits, file by file at their paths before the move, that keep the imports by path of `files`, each a full path
/// and its text, finding their files once `moves` are made, each a file's full path and its new one: every import of a
/// moved file, written from its importer's folder, and each of a moved file's own, written from its new folder, each
/// as it was written, with `./` and `.nyx` where they were. A file that needs none is left out. Refused, with the
/// reason, for a move that would leave an import naming two files, or one that couldn't find its file again.
let edits (files: (string * string) list) (moves: (string * string) list) : Result<(string * TextEdit list) list, string> =
    let moves = moves |> List.map (fun (old, renamed) -> Path.GetFullPath old, Path.GetFullPath renamed)
    match refusal moves with
    | Some reason -> Error reason
    | None ->
        let edited =
            files
            |> List.map (fun (path, source) -> path, editsIn moves (Path.GetFullPath path) (RefactoringText.normalised source))
        match edited |> List.tryPick (function _, Error reason -> Some reason | _ -> None) with
        | Some reason -> Error reason
        | None ->
            edited
            |> List.choose (function path, Ok edits when not edits.IsEmpty -> Some (path, edits) | _ -> None)
            |> Ok
