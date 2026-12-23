namespace NyxCompiler

open System
open System.IO
open System.Text.RegularExpressions
open Parser.Program
open Parser.Program.DataValues

/// Where a package a manifest depends on is found, as the tag in an entry's `from` says.
type DependencySource =
    /// In a directory on disk, by its full path: `from = #path("../util")`.
    | AtPath of directory: string
    /// From the package index, which lists the packages the compiler ships too, at the versions the requirement
    /// accepts: `from = #version("1.2")`.
    | FromIndex of VersionRequirement
    /// In a GitHub repository, at a commit: `from = #github(repo = "acme/web", commit = "...")`.
    | OnGitHub of GitHubReference

/// A package another depends on: in a directory on disk, `(package = "acme.util", from = #path("../util"))` in
/// `dependencies`; from the package index, at a version, `(package = "acme.web", from = #version("1.2"))`; or in a
/// GitHub repository, `(package = "acme.web", from = #github(repo = "acme/web", commit = "..."))`.
type Dependency =
    { /// The package's name, which its own manifest must give it too.
      Name: string
      /// Where it is found.
      Source: DependencySource
      /// Where its `package` is written.
      NameSpan: SourceSpan
      /// Where its `from` is written: its `package`'s, for a package the compiler ships, which needs none.
      SourceSpan: SourceSpan }

/// A file in a GitHub repository that a package depends on, which is a module of the package, named by its manifest's
/// `modules`: `(name = "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "..."))`.
type FileReference =
    { /// The module name the file has in the package.
      Module: string
      /// The file, and the commit it is pinned to.
      Reference: GitHubReference
      /// Where the entry is written.
      Span: SourceSpan
      /// Where its `from` is written.
      GitHubSpan: SourceSpan }

/// The host an application's manifest names in its `host` field: a package the compiler ships, at its version, one
/// from the package index, `from = #version("1.0.0")`, or one found by its path, `host = (package = "acme.server",
/// from = #path("../server"))`.
type HostEntry =
    { /// The host's package.
      Package: string
      /// The full path of the host package's directory, for a host found by its path, `#path`; none for one from the
      /// package index, at `Version`.
      Path: string option
      /// The versions of the host that the entry accepts, for one from the package index, `from = #version("0.43.0")`:
      /// those compatible with it, as a dependency's are; none for one found by its path.
      Version: VersionRequirement option
      /// Where the entry is written, which an error about the host it names is reported at.
      Span: SourceSpan
      /// The settings its `settings` gives the host, which must be ones the host takes (see `Host.Settings`).
      Settings: DataField list }

/// A linter package an entry of a manifest's `linters` names: one from the package index, at a version,
/// `(package = "acme.lint", from = #version("1.0.0"))`, or one found by its path, `(package = "acme.lint", from =
/// #path("../lint"))`. One the compiler ships, as the official linter, `(package = "nanyx.lint")`, is at the compiler's
/// version.
type LinterEntry =
    { /// The linter's package.
      Package: string
      /// The full path of the linter package's directory, for one found by its path; none for one from the index.
      Path: string option
      /// The versions of the linter the entry accepts, for one from the index: those compatible with it, as a
      /// dependency's are; none for one found by its path.
      Version: VersionRequirement option
      /// Where the entry is written, which an error about the linter it names is reported at.
      Span: SourceSpan
      /// Its `settings`, checked against the rules the linter declares once it is read (see `Manifest.linterSettings`).
      Settings: DataValue option }

/// A package's `.nyxp` manifest, as far as it is read so far: what the package is called, which files are its
/// sources, what it depends on, which linters check it, and which host runs its `@entry`. Which of its modules other
/// packages may import its files say, with `export module` (see `PackageModules`). Its `formatter` field is the formatter's, which reads it itself.
type Manifest =
    { /// The manifest's full path.
      Path: string
      /// The directory the manifest is in, which its `sources` are relative to.
      Root: string
      Name: string
      Version: string
      /// Globs relative to `Root`: `**/*.nyx` unless the manifest says otherwise, or none for a test package, whose
      /// manifest gives `tests` and no `sources` (see `Manifest.isTestPackage`).
      Sources: string list
      /// Globs relative to `Root` that select the package's test files, which are part of it only in a test build (see
      /// `Package.testResult`); none unless the manifest says.
      Tests: string list
      /// What the package is for, `description = "..."`, which the package index shows; none if the manifest doesn't
      /// say. `nanyx publish` refuses a package without one.
      Description: string option
      /// The terms the package may be used under, an SPDX license expression (see `SpdxExpression`), `license =
      /// "MIT"`; none if the manifest doesn't say. `nanyx publish` refuses a package without one.
      License: string option
      /// The GitHub repository whose releases are the package's versions, `repository = "acme/web"`, which
      /// `nanyx publish` creates them in; none if the manifest doesn't say.
      Repository: GitHubRepository option
      /// The compilers the package builds with, `nanyx = "0.39"`, that compiler or a later one, or `nanyx = "=0.43.0"`,
      /// that compiler only, which the package index records and the resolver reads; none if the manifest doesn't say.
      /// A compiler it doesn't accept refuses the manifest (`NeedsOtherCompiler`).
      Nanyx: CompilerRequirement option
      /// Where its `package` is written, which an error about the package as a whole is reported at.
      PackageSpan: SourceSpan
      /// The packages it depends on, in the order `dependencies` lists them.
      Dependencies: Dependency list
      /// The files from GitHub it depends on, each a module of the package, in the order `modules` lists them.
      Files: FileReference list
      /// The severities the manifest's `lint` sets the linter host's own checks (see `Linters.host`), with no linters:
      /// a build adds those it makes from `LinterPackages` (see `Package.linterOptions`).
      Linters: LinterOptions
      /// The linter packages the manifest's `linters` names, in the order it lists them, which a build reads (see
      /// `Package.LinterPackages`).
      LinterPackages: LinterEntry list
      /// The host `host` names, if the manifest has one: a package with none is a library, which has no `@entry`.
      Host: HostEntry option
      /// The host this package is, if its `package` declares one (see `HostPackages`).
      Declares: Host option
      /// The linter this package is, if its `package` declares one (see `LinterPackages`).
      DeclaresLinter: LinterDeclaration option
      /// Whether its `package` declares it a host library, whose modules may require `HostRuntime` (see
      /// `HostLibraries.field`).
      HostLibrary: bool
      /// The whole manifest as it is written, for tools that read the rest (see `toJson`).
      Value: DataValue }

