module Nanyx.Compiler.Tests.Features.Imports

open System
open System.IO
open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``Import brings members into scope unqualified`` () =
    withTempDir (fun dir ->
        let modulePath = Path.Combine(dir, "mod.nyx")
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(modulePath, "module mod\nexport def foo = 1")
        File.WriteAllText(mainPath, "module main\nimport mod\ndef value = foo")
        let result = compileInPackage mainPath
        Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
        let typed = result.Typed.Value
        Assert.Equal(TyPrimitive "int", typed.Types.["value"]))

[<Fact>]
let ``Import with alias is qualified`` () =
    withTempDir (fun dir ->
        let modulePath = Path.Combine(dir, "mod.nyx")
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(modulePath, "module mod\nexport def foo = 1")
        File.WriteAllText(mainPath, "module main\nimport mod as m1\ndef value = m1.foo")
        let result = compileInPackage mainPath
        Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
        let typed = result.Typed.Value
        Assert.Equal(TyPrimitive "int", typed.Types.["value"]))

[<Fact>]
let ``Import with alias does not bring unqualified names`` () =
    withTempDir (fun dir ->
        let modulePath = Path.Combine(dir, "mod.nyx")
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(modulePath, "module mod\nexport def foo = 1")
        File.WriteAllText(mainPath, "module main\nimport mod as m1\ndef value = foo")
        let result = compileInPackage mainPath
        assertReports DiagnosticCodes.UnknownIdentifier result
        let message = result.Diagnostics |> List.head |> fun diag -> diag.Message
        Assert.Contains("is not in scope", message))

let private csvAndJson =
    [ "csvParser.nyx", "module csvParser\nexport def parse = { s -> 1 }\nexport def csvOnly = 1"
      "jsonParser.nyx", "module jsonParser\nexport def parse = { s -> 2 }" ]

