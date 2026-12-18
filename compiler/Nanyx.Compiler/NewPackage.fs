namespace NyxCompiler

open System.IO

/// `nanyx new`: the first files of a package, a manifest and an `@entry` that fits the host it names.
module NewPackage =
    /// A host `nanyx new` can start a package on: the settings its manifest gives the host, if any, and the package's
    /// one source file, `src/main.nyx`, whose `@entry` fits it.
    type Starter = { Host: string; Settings: string option; Entry: string }

    /// The hosts `nanyx new` can start a package on, the console host first, which it names when it is given none.
    let starters =
        [ { Host = Hosts.consolePackage
            Settings = None
            Entry =
              """module main

@entry
def main = {
  println("Hello, World!")
}
"""
                  .ReplaceLineEndings "\n" }
          { Host = Hosts.httpPackage
            Settings = Some "(port = 3000)"
            Entry =
              """module main

@entry
def main: Request -> Response = { request ->
  match Request.segments(request)
    | [] -> Response.text(200, "Welcome to Nanyx!")
    | ["hello", name] -> Response.text(200, "Hello, {name}!")
    | _ -> Response.text(404, "Not Found")
}
"""
                  .ReplaceLineEndings "\n" }
          { Host = Hosts.browserPackage
            Settings = Some "(port = 3000)"
            Entry =
              """module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([]) {
    button([onClick(#decrement)]) { text("-") }
    text("{count}")
    button([onClick(#increment)]) { text("+") }
  }
}

@entry
def main = (init = 0, update = update, view = view)
"""
                  .ReplaceLineEndings "\n" } ]

    /// The starter for the host `host`, or an error naming the hosts `nanyx new` knows.
    let starterFor (host: string) : Result<Starter, string> =
        match starters |> List.tryFind (fun starter -> starter.Host = host) with
        | Some starter -> Result.Ok starter
        | None ->
            let named = starters |> List.map (fun starter -> $"'{starter.Host}'")
            let known = String.concat ", " (List.take (named.Length - 1) named) + " or " + List.last named
            Result.Error $"`nanyx new` starts a package on {known}, not '{host}': make it on one of those, then name '{host}' in its manifest's `host`"

    /// The `nanyx` a package's manifest writes for the compiler release `toolVersion`, the oldest it builds with:
    /// `"0.39"` for 0.39.2, the release's major and minor version.
    let nanyxOf (toolVersion: string) =
        match SemanticVersion.tryParse toolVersion with
        | Some version -> $"{version.Major}.{version.Minor}"
        | None -> toolVersion

    /// The manifest of a new package called `name`: its sources are under `src`, it builds with the release
    /// `toolVersion` of the compiler making it or a later one, the official linter is on with every rule at its default,
    /// and `starter`'s host runs it. Both name no version, so they are those of whichever compiler builds it.
    let manifest (name: string) (toolVersion: string) (starter: Starter) =
        let settings = starter.Settings |> Option.map (fun settings -> $", settings = {settings}") |> Option.defaultValue ""
        $"""package = (name = {Manifest.quotedString name}, version = "0.1.0", sources = ["src/**/*.nyx"], nanyx = "{nanyxOf toolVersion}")
linters = [(package = "nanyx.lint")]
host = (package = {Manifest.quotedString starter.Host}{settings})
"""
            .ReplaceLineEndings "\n"

    /// The directory a package called `name` is made in when none is given: the name's last segment.
    let defaultDirectory (name: string) = name.Substring(name.LastIndexOf '.' + 1)

    /// Makes a package called `name` in `directory`, which must not exist yet or must be empty, on the host `host`, with
    /// a manifest naming the compiler's release `toolVersion`, and gives the full path of its manifest. An error says why
    /// it was not made; nothing is written then.
    let create (name: string) (host: string) (toolVersion: string) (directory: string) : Result<string, string> =
        let full = Path.GetFullPath directory
        if not (Manifest.namePattern.IsMatch name) then
            Result.Error $"""The package name '{name}' must be {Manifest.nameRule}"""
        else
            match starterFor host with
            | Result.Error message -> Result.Error message
            | Result.Ok _ when File.Exists full -> Result.Error $"'{full}' is a file, not a directory"
            | Result.Ok _ when Directory.Exists full && not (Seq.isEmpty (Directory.EnumerateFileSystemEntries full)) ->
                match Manifest.manifestsIn full with
                | [||] -> Result.Error $"'{full}' is not empty, and a new package is made in a new or empty directory: give another directory"
                | manifests -> Result.Error $"'{full}' is already a package, with the manifest '{Path.GetFileName manifests[0]}'"
            | Result.Ok starter ->
                Directory.CreateDirectory(Path.Combine(full, "src")) |> ignore
                let manifestPath = Path.Combine(full, name + Manifest.extension)
                File.WriteAllText(manifestPath, manifest name toolVersion starter)
                File.WriteAllText(Path.Combine(full, "src", "main.nyx"), starter.Entry)
                Result.Ok manifestPath