/// Reading a manifest: one Nanyx record, written as data (see `DataValue.read`), a literal of `nanyx/manifest`'s `Manifest`.
module Manifest =
    /// The manifest's file extension.
    let extension = ".nyxp"

    /// Whether `manifest` is a test package's: one that selects test files and no sources, `sources = []` or none at
    /// all, to hold the tests of the packages it depends on. It has no `@entry` and exports nothing, so only a test
    /// build builds it.
    let isTestPackage (manifest: Manifest) = manifest.Sources.IsEmpty && not manifest.Tests.IsEmpty

    /// Lower-case dotted names, as packaging.md proposes: `acme.web`, `word_counter`.
    let internal namePattern = Regex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$")

    /// What `namePattern` asks of a name, to finish "must be ...".
    let internal nameRule = "lower case, with words separated by dots, as `acme.web`"

    /// A GitHub repository, `owner/name`.
    let private repositoryPattern = Regex(@"^(?<owner>[A-Za-z0-9-]+)/(?<name>[A-Za-z0-9_.-]+)$")

    let private versionPattern = Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$")

    /// The severities a rule can be given, by name, `off` turning it off. A manifest writes them as tags, `#error`.
    let severities =
        [ "error", Some Severity.Error
          "warning", Some Severity.Warning
          "info", Some Severity.Info
          "hint", Some Severity.Hint
          "off", None ]

    /// `text` with its line breaks `\n`, as a manifest or a script is read.
    let internal normalized (text: string) = text.Replace("\r\n", "\n").Replace("\r", "\n")

    /// The manifests in `directory`, in order: a package's directory has one.
    let internal manifestsIn (directory: string) = Directory.GetFiles(directory, "*" + extension) |> Array.sort

    /// The manifest of the package in `directory`, the one `.nyxp` file there, by its full path, or what is wrong.
    let internal manifestIn (directory: string) : Result<string, string> =
        if not (Directory.Exists directory) then
            Result.Error $"'{directory}' is not a directory"
        else
            match manifestsIn directory with
            | [| manifest |] -> Result.Ok(Path.GetFullPath manifest)
            | [||] -> Result.Error $"'{directory}' has no {extension} manifest"
            | several -> Result.Error $"""'{directory}' has more than one {extension} manifest: {several |> Array.map (Path.GetFileName >> sprintf "'%s'") |> List.ofArray |> Diagnostics.listed}"""

    /// The manifests in `directory`, or none when it can't be listed: a directory above a file that the user can't
    /// read, such as `/` in Homebrew's test sandbox, is no package's.
    let private readableManifestsIn (directory: string) =
        try
            manifestsIn directory
        with
        | :? System.UnauthorizedAccessException
        | :? IOException -> [||]

    /// The manifest in `directory` or the nearest directory above it that has one, or an error if that directory
    /// has more than one. A directory that can't be listed has none.
    let rec tryFind (directory: string) : Result<string option, string> =
        match readableManifestsIn directory with
        | [| manifest |] -> Result.Ok(Some manifest)
        | [||] ->
            match Path.GetDirectoryName directory with
            | null -> Result.Ok None
            | parent -> tryFind parent
        | several -> Result.Error $"""{directory} has more than one {extension} manifest: {several |> Array.map Path.GetFileName |> String.concat ", "}"""

    let private quoted (names: string seq) = names |> Seq.map (fun name -> $"'{name}'") |> String.concat ", "

    /// `text` as a manifest writes a string: in quotes, with `\` and `"` escaped.
    let internal quotedString (text: string) = "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""

    /// Collects the problems with a manifest as its fields are read. A message may start with the `what` of the field it
    /// is about, "a dependency", and starts with a capital letter however it is written.
    type private Problems() =
        let found = Collections.Generic.List<Diagnostic>()
        let sentence (message: string) = if message = "" then message else string (Char.ToUpperInvariant message[0]) + message.Substring 1
        member _.All = List.ofSeq found
        member _.Add (code: DiagnosticCode) (span: SourceSpan) (message: string) = found.Add(Diagnostics.at code span (sentence message))
        /// `Add`, with `subject`, the field the problem is about, in the headline.
        member _.AddAbout (code: DiagnosticCode) (span: SourceSpan) (subject: string) (message: string) =
            found.Add(Diagnostics.at code span (sentence message) |> Diagnostics.about subject)
        member _.AddWithFixes (code: DiagnosticCode) (span: SourceSpan) (message: string) (fixes: Fix list) =
            found.Add { Diagnostics.at code span (sentence message) with Fixes = fixes }

        /// The fields of `value`, `what` in messages, if it is a record; each one not in `known` is an error. Only what
        /// the manifest's types leave out is read with it: a host's or a linter's settings, and a script's `::lint` lines.
        member this.Record (what: string) (known: string list) (value: DataValue) : DataField list option =
            match value.Data with
            | DataRecord fields ->
                for field in fields do
                    if not (List.contains field.Name known) then
                        this.AddAbout DiagnosticCodes.UnknownManifestField field.NameSpan field.Name $"{what} has no field '{field.Name}': its fields are {quoted known}"
                Some fields
            | _ ->
                this.Add DiagnosticCodes.InvalidManifestValue value.Location $"{what} must be a record, `(name = value, ...)`, not {DataValue.describe value}"
                None

        /// The string in the field `name` of `fields`, `what` in messages, if it has one; one that does not match
        /// `pattern` is an error that says it must be `rule`.
        member this.Text (what: string) (fields: DataField list) (name: string) (pattern: Regex) (rule: string) : string option =
            this.TextWhere what fields name pattern.IsMatch rule

        /// The string in the field `name` of `fields`, if `accepts` it; an error at it, saying it must be `rule`, if not.
        member this.TextWhere (what: string) (fields: DataField list) (name: string) (accepts: string -> bool) (rule: string) : string option =
            match DataValue.field name fields with
            | Some { DataField.Value = { DataValue.Data = DataString text } } when accepts text -> Some text
            | Some { DataField.Value = { DataValue.Data = DataString text } as value } ->
                this.AddAbout DiagnosticCodes.InvalidManifestValue value.Location name $"""{what}'s {name} "{text}" must be {rule}"""
                None
            | _ -> None

        /// The strings of the list in the field `name` of `fields`, each with where it is written, if it has one.
        member this.Strings (fields: DataField list) (name: string) : (string * SourceSpan) list option =
            match DataValue.field name fields with
            | Some { DataField.Value = { DataValue.Data = DataList items } } ->
                Some(items |> List.choose (fun item -> match item.Data with DataString text -> Some(text, item.Location) | _ -> None))
            | _ -> None

        /// An error at each of `entries` whose name an earlier one has already, which `message` describes given the name.
        member this.Repeats (entries: (string * SourceSpan) list) (message: string -> string) =
            let seen = Collections.Generic.HashSet<string>()
            for name, span in entries do
                if not (seen.Add name) then
                    this.Add DiagnosticCodes.InvalidManifestValue span (message name)

    /// The fields of `value`, a record of the manifest's types (see `ManifestTypes`).
    let private fieldsOf (value: DataValue) : DataField list =
        match value.Data with
        | DataRecord fields -> fields
        | _ -> []

    /// The versions of a package the compiler ships that an entry without a `from` accepts: the compiler's own.
    let private shippedVersion () = VersionRequirement.tryParse Toolchain.version

    /// Where an entry's `from` says its package is found, as written, each with where it is written.
    type private From =
        /// `#path("../core")`: a directory, relative to the manifest.
        | FromPath of directory: string * SourceSpan
        /// `#version("1.2")`: the versions from the package index to accept.
        | FromVersion of written: string * SourceSpan
        /// `#github(repo = "acme/web", commit = "...")`: a repository, or a file in one, and the commit it is pinned to,
        /// if it gives one, with where the repository and the commit are written.
        | FromGitHub of repo: string * repoSpan: SourceSpan * commit: (string * SourceSpan) option

    /// The string a tag's payload is, `"../core"` in `#path("../core")`, if it is one.
    let private payloadText (payload: DataValue) : string option =
        match payload.Data with
        | DataString text
        | DataTuple [ { Data = DataString text } ] -> Some text
        | _ -> None

    /// What the `from` field `field` of an entry says, a `Source` of `nanyx/manifest`.
    let private readFrom (field: DataField) : From option =
        match field.Value.Data with
        | DataTag("path", Some payload) -> payloadText payload |> Option.map (fun directory -> FromPath(directory, payload.Location))
        | DataTag("version", Some payload) -> payloadText payload |> Option.map (fun written -> FromVersion(written, payload.Location))
        | DataTag("github", Some payload) ->
            let text name =
                match DataValue.field name (fieldsOf payload) with
                | Some { DataField.Value = { DataValue.Data = DataString text } as value } -> Some(text, value.Location)
                | _ -> None
            text "repo" |> Option.map (fun (repo, span) -> FromGitHub(repo, span, text "commit"))
        | _ -> None

    /// The severities as a manifest writes them: `#error`, `#warning`, ...
    let private severityTags = severities |> List.map (fst >> sprintf "#%s") |> String.concat ", "

    /// The severities `value`, `what` in messages, gives the rules `rules`, whose codes start with `name`: `(unusedBindings
    /// = #error)`, by code. A rule not among them is an error that names those there are.
    let private severitiesOf (problems: Problems) (what: string) (name: string) (rules: Rule list) (value: DataValue) : (string * Severity option) list =
        let known = rules |> List.map _.Id
        problems.Record what known value
        |> Option.defaultValue []
        |> List.choose (fun rule ->
            match rule.Value.Data with
            | _ when not (List.contains rule.Name known) -> None
            | DataTag(severity, None) when severities |> List.exists (fst >> (=) severity) ->
                Some($"{name}/{rule.Name}", severities |> List.find (fst >> (=) severity) |> snd)
            | _ ->
                problems.Add
                    DiagnosticCodes.InvalidManifestValue
                    rule.Value.Location
                    $"the rule {rule.Name} must be {severityTags}, not {DataValue.describe rule.Value}"
                None)

    /// The severities `settings`, an entry of `linters`, gives the rules of the linter package `package`, whose codes
    /// start with `name` and whose rules are `rules`: `settings = (rules = (unusedBindings = #error))`, by code. A rule
    /// the linter doesn't have is an error that names those it has.
    let private settingsOf (problems: Problems) (package: string) (name: string) (rules: Rule list) (settings: DataValue) : (string * Severity option) list =
        problems.Record $"the settings of '{package}'" [ "rules" ] settings
        |> Option.bind (DataValue.field "rules")
        |> Option.map (fun field -> severitiesOf problems $"the rules of '{package}'" name (rules @ [ Linters.failedRule ]) field.Value)
        |> Option.defaultValue []

    /// The severities `value`, the manifest's `lint`, gives the linter host's own checks (see `Linters.host`):
    /// `lint = (unusedAllows = #off)`, by code.
    let private hostChecksOf (problems: Problems) (what: string) (value: DataValue) : (string * Severity option) list =
        severitiesOf problems what Linters.host.Name Linters.host.Rules value

    /// The linter package `name` the entry `value` of `linters`, whose fields are `fields`, names, if the entry is right:
    /// one from the index, `from = #version("1.0")`, or one found by its path, `from = #path("../lint")`, relative to
    /// `root`. A linter the compiler ships, as the official one, `nanyx.lint`, is at the compiler's version, and needs no
    /// `from`. Whether it is a linter, and whether its `settings` name its rules, is known once it is read (see
    /// `Package`).
    let private readLinterPackage (problems: Problems) (root: string) (name: string) (fields: DataField list) (value: DataValue) : LinterEntry option =
        let entry path version = { Package = name; Path = path; Version = version; Span = value.Location; Settings = DataValue.field "settings" fields |> Option.map _.Value }
        let shipped = List.contains name (ShippedPackages.names ())
        match DataValue.field "from" fields with
        | None when shipped -> shippedVersion () |> Option.map (fun version -> entry None (Some version))
        | None ->
            problems.AddAbout
                DiagnosticCodes.InvalidManifestValue
                value.Location
                "from"
                $"The compiler doesn't ship '{name}', so its entry needs a `from`: give the directory its package is in, `from = #path(\"../lint\")`, or the version to download, `from = #version(\"1.0\")`"
            None
        | Some from ->
            match readFrom from with
            | Some (FromVersion(written, span)) when shipped && written <> Toolchain.version ->
                problems.Add
                    DiagnosticCodes.VersionNotShipped
                    span
                    $"The compiler ships '{name}' {Toolchain.version}, not {written}: name a package the compiler ships at its version exactly"
                None
            | Some (FromVersion(written, span)) ->
                match VersionRequirement.tryParse written with
                | Some requirement -> Some(entry None (Some requirement))
                | None ->
                    problems.Add DiagnosticCodes.InvalidManifestValue span $"""a linter's version "{written}" must be {VersionRequirement.rule}"""
                    None
            | Some (FromPath(directory, _)) -> Some(entry (Some(Path.GetFullPath(Path.Combine(root, directory)))) None)
            // A manifest's type allows only those, but a script's `::linter` may name a place on GitHub.
            | Some (FromGitHub _) ->
                problems.Add DiagnosticCodes.InvalidManifestValue from.Value.Location $"The linter '{name}' must be found by its path, `#path`, or from the package index, `#version`, not on GitHub"
                None
            | None -> None

    /// The linter packages the manifest's `linters` names, each found relative to `root`, in the order it lists them: one
    /// entry per linter to run, whose `settings` give its rules' severities once it is read, `settings = (rules =
    /// (unusedBindings = #error))`.
    let private readLinters (problems: Problems) (root: string) (value: DataValue) : LinterEntry list =
        let read (value: DataValue) : LinterEntry option =
            let fields = fieldsOf value
            problems.Text "a linter" fields "package" namePattern nameRule |> Option.bind (fun name -> readLinterPackage problems root name fields value)
        let packages =
            match value.Data with
            | DataList entries -> entries |> List.choose read
            | _ -> []
        problems.Repeats
            (packages |> List.map (fun entry -> entry.Package, entry.Span))
            (fun name -> $"The linter '{name}' is listed twice, but a package lists each linter it runs once: remove one")
        packages

    /// The host the manifest's `host` names, if the entry is right: a package from the index, at a version, `from =
    /// #version("1.0.0")`, or one found by its path, `from = #path("../server")`, relative to `root`. A host the compiler
    /// ships needs no `from`, which means the one it ships. Whether it is a host is known once it is read (see
    /// `Package`). Its `settings`, a record, are checked against those the host takes once the host is read (see
    /// `Package`).
    let private readHost (problems: Problems) (root: string) (value: DataValue) : HostEntry option =
        let fields = fieldsOf value
        let settings =
            match DataValue.field "settings" fields with
            | Some { DataField.Value = { DataValue.Data = DataRecord settings } } -> settings
            | Some field ->
                problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"The host's `settings` must be a record, `(port = 3000)`, not {DataValue.describe field.Value}"
                []
            | None -> []
        let entry name path version : HostEntry = { Package = name; Path = path; Version = version; Span = value.Location; Settings = settings }
        let from = DataValue.field "from" fields |> Option.map (fun field -> field, readFrom field)
        match problems.Text "the host" fields "package" namePattern nameRule, from with
        | Some name, Some (_, Some (FromPath(directory, _))) -> Some(entry name (Some(Path.GetFullPath(Path.Combine(root, directory)))) None)
        | Some name, (None | Some (_, Some (FromVersion _))) when (RenamedPackages.asHost name).IsSome ->
            problems.AddAbout DiagnosticCodes.RenamedPackage (DataValue.field "package" fields).Value.Value.Location name (RenamedPackages.asHost name).Value
            None
        // A host the compiler ships needs no `from`, which means the compiler's version: the one it ships.
        | Some name, None when List.contains name (ShippedPackages.names ()) -> shippedVersion () |> Option.map (Some >> entry name None)
        | Some name, None ->
            problems.AddAbout
                DiagnosticCodes.InvalidManifestValue
                value.Location
                "from"
                $"The compiler doesn't ship the host '{name}', so it needs a `from`: give the directory its package is in, `from = #path(\"../server\")`, or the version to download, `from = #version(\"1.0.0\")`"
            None
        | Some name, Some (_, Some (FromVersion(written, _))) when versionPattern.IsMatch written ->
            VersionRequirement.tryParse written |> Option.map (Some >> entry name None)
        | Some _, Some (_, Some (FromVersion(written, span))) ->
            problems.Add DiagnosticCodes.InvalidManifestValue span $"""The host's version "{written}" must be a semantic version, `1.2.0`"""
            None
        // A manifest's type allows only a path or a version, but a script's `::host` may name a place on GitHub.
        | Some name, Some (field, Some (FromGitHub _)) ->
            problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"The host '{name}' must be found by its path, `#path`, or from the package index, `#version`, not on GitHub"
            None
        | _ -> None

    /// Checks the `entries` of a host's declaration, `value`: a record of the attributes that mark a program's entry points,
    /// each `#one` or `#optional`, at least one of them `#one`, and none an attribute the compiler has a meaning for.
    let private checkHostEntries (problems: Problems) (value: DataValue) =
        let kinds = $"`#{HostPackages.oneEntry}`, one def, or `#{HostPackages.optionalEntry}`, one that may be left out"
        match value.Data with
        | DataRecord fields ->
            let checkEntry (field: DataField) =
                if List.contains field.Name Attributes.ownAttributes then
                    problems.Add
                        DiagnosticCodes.InvalidManifestValue
                        field.NameSpan
                        $"A host can't name `@{field.Name}` among its `entries`, since the compiler gives that attribute a meaning of its own: give it another name"
                match field.Value.Data with
                | DataTag(tag, None) when tag = HostPackages.oneEntry || tag = HostPackages.optionalEntry -> ()
                | _ -> problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"How many defs `@{field.Name}` marks must be {kinds}, not {DataValue.describe field.Value}"
            List.iter checkEntry fields
            let isOne (field: DataField) = match field.Value.Data with DataTag(tag, None) -> tag <> HostPackages.optionalEntry | _ -> true
            if not (List.exists isOne fields) then
                problems.Add
                    DiagnosticCodes.InvalidManifestValue
                    value.Location
                    $"A host's `entries` must have an attribute that is `#{HostPackages.oneEntry}`, since a program with nothing marked has nothing to run"
        | _ ->
            problems.Add
                DiagnosticCodes.InvalidManifestValue
                value.Location
                $"A host's `entries` must be a record of the attributes that mark a program's entry points, `(model = #one, view = #one)`, each {kinds}, not {DataValue.describe value}"

    /// Checks the `settings`, the `entries` and the `runner` of the `host` field of the manifest's `package`, which
    /// declares the package a host (see `HostPackages`), whose manifest is in `root`: the rest of it is checked by its
    /// type. The runner is a directory in the package, since it is packed with it.
    let private checkHostDeclaration (problems: Problems) (root: string) (value: DataValue) =
        match DataValue.field HostPackages.settingsField (fieldsOf value) with
        | Some { DataField.Value = { DataValue.Data = DataRecord _ } }
        | None -> ()
        | Some field ->
            problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"A host's `settings` must be a record of the settings it takes with their defaults, `(port = 3000)`, not {DataValue.describe field.Value}"
        DataValue.field HostPackages.entriesField (fieldsOf value) |> Option.iter (fun field -> checkHostEntries problems field.Value)
        match DataValue.field HostPackages.runnerField (fieldsOf value) with
        | Some ({ DataField.Value = { DataValue.Data = DataString runner } } as field) ->
            let full = Path.GetFullPath(Path.Combine(root, runner))
            let inside = Path.GetRelativePath(root, full)
            if Path.IsPathRooted runner || inside = "." || inside = ".." || inside.StartsWith(".." + string Path.DirectorySeparatorChar) then
                problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"A host's `runner` must be a directory in its package, relative to its manifest, as `\"runner\"`, since it is packed with the package, not \"{runner}\""
            elif not (Directory.Exists full) then
                problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"The host's runner, \"{runner}\", isn't a directory in its package: make it, or leave out `runner`"
        | _ -> ()

    /// What a linter's name must be, the first part of its rules' codes: `acme` in `acme/noTodo`.
    let private linterNamePattern = Regex(@"^[a-z][A-Za-z0-9]*$")

    /// What a rule's `id` must be, in camelCase: `noTodo`.
    let private ruleIdPattern = Regex(@"^[a-z][A-Za-z0-9]*$")

    /// Checks the `linter` field of the manifest's `package`, which declares the package a linter (see `LinterPackages`),
    /// for what its type can't say: its name and its rules' ids are words in camelCase, the name isn't the linter host's,
    /// and each rule's id is its own.
    let private checkLinterDeclaration (problems: Problems) (value: DataValue) =
        let what = "the package's linter"
        let fields = fieldsOf value
        match problems.Text what fields LinterPackages.nameField linterNamePattern "a word in camelCase, the first part of its rules' codes, as `acme`" with
        | Some name when name = Linters.host.Name ->
            problems.Add
                DiagnosticCodes.InvalidManifestValue
                (DataValue.field LinterPackages.nameField fields).Value.Value.Location
                $"The linter host's own checks have the codes that start `{name}/`, as `{name}/unusedAllows`: give the linter another name"
        | _ -> ()
        let rules = DataValue.field LinterPackages.rulesField fields |> Option.map (fun field -> match field.Value.Data with DataList rules -> rules | _ -> []) |> Option.defaultValue []
        let ids =
            rules
            |> List.choose (fun rule ->
                let ruleFields = fieldsOf rule
                match problems.Text "a rule" ruleFields "id" ruleIdPattern "a word in camelCase, as `noTodo`" with
                | Some id when id = Linters.failedRule.Id ->
                    problems.Add
                        DiagnosticCodes.InvalidManifestValue
                        (DataValue.field "id" ruleFields).Value.Value.Location
                        $"Every linter has the rule '{id}', which the compiler reports when the linter fails: give the rule another id"
                    None
                | Some id -> Some(id, (DataValue.field "id" ruleFields).Value.Value.Location)
                | None -> None)
        problems.Repeats ids (fun id -> $"The rule '{id}' is declared twice, but each of a linter's rules has an id of its own: remove one")

    /// Checks that the package `name`, whose manifest's `package` is `fields`, is named for a host exactly when it
    /// declares that it is one: a host's name ends in `Hosts.nameSuffix`, and a library's doesn't.
    let private checkHostName (problems: Problems) (fields: DataField list) (name: string) =
        let declaresHost = (DataValue.field HostPackages.field fields).IsSome
        if declaresHost <> name.EndsWith Hosts.nameSuffix then
            let message =
                if declaresHost then
                    $"The package '{name}' declares a `host`, so its name must end in `{Hosts.nameSuffix}`, as '{name}{Hosts.nameSuffix}' does: a host is named for the library it runs programs against, with `{Hosts.nameSuffix}` after it"
                else
                    $"The package '{name}' declares no `host`, so its name must not end in `{Hosts.nameSuffix}`, which only a host's does: rename it, or declare the host it is"
            problems.AddAbout DiagnosticCodes.HostNameConvention (DataValue.field "name" fields).Value.Value.Location name message

    /// What a module name must be, as the name a manifest gives a file from GitHub.
    let private modulePattern = Regex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)*$")

    /// Finds the commit a tag or branch of a repository points at now, for the fix of an entry that is not pinned; none
    /// when it can't be found.
    type Pin = GitHubRepository -> string -> string option

    /// The commit a `#github` reference, `reference` to `repository`, is pinned to: its `commit`, `commit`, if that is a
    /// full commit SHA. One that names a tag or a branch, or gives no commit, is an error, since what a tag or a branch
    /// names can move, and two machines with the same manifest must build the same program. Its fix, where `pin` finds
    /// the commit, writes that commit in: in place of the tag or branch, or after the `repo`, at `repoSpan`.
    let private pinned (problems: Problems) (pin: Pin) (repository: GitHubRepository) (reference: string) (repoSpan: SourceSpan) (from: SourceSpan) (commit: (string * SourceSpan) option) =
        let notPinned (span: SourceSpan) (message: string) (named: string) (edit: string -> TextEdit) =
            let fixes = pin repository named |> Option.map (fun found -> { Title = $"Pin to {found}"; Edits = [ edit found ] }) |> Option.toList
            problems.AddWithFixes DiagnosticCodes.GitHubReferenceNotPinned span message fixes
            None
        match commit with
        | Some (commit, _) when GitHub.isCommit commit -> Some commit
        | Some (named, span) ->
            notPinned
                span
                $"""'{reference}' names "{named}", which is not a full commit SHA, so what it names can move: pin it to the commit it names, `commit = "<SHA>"`"""
                named
                (fun found -> { Span = span; NewText = quotedString found })
        | None ->
            let after = { repoSpan with Start = repoSpan.End; StartColumn = repoSpan.StartColumn + (repoSpan.End - repoSpan.Start) }
            notPinned
                from
                $"'{reference}' has no `commit`, so nothing pins it to one: give the commit, `commit = \"<SHA>\"`"
                "HEAD"
                (fun found -> { Span = after; NewText = $", commit = {quotedString found}" })

    /// The GitHub reference `#github(repo = repo, commit = commit)` is, the `from` at `from`, pinned to a commit, if it
    /// is right: a repository, `acme/web`, or a file in one, `acme/snippets/retry.nyx`, as `file` says it must be.
    let private gitHubReference (problems: Problems) (pin: Pin) (file: bool) (repo: string) (repoSpan: SourceSpan) (from: SourceSpan) commit : GitHubReference option =
        match GitHub.parse repo with
        | Result.Error rule ->
            problems.Add DiagnosticCodes.InvalidManifestValue repoSpan $"""`#github`'s repo "{repo}" must be {rule}"""
            None
        | Result.Ok (repository, Some path) when not file ->
            problems.Add
                DiagnosticCodes.InvalidManifestValue
                repoSpan
                $"""A package on GitHub is a whole repository, `repo = "{repository}"`: depend on '{path}' as a module of this package, in `modules`"""
            None
        | Result.Ok (repository, None) when file ->
            problems.Add DiagnosticCodes.InvalidManifestValue repoSpan $"""A module on GitHub is one file of a repository: give the file's path, `repo = "{repository}/retry.nyx"`"""
            None
        | Result.Ok (_, Some path) when not (path.EndsWith ".nyx") ->
            problems.Add DiagnosticCodes.InvalidManifestValue repoSpan $"A module on GitHub is a Nanyx file, whose name ends `.nyx`, not '{path}'"
            None
        | Result.Ok (repository, path) ->
            pinned problems pin repository repo repoSpan from commit
            |> Option.map (fun commit -> { Repository = repository; File = path; Commit = commit })

    /// The packages the manifest's `dependencies` lists: each in a directory relative to `root`, `from = #path(...)`;
    /// from the index, at a version, `from = #version(...)`; on GitHub, at a commit, `from = #github(...)`; or one the
    /// compiler ships, which needs no `from`, at the compiler's version. `pin` finds the commit for the fix of a GitHub
    /// reference that is not pinned to one.
    let private readDependencies (problems: Problems) (pin: Pin) (root: string) (value: DataValue) : Dependency list =
        let readPackage (fields: DataField list) (value: DataValue) : Dependency option =
            let name = problems.Text "a dependency" fields "package" namePattern nameRule
            let nameSpan = DataValue.field "package" fields |> Option.map _.Value.Location |> Option.defaultValue value.Location
            let from = DataValue.field "from" fields |> Option.map (fun field -> field, readFrom field)
            let renamed = name |> Option.bind RenamedPackages.asDependency
            let dependency source (span: SourceSpan) = name |> Option.map (fun name -> { Name = name; Source = source; NameSpan = nameSpan; SourceSpan = span })
            match from with
            | None
            | Some (_, Some (FromVersion _)) when renamed.IsSome ->
                problems.AddAbout DiagnosticCodes.RenamedPackage nameSpan name.Value renamed.Value
                None
            // A package the compiler ships needs no `from`, which means the compiler's version: the copy it ships.
            | None when name |> Option.exists (fun name -> List.contains name (ShippedPackages.names ())) ->
                shippedVersion () |> Option.bind (fun requirement -> dependency (FromIndex requirement) nameSpan)
            | None ->
                let example = name |> Option.map (fun name -> name.Substring(name.LastIndexOf '.' + 1)) |> Option.defaultValue "util"
                let named = name |> Option.map (fun name -> $" '{name}'") |> Option.defaultValue ""
                problems.AddAbout
                    DiagnosticCodes.InvalidManifestValue
                    value.Location
                    "from"
                    $"The compiler doesn't ship the dependency{named}, so it needs a `from`: give the directory the package is in, `from = #path(\"../{example}\")`, the version to download, `from = #version(\"1.2\")`, or the repository on GitHub, `from = #github(repo = \"acme/{example}\", commit = \"<SHA>\")`"
                None
            | Some (_, Some (FromPath(directory, span))) -> dependency (AtPath(Path.GetFullPath(Path.Combine(root, directory)))) span
            | Some (_, Some (FromVersion(written, span))) ->
                match VersionRequirement.tryParse written with
                | Some requirement -> dependency (FromIndex requirement) span
                | None ->
                    problems.Add DiagnosticCodes.InvalidManifestValue span $"""a dependency's version "{written}" must be {VersionRequirement.rule}"""
                    None
            | Some (field, Some (FromGitHub(repo, repoSpan, commit))) ->
                gitHubReference problems pin false repo repoSpan field.Value.Location commit
                |> Option.bind (fun reference -> dependency (OnGitHub reference) field.Value.Location)
            | Some (_, None) -> None
        let dependencies =
            match value.Data with
            | DataList entries -> entries |> List.choose (fun entry -> readPackage (fieldsOf entry) entry)
            | _ -> []
        problems.Repeats
            (dependencies |> List.map (fun dependency -> dependency.Name, dependency.NameSpan))
            (fun name -> $"The dependency '{name}' is listed twice, but a package lists each package it depends on once: remove one")
        dependencies

    /// The files on GitHub the manifest's `modules` lists, each a module of the package by its `name`, `(name =
    /// "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "..."))`. `pin` finds the commit for the fix of
    /// one that is not pinned to one.
    let private readModules (problems: Problems) (pin: Pin) (value: DataValue) : FileReference list =
        let read (value: DataValue) =
            let fields = fieldsOf value
            let name = problems.Text "a module" fields "name" modulePattern "a module name, `retry` or `acme.retry`"
            match name, DataValue.field "from" fields with
            | Some name, Some field ->
                match readFrom field with
                | Some (FromGitHub(repo, repoSpan, commit)) ->
                    gitHubReference problems pin true repo repoSpan field.Value.Location commit
                    |> Option.map (fun reference -> { Module = name; Reference = reference; Span = value.Location; GitHubSpan = field.Value.Location })
                | _ -> None
            | _ -> None
        let files =
            match value.Data with
            | DataList entries -> entries |> List.choose read
            | _ -> []
        problems.Repeats
            (files |> List.map (fun file -> file.Module, file.Span))
            (fun name -> $"The module '{name}' is listed twice, but a package gives each module name to one file: remove one")
        files

    /// The host `value` names, written as a manifest's `host` is, with its `path` relative to `root`, or what is wrong
    /// with it, as `check` reports it: how a script's `::host` directive is read (see `Script`).
    let internal hostEntry (root: string) (value: DataValue) : Result<HostEntry, Diagnostic list> =
        let problems = Problems()
        match readHost problems root value, problems.All with
        | Some entry, [] -> Result.Ok entry
        | _, problems -> Result.Error problems

    /// The packages `dependencies` lists and the files from GitHub `modules` lists, written as a manifest's are, each
    /// `#path` relative to `root`, with what is wrong with them, as `check` reports it: how a script's `::install`
    /// directives are read (see `Script`).
    let internal dependencyEntries (root: string) (dependencies: DataValue) (modules: DataValue) : Dependency list * FileReference list * Diagnostic list =
        let problems = Problems()
        let pin _ _ = None
        let read = readDependencies problems pin root dependencies
        let files = readModules problems pin modules
        read, files, problems.All

    /// The linter packages `value` names, written as a manifest's `linters` is, with what is wrong with it, as `check`
    /// reports it: how a script's `::linter` and `::lint` directives are read (see `Script`), which find none by its path.
    let internal linterEntries (value: DataValue) : LinterEntry list * Diagnostic list =
        let problems = Problems()
        let packages = readLinters problems "" value
        packages, problems.All

    /// The severities `value` gives the linter host's own checks, written as a manifest's `lint` is, `what` in messages,
    /// with what is wrong with it: how a script's `::lint lint/unusedAllows #off` lines are read (see `Script`).
    let internal hostChecks (what: string) (value: DataValue) : (string * Severity option) list * Diagnostic list =
        let problems = Problems()
        let severities = hostChecksOf problems what value
        severities, problems.All

    /// The severities the `settings` of `entry` give the rules of the linter `linter` declares, by code, with what is
    /// wrong with them: a rule it doesn't declare is an error that names those it does.
    let internal linterSettings (entry: LinterEntry) (linter: LinterDeclaration) : (string * Severity option) list * Diagnostic list =
        let problems = Problems()
        let severities = entry.Settings |> Option.map (settingsOf problems entry.Package linter.Name linter.Rules) |> Option.defaultValue []
        severities, problems.All

    /// What is wrong with a file that is not one data value, as diagnostics.
    let internal dataErrors (errors: DataError list) =
        errors
        |> List.map (function
            | NotParsed error -> Diagnostics.ofParseError error
            | NotData (span, message) -> Diagnostics.at DiagnosticCodes.CodeInManifest span message)

    /// A TOML table header, `[package]`.
    let private tomlLine = Regex(@"^\[[A-Za-z_][\w.\-""]*\]")

    /// An error at the first line of `text` if it is written as a TOML manifest was, before manifests were Nanyx records:
    /// its first line that is not blank or a comment is a table header, where a record's first field is `name =`.
    let private tomlError (path: string) (text: string) : Diagnostic option =
        // Each line keeps a `\r` before its `\n`, so the offsets are the text's own.
        let lines = text.Split '\n'
        let starts = lines |> Array.scan (fun start (line: string) -> start + line.Length + 1) 0
        lines
        |> Array.indexed
        |> Array.tryFind (fun (_, line) -> let trimmed = line.Trim() in trimmed <> "" && not (trimmed.StartsWith "#") && not (trimmed.StartsWith "--"))
        |> Option.filter (fun (_, line) -> tomlLine.IsMatch(line.TrimStart()))
        |> Option.map (fun (index, line) ->
            let column = line.Length - line.TrimStart().Length
            let span = { File = path; Start = starts.[index] + column; End = starts.[index] + line.TrimEnd().Length; StartLine = index; StartColumn = column }
            Diagnostics.at DiagnosticCodes.TomlManifest span "The manifest is a Nanyx record, its fields one to a line, `package = (...)`, not TOML")

    /// The compilers `field`, a package's `nanyx`, says the package builds with, if it says ones this compiler can read:
    /// an error at the field where it isn't a compiler requirement, or doesn't accept this compiler.
    let private readNanyx (problems: Problems) (field: DataField) : CompilerRequirement option =
        match field.Value.Data with
        | DataString written ->
            match CompilerRequirement.tryParse written, SemanticVersion.tryParse Toolchain.version with
            | Some requirement, Some running when not (CompilerRequirement.accepts requirement running) ->
                let fix =
                    if requirement.Exact then "build it with that compiler, or use a version of the package made for this one"
                    elif requirement.Oldest > running then "install a newer compiler to build it"
                    else "build it with one of those"
                problems.Add
                    DiagnosticCodes.NeedsOtherCompiler
                    field.Value.Location
                    $"The package builds with {CompilerRequirement.describe requirement}, and this is nanyx {Toolchain.version}: {fix}"
                None
            | Some requirement, _ -> Some requirement
            | None, _ ->
                problems.Add DiagnosticCodes.InvalidManifestValue field.Value.Location $"""The package's `nanyx` "{written}" must be {CompilerRequirement.rule}"""
                None
        | _ -> None

    /// The last manifest read at each full path, with its text, as it parsed, which depends on the text alone. A build
    /// reads every manifest of its packages again, so a process that builds again and again, as `--watch` and the
    /// compile server do, parses only one whose text changed; its type errors are kept as `ManifestTypes.check` keeps
    /// them.
    let private parsed = System.Collections.Concurrent.ConcurrentDictionary<string, string * Result<DataValue, DataError list>>()

    /// How many manifests are kept in `parsed` before it is emptied, as `ManifestTypes` keeps as many.
    let private kept = 256

    /// The manifest at `path`, whose text is `text`, as it parses, as `parsed` keeps it.
    let private parse (path: string) (text: string) =
        match parsed.TryGetValue path with
        | true, (read, value) when read = text -> value
        | _ ->
            let value = DataValue.read path text
            if parsed.Count >= kept then parsed.Clear()
            parsed.[path] <- (text, value)
            value

    /// The manifest at `path`, whose text is `text`, or every problem with it, each at the field it is about. One in
    /// the old TOML form has the one error that says so. A GitHub reference that is not pinned to a commit has a fix
    /// that pins it to the commit `pin` finds, if it finds one.
    let checkPinning (pin: Pin) (path: string) (text: string) : Result<Manifest, Diagnostic list> =
        let path = Path.GetFullPath path
        match parse path text with
        | Result.Error errors ->
            match tomlError path text with
            | Some error -> Result.Error [ error ]
            | None -> Result.Error(dataErrors errors)
        | Result.Ok manifest ->
        // Its shape is checked as a literal of `nanyx/manifest`'s `Manifest` (see `ManifestTypes`); what a type can't
        // say is checked here, of a manifest of that shape.
        match ManifestTypes.check path text manifest with
        | _ :: _ as typeErrors -> Result.Error typeErrors
        | [] ->
            let problems = Problems()
            let field name = DataValue.field name (fieldsOf manifest)
            let dependencies = field "dependencies" |> Option.map (fun field -> readDependencies problems pin (Path.GetDirectoryName path) field.Value)
            let modules = field "modules" |> Option.map (fun field -> readModules problems pin field.Value)
            let package = field "package" |> Option.map (fun field -> fieldsOf field.Value, field.Value.Location)
            let name, version, sources, tests, repository, nanyx, description, license =
                match package with
                | Some (fields, _) ->
                    let name = problems.Text "package" fields "name" namePattern nameRule
                    name |> Option.iter (checkHostName problems fields)
                    let version = problems.Text "package" fields "version" versionPattern "a semantic version, `1.2.0`"
                    DataValue.field HostPackages.field fields |> Option.iter (fun field -> checkHostDeclaration problems (Path.GetDirectoryName path) field.Value)
                    DataValue.field LinterPackages.field fields |> Option.iter (fun field -> checkLinterDeclaration problems field.Value)
                    let repository =
                        problems.Text "package" fields "repository" repositoryPattern "a GitHub repository, `owner/name`, as `acme/web`"
                        |> Option.map (fun text -> let found = repositoryPattern.Match text in { Owner = found.Groups["owner"].Value; Name = found.Groups["name"].Value })
                    let nanyx = DataValue.field "nanyx" fields |> Option.bind (readNanyx problems)
                    let tests = problems.Strings fields "tests" |> Option.map (List.map fst)
                    let description = problems.TextWhere "package" fields "description" (not << String.IsNullOrWhiteSpace) "a sentence saying what the package is for"
                    let license =
                        problems.TextWhere "package" fields "license" SpdxExpression.isValid "an SPDX license expression, as `MIT` or `MIT OR Apache-2.0`"
                    name, version, problems.Strings fields "sources" |> Option.map (List.map fst), tests, repository, nanyx, description, license
                | None -> None, None, None, None, None, None, None, None
            let linters = field "linters" |> Option.map (fun field -> readLinters problems (Path.GetDirectoryName path) field.Value)
            let hostChecks = field "lint" |> Option.map (fun field -> hostChecksOf problems "`lint`" field.Value) |> Option.defaultValue []
            let host = field "host" |> Option.bind (fun field -> readHost problems (Path.GetDirectoryName path) field.Value)
            match problems.All with
            | [] ->
                Result.Ok
                    { Path = path
                      Root = Path.GetDirectoryName path
                      Name = defaultArg name ""
                      Version = defaultArg version ""
                      // A manifest that selects tests and no sources is a test package's, which has no sources.
                      Sources = defaultArg sources (if tests |> Option.exists (not << List.isEmpty) then [] else [ "**/*.nyx" ])
                      Tests = defaultArg tests []
                      Description = description
                      License = license
                      Repository = repository
                      Nanyx = nanyx
                      PackageSpan = package |> Option.map snd |> Option.defaultValue manifest.Location
                      Dependencies = defaultArg dependencies []
                      Files = defaultArg modules []
                      // No `linters` means no linters: a package turns on the official one by naming nanyx.lint.
                      Linters = { Linters.none with Severities = Map.ofList hostChecks }
                      LinterPackages = linters |> Option.defaultValue []
                      // No `host` means a library: an application names the host it runs under.
                      Host = host
                      Declares = HostPackages.ofManifest (defaultArg name "") (Path.GetDirectoryName path) manifest
                      DeclaresLinter = LinterPackages.ofManifest (defaultArg name "") manifest
                      HostLibrary = HostLibraries.declares manifest
                      Value = manifest }
            | problems -> Result.Error problems

    /// The manifest at `path`, whose text is `text`, or every problem with it (see `checkPinning`).
    let check (path: string) (text: string) : Result<Manifest, Diagnostic list> = checkPinning (fun _ _ -> None) path text

    /// An error at each GitHub reference of `manifest`, since a package that has one can't be packed or published: a
    /// published package must keep building for as long as anything depends on it, and what is in someone else's
    /// repository can disappear. Building and running it is fine.
    let publishErrors (manifest: Manifest) : Diagnostic list =
        let error (span: SourceSpan) (what: string) =
            Diagnostics.at
                DiagnosticCodes.GitHubReferenceNotPublishable
                span
                $"{what} is on GitHub, so '{manifest.Name}' can't be packed or published, since a published package must keep building for as long as anything depends on it, and what is in someone else's repository can disappear"
        (manifest.Dependencies
         |> List.choose (fun dependency ->
             match dependency.Source with
             | OnGitHub reference -> Some(error dependency.SourceSpan $"The dependency '{dependency.Name}', '{reference}',")
             | AtPath _
             | FromIndex _ -> None))
        @ (manifest.Files |> List.map (fun file -> error file.GitHubSpan $"The module '{file.Module}', '{file.Reference}',"))

    /// The entry of `dependencies`, or the `host`, that names the package `name` found at `source`, as `nanyx migrate`,
    /// `nanyx install` and `nanyx new` write it: `(package = "acme.util", from = #path("../util"))`, its path relative
    /// to `root`, the manifest's directory; one from the index at a version, `(package = "acme.json", from =
    /// #version("0.5.1"))`, but one the compiler ships, at its version, with no `from`, `(package = "nanyx.fs")`; and
    /// one on GitHub, `(package = "acme.web", from = #github(repo = "acme/web", commit = "..."))`. A file on GitHub is a
    /// module of the package, whose entry goes in `modules`, `(name = "retry", from = #github(repo =
    /// "acme/snippets/retry.nyx", commit = "..."))`, `name` being the module's. A reference with no commit yet is
    /// written with none, which the build's fix pins.
    let entryText (root: string) (name: string) (source: DependencySource) : string =
        match source with
        | AtPath directory -> $"(package = {quotedString name}, from = #path({quotedString (PackageModules.relativePath root directory)}))"
        | FromIndex requirement when ShippedPackages.isThisCompilers name (string requirement) -> $"(package = {quotedString name})"
        | FromIndex requirement -> $"(package = {quotedString name}, from = #version({quotedString (string requirement)}))"
        | OnGitHub reference ->
            let key = if reference.File.IsSome then "name" else "package"
            let commit = if reference.Commit = "" then "" else $", commit = {quotedString reference.Commit}"
            $"({key} = {quotedString name}, from = #github(repo = {quotedString (string reference)}{commit}))"

    /// `diagnostic`, one of a manifest's, as one line: `path:line:column: error NYX0021: message`.
    let describe (diagnostic: Diagnostic) =
        let severity = (string diagnostic.Severity).ToLowerInvariant()
        match diagnostic.Span with
        | Some span -> $"{span.File}:{span.StartLine + 1}:{span.StartColumn + 1}: {severity} {diagnostic.Code}: {diagnostic.Message}"
        | None -> $"{severity} {diagnostic.Code}: {diagnostic.Message}"

    /// `value` as JSON, for tools outside the compiler: a record is an object, a list or tuple an array, and a tag a string
    /// `"#name"`, or an object `{ "#name": payload }` when it has a payload.
    let toJson (value: DataValue) : string =
        use stream = new MemoryStream()
        (
            use writer = new Text.Json.Utf8JsonWriter(stream, Text.Json.JsonWriterOptions(Indented = true))
            let rec write (value: DataValue) =
                match value.Data with
                | DataRecord fields ->
                    writer.WriteStartObject()
                    for field in fields do
                        writer.WritePropertyName field.Name
                        write field.Value
                    writer.WriteEndObject()
                | DataList items
                | DataTuple items ->
                    writer.WriteStartArray()
                    List.iter write items
                    writer.WriteEndArray()
                | DataString text -> writer.WriteStringValue text
                | DataInt n -> writer.WriteRawValue(string n)
                | DataFloat n -> writer.WriteNumberValue n
                | DataBool b -> writer.WriteBooleanValue b
                | DataTag(name, None) -> writer.WriteStringValue $"#{name}"
                | DataTag(name, Some payload) ->
                    writer.WriteStartObject()
                    writer.WritePropertyName $"#{name}"
                    write payload
                    writer.WriteEndObject()
            write value
        )
        Text.Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings "\n"

    /// The manifest at `path`, or every problem with it (see `check`).
    let read (path: string) : Result<Manifest, Diagnostic list> = check path (SharedFiles.readText path)

    /// The manifest of the package in `directory`, if it has one and it reads: what is wrong with it is left for the
    /// build to report.
    let internal tryReadIn (directory: string) : Manifest option =
        manifestIn directory |> Result.toOption |> Option.bind (read >> Result.toOption)