[<Fact>]
let ``A name two imports export is ambiguous where it is used`` () =
    let result = compileImportingAll csvAndJson (normalized """module main
import csvParser
import jsonParser
def data = parse("x")""")
    assertReports DiagnosticCodes.AmbiguousName result
    Assert.Contains("It could be 'csvParser.parse' or 'jsonParser.parse'", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``A name two imports export is ambiguous as a value too`` () =
    let result = compileImportingAll csvAndJson "module main\nimport csvParser\nimport jsonParser\ndef f = parse"
    assertReports DiagnosticCodes.AmbiguousName result
    Assert.Contains("It could be 'csvParser.parse'", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``A name two imports export is not an error when unused`` () =
    let result = compileImportingAll csvAndJson "module main\nimport csvParser\nimport jsonParser\ndef value = csvOnly"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``Aliasing one import resolves an ambiguous name`` () =
    let result = compileImportingAll csvAndJson (normalized """module main
import csvParser as csv
import jsonParser
def a = parse("x")
def b = csv.parse("x")""")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``The module's own definition wins over a name two imports export`` () =
    let result = compileImportingAll csvAndJson (normalized """module main
import csvParser
import jsonParser
def parse = { s -> 3 }
def data = parse("x")""")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``A local shadows a name two imports export`` () =
    let result = compileImportingAll csvAndJson "module main\nimport csvParser\nimport jsonParser\ndef data = { parse -> parse }"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``Importing the same module twice is not ambiguous`` () =
    let result = compileImportingAll csvAndJson (normalized """module main
import csvParser
import csvParser
def data = parse("x")""")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``A module imported along two paths is checked once`` () =
    let modules =
        [ "shared.nyx", "module shared\nexport def foo = 1"
          "left.nyx", "module left\nimport shared\nexport def l = foo"
          "right.nyx", "module right\nimport shared\nexport def r = foo" ]
    let result = compileImportingAll modules "module main\nimport left\nimport right\nimport shared\nimport shared as s2\ndef a = foo\ndef b = s2.foo"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let typed = result.Typed.Value
    let fooSymbols =
        typed.References
        |> Map.values
        |> Seq.distinct
        |> Seq.filter (fun id -> typed.Symbols |> Map.tryFind id |> Option.exists (fun symbol -> symbol.Name = "foo"))
        |> Seq.toList
    Assert.Equal(1, fooSymbols.Length)

[<Fact>]
let ``An error in a module imported along two paths is reported once`` () =
    let modules =
        [ "shared.nyx", "module shared\nexport def foo = undefinedName"
          "left.nyx", "module left\nimport shared\nexport def l = foo"
          "right.nyx", "module right\nimport shared\nexport def r = foo" ]
    let result = compileImportingAll modules "module main\nimport left\nimport right\ndef a = l"
    let unknown = result.Diagnostics |> List.filter (fun diag -> diag.Message.Contains "undefinedName")
    Assert.Equal(1, unknown.Length)

let private valueDefinitionNames (result: CompileResult) =
    result.Typed.Value.Module
    |> List.choose (function
        | Kind (Def (ValueDef(_, name, _, _))) -> Some name
        | _ -> None)
    |> Set.ofList

[<Fact>]
let ``Only the imported definitions a module reaches are inlined`` () =
    let modules =
        [ "mod.nyx",
          normalized """module mod
def c = { 1 }
def b = { c() + 1 }
export def a = { b() + 1 }
export def unused = { 5 }""" ]
    let result = compileImportingAll modules "module main\nimport mod\ndef x = a()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names = valueDefinitionNames result
    // Each under its one name, as the definitions of every module but the standard library's are (see `DefinitionNames`).
    Assert.Contains("test/mod:a", names)
    Assert.Contains("test/mod:b", names)
    Assert.Contains("test/mod:c", names)
    Assert.DoesNotContain("test/mod:unused", names)

[<Fact>]
let ``Only the standard-library definitions a program reaches are inlined`` () =
    let result = Compiler.compile (normalized """import nanyx/string
def x = string.contains("abc", "b")""")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names = valueDefinitionNames result
    Assert.Contains("nanyx/string:string.contains", names)
    Assert.DoesNotContain("nanyx/string:string.padStart", names)
    Assert.DoesNotContain("nanyx/string:string.words", names)

[<Fact>]
let ``A definition named like a member of another module's context isn't inlined unless the program reaches it`` () =
    // `nanyx/tcp`'s `write` shares its name with `Console`'s member, which the host's prelude makes ambient: only a
    // member under the alias of its own context's import (`c.write`, of `c.Console`) is kept without being named.
    let result = Compiler.compile (normalized """import nanyx/tcp as tcp
def f = { x -> x + 1 }""")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.DoesNotContain("tcp.write", valueDefinitionNames result)

[<Fact>]
let ``Definitions reached through an aliased import are inlined`` () =
    let modules = [ "mod.nyx", "module mod\nexport def a = { 1 }\nexport def unused = { 5 }" ]
    let result = compileImportingAll modules "module main\nimport mod as m\ndef x = m.a()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names = valueDefinitionNames result
    // Under its own name, not the alias's.
    Assert.Contains("test/mod:a", names)
    Assert.DoesNotContain("test/mod:unused", names)

[<Fact>]
let ``A definition imported in several ways is inlined once, under its one name`` () =
    let modules =
        [ "util.nyx", "module util\ndef twice = { n -> n * 2 }\nexport def helper = { twice(1) }"
          "viaAlias.nyx", "module viaAlias\nimport util as u\nexport def aliased = { u.helper() }"
          "viaSelection.nyx", "module viaSelection\nimport util as (helper)\nexport def selected = { helper() }" ]
    let result = compileImportingAll modules "module main\nimport util\nimport viaAlias\nimport viaSelection\ndef x = helper() + aliased() + selected()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names =
        result.Typed.Value.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when name.Contains "helper" || name.Contains "twice" -> Some name | _ -> None)
    Assert.Equal<string list>([ "test/util:helper"; "test/util:twice" ], List.sort names)

[<Fact>]
let ``A definition of the standard library is inlined once, under its one name, however it is imported`` () =
    let modules = [ "viaAlias.nyx", "module viaAlias\nimport nanyx/math as m\nexport def aliased = { m.sign(-2) }" ]
    let result = compileImportingAll modules "module main\nimport nanyx/math as (sign)\nimport viaAlias\ndef x = sign(3) + aliased()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names =
        result.Typed.Value.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when name.Contains "sign" -> Some name | _ -> None)
    Assert.Equal<string list>([ "nanyx/math:sign" ], names)

