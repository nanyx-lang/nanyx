/// What an editor says of a program made of parts (see `EntryRoots`) as one of its files is typed. A build checks the
/// parts together, in the root it makes up, but an editor compiles one file, so it makes the root for that file: it
/// says, at the parts the file marks, what the build would.
module internal NyxCompiler.PartChecks

open System.IO

/// The files of the package `modules` that mark a def, with `filePath` marking what `source` does. The others are read
/// from disk, where the names of their defs seldom differ from an editor's unsaved text.
let private markedFiles (modules: PackageModules) (filePath: string) (source: string) : EntryRoots.MarkedFile list =
    modules.Files
    |> List.map (fun file ->
        if PackageModules.samePath file filePath then
            let declared = PackageModules.declarationOf filePath source
            { File = filePath; Module = declared |> Option.bind _.Module |> Option.map fst; Marked = declared |> Option.map _.Marked |> Option.defaultValue [] }
        else
            { File = file; Module = PackageModules.declaredModule file |> Option.map fst; Marked = PackageModules.markedIn file })

/// `result`, the compile of the text `source` as the file `filePath` of the package `modules`, with the errors of the
/// parts it marks that only the program as a whole shows: a second def with one attribute, and a part that doesn't fit
/// the host with the others. The root is compiled after the file, which may be checked again for it, only for a file that
/// marks a part, so that no other file waits for it.
let withErrors (listener: CompileListener) (readFile: string -> string) (modules: PackageModules) (filePath: string) (source: string) (result: CompileResult) : CompileResult =
    match modules.Host with
    | Some host when host.TakesParts && modules.TestHost.IsNone && not modules.Script && modules.Files |> List.exists (PackageModules.samePath filePath) ->
        let filePath = Path.GetFullPath filePath
        let files = markedFiles modules filePath source
        let marksPart = files |> List.exists (fun file -> file.File = filePath && file.Marked |> List.exists (fun mark -> host.Entries |> List.exists (fun entry -> entry.Name = mark.Attribute)))
        let isHere (diagnostic: Diagnostic) = diagnostic.Span |> Option.exists (fun span -> PackageModules.samePath span.File filePath)
        let errors =
            if not marksPart then []
            else
                match EntryRoots.repeated (PackageModules.relativePath modules.Root) (Some host) files with
                | _ :: _ as repeated -> repeated
                | [] ->
                    match EntryRoots.make modules.Root host files with
                    | None -> []
                    | Some root ->
                        let read (file: string) =
                            if PackageModules.samePath file filePath then source
                            elif file = root.Path then SharedFiles.readText file
                            else readFile file
                        let modules = { modules with EntryRoot = Some { Path = root.Path; Attributes = root.Parts |> List.map _.Def.Attribute } }
                        // Only that a part doesn't fit is the root's to say: what is wrong in a part's module, that module's
                        // own compile says.
                        (Compiler.compileSourceInReporting listener read modules Linters.none root.Path (SharedFiles.readText root.Path)).Diagnostics
                        |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.EntryDoesNotFitHost.Code)
                        |> EntryRoots.placed root
        match errors |> List.filter isHere with
        | [] -> result
        | errors -> { result with Diagnostics = result.Diagnostics @ errors; ErrorsDeferred = false }
    | _ -> result
