namespace NyxCompiler

open System.IO
open Parser.Program.DataValues

/// Packages that are hosts. A host package says so in its own manifest, in its `package`'s `host` field:
/// `host = (root = "cli.host", prelude = "cli.prelude")` names its root module, which exports `run`, and the
/// module whose exports every module of a program it runs sees without importing them, if it has one, and
/// `settings = (port = 3000)`, if it takes any, the settings a program may give it, with their defaults, and
/// `runner = "runner"`, if it has one, the directory of files that `nanyx build` writes beside the module, and
/// `entries = (model = #one, view = #one)`, if they aren't `@entry` alone, the attributes that mark its entry points.
/// `Manifest.check` checks the field; this reads it. A program names its host in its own manifest's `host` (see
/// `Manifest.HostEntry`).
module HostPackages =
    /// The field of a package's `package` that declares it a host.
    let field = "host"

    /// The fields of a host's declaration: its root module, and its prelude.
    let rootField = "root"

    let preludeField = "prelude"

    /// The field of a host's declaration that names its component root and the world it is written against:
    /// `component = (root = "cli.host.wasi", world = "nanyx:console/command", library = "nanyx:console/library")`
    /// (see `HostComponent`).
    let componentField = "component"

    let worldField = "world"

    /// The field of a host's `component` that names the world a library component is built in:
    /// `library = "nanyx:console/library"`.
    let libraryField = "library"

    /// The field of a host's declaration that names the root whose `run` runs the entry point with its files in memory:
    /// `filesInMemory = "cli.host.memory"` (see `Host.InMemory`).
    let filesInMemoryField = "filesInMemory"

    /// The field of a host's declaration that gives the settings it takes, each with its default:
    /// `settings = (port = 3000)`.
    let settingsField = "settings"

    /// The field of a host's declaration that names the directory, relative to its manifest, of the files that run a
    /// program built for it, which `nanyx build` writes beside the module: `runner = "runner"` (see `Host.Runner`).
    let runnerField = "runner"

    /// The field of a host's declaration that says when its program's start runs: `start = #exported` exports it from
    /// a core module, rather than running it when the module is instantiated (see `Host.ExportsStart`).
    let startField = "start"

    let exportedStart = "exported"

    /// The field of a host's declaration that names the attributes that mark a program's entry points, each with how
    /// many defs it marks: `entries = (model = #one, update = #one, view = #one)` (see `Host.Entries`).
    let entriesField = "entries"

    /// How many defs an attribute among a host's `entries` marks: exactly one, or one that may be left out.
    let oneEntry = "one"

    let optionalEntry = "optional"

    let private text (fields: DataField list) (name: string) =
        match DataValue.field name fields with
        | Some { DataField.Value = { DataValue.Data = DataString text } } -> Some text
        | _ -> None

    /// The attributes the declaration `host` names, or `@entry`.
    let private entriesOf (host: DataField list) : EntryAttribute list =
        match DataValue.field entriesField host with
        | Some { DataField.Value = { DataValue.Data = DataRecord((_ :: _) as entries) } } ->
            entries
            |> List.map (fun entry ->
                { EntryAttribute.Name = entry.Name
                  Optional = (match entry.Value.Data with DataTag(tag, None) -> tag = optionalEntry | _ -> false) })
        | _ -> Hosts.defaultEntries

    /// The host the package `name` in `directory`, whose manifest is `manifest`, declares it is, if it does.
    let ofManifest (name: string) (directory: string) (manifest: DataValue) : Host option =
        match manifest.Data with
        | DataRecord top ->
            match DataValue.field "package" top with
            | Some { DataField.Value = { DataValue.Data = DataRecord package } } ->
                match DataValue.field field package with
                | Some { DataField.Value = { DataValue.Data = DataRecord host } } ->
                    text host rootField
                    |> Option.map (fun root ->
                        let settings =
                            match DataValue.field settingsField host with
                            | Some { DataField.Value = { DataValue.Data = DataRecord settings } } -> settings
                            | _ -> []
                        let built =
                            match DataValue.field componentField host with
                            | Some { DataField.Value = { DataValue.Data = DataRecord built } } ->
                                Option.map2 (fun componentRoot world -> { Root = componentRoot; World = world; Library = text built libraryField; CoreRoot = root }) (text built rootField) (text built worldField)
                            | _ -> None
                        let runner = text host runnerField |> Option.map (fun runner -> Path.GetFullPath(Path.Combine(directory, runner)))
                        let exportsStart =
                            match DataValue.field startField host with
                            | Some { DataField.Value = { DataValue.Data = DataTag(tag, None) } } -> tag = exportedStart
                            | _ -> false
                        { Package = name; Module = root; Prelude = text host preludeField; Directory = directory; Settings = settings; Component = built; FilesInMemory = text host filesInMemoryField; Runner = runner; ExportsStart = exportsStart; Entries = entriesOf host })
                | _ -> None
            | _ -> None
        | _ -> None

    /// The file a runner reads to find what was built beside it: `program.json`, as `{"module": "app.wasm", "settings":
    /// {"port": 3000}}`.
    let programFile = "program.json"

    /// The directory of a package, beside its manifest, whose files `nanyx build` writes beside a program built for a host
    /// with a runner, as they are: an app's stylesheets, images and fonts (see `writeStatic`).
    let staticDirectory = "static"

    /// Writes `value`, a setting's, as JSON: a tag as its name, and a tag's payload, a tuple's items and a record's fields
    /// as JSON's own.
    let rec private writeSetting (writer: System.Text.Json.Utf8JsonWriter) (value: DataValue) =
        match value.Data with
        | DataString text -> writer.WriteStringValue text
        | DataInt number -> writer.WriteRawValue(string number)
        | DataFloat number -> writer.WriteNumberValue number
        | DataBool flag -> writer.WriteBooleanValue flag
        | DataTag(tag, None) -> writer.WriteStringValue tag
        | DataTag(_, Some payload) -> writeSetting writer payload
        | DataList items
        | DataTuple items ->
            writer.WriteStartArray()
            for item in items do
                writeSetting writer item
            writer.WriteEndArray()
        | DataRecord fields ->
            writer.WriteStartObject()
            for field in fields do
                writer.WritePropertyName field.Name
                writeSetting writer field.Value
            writer.WriteEndObject()

    /// Writes the files of `host`'s runner, if it has one, into `directory`, beside the module built for it, whose file
    /// is `moduleFile`, each at its path in the runner and over any file there; and `programFile`, which names the
    /// module, since the runner's files are the same whatever the program is called, and gives the host's `settings`, by
    /// name, as the program's manifest gives them, for the runner to read: the browser host's page reads its title and
    /// its stylesheets so.
    let writeRunner (host: Host) (settings: (string * DataValue) list) (directory: string) (moduleFile: string) =
        match host.Runner with
        | Some runner ->
            for file in Directory.GetFiles(runner, "*", SearchOption.AllDirectories) do
                let target = Path.Combine(directory, Path.GetRelativePath(runner, file))
                Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
                File.Copy(file, target, true)
            // Written without `JsonSerializer`, whose reflection the published nanyx, which is trimmed, turns off.
            let program =
                use buffer = new MemoryStream()
                (
                    use writer = new System.Text.Json.Utf8JsonWriter(buffer)
                    writer.WriteStartObject()
                    writer.WriteString("module", moduleFile)
                    writer.WriteStartObject "settings"
                    for name, value in settings do
                        writer.WritePropertyName name
                        writeSetting writer value
                    writer.WriteEndObject()
                    writer.WriteEndObject()
                )
                System.Text.Encoding.UTF8.GetString(buffer.ToArray())
            File.WriteAllText(Path.Combine(directory, programFile), program + "\n")
        | None -> ()

    /// Copies `file` to `target`, over any file there, reading it in a way that lets another process write or delete it
    /// meanwhile, as an editor saving it while `nanyx run` copies it does, which `File.Copy` doesn't (#3795). The target
    /// may be read at that moment, as `nanyx run`'s server reads it to serve it, so a write that can't open it is tried
    /// again a few times. False when `file` is gone, as a file deleted after it was listed is.
    let private copyLettingWritersIn (file: string) (target: string) : bool =
        let rec attempt (left: int) =
            try
                use source = SharedFiles.openRead file
                use written = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read)
                source.CopyTo written
                true
            with
            | :? FileNotFoundException
            | :? DirectoryNotFoundException -> false
            | :? IOException when left > 0 ->
                System.Threading.Thread.Sleep 20
                attempt (left - 1)
        attempt 10

    /// Writes the files of the package in `root`'s `staticDirectory`, if it has one, into `directory`, beside a program
    /// built for a host with a runner, each at its path there and over any file there, a runner's included: so a package
    /// gives its page stylesheets, images and fonts, or a page of its own. Gives the files it wrote.
    let writeStatic (root: string) (directory: string) : string list =
        let source = Path.Combine(root, staticDirectory)
        if Directory.Exists source then
            [ for file in Directory.GetFiles(source, "*", SearchOption.AllDirectories) do
                  let target = Path.Combine(directory, Path.GetRelativePath(source, file))
                  Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
                  if copyLettingWritersIn file target then target ]
        else []

    /// The error for naming the package `name` as a host when its manifest doesn't declare it one.
    let notAHost (name: string) =
        $"'{name}' is not a host: a host's manifest declares that it is one, with the module that exports '{Hosts.runFunction}', as `package = (..., {field} = ({rootField} = \"<module>\"))`"

    /// The host the package `name` the compiler ships declares it is, as the compiler's own copy of it declares it; none
    /// if it ships no such package, or the package is no host.
    let shipped (name: string) : Host option =
        let directory = ShippedPackages.directoryOf name
        let path = Path.Combine(directory, name + ".nyxp")
        if File.Exists path then
            match DataValue.read path (SharedFiles.readText path) with
            | Ok manifest -> ofManifest name directory manifest
            | Error _ -> None
        else
            None

    /// The console host, as the compiler's own copy of it declares it: what a loose file, which has no package store, runs
    /// under, and what a package and a script run under when they name no host (see `Package` for the version of it a
    /// package resolves). Its manifest never changes while the process runs, so it is read once.
    let console : Lazy<Host> =
        lazy
            (match shipped Hosts.consolePackage with
             | Some host -> host
             | None ->
                 let path = Path.Combine(ShippedPackages.directoryOf Hosts.consolePackage, Hosts.consolePackage + ".nyxp")
                 raise (InvalidDataException $"The compiler is not installed correctly: its console host, '{path}', can't be read"))