[<Fact>]
let ``A program holds each module's definitions after those of the modules it imports, whatever imports it first`` () =
    let modules =
        [ "base.nyx", "module base\nexport def one = { 1 }"
          "middle.nyx", "module middle\nimport base\nexport def two = { one() + 1 }"
          "other.nyx", "module other\nexport def three = { 3 }" ]
    let namesFor (root: string) =
        let result = compileImportingAll modules root
        Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
        result.Typed.Value.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when name.StartsWith "test/" -> Some name | _ -> None)
    // `middle` is written first, and `base`, which it imports, comes before it; `other` follows as it is written.
    Assert.Equal<string list>([ "test/base:one"; "test/middle:two"; "test/other:three" ], namesFor "module main\nimport middle\nimport other\nimport base\ndef x = two() + three() + one()")
    Assert.Equal<string list>([ "test/other:three"; "test/base:one"; "test/middle:two" ], namesFor "module main\nimport other\nimport middle\ndef x = two() + three()")

[<Fact>]
let ``Only the module compiled gathers a program, however many modules it reaches`` () =
    let modules =
        [ "base.nyx", "module base\nexport def one = { 1 }"
          "middle.nyx", "module middle\nimport base\nexport def two = { one() + 1 }"
          "other.nyx", "module other\nimport middle\nexport def three = { two() + 1 }" ]
    let result, programs =
        NyxCompiler.ProgramGathering.countingPrograms (fun () -> compileImportingAll modules "module main\nimport other\ndef x = three()")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.Equal(1, programs)
    Assert.Contains("test/base:one", valueDefinitionNames result)

[<Fact>]
let ``A program's tests are its root's, then each module's before those of the modules it imports`` () =
    let testOf (name: string) = $"@test\ndef `{name}` = {{\n  assert(1 + 1 == 2)\n}}\n"
    let modules =
        [ "base.nyx", "module base\n" + testOf "base adds"
          "middle.nyx", "module middle\nimport base\n" + testOf "middle adds"
          "other.nyx", "module other\n" + testOf "other adds" ]
    let result = compileImportingAll modules ("module main\nimport middle\nimport other\n" + testOf "main adds")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.Equal<(string * string * string) list>(
        [ "main", "main adds", "main adds"
          "middle", "middle adds", "test/middle:`middle adds`"
          "base", "base adds", "test/base:`base adds`"
          "other", "other adds", "test/other:`other adds`" ],
        result.Typed.Value.Tests |> List.map (fun test -> test.Module, test.Name, test.Definition))

[<Fact>]
let ``A program's root has its definitions under their names for the backend, and as it writes them for the tools`` () =
    let modules = [ "util.nyx", "module util\nexport def twice = { n -> n * 2 }" ]
    let source =
        "module main\nimport util\ntype Point = (x: int)\ndef Point.show = { p -> \"{p.x}\" }\ndef helper = { n -> twice(n) }\n"
        + "def total = { (count: int) ->\n  def doubled = helper(count)\n  def inner = { (helper: int) -> helper + 1 }\n  doubled + inner(count)\n}\n"
    let result = compileImportingAll modules source
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let named (typed: TypedModule) =
        typed.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when not (name.StartsWith "nanyx/") && not (name.StartsWith "__") -> Some name | _ -> None)
    // As written, for the tools.
    Assert.Equal<string list>([ "test/util:twice"; "Point.show"; "helper"; "total" ], named result.Typed.Value)
    // Under their names, for the backend, with what is known of them by name.
    let program = RootProgram.ofModule result.Typed.Value
    Assert.Equal<string list>([ "test/util:twice"; "test/main:Point.show"; "test/main:helper"; "test/main:total" ], named program)
    Assert.True(program.Types.ContainsKey "test/main:total")
    Assert.Equal(Some "total", program.WrittenNames |> Map.tryFind "test/main:total")
    // A reference the checker resolved to the definition is written by its name; a local of the same name is not.
    let total = program.Module |> List.pick (function Kind (Def (ValueDef(_, "test/main:total", _, value))) -> Some value | _ -> None)
    let names = ResizeArray<string>()
    total
    |> NyxCompiler.ExpressionRewrites.mapExpressionKinds (fun _ kind ->
        match kind with
        | IdentifierExpr name
        | FunctionCall(name, _, _) -> names.Add name
        | _ -> ()
        kind)
    |> ignore
    Assert.Contains("test/main:helper", names)
    Assert.Contains("helper", names)
    // The program of a program is itself.
    Assert.Same(program, RootProgram.ofModule program)

[<Fact>]
let ``A field read in an imported definition keeps no definition attached under the field's name`` () =
    let modules = [ "span.nyx", "module span\nexport type Span = (first: int, last: int)\nexport def width = { (s: Span) -> s.last - s.first }" ]
    let result = compileImportingAll modules "module main\nimport span\ndef x = width(Span(first = 1, last = 4))"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names = valueDefinitionNames result
    Assert.Contains("test/span:width", names)
    // What `width` reaches is its own to say: `s.last` reads a field, whatever else is named `last`.
    Assert.Empty(names |> Set.filter (fun name -> name.EndsWith ".last" || name.EndsWith ".first"))

[<Fact>]
let ``A definition attached to a type is inlined once, under its one name, however it is imported`` () =
    let modules =
        [ "money.nyx", "module money\nexport type Money = (pence: int)\nexport def Money.show = { m -> \"{m.pence}p\" }"
          "viaAlias.nyx", "module viaAlias\nimport money as m\nexport def aliased = { m.Money.show(m.Money(pence = 1)) }" ]
    // By its name under an alias, by a pipe, and by the name alone as a value: each is the one definition.
    let result =
        compileImportingAll modules "module main\nimport money\nimport viaAlias\ndef piped = Money(pence = 2) \\show\ndef named = Money.show\ndef x = aliased()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names =
        result.Typed.Value.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when name.Contains "show" -> Some name | _ -> None)
    Assert.Equal<string list>([ "test/money:Money.show" ], names)

/// The names `result`'s definition `owner` writes for what it calls or reads, as the backend is given them.
let private namesWrittenIn (owner: string) (result: CompileResult) : string list =
    let written (value: Expression) : string list =
        let names = ResizeArray<string>()
        value
        |> NyxCompiler.ExpressionRewrites.mapExpressionKinds (fun _ kind ->
            match kind with
            | IdentifierExpr name
            | FunctionCall(name, _, _)
            | Pipe(_, name, _, _) -> names.Add name
            | _ -> ()
            kind)
        |> ignore
        List.ofSeq names
    result.Typed.Value.Module
    |> List.collect (function Kind (Def (ValueDef(_, name, _, value))) when name = owner -> written value | _ -> [])

[<Fact>]
let ``A parameter or a local named like an imported definition is not written as that definition`` () =
    let result =
        Compiler.compile (normalized "import nanyx/math as (sign)\n\ndef viaParameter = { sign -> sign + 1 }\ndef viaLocal = {\n  def sign = 2\n  sign + 1\n}\ndef viaImport = { sign(-3) }")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.DoesNotContain("nanyx/math:sign", namesWrittenIn "viaParameter" result)
    Assert.Contains("sign", namesWrittenIn "viaParameter" result)
    Assert.DoesNotContain("nanyx/math:sign", namesWrittenIn "viaLocal" result)
    Assert.Contains("nanyx/math:sign", namesWrittenIn "viaImport" result)

[<Fact>]
let ``A definition reached through a re-export is inlined under the name of the module that defines it`` () =
    let modules =
        [ "util.nyx", "module util\nexport def helper = { 1 }"
          "facade.nyx", "module facade\nexport util (helper)" ]
    let result = compileImportingAll modules "module main\nimport facade\nimport facade as f\ndef x = helper() + f.helper()"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names =
        result.Typed.Value.Module
        |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when name.Contains "helper" -> Some name | _ -> None)
    Assert.Equal<string list>([ "test/util:helper" ], names)
    Assert.Equal<string list>([ "test/util:helper"; "test/util:helper" ], namesWrittenIn "x" result |> List.filter (fun name -> name.Contains "helper"))

[<Fact>]
let ``A helper of the standard library that the compiler calls keeps the name it calls it by`` () =
    let result = Compiler.compile (normalized "def x = 1\ndef shown = \"{x}\"")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    let names = valueDefinitionNames result
    Assert.Contains("__interpolate", names)
    Assert.DoesNotContain("nanyx/prelude:__interpolate", names)

