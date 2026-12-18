/// What `nanyx bump` makes of changes to the defaults and `?` of an exported type's fields and a def's parameters
/// (#3516), as `api.json` records them: a field or parameter marked optional or no longer, or a default taken away,
/// needs a major bump; a default added, a minor one; and a default changed, a patch.
module Nanyx.Compiler.Tests.Features.Packages.DefaultVersioning

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private def name signature = { Kind = ApiDef; Name = name; Signature = signature; Variances = None }
let private typeNamed name definition = { Kind = ApiType; Name = name; Signature = definition; Variances = None }
let private api (exports: ApiExport list) = { Package = "acme.util"; Version = "1.0.0"; Modules = [ "opts", exports ] }

/// The one change from `before` to `after`, as its bump and description.
let private onlyChange (before: ApiExport) (after: ApiExport) =
    match PackageApi.compare (api [ before ]) (api [ after ]) with
    | [ change ] -> change.Bump, change.Description
    | other -> failwith $"Expected one change, got %A{other}"

let private options (fields: string) = typeNamed "Options" $"type Options = ({fields})"
let private join (parameters: string) = def "join" $"({parameters}) -> string"

[<Fact>]
let ``A default added to a field or a parameter needs a minor bump`` () =
    let bump, description = onlyChange (options "url: string, timeout: int") (options "url: string, timeout: int = 30")
    Assert.Equal(MinorBump, bump)
    Assert.Equal("the timeout of opts's type Options was given the default 30", description)
    Assert.Equal(MinorBump, fst (onlyChange (join "list(string), sep: string") (join "list(string), sep: string = \", \"")))

[<Fact>]
let ``A default taken away needs a major bump`` () =
    Assert.Equal(MajorBump, fst (onlyChange (options "url: string, timeout: int = 30") (options "url: string, timeout: int")))
    Assert.Equal(MajorBump, fst (onlyChange (join "list(string), sep: string = \", \"") (join "list(string), sep: string")))

[<Fact>]
let ``A default changed needs only a patch`` () =
    let bump, description = onlyChange (options "url: string, timeout: int = 30") (options "url: string, timeout: int = 60")
    Assert.Equal(PatchBump, bump)
    Assert.Equal("the default of the timeout of opts's type Options changed from 30 to 60", description)
    Assert.Equal(PatchBump, fst (onlyChange (join "list(string), sep: string = \", \"") (join "list(string), sep: string = \"-\"")))

[<Fact>]
let ``A field or parameter marked optional, or no longer, needs a major bump`` () =
    Assert.Equal(MajorBump, fst (onlyChange (options "url: string, repository: string") (options "url: string, repository?: string")))
    Assert.Equal(MajorBump, fst (onlyChange (options "url: string, repository?: string") (options "url: string, repository: string")))
    Assert.Equal(MajorBump, PackageApi.required (PackageApi.compare (api [ join "list(string), title: string" ]) (api [ join "list(string), title?: string" ])))

[<Fact>]
let ``The union a field is written as with the default none, made optional with ?, needs a major bump`` () =
    let bump, description =
        onlyChange (options "url: string, repository: #some(string) | #none = #none") (options "url: string, repository?: string")
    Assert.Equal(MajorBump, bump)
    Assert.Contains("was marked optional", description)

[<Fact>]
let ``A field added with a default needs a major bump, as any field added does`` () =
    Assert.Equal(MajorBump, fst (onlyChange (options "url: string") (options "url: string, timeout: int = 30")))

[<Fact>]
let ``An api.json records each default and ? of what a package exports`` () =
    use package =
        new TempPackage(
            [ "util/acme.util.nyxp", "(package = (name = \"acme.util\", version = \"1.0.0\"))\n"
              "util/opts.nyx",
              withFinalNewline
                  """export module opts

export type Options = (url: string, timeout: int = 30, repository?: string)

export def join: (list(string), sep: string = ", ", title?: string) -> string = { items, sep, title -> string.join(items, sep) }

export def connect = { url: string, retries = 3 -> url }""" ]
        )
    let found = okOf (Package.ofManifestFrom (storeOf package) (package.Path "util/acme.util.nyxp"))
    let made = okOf (PackageApi.ofPackage found)
    Assert.Equal<(string * string) list>(
        [ "Options", "type Options = (url: string, timeout: int = 30, repository?: string)"
          "connect", "(string, retries: int = 3) -> string"
          "join", "(list(string), sep: string = \", \", title?: string) -> string" ],
        made.Modules |> List.collect snd |> List.map (fun export -> export.Name, export.Signature))
    Assert.Equal(made, okOf (PackageApi.ofJson (PackageApi.toJson made)))