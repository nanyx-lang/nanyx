/// A string with holes in a pattern, `"{name}: {age:d}"` (#3494): its text decoded, and each hole a name or `_`, or a
/// name with the type it reads, `(id: TodoId)`, with its spec where one is written.
module ParserTests.Features.StringPatterns

open Xunit
open Parser.Program
open ParserTestHelpers

/// The parts of the pattern of the first arm of the match `def r = match s | <pattern> -> ...` in `source`, each
/// text as `text:...`, and each hole as what it binds, its type's text and its spec.
let private partsOf (source: string) =
    match parseModuleFile "t.nyx" source with
    | Result.Ok [ Kind (Def (ValueDef (_, "r", _, Kind (Match(_, ([ Kind (StringTemplatePattern parts) ], _) :: _))))) ] ->
        parts
        |> List.map (function
            | TemplateText text -> $"text:{text}"
            | TemplateHole(binder, written, spec) ->
                let bound = match binder.Kind with IdentifierPattern name -> name | WildcardPattern -> "_" | other -> $"%A{other}"
                let typed = written |> Option.map (fun t -> $" as {textOf source t.Span}") |> Option.defaultValue ""
                let specText = spec |> Option.map (fun (spec, span) -> $" by {spec} at {textOf source span}") |> Option.defaultValue ""
                $"hole:{bound}{typed}{specText}")
    | other -> failwith $"Unexpected parse: %A{other}"

let private inMatch (pattern: string) = $"def r = match s\n  | {pattern} -> 1\n  | _ -> 0\n"

[<Fact>]
let ``A string with holes in a pattern is its text and the names its holes bind`` () =
    Assert.Equal<string list>(
        [ "hole:name"; "text:: "; "hole:age by d at d" ],
        partsOf (inMatch "\"{name}: {age:d}\""))

[<Fact>]
let ``A hole binds _, or a name with the type it reads written in brackets`` () =
    Assert.Equal<string list>(
        [ "text:# "; "hole:_"; "text: "; "hole:id as TodoId"; "text:/"; "hole:n as int by 04d at 04d" ],
        partsOf (inMatch "\"# {_} {(id: TodoId)}/{(n: int):04d}\""))

[<Fact>]
let ``Escaped braces in a string pattern are its text`` () =
    Assert.Equal<string list>([ "text:{"; "hole:k"; "text:}" ], partsOf (inMatch "\"\\{{k}\\}\""))

[<Fact>]
let ``Two holes may be next to each other`` () =
    Assert.Equal<string list>([ "hole:year by 04d at 04d"; "hole:month by 02d at 02d" ], partsOf (inMatch "\"{year:04d}{month:02d}\""))

[<Fact>]
let ``A string pattern nests inside other patterns and an is`` () =
    let source = "def r = match x\n  | #some(\"{a}-{b}\") -> 1\n  | [\"todos\", \"{id:d}\"] -> 2\n  | _ -> 0\ndef t = s is \"{k}={v}\"\n"
    match parseModuleFile "t.nyx" source with
    | Result.Ok [ Kind (Def (ValueDef (_, "r", _, Kind (Match(_, arms))))); Kind (Def (ValueDef (_, "t", _, Kind (IsSyntax.Test(_, test, _))))) ] ->
        let within = arms |> List.collect (fst >> List.collect Pattern.within)
        Assert.Equal(2, within |> List.filter (function Kind (StringTemplatePattern _) -> true | _ -> false) |> List.length)
        Assert.Equal<Identifier list>([ "a"; "b"; "id" ], arms |> List.collect (fst >> List.collect Pattern.boundNames))
        Assert.Equal<Identifier list>([ "k"; "v" ], Pattern.boundNames test)
    | other -> failwith $"Unexpected parse: %A{other}"

[<Fact>]
let ``A hole in a string pattern that is an expression doesn't read`` () =
    Assert.True(isError (parseModuleFile "t.nyx" (inMatch "\"{a + 1}\"")))
