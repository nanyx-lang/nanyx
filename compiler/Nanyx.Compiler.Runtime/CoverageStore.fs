namespace Nanyx.Runtime

open System
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open Parser.Program

/// A top-level item of a project's file, as the coverage store tells one from another: its key, `def add#0` or
/// `import#0`, the hash of its text, with the attribute lines before it, whether it is a function's definition, and
/// where it is in the file's text.
type CoverageItem =
    { Key: string
      Hash: string
      IsFunction: bool
      Start: int
      End: int }

/// A project's file as it is now, as the coverage store compares it: its top-level items, in order, and the hash of
/// those that aren't functions' definitions together, its shape.
type CoverageFile = { Items: CoverageItem list; Shape: string }

/// What ran code whose coverage the store keeps: a test, `test` and its full name, or later a trace, by its path.
type Covering = { Kind: string; Name: string }

/// A coverage point that ran, kept by the item it is in, so that it is found again however the code around the item
/// moves: the file, named from the project's root, the item's key and the hash of its text then, and where the point
/// starts and ends in the item's text.
type StoredPoint =
    { File: string
      Item: string
      Hash: string
      Start: int
      End: int }

/// Where a test failed, kept as a point is, with what it said.
type StoredFailure =
    { File: string
      Item: string
      Hash: string
      Offset: int
      Message: string }

/// What the last run of something that ran code ran: whether it passed, the points it ran, the shape of each file it
/// ran in, the hash of what it was built with besides the project's files, and where it failed.
type CoveredEntry =
    { Covering: Covering
      Passed: bool
      Points: StoredPoint list
      Shapes: Map<string, string>
      Dependencies: string
      FailedAt: StoredFailure option }

/// The coverage a project keeps of what its tests last ran, to tell which a change reaches (`nanyx test --impacted`)
/// and to mark the lines they ran however the code has moved since. It is kept in `.nanyx/coverage/coverage.json`
/// under the project's root, beside its traces, with a `.gitignore` that keeps it out of git.
///
/// A change reaches a test when:
/// - a function's definition it ran changed, or is gone;
/// - a file it ran in changed in something other than a function's definition, its shape: a type, a context, an
///   instance, a top-level value, an import, an attribute or the module's header, which can change what runs with no
///   call changing;
/// - what the project is built with besides its own files changed: its manifest, its lockfile, a local dependency's
///   files or the compiler;
/// - or nothing was kept of it, as for a new test.
module CoverageStore =
    /// The directory a project with root `root` keeps its coverage in.
    let directoryIn (root: string) = Path.Combine(root, ".nanyx", "coverage")

    let private fileIn (root: string) = Path.Combine(directoryIn root, "coverage.json")

    /// The hash of `text`, as a store writes it.
    let hashOf (text: string) =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes text)).Substring(0, 16).ToLowerInvariant()

    /// `parsed`, the file whose text is `text`, as the store compares it. A module block's items are the file's items.
    let fileOf (text: string) (parsed: Module) : CoverageFile =
        let rec flatten (items: TopLevelItem list) =
            items
            |> List.collect (fun item ->
                match item.Kind with
                | ModuleBlock(_, inner) -> flatten inner
                | _ when SourceSpan.isNone item.Span -> []
                | _ -> [ item ])
        let counts = Collections.Generic.Dictionary<string, int>()
        // An attribute line belongs to the item after it, which it applies to: `@test` before a test's def, so a new test
        // is a new function's definition, and a change to `@test(#io)` changes that test's.
        let rec attached (pending: int option) (items: TopLevelItem list) =
            match items with
            | [] -> []
            | ({ Kind = Attribute _ } as attribute) :: rest -> attached (Some(defaultArg pending attribute.Span.Start)) rest
            | item :: rest -> (item, defaultArg pending item.Span.Start) :: attached None rest
        let items =
            attached None (flatten parsed)
            |> List.map (fun (item, from) ->
                let kind, isFunction =
                    match item.Kind with
                    | Def(ValueDef(_, name, _, value)) -> $"def {name}", value.Kind.IsLambda
                    | Def(TypeDef(name, _, _, _)) -> $"type {name}", false
                    | ModuleDecl _ -> "module", false
                    | Import _ -> "import", false
                    | ReExport _ -> "export", false
                    | Expr _ -> "expression", false
                    | Attribute(name, _) -> $"@{name}", false
                    | DimensionDecl(_, name, _, _) -> $"dimension {name}", false
                    | UnitDecl(_, name, _, _) -> $"unit {name}", false
                    | ModuleBlock _ -> "module block", false
                let occurrence = match counts.TryGetValue kind with | true, count -> count | _ -> 0
                counts.[kind] <- occurrence + 1
                let start, end' = max 0 from, min text.Length item.Span.End
                { Key = $"{kind}#{occurrence}"
                  Hash = hashOf (if end' > start then text.Substring(start, end' - start) else "")
                  IsFunction = isFunction
                  Start = start
                  End = end' })
        let shape = items |> List.filter (fun item -> not item.IsFunction) |> List.map (fun item -> $"{item.Key}={item.Hash}") |> String.concat "\n"
        { Items = items; Shape = hashOf shape }

    /// The item of `file` that holds the text from `start` to `end'`.
    let private itemAt (file: CoverageFile) (start: int) (end': int) =
        file.Items |> List.tryFind (fun item -> item.Start <= start && end' <= item.End)

    /// What `covering` ran, as the store keeps it: `points`, each file named from the project's root and where the
    /// point starts and ends in its text, and `failedAt`, the file, where in its text, and what it said, of the
    /// project's files as they are now, `files`, built with `dependencies`. A point outside every item is left out.
    let entryOf (files: Map<string, CoverageFile>) (dependencies: string) (covering: Covering) (passed: bool) (points: (string * int * int) list) (failedAt: (string * int * string) option) : CoveredEntry =
        let stored =
            points
            |> List.choose (fun (name, start, end') ->
                files
                |> Map.tryFind name
                |> Option.bind (fun file -> itemAt file start end')
                |> Option.map (fun item -> { File = name; Item = item.Key; Hash = item.Hash; Start = start - item.Start; End = end' - item.Start }))
        let failure =
            failedAt
            |> Option.bind (fun (name, offset, message) ->
                files
                |> Map.tryFind name
                |> Option.bind (fun file -> itemAt file offset offset)
                |> Option.map (fun item -> { File = name; Item = item.Key; Hash = item.Hash; Offset = offset - item.Start; Message = message }))
        { Covering = covering
          Passed = passed
          Points = stored
          Shapes = stored |> List.map _.File |> List.distinct |> List.choose (fun name -> files |> Map.tryFind name |> Option.map (fun file -> name, file.Shape)) |> Map.ofList
          Dependencies = dependencies
          FailedAt = failure }

    /// The item of `files` that `name` and `key` name now, if its text is still `hash`.
    let private unchanged (files: Map<string, CoverageFile>) (name: string) (key: string) (hash: string) =
        files |> Map.tryFind name |> Option.bind (fun file -> file.Items |> List.tryFind (fun item -> item.Key = key && item.Hash = hash))

    /// Whether a change reaches what `entry`, the store's last run of it, if any, ran: given the project's files as they
    /// are now, `files`, built with `dependencies` (see the module's comment).
    let impacted (files: Map<string, CoverageFile>) (dependencies: string) (entry: CoveredEntry option) : bool =
        match entry with
        | None -> true
        | Some entry ->
            entry.Dependencies <> dependencies
            || (entry.Shapes |> Map.exists (fun name shape -> files |> Map.tryFind name |> Option.forall (fun file -> file.Shape <> shape)))
            || (entry.Points |> List.exists (fun point -> (unchanged files point.File point.Item point.Hash).IsNone))

    /// Where the points `entry` ran are in `files` now, each file named from the project's root with where the point
    /// starts and ends in its text, and where it failed, with what it said: those in an item whose text has changed
    /// are left out, since they no longer name a place.
    let carried (files: Map<string, CoverageFile>) (entry: CoveredEntry) : (string * int * int) list * (string * int * string) option =
        let points =
            entry.Points
            |> List.choose (fun point ->
                unchanged files point.File point.Item point.Hash |> Option.map (fun item -> point.File, item.Start + point.Start, item.Start + point.End))
        let failure =
            entry.FailedAt
            |> Option.bind (fun failed ->
                unchanged files failed.File failed.Item failed.Hash |> Option.map (fun item -> failed.File, item.Start + failed.Offset, failed.Message))
        points, failure

    let private write (json: Utf8JsonWriter) (entry: CoveredEntry) =
        json.WriteStartObject()
        json.WriteString("kind", entry.Covering.Kind)
        json.WriteString("name", entry.Covering.Name)
        json.WriteBoolean("passed", entry.Passed)
        json.WriteString("dependencies", entry.Dependencies)
        json.WriteStartObject("shapes")
        for KeyValue(name, shape) in entry.Shapes do
            json.WriteString(name, shape)
        json.WriteEndObject()
        json.WriteStartArray("points")
        for point in entry.Points do
            json.WriteStartArray()
            json.WriteStringValue point.File
            json.WriteStringValue point.Item
            json.WriteStringValue point.Hash
            json.WriteNumberValue point.Start
            json.WriteNumberValue point.End
            json.WriteEndArray()
        json.WriteEndArray()
        match entry.FailedAt with
        | Some failed ->
            json.WriteStartObject("failedAt")
            json.WriteString("file", failed.File)
            json.WriteString("item", failed.Item)
            json.WriteString("hash", failed.Hash)
            json.WriteNumber("offset", failed.Offset)
            json.WriteString("message", failed.Message)
            json.WriteEndObject()
        | None -> ()
        json.WriteEndObject()

    let private read (element: JsonElement) : CoveredEntry =
        let text (name: string) (from: JsonElement) = from.GetProperty(name).GetString()
        { Covering = { Kind = text "kind" element; Name = text "name" element }
          Passed = element.GetProperty("passed").GetBoolean()
          Dependencies = text "dependencies" element
          Shapes = element.GetProperty("shapes").EnumerateObject() |> Seq.map (fun shape -> shape.Name, shape.Value.GetString()) |> Map.ofSeq
          Points =
            element.GetProperty("points").EnumerateArray()
            |> Seq.map (fun point ->
                let parts = point.EnumerateArray() |> Array.ofSeq
                { File = parts.[0].GetString(); Item = parts.[1].GetString(); Hash = parts.[2].GetString(); Start = parts.[3].GetInt32(); End = parts.[4].GetInt32() })
            |> List.ofSeq
          FailedAt =
            match element.TryGetProperty "failedAt" with
            | true, failed ->
                Some { File = text "file" failed; Item = text "item" failed; Hash = text "hash" failed; Offset = failed.GetProperty("offset").GetInt32(); Message = text "message" failed }
            | _ -> None }

    /// What the project with root `root` keeps, by what ran: nothing when it keeps nothing, or what it keeps can't be
    /// read, as one an older compiler wrote.
    let load (root: string) : Map<Covering, CoveredEntry> =
        try
            use document = JsonDocument.Parse(File.ReadAllText(fileIn root))
            document.RootElement.GetProperty("entries").EnumerateArray() |> Seq.map read |> Seq.map (fun entry -> entry.Covering, entry) |> Map.ofSeq
        with
        | :? FileNotFoundException
        | :? DirectoryNotFoundException
        | :? JsonException
        | :? Collections.Generic.KeyNotFoundException
        | :? InvalidOperationException -> Map.empty

    /// Keeps `entries` for the project with root `root`, in place of what it kept: written to a file beside it, then
    /// moved over it, so that a run reading it at the same time reads one or the other whole.
    let save (root: string) (entries: Map<Covering, CoveredEntry>) =
        let directory = directoryIn root
        Directory.CreateDirectory directory |> ignore
        let gitignore = Path.Combine(directory, ".gitignore")
        if not (File.Exists gitignore) then File.WriteAllText(gitignore, "# What this project's tests last ran (nanyx test --coverage), kept out of git.\n*\n")
        let written = Path.Combine(directory, $"coverage.{Guid.NewGuid():N}.json")
        using (File.Create written) (fun stream ->
            use json = new Utf8JsonWriter(stream)
            json.WriteStartObject()
            json.WriteStartArray("entries")
            for entry in entries.Values do
                write json entry
            json.WriteEndArray()
            json.WriteEndObject())
        File.Move(written, fileIn root, true)
