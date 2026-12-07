namespace NyxCompiler

open System
open System.IO
open Microsoft.Extensions.FileSystemGlobbing
open Parser.Program
open Parser.Program.DataValues

/// A package of a project: the directory it is in, relative to the project's, with `/` between its parts, and its
/// manifest.
type ProjectMember = { Directory: string; Manifest: Manifest }

/// A project, read from its `.nyxproj`: packages developed together, which `nanyx build`, `check`, `test` and `pull`
/// in its directory work on one after another, each after the packages of the project it depends on, and the one of
/// them `nanyx run` there runs. Its packages depend on each other by path, as they would without it, so each of them
/// still builds on its own.
type Project =
    { /// The full path of its `.nyxproj`.
      Path: string
      /// The directory it is in.
      Root: string
      /// Its name, from its `project`'s `name`.
      Name: string
      /// Its packages, each after those of them it depends on, and otherwise in the order `packages` lists them.
      Members: ProjectMember list
      /// The package `run` names, which `nanyx run` in the project's directory runs, if it names one.
      Run: ProjectMember option }

module Project =
    /// The extension of a project's file.
    let extension = ".nyxproj"

    /// The project files in `directory`, in order, or none when it can't be listed.
    let private projectsIn (directory: string) =
        try
            Directory.GetFiles(directory, "*" + extension) |> Array.sort
        with
        | :? UnauthorizedAccessException
        | :? IOException -> [||]

    /// The project `path` names, by its file's full path: a `.nyxproj` file, or a directory that has one and no
    /// package's manifest, since a directory with a `.nyxp` is that package's; `None` for any other path. A directory
    /// with more than one project file is an error.
    let tryAt (path: string) : Result<string option, string> =
        if File.Exists path then
            if path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) then Result.Ok(Some(Path.GetFullPath path)) else Result.Ok None
        elif not (Directory.Exists path) || not (Array.isEmpty (Manifest.manifestsIn path)) then
            Result.Ok None
        else
            match projectsIn path with
            | [||] -> Result.Ok None
            | [| project |] -> Result.Ok(Some(Path.GetFullPath project))
            | several ->
                let names = several |> Array.map (Path.GetFileName >> sprintf "'%s'") |> List.ofArray |> Diagnostics.listed
                Result.Error $"'{path}' has more than one {extension} project: {names}"

    /// `directory` relative to `root`, with `/` between its parts, as the project lists it.
    let private relative (root: string) (directory: string) =
        Path.GetRelativePath(root, directory).Replace('\\', '/')

    /// Whether `directory` is `root` or inside it.
    let private inside (root: string) (directory: string) =
        let written = relative root directory
        written <> ".." && not (written.StartsWith "../") && not (Path.IsPathRooted written)

    /// The directories an entry of `packages` names, by their full paths: the one it is, or, for a pattern with a `*`,
    /// each directory under `root` it matches that has a package's manifest, in order.
    let private directoriesOf (root: string) (entry: string) =
        if entry.Contains '*' then
            let matcher = Matcher(StringComparison.OrdinalIgnoreCase)
            matcher.AddInclude(entry.TrimEnd('/') + "/*" + Manifest.extension) |> ignore
            matcher.GetResultsInFullPath root |> Seq.map Path.GetDirectoryName |> Seq.distinct |> Seq.sort |> List.ofSeq
        else
            [ Path.GetFullPath(Path.Combine(root, entry)) ]

    /// The directories of the members `members` depends on by path, among them.
    let private dependsOn (members: ProjectMember list) (on: ProjectMember) =
        on.Manifest.Dependencies
        |> List.choose (fun dependency ->
            match dependency.Source with
            | AtPath directory -> members |> List.tryFind (fun m -> m.Manifest.Root = Path.GetFullPath directory)
            | _ -> None)

    /// `members`, each after those of them it depends on, and otherwise in their order; or the members of a cycle, when
    /// some depend on each other in one.
    let ordered (members: ProjectMember list) : Result<ProjectMember list, ProjectMember list> =
        let isPlaced (placed: ProjectMember list) (m: ProjectMember) = placed |> List.exists (fun p -> p.Directory = m.Directory)
        let rec place (placed: ProjectMember list) (left: ProjectMember list) =
            match left with
            | [] -> Result.Ok(List.rev placed)
            | _ ->
                match left |> List.tryFind (fun m -> dependsOn members m |> List.forall (isPlaced placed)) with
                | Some next -> place (next :: placed) (left |> List.filter (fun m -> m.Directory <> next.Directory))
                | None -> Result.Error left
        place [] members

    /// The project in the file at `path`, whose text is `text`, with the manifests of its packages, or every problem
    /// with it, each where it is written: a field it doesn't have, a name that isn't a package's, an entry of
    /// `packages` that isn't a package's directory inside the project's, a package listed twice, two packages of one
    /// name, a `run` that isn't one of its packages or is a library, and packages that depend on each other in a
    /// cycle. A package's own manifest's problems are its own.
    let check (path: string) (text: string) : Result<Project, Diagnostic list> =
        let path = Path.GetFullPath path
        let root = Path.GetDirectoryName path
        match DataValue.read path text with
        | Result.Error errors -> Result.Error(Manifest.dataErrors errors)
        | Result.Ok value ->
            let problems = Collections.Generic.List<Diagnostic>()
            let add (code: DiagnosticCode) (span: SourceSpan) (message: string) = problems.Add(Diagnostics.at code span message)
            let fields =
                match value.Data with
                | DataRecord fields -> fields
                | _ ->
                    add DiagnosticCodes.InvalidManifestValue value.Location $"A project is a record, `project = (...)`, its fields one to a line, not {DataValue.describe value}"
                    []
            let known = [ "project"; "packages"; "run" ]
            for field in fields do
                if not (List.contains field.Name known) then
                    add DiagnosticCodes.UnknownManifestField field.NameSpan $"A project has no field '{field.Name}': its fields are 'project', 'packages' and 'run'"
            let name =
                match DataValue.field "project" fields with
                | Some { Value = { Data = DataRecord projectFields } as projectValue } ->
                    for field in projectFields do
                        if field.Name <> "name" then
                            add DiagnosticCodes.UnknownManifestField field.NameSpan $"A project's `project` has no field '{field.Name}': its one field is 'name'"
                    match DataValue.field "name" projectFields with
                    | Some { Value = { Data = DataString name } } when Manifest.namePattern.IsMatch name -> Some name
                    | Some { Value = { Data = DataString name } as written } ->
                        add DiagnosticCodes.InvalidManifestValue written.Location $"""The project's name "{name}" must be {Manifest.nameRule}"""
                        None
                    | Some other ->
                        add DiagnosticCodes.InvalidManifestValue other.Value.Location $"The project's name must be a string, not {DataValue.describe other.Value}"
                        None
                    | None ->
                        add DiagnosticCodes.InvalidManifestValue projectValue.Location "The project has no name: give it one, `project = (name = \"acme.web\")`"
                        None
                | Some other ->
                    add DiagnosticCodes.InvalidManifestValue other.Value.Location $"A project's `project` is a record, `(name = \"acme.web\")`, not {DataValue.describe other.Value}"
                    None
                | None ->
                    add DiagnosticCodes.InvalidManifestValue value.Location "A project needs a `project = (name = \"...\")`"
                    None
            let entries =
                match DataValue.field "packages" fields with
                | Some { Value = { Data = DataList [] } as written } ->
                    add DiagnosticCodes.InvalidManifestValue written.Location "A project lists at least one package's directory in `packages`"
                    []
                | Some { Value = { Data = DataList items } } ->
                    items
                    |> List.choose (fun item ->
                        match item.Data with
                        | DataString entry -> Some(entry, item.Location)
                        | _ ->
                            add DiagnosticCodes.InvalidManifestValue item.Location $"An entry of `packages` is a directory, as a string, not {DataValue.describe item}"
                            None)
                | Some other ->
                    add DiagnosticCodes.InvalidManifestValue other.Value.Location $"A project's `packages` is a list of directories, `[\"shared\", \"server\"]`, not {DataValue.describe other.Value}"
                    []
                | None ->
                    add DiagnosticCodes.InvalidManifestValue value.Location "A project needs `packages`, the directories of its packages: `packages = [\"shared\", \"server\"]`"
                    []
            // Each entry's packages, with where the entry is written, each read once, in the order they are listed.
            let seen = Collections.Generic.HashSet<string>()
            let members =
                entries
                |> List.collect (fun (entry, span) ->
                    let directories = directoriesOf root entry
                    if entry.Contains '*' && directories.IsEmpty then
                        add DiagnosticCodes.InvalidManifestValue span $"""No package's directory matches "{entry}" """
                    directories
                    |> List.choose (fun directory ->
                        if not (inside root directory) then
                            add DiagnosticCodes.InvalidManifestValue span $"""A project's package is in a directory inside the project's, and "{entry}" isn't"""
                            None
                        elif not (seen.Add directory) then
                            add DiagnosticCodes.InvalidManifestValue span $"""The package in "{relative root directory}" is listed twice"""
                            None
                        else
                            match Manifest.manifestIn directory with
                            | Result.Error why ->
                                add DiagnosticCodes.InvalidManifestValue span $"{why}: an entry of `packages` is a package's directory"
                                None
                            | Result.Ok manifestPath ->
                                match Manifest.read manifestPath with
                                | Result.Ok manifest -> Some({ Directory = relative root directory; Manifest = manifest }, span)
                                | Result.Error errors ->
                                    problems.AddRange errors
                                    None))
            members
            |> List.groupBy (fun (m, _) -> m.Manifest.Name)
            |> List.iter (fun (name, named) ->
                match named with
                | _ :: (_, span) :: _ ->
                    let where = named |> List.map (fun (m, _) -> $"'{m.Directory}'") |> Diagnostics.listed
                    add DiagnosticCodes.InvalidManifestValue span $"Two of the project's packages are named '{name}', in {where}: each needs a name of its own"
                | _ -> ())
            let members = List.map fst members
            let run =
                match DataValue.field "run" fields with
                | Some { Value = { Data = DataString entry } as written } ->
                    let directory = Path.GetFullPath(Path.Combine(root, entry))
                    match members |> List.tryFind (fun m -> m.Manifest.Root = directory) with
                    | Some m when m.Manifest.Host.IsSome -> Some m
                    | Some m ->
                        add DiagnosticCodes.InvalidManifestValue written.Location $"'{m.Manifest.Name}' is a library, with no host, so it has nothing to run: `run` names a package with a host"
                        None
                    | None when problems.Count = 0 ->
                        let listed = members |> List.map (fun m -> $"'{m.Directory}'") |> Diagnostics.listed
                        add DiagnosticCodes.InvalidManifestValue written.Location $"""`run` names one of the project's packages by its directory, {listed}, and "{entry}" isn't one"""
                        None
                    | None -> None
                | Some other ->
                    add DiagnosticCodes.InvalidManifestValue other.Value.Location $"A project's `run` is a package's directory, as a string, not {DataValue.describe other.Value}"
                    None
                | None -> None
            let order =
                match DataValue.field "packages" fields with
                | Some field when problems.Count = 0 ->
                    match ordered members with
                    | Result.Ok order -> order
                    | Result.Error cycle ->
                        let names = cycle |> List.map (fun m -> $"'{m.Manifest.Name}'") |> Diagnostics.listed
                        add DiagnosticCodes.PackageCycle field.Value.Location $"The project's packages {names} depend on each other in a cycle, so none of them can be built first"
                        []
                | _ -> members
            match List.ofSeq problems with
            | [] -> Result.Ok { Path = path; Root = root; Name = defaultArg name ""; Members = order; Run = run }
            | all -> Result.Error all

    /// The project in the file at `path`, or every problem with it (see `check`).
    let read (path: string) : Result<Project, Diagnostic list> = check path (SharedFiles.readText path)
