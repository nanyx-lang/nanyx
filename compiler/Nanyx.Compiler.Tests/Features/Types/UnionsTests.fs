module Nanyx.Compiler.Tests.Features.Types.Unions

open System
open System.IO
open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``Typecheck treats union order as assignable`` () =
    let source =
        normalized """def f: (#some(int) | #notFound) -> int = { x -> 1 }
def g: (#notFound | #some(int)) -> int = f
def result = g(#some(1))"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty)
    let typed = result.Typed.Value
    Assert.Equal(TyPrimitive "int", typed.Types.["result"])

[<Fact>]
let ``A function that takes a wider union can be given where one that takes a narrower union is expected`` () =
    let source =
        normalized """def f: (#some(int) | #notFound | #error(string)) -> int = { x -> 1 }
def g: (#some(int) | #notFound) -> int = f
def result = g(#notFound)"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty)
    let typed = result.Typed.Value
    Assert.Equal(TyPrimitive "int", typed.Types.["result"])
    // The reverse would give `f` a tag it does not handle (#354).
    let narrower =
        normalized """def f: (#some(int) | #notFound) -> int = { x -> 1 }
def g: (#some(int) | #notFound | #error(string)) -> int = f"""
    let diagnostic = Assert.Single((Compiler.compile narrower).Diagnostics)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code)

[<Fact>]
let ``Typecheck supports tag union rest parameter`` () =
    let source =
        normalized """def mapSome: (#some(a) | r), (a -> b) -> #some(b) | r = { o, f ->
  match o
  | #some(v) -> #some(f(v))
  | other -> other
}
def result = mapSome(#some(1), { x -> x })"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty)
    let typed = result.Typed.Value
    // `#some(1)` has no other tags, so the rest is empty.
    Assert.Equal(TyTag("some", Some (TyPrimitive "int")), typed.Types.["result"])

[<Fact>]
let ``Typecheck requires catch-all for tag union rest`` () =
    let source =
        normalized """def mapSome: (#some(a) | r), (a -> b) -> #some(b) | r = { o, f ->
  match o
  | #some(v) -> #some(f(v))
}
"""
    let result = Compiler.compile source
    assertReports DiagnosticCodes.MissingCatchAllArm result
    let message = result.Diagnostics |> List.head |> fun diag -> diag.Message
    Assert.Contains("catch-all", message)

[<Fact>]
let ``Typecheck tag union width and rest regression`` () =
    let source =
        normalized """def u: #some(string) | #nil = #nil
def g: (#some(string) | #nil | #notFound) -> string = { o -> "" }
def _ = g(u)
def mapSome: (#some(a) | r), (a -> b) -> #some(b) | r = { o, f ->
  match o
  | #some(v) -> #some(f(v))
  | other -> other
}
def l: #some(string) | #nil = #some("")
def mapper: string -> int = { s -> 1 }
def l2 = l \mapSome(mapper)"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty)
    let typed = result.Typed.Value
    match typed.Types.["l2"] with
    | TyUnion [ TyTag("some", Some (TyPrimitive "int")); TyTag("nil", None) ] -> ()
    | other -> Assert.True(false, $"Unexpected l2 type: %A{other}")

[<Fact>]
let ``A piped lambda can match only the tags left of a union's rest`` () =
    // `parsed` widens into `#some(α) | ω`, which leaves `ω` as `#invalidInt` and room for more. The lambda handles
    // `#invalidInt` alone, as it may when the same call is written with its arguments in parentheses (#452).
    let source =
        normalized """def mapError: #some(α) | ω, (ω -> #some(α) | b) -> #some(α) | b = {
  | #some(x), _ -> #some(x)
  | other, f -> f(other)
}
def parsed: #some(int) | #invalidInt = #invalidInt
def direct = mapError(parsed, { #invalidInt -> #bad("y") })
def piped = parsed \mapError({ #invalidInt -> #bad("y") })"""
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    let typed = result.Typed.Value
    let expected = TyUnion [ TyTag("some", Some (TyPrimitive "int")); TyTag("bad", Some (TyPrimitive "string")) ]
    Assert.Equal(expected, typed.Types.["direct"])
    Assert.Equal(expected, typed.Types.["piped"])

[<Fact>]
let ``A match arm of a type not known yet joins the other arms' tags as the union's rest`` () =
    // `f(other)` is of no known type when the arms are joined, so it adds a rest to `#some(x)` rather than being
    // made a `#some`: `f` can give back other tags, as the annotated `mapError` above says it can.
    let source =
        normalized """def mapOther = {
  | #some(x), _ -> #some(x)
  | other, f -> f(other)
}
def parsed: #some(int) | #invalidInt = #invalidInt
def mapped = mapOther(parsed, { _ -> #bad("y") })"""
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    let typed = result.Typed.Value
    match typed.Types.["mapOther"] with
    | TyFunc(TyRecord(fields, _), TyUnion [ TyTag("some", Some (TyVar a)); TyVar resultRest ], _) ->
        match fields.["0"], fields.["1"] with
        | TyUnion [ TyTag("some", Some (TyVar a')); TyVar inputRest ],
          TyFunc(TyVar fInput, TyUnion [ TyTag("some", Some (TyVar a'')); TyVar fRest ], _) ->
            Assert.Equal(a.Id, a'.Id)
            Assert.Equal(a.Id, a''.Id)
            Assert.Equal(inputRest.Id, fInput.Id)
            Assert.Equal(resultRest.Id, fRest.Id)
            Assert.NotEqual(inputRest.Id, resultRest.Id)
        | other -> Assert.Fail($"Unexpected parameters: %A{other}")
    | other -> Assert.Fail($"Unexpected mapOther type: %A{other}")
    Assert.Equal(TyUnion [ TyTag("some", Some (TyPrimitive "int")); TyTag("bad", Some (TyPrimitive "string")) ], typed.Types.["mapped"])

[<Fact>]
let ``A recursive call's arm joins the tags of the arms around it`` () =
    // `loop(rest)` is of no known type inside `loop`: the `if` makes it `#found(string) | s`, and the match around
    // it adds `#missing` to that `s` rather than asking `s` to hold itself.
    let source =
        normalized """def find = { xs, name ->
  rec loop = {
    | [] -> #missing
    | [x, ...rest] -> if x == name then #found(x) else loop(rest)
  }
  loop(xs)
}
def found = find(["a", "b"], "b")
def described = match found
  | #missing -> "missing"
  | #found(x) -> x
"""
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    let typed = result.Typed.Value
    Assert.Equal(TyPrimitive "string", typed.Types.["described"])

[<Fact>]
let ``A match arm whose type is an annotation's variable is not made a union`` () =
    // `b` stands for any type, so the arm cannot join `#some(x)` as a rest: the annotation is too general.
    let source =
        normalized """def broken: #some(α) | ω, (ω -> b) -> #some(α) | b = {
  | #some(x), _ -> #some(x)
  | other, f -> f(other)
}
"""
    let result = Compiler.compile source
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal("NYX0202", diagnostic.Code)

[<Fact>]
let ``Typecheck binds a catch-all after a tag arm at the union's rest`` () =
    // `other` cannot be a `#some`, so it is the rest `r`: returning it does not force `a` and `b` together.
    let source =
        normalized """def mapSome
  : (#some(a) | r), (a -> b) -> (#some(b) | r)
  = { | #some(a), f -> #some(f(a))
      | other, _ -> other }
def x: #some(int) | #notFound | #error = #some(1)
def y = mapSome(x, { n -> "{n}" })"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)
    let typed = result.Typed.Value
    match typed.Types.["mapSome"] with
    | TyFunc(TyRecord(fields, _), TyUnion [ TyTag("some", Some (TyVar b)); TyVar resultRest ], _) ->
        match fields.["0"], fields.["1"] with
        | TyUnion [ TyTag("some", Some (TyVar a)); TyVar inputRest ], TyFunc(TyVar fa, TyVar fb, _) ->
            Assert.NotEqual(a.Id, b.Id)
            Assert.Equal(a.Id, fa.Id)
            Assert.Equal(b.Id, fb.Id)
            Assert.Equal(inputRest.Id, resultRest.Id)
        | other -> Assert.True(false, $"Unexpected mapSome parameters: %A{other}")
    | other -> Assert.True(false, $"Unexpected mapSome type: %A{other}")
    match typed.Types.["y"] with
    | TyUnion [ TyTag("some", Some (TyPrimitive "string")); TyTag("error", None); TyTag("notFound", None) ] -> ()
    | other -> Assert.True(false, $"Unexpected y type: %A{other}")

[<Fact>]
let ``Typecheck matches a call's result whose union rest is already solved`` () =
    // `mapSome`'s result is `#some(b) | r`, but here `r` is `#notFound`, so naming both tags is exhaustive.
    let mapSome =
        normalized """def mapSome
  : (#some(a) | r), (a -> b) -> (#some(b) | r)
  = { | #some(a), f -> #some(f(a))
      | other, _ -> other }
def x: #some(int) | #notFound = #notFound
"""
    let exhaustive =
        mapSome +
        normalized """def y = {
  def a = x \mapSome { n -> n + 1 }
  match a
    | #some(n) -> n
    | #notFound -> 0
}
"""
    let result = Compiler.compile exhaustive
    Assert.True(result.Diagnostics.IsEmpty, $"%A{result.Diagnostics}")
    let missing =
        mapSome +
        normalized """def y = {
  def a = x \mapSome { n -> n + 1 }
  match a
    | #some(n) -> n
}
"""
    let result = Compiler.compile missing
    assertReports DiagnosticCodes.NonExhaustiveMatch result
    Assert.Contains("Missing tags: notFound", (List.head result.Diagnostics).Message)

[<Fact>]
let ``Typecheck rejects a tag union with a rest where a string is expected`` () =
    // The rest `r` stands for more tags, so it cannot make `#some(string) | r` a `string`.
    let source =
        normalized """def mapSome
  : (#some(a) | r), (a -> b) -> (#some(b) | r)
  = { | #some(a), f -> #some(f(a))
      | other, _ -> other }
def takesString: string -> string = { s -> s }
def x: #some(int) | #notFound = #notFound
def y = takesString(x \mapSome { n -> "{n}" })"""
    let result = Compiler.compile source
    assertReports DiagnosticCodes.TypeMismatch result
    Assert.Contains("' vs '", (List.head result.Diagnostics).Message)

[<Fact>]
let ``Typecheck joins the tags of if branches into a union`` () =
    let source =
        normalized """def getMessage = {
  def message = "Hello"
  if false then #some(message)
  else #noMessage
}"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let typed = result.Typed.Value
    let expected = TyFunc(TyPrimitive "unit", TyUnion [ TyTag("some", Some (TyPrimitive "string")); TyTag("noMessage", None) ], [])
    Assert.Equal(expected, typed.Types.["getMessage"])

[<Fact>]
let ``Typecheck joins the tags of match arms into a union`` () =
    let source =
        normalized """def classify = { n ->
  match n
    | 0 -> #zero
    | 1 -> #one(n)
    | _ -> #many(n)
}"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let typed = result.Typed.Value
    let expected =
        TyFunc(TyPrimitive "int", TyUnion [ TyTag("zero", None); TyTag("one", Some (TyPrimitive "int")); TyTag("many", Some (TyPrimitive "int")) ], [])
    Assert.Equal(expected, typed.Types.["classify"])

[<Fact>]
let ``Typecheck joins nested if branches and repeated tags once`` () =
    let source =
        normalized """def pick = { n ->
  if n == 0 then #zero
  else if n == 1 then #small(n)
  else if n == 2 then #small(n)
  else #big
}"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let typed = result.Typed.Value
    let expected = TyFunc(TyPrimitive "int", TyUnion [ TyTag("zero", None); TyTag("small", Some (TyPrimitive "int")); TyTag("big", None) ], [])
    Assert.Equal(expected, typed.Types.["pick"])

[<Fact>]
let ``Typecheck joins the tags inside tuple branches field by field`` () =
    let source =
        normalized """def splitOnce: (string, string) -> (string, #some(string) | #none) = { s, separator ->
  match s == separator
    | true -> ("", #some(s))
    | false -> (s, #none)
}"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``Typecheck still rejects tuple branches whose fields disagree`` () =
    let source = """def f = { c -> if c then (1, #a) else ("one", #b) }"""
    let result = Compiler.compile source
    assertReports DiagnosticCodes.TypeMismatch result

[<Fact>]
let ``Typecheck still rejects same-named tags with different payloads across branches`` () =
    let source = """def f = { c -> if c then #some(1) else #some("one") }"""
    let result = Compiler.compile source
    assertReports DiagnosticCodes.TypeMismatch result
    Assert.Contains("' vs '", (List.head result.Diagnostics).Message)

[<Fact>]
let ``Typecheck still rejects branches of different non-tag types`` () =
    let source = """def f = { c -> if c then 1 else "one" }"""
    let result = Compiler.compile source
    assertReports DiagnosticCodes.TypeMismatch result
    Assert.Equal("The `else` branch gives 'string', but the `then` branch gives 'int'", (List.head result.Diagnostics).Message)

[<Fact>]
let ``Typecheck leaves the scrutinee union open when a match has a catch-all arm`` () =
    // `| #some(v) -> ... | _ -> ...` names only one tag; the scrutinee may still be a wider union.
    let result =
        Compiler.compile (
            withFinalNewline """def get: int -> #some(int) | #none = { n -> #some(n) }
def d = { n -> match get(n)
  | #some(v) -> v
  | _ -> 0
}
def e = if get(1) is #some(v) then v else 0""")
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)

[<Fact>]
let ``A call to a def that matches on a tag union keeps the argument's payload type`` () =
    // Regression: the def's type was generalized before its constraints were solved, so its input came out
    // as a fresh variable unrelated to its result, and `y` had a payload of no particular type.
    let source =
        normalized """def mapId = { | #some(a) -> #some(a) | other -> other }
def y = mapId(#some(5))"""
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    // `#some(5)` has no other tags, so neither has `y`.
    Assert.Equal(TyTag("some", Some (TyPrimitive "int")), result.Typed.Value.Types.["y"])

[<Fact>]
let ``Typecheck joins the tags of a list literal's elements into a union`` () =
    let typed = compileClean "def colors = [#red, #green, #red]"
    let expected = TyApply("list", [ TyUnion [ TyTag("red", None); TyTag("green", None) ] ])
    Assert.Equal(expected, typed.Types.["colors"])

[<Fact>]
let ``Typecheck takes a list literal of tags at its annotation's element type`` () =
    let typed =
        compileClean
            """
type Color = #red | #green
def annotated: list(Color) = [#red, #green]
def wider: list(#red | #green | #blue) = [#red, #green]
"""
    let color = TyAlias("Color", [], TyUnion [ TyTag("red", None); TyTag("green", None) ])
    Assert.Equal(TyApply("list", [ color ]), typed.Types.["annotated"])
    let wider = TyUnion [ TyTag("red", None); TyTag("green", None); TyTag("blue", None) ]
    Assert.Equal(TyApply("list", [ wider ]), typed.Types.["wider"])

[<Fact>]
let ``Typecheck keeps the name of a list literal's named records`` () =
    let typed =
        compileClean
            """
type Point = (x: int, y: int)
def points = [Point(x = 1, y = 2), Point(x = 3, y = 4)]
"""
    Assert.Equal("list(Point)", Unifier.tyToString typed.Types.["points"])

[<Fact>]
let ``Typecheck joins the tags inside a list literal's tuples field by field`` () =
    let typed = compileClean "def pairs = [(1, #some(2)), (3, #none)]"
    Assert.Equal("list((int, #some(int) | #none))", Unifier.tyToString typed.Types.["pairs"])

[<Fact>]
let ``Typecheck still rejects list elements that are same-named tags with different payloads`` () =
    let result = Compiler.compile """def f = [#some(1), #some("one")]"""
    let diagnostic = Assert.Single result.Diagnostics
    Assert.Equal("in the payload of '#some': 'int' vs 'string'", diagnostic.Message)

[<Fact>]
let ``Typecheck joins the tag payloads of same-named tags across branches`` () =
    let typed =
        compileClean
            """
def load = {
  | 0 -> #error(#notFound)
  | 2 -> #error(#denied)
  | n -> #some(n)
}
"""
    let expected =
        TyFunc(
            TyPrimitive "int",
            TyUnion
                [ TyTag("error", Some (TyUnion [ TyTag("notFound", None); TyTag("denied", None) ]))
                  TyTag("some", Some (TyPrimitive "int")) ],
            []
        )
    Assert.Equal(expected, typed.Types.["load"])

[<Fact>]
let ``Typecheck checks branches whose same-named tags hold different tags against an annotation`` () =
    let typed =
        compileClean
            """
def load: int -> #some(int) | #error(#notFound | #denied) = {
  | 0 -> #error(#notFound)
  | 2 -> #error(#denied)
  | n -> #some(n)
}
"""
    let expected =
        TyFunc(
            TyPrimitive "int",
            TyUnion
                [ TyTag("some", Some (TyPrimitive "int"))
                  TyTag("error", Some (TyUnion [ TyTag("notFound", None); TyTag("denied", None) ])) ],
            []
        )
    Assert.Equal(expected, typed.Types.["load"])

// A union has one rest variable: a second is an error where it is written, not dropped (#680).
[<Theory>]
[<InlineData("""def both: (#some(a) | r), (a -> #some(b) | s) -> #some(b) | r | s = { x, f -> bindOption(x, f) }""", "s")>]
[<InlineData("""def ignore: (#a | r | s) -> int = { _ -> 0 }""", "s")>]
[<InlineData("""type Wide(r, s) = #a | r | s""", "s")>]
let ``A union written with two rest variables is an error at the second`` (source: string, second: string) =
    let code, text = singleError source
    Assert.Equal(DiagnosticCodes.UnionWithTwoRests.Code, code)
    Assert.Equal(second, text)

[<Fact>]
let ``Each rest variable after the first is an error`` () =
    let result = Compiler.compile "def ignore: (#a | r | s | t) -> int = { _ -> 0 }"
    Assert.Equal<string list>([ "s"; "t" ], result.Diagnostics |> List.map (fun diagnostic -> textAt "def ignore: (#a | r | s | t) -> int = { _ -> 0 }" diagnostic.Span.Value))
    Assert.All(result.Diagnostics, fun diagnostic -> Assert.Equal(DiagnosticCodes.UnionWithTwoRests.Code, diagnostic.Code))

[<Fact>]
let ``A value that isn't a tag, given for a closed union of tags, is a mismatch with the whole union`` () =
    // It named only the union's last member, as if that were the type expected (#3105).
    let code, message, at = onlyDiagnostic "def u: #a | #b(int) = 3\n"
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "'int' vs '#a | #b(int)'", "3"), (code, message, at))

[<Fact>]
let ``A tag of the union's with another payload is still a mismatch with that tag`` () =
    let code, message, _ = onlyDiagnostic "def u: #a | #b(int) = #b(\"x\")\n"
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in the payload of '#b': 'string' vs 'int'"), (code, message))