[<Fact>]
let ``An attached name two imports define is ambiguous where it is used`` () =
    let modules =
        [ "one.nyx", "module one\nexport def string.shout: string -> string = { s -> s }"
          "two.nyx", (normalized """module two
export def string.shout: string -> string = { s -> s ++ "!" }""") ]
    let result = compileImportingAll modules (normalized """module main
import one
import two
def a = "x" \ shout""")
    assertReports DiagnosticCodes.AmbiguousAttachedFunction result
    Assert.Contains("'string.shout', which is defined in 'one' and 'two'", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``Import does not bring private definitions into scope`` () =
    let result = compileImporting "module mod\nexport def foo = 1\ndef bar = 2" "module main\nimport mod\ndef value = bar"
    assertReports DiagnosticCodes.NotExported result

/// The one error `result` reports, as its code and message.
let private onlyError (result: CompileResult) =
    match result.Diagnostics with
    | [ diagnostic ] -> diagnostic.Code, diagnostic.Message
    | diagnostics -> failwith $"Expected one diagnostic: %A{diagnostics}"

[<Fact>]
let ``Import with alias does not expose private definitions`` () =
    let result = compileImporting "module mod\nexport def foo = 1\ndef bar = 2" "module main\nimport mod as m1\ndef value = m1.bar"
    Assert.Equal(
        (DiagnosticCodes.NotExported.Code, "'mod' defines 'bar' but does not export it: mark its definition `export` to use it here"),
        onlyError result)

[<Fact>]
let ``Private definitions of an import cannot be reached by the module's name`` () =
    let result = compileImporting "module mod\nexport def foo = 1\ndef bar = 2" "module main\nimport mod\ndef value = mod.bar"
    assertReports DiagnosticCodes.UnknownIdentifier result

[<Fact>]
let ``A call of an import's private function says it is not exported`` () =
    let result = compileImporting "def sayHello = { println(\"hi\") }" "import \"mod.nyx\" as sub\n\nsub.sayHello()"
    Assert.Equal(
        (DiagnosticCodes.NotExported.Code, "'mod.nyx' defines 'sayHello' but does not export it: mark its definition `export` to use it here"),
        onlyError result)
    Assert.Equal<(string * int) list>([ "mod.nyx", 0 ], result.Diagnostics.Head.Related |> List.map (fun (span, _) -> Path.GetFileName span.File, span.StartLine))

[<Fact>]
let ``A call of an import's private function by its bare name says it is not exported`` () =
    let result = compileImporting "module mod\nexport def foo = 1\ndef bar = { 2 }" "module main\nimport mod\ndef value = bar()"
    Assert.Equal(DiagnosticCodes.NotExported.Code, fst (onlyError result))

[<Fact>]
let ``A name an import's module does not define is still unknown`` () =
    let result = compileImporting "def sayHello = { println(\"hi\") }" "import \"mod.nyx\" as sub\n\nsub.sayGoodbye()"
    Assert.Equal(DiagnosticCodes.UnknownFunction.Code, fst (onlyError result))

[<Fact>]
let ``Import does not bring private types into scope`` () =
    let result = compileImporting "module mod\ntype Secret = int\nexport def foo = 1" "module main\nimport mod\ndef value: Secret = 1"
    Assert.Equal(DiagnosticCodes.NotExported.Code, fst (onlyError result))

[<Fact>]
let ``Private definitions of a nested module are not visible outside it`` () =
    let result = Compiler.compile "module inner =\n  def secret = 1\n  export def open = secret + 1\ndef value = inner.secret"
    assertReports DiagnosticCodes.NotExported result
    Assert.Contains("'inner.secret' is not exported from module 'inner'", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``Private functions of a nested module cannot be called outside it`` () =
    let result = Compiler.compile "module inner =\n  def secret = { x -> x + 1 }\n  export def open = { x -> secret(x) }\ndef value = inner.secret(1)"
    assertReports DiagnosticCodes.NotExported result
    Assert.Contains("is not exported from module 'inner'", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``Exported definitions of a nested module are visible outside it`` () =
    let result = Compiler.compile "module inner =\n  def secret = 1\n  export def open = secret + 1\ndef value = inner.open"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.Equal(TyPrimitive "int", result.Typed.Value.Types.["value"])

/// The code of each diagnostic `mainSource` compiles to, importing `modSource` as `mod.nyx`, and the text it is
/// reported at.
let private importErrors (modSource: string) (mainSource: string) =
    (compileImporting modSource mainSource).Diagnostics
    |> List.map (fun diagnostic ->
        let span = diagnostic.Span.Value
        diagnostic.Code, mainSource.ReplaceLineEndings("\n").Substring(span.Start, span.End - span.Start))

[<Fact>]
let ``A file-path import without an alias is an error at the import`` () =
    let main = """
import "./mod"

def value = helper(1)
"""
    let result = compileImporting "export def helper: int -> int = { x -> x + 1 }" main
    Assert.Equal<(string * string) list>([ DiagnosticCodes.PathImportWithoutAlias.Code, "\"./mod\"" ], importErrors "export def helper: int -> int = { x -> x + 1 }" main)
    Assert.Contains("""write `import "./mod" as mod`""", (result.Diagnostics |> List.head).Message)

[<Fact>]
let ``A script imported by file path with an alias is qualified by the alias`` () =
    let main = """
import "./mod" as s

def value = s.helper(1)
"""
    let result = compileImporting "export def helper: int -> int = { x -> x + 1 }" main
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    Assert.Equal(TyPrimitive "int", result.Typed.Value.Types.["value"])

[<Fact>]
let ``A named module imported by file path is an error at the import`` () =
    let main = """
import "./mod" as u

def value = u.double(2)
"""
    let modSource = "module util\n\nexport def double: int -> int = { x -> x * 2 }"
    Assert.Equal<(string * string) list>([ DiagnosticCodes.NamedModuleImportedByPath.Code, "\"./mod\" as u" ], importErrors modSource main)
    Assert.Contains("declares the module name 'util'", ((compileImporting modSource main).Diagnostics |> List.head).Message)

[<Fact>]
let ``A script that holds a module block is not a named module`` () =
    let main = """
import "./mod" as s

def value = s.inner.double(2)
"""
    let modSource = "module inner =\n  export def double: int -> int = { x -> x * 2 }\n"
    let result = compileImporting modSource main
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``An entrypoint imported by file path is an error at the import`` () =
    let main = """
import "./mod" as h

def value = 1
"""
    let modSource = withFinalNewline """println("side effect")"""
    Assert.Equal<(string * string) list>([ DiagnosticCodes.EntrypointImported.Code, "\"./mod\" as h" ], importErrors modSource main)

[<Fact>]
let ``A named module with top-level statements cannot be imported by its name`` () =
    let main = """
import mod

def value = 1
"""
    let modSource = withFinalNewline """module mod
export def helper = 1
println("side effect")"""
    Assert.Equal<(string * string) list>([ DiagnosticCodes.EntrypointImported.Code, "mod" ], importErrors modSource main)

[<Fact>]
let ``A module whose entry point is marked with @entry can be imported`` () =
    let modSource = "module mod\nexport def helper = 1\n@entry\ndef main = { helper }\n"
    let result = compileImporting modSource "module main\nimport mod\ndef value = helper"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
[<Fact>]
let ``An error in a module imported through another names the import that brings it in`` () =
    withTempDir (fun dir ->
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(Path.Combine(dir, "mod.nyx"), "module mod\nimport sub\nexport def value = 1")
        File.WriteAllText(Path.Combine(dir, "sub.nyx"), "module sub\nexport def other = missing")
        let main = "module main\nimport mod\ndef copy = value"
        File.WriteAllText(mainPath, main)
        let result = compileInPackage mainPath
        let diagnostic = Assert.Single(result.Diagnostics)
        Assert.Equal(DiagnosticCodes.UnknownIdentifier.Code, diagnostic.Code)
        Assert.Equal(Some (Path.Combine(dir, "sub.nyx")), diagnostic.Span |> Option.map _.File)
        Assert.Equal(Some "mod", diagnostic.Import |> Option.map (fun span -> main.Substring(span.Start, span.End - span.Start))))