module ParserTests.Features.BoundedTypes

open Xunit
open Parser.Program
open ParserTestHelpers

[<Fact>]
let ``A bound between type and the name is the type's bound, each context with the names it is applied to`` () =
    let source = "export type [Num(a), Convert(a, b)] Bridge(a, b) = (from: a, to: b)"
    match parseModule source with
    | Result.Ok [ Kind (Def (TypeDef ("Bridge", modifiers, [ "a", None; "b", None ], _))) ] ->
        Assert.Contains(Export, modifiers)
        let bound = TypeDefModifier.bound modifiers
        Assert.Equal<(string * string list) list>([ "Num", [ "a" ]; "Convert", [ "a"; "b" ] ], bound |> List.map (fun context -> context.Context, context.Arguments))
        let spans = bound |> List.map (fun context -> context.Span.Start, context.Span.End)
        Assert.Equal<(int * int) list>([ source.IndexOf "Num", source.IndexOf ", Convert"; source.IndexOf "Convert", source.IndexOf "]" ], spans)
    | other -> failwith $"Unexpected parse: %A{other}"

[<Fact>]
let ``A bound's context may be applied to nothing, which the checker reports`` () =
    match parseModule "type [Console] Hide(a) = (x: a)" with
    | Result.Ok [ Kind (Def (TypeDef ("Hide", modifiers, _, _))) ] ->
        Assert.Equal<(string * string list) list>([ "Console", [] ], TypeDefModifier.bound modifiers |> List.map (fun context -> context.Context, context.Arguments))
    | other -> failwith $"Unexpected parse: %A{other}"
