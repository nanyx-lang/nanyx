/// `scan(text, "{name}: {age:d}")` and `text \scan("...")` (#3495): a call of `scan` whose template is a string with holes
/// and nothing after it, which the parser reads as a match of the text against the template (see `ScanSyntax`). Any
/// other call of `scan`, as `list.scan`'s `xs \scan(0) { + }`, is an ordinary call.
module ParserTests.Features.Scan

open Xunit
open Parser.Program
open ParserTestHelpers

/// The value of `def r` in `source`.
let private valueOf (source: string) =
    match parseModuleFile "t.nyx" source with
    | Result.Ok [ Kind (Def (ValueDef (_, "r", _, value))) ] -> value
    | other -> failwith $"Unexpected parse: %A{other}"

/// The text and the template's parts of the `scan` `def r` is, as `text|part|part`.
let private scanOf (source: string) =
    match (valueOf source).Kind with
    | ScanSyntax.Call(subject, _, parts) ->
        let part =
            function
            | TemplateText text -> $"'{text}'"
            | TemplateHole(binder, written, spec) ->
                let bound = match binder.Kind with IdentifierPattern name -> name | _ -> "_"
                bound + (written |> Option.map (fun t -> ":" + textOf source t.Span) |> Option.defaultValue "") + (spec |> Option.map (fun (s, _) -> "/" + s) |> Option.defaultValue "")
        String.concat "|" (textOf source subject.Span :: List.map part parts)
    | other -> failwith $"Not a scan: %A{other}"

[<Fact>]
let ``A call of scan with a template reads the template as a string pattern`` () =
    Assert.Equal("line|name|': '|age/d", scanOf "def r = scan(line, \"{name}: {age:d}\")\n")

[<Fact>]
let ``A pipe to scan with a template reads it the same way`` () =
    Assert.Equal("line \\string.trim|_|'='|id:TodoId", scanOf "def r = line \\string.trim \\scan(\"{_}={(id: TodoId)}\")\n")

[<Fact>]
let ``A call of scan without a template is an ordinary call`` () =
    match (valueOf "def r = [1, 2] \\scan(0) { + }\n").Kind with
    | Pipe(_, "scan", _, [ _; _ ])
    | FunctionCall("scan", _, [ _; _; _ ]) -> ()
    | other -> failwith $"Unexpected: %A{other}"
    match (valueOf "def r = scan(xs, template)\n").Kind with
    | FunctionCall("scan", _, [ Kind (TupleExpr [ _; _ ]) ]) -> ()
    | other -> failwith $"Unexpected: %A{other}"
