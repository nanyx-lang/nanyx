module Nanyx.Compiler.Tests.Features.BuiltinTypeNames

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The `NYX0114` errors `source` has, each as the text it is reported at and the source its fix makes.
let private notTypes (source: string) =
    let result = Compiler.compile source
    result.Diagnostics
    |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.NotABuiltInType.Code)
    |> List.map (fun diagnostic ->
        Assert.Equal(Severity.Error, diagnostic.Severity)
        let span = diagnostic.Span.Value
        source.Substring(span.Start, span.End - span.Start), applyFix source (List.exactlyOne diagnostic.Fixes))

[<Fact>]
let ``A definition attached to a built-in type is called by the type's alias`` () =
    let typed = compileClean (normalized """def n = int.fromString("42")
def s = string.toString("ab")
def xs = list.map([1], { x -> x + 1 })""")
    Assert.Equal(TyApply("list", [ TyPrimitive "int" ]), typed.Types.["xs"])

[<Fact>]
let ``A definition attached under the type's alias is reached by a pipe`` () =
    let typed = compileClean "def int.double = { n -> n * 2 }\ndef n = 3 \\double"
    Assert.Equal(TyPrimitive "int", typed.Types.["n"])
    Assert.Equal(TyFunc(TyPrimitive "int", TyPrimitive "int", []), typed.Types.["int.double"])

[<Fact>]
let ``An attached definition is used as a value by the type's alias`` () =
    let typed = compileClean "def show = int.toString"
    Assert.Equal(TyFunc(TyPrimitive "int", TyPrimitive "string", []), typed.Types.["show"])

[<Fact>]
let ``A value named as a built-in type is the value`` () =
    let typed = compileClean "def count = { (list: list(int)) -> list.length }"
    Assert.Equal(TyFunc(TyApply("list", [ TyPrimitive "int" ]), TyPrimitive "int", []), typed.Types.["count"])

[<Fact>]
let ``A top-level def named as a built-in type leaves the type's definitions alone`` () =
    // #1841: only a local value of the type's name is read as the value.
    let typed =
        compileClean (normalized """def map: int -> int = { x -> x }
def empty: Map(string, int) = Map.empty
def alsoEmpty: Map(string, int) = Map.empty
def size = Map.length(empty)""")
    Assert.Equal(TyPrimitive "int", typed.Types.["size"])

[<Fact>]
let ``A capitalised built-in type is the type its alias names`` () =
    let typed =
        compileClean
            """def Utf8String.shout = { (s: string) -> s ++ "!" }
def a = Utf8String.shout("hi")
def b = string.shout("hi")
def c = "hi" \shout
def List.second = { (xs: List(int)) -> xs }
def d = list.second([1])
def e = Utf8String.toString("ab")
def g: List(Utf8String) = ["x"]
def f = List.map
def m: Map(string, int) = ["a" => 1]
def s: Set(int) = Set.fromList([1])"""
    Assert.Equal(TyPrimitive "string", typed.Types.["a"])
    Assert.Equal(TyPrimitive "string", typed.Types.["c"])
    Assert.Equal(TyFunc(TyPrimitive "string", TyPrimitive "string", []), typed.Types.["string.shout"])
    Assert.Equal(TyApply("list", [ TyPrimitive "int" ]), typed.Types.["d"])
    Assert.Equal(TyApply("list", [ TyPrimitive "string" ]), typed.Types.["g"])

[<Fact>]
let ``I64, F64 and Boolean are the types int, float and bool name`` () =
    let typed =
        compileClean
            """def I64.double = { (n: int) -> n * 2 }
def a = I64.double(3)
def b = int.double(3)
def c: I64 = 3 \double
def total: I64, int -> I64 = { x, y -> x + y }
def half: F64 = 0.5
def F64.twice = { (x: F64) -> x * 2.0 }
def d = float.twice(half)
def yes: Boolean = true
def flags: List(Boolean) = [yes, false]
def show = I64.toString"""
    Assert.Equal(TyPrimitive "int", typed.Types.["a"])
    Assert.Equal(TyPrimitive "int", typed.Types.["b"])
    Assert.Equal(TyPrimitive "int", typed.Types.["c"])
    Assert.Equal(TyFunc(TyRecord(Map.ofList [ "0", TyPrimitive "int"; "1", TyPrimitive "int" ], FieldOrder.none), TyPrimitive "int", []), typed.Types.["total"])
    Assert.Equal(TyFunc(TyPrimitive "int", TyPrimitive "int", []), typed.Types.["int.double"])
    Assert.Equal(TyPrimitive "float", typed.Types.["d"])
    Assert.Equal(TyApply("list", [ TyPrimitive "bool" ]), typed.Types.["flags"])
    Assert.Equal(TyFunc(TyPrimitive "int", TyPrimitive "string", []), typed.Types.["show"])

[<Fact>]
let ``Int, Float and Bool are not types, and the fix writes the alias`` () =
    let source =
        """def Int.double = { n -> n * 2 }
def n = Int.fromString("4")
def m = 3 \Int.double
def show = Float.toString
def b: Bool = true""".ReplaceLineEndings "\n"
    Assert.Equal<(string * string) list>(
        [ "Int", source.Replace("def Int.double", "def int.double")
          "Int", source.Replace("Int.fromString", "int.fromString")
          "Int", source.Replace("\\Int.double", "\\int.double")
          "Float", source.Replace("Float.toString", "float.toString")
          "Bool", source.Replace(": Bool", ": bool") ],
        notTypes source)

[<Fact>]
let ``Int, Float and Bool are errors in a type and named on their own`` () =
    let source = "def xs: List(Int) = [1]\ndef f = Float(1)\ndef g = Bool"
    Assert.Equal<string list>([ "Int"; "Float"; "Bool" ], notTypes source |> List.map fst)

[<Fact>]
let ``String is not a type, and the fix writes string`` () =
    let source =
        """def String.shout = { (s: string) -> s ++ "!" }
def name: String = "x"
def a = String.trim(" hi ")""".ReplaceLineEndings "\n"
    Assert.Equal<(string * string) list>(
        [ "String", source.Replace("def String.shout", "def string.shout")
          "String", source.Replace(": String", ": string")
          "String", source.Replace("String.trim", "string.trim") ],
        notTypes source)

[<Fact>]
let ``An error for Int is the only one when the alias would check`` () =
    let result = Compiler.compile "def n: Int = 3"
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.NotABuiltInType.Code, diagnostic.Code)
    Assert.Equal("A built-in type's name is in lower case: write 'int'", diagnostic.Message)

[<Fact>]
let ``map and set are deprecated names of Map and Set, a warning whose fix writes Map or Set`` () =
    let source =
        """def Map.twice = { (m: Map(string, int)) -> m }
def map.size = { (m: Map(string, int)) -> Map.length(m) }
def m: map(string, int) = ["a" => 1]
def s: set(int) = [1]
def e = set.fromList([1])
def n = map.size(m)""".ReplaceLineEndings "\n"
    let result = Compiler.compile source
    Assert.DoesNotContain(result.Diagnostics, fun diagnostic -> diagnostic.Severity = Severity.Error)
    let deprecated =
        result.Diagnostics
        |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.DeprecatedTypeName.Code)
        |> List.map (fun diagnostic ->
            Assert.Equal(Severity.Warning, diagnostic.Severity)
            let span = diagnostic.Span.Value
            source.Substring(span.Start, span.End - span.Start), applyFix source (List.exactlyOne diagnostic.Fixes))
    Assert.Equal<(string * string) list>(
        [ "map", source.Replace("def map.size", "def Map.size")
          "map", source.Replace(": map(string, int) =", ": Map(string, int) =")
          "set", source.Replace(": set(int)", ": Set(int)")
          "set", source.Replace("set.fromList", "Set.fromList")
          "map", source.Replace("map.size(m)", "Map.size(m)") ],
        deprecated)
    let diagnostic = Assert.Single((Compiler.compile "def s: set(int) = [1]").Diagnostics)
    Assert.Equal("The built-in type is written 'Set': 'set' is deprecated, and will be an error", diagnostic.Message)

[<Fact>]
let ``Map and Set are what the compiler works with and prints`` () =
    let typed = compileClean "def m: Map(string, int) = [\"a\" => 1]\ndef s: Set(int) = [1]"
    Assert.Equal("Map(string, int)", Unifier.typeText Map.empty typed.Types.["m"])
    Assert.Equal("Set(int)", Unifier.typeText Map.empty typed.Types.["s"])

[<Fact>]
let ``A value named map or set is the value before a dot`` () =
    compileClean "def size = { (set: (length: int)) -> set.length }\ndef keys = { (map: (count: int)) -> map.count }" |> ignore
    compileClean "def map = (length = 2)\ndef n = map.length" |> ignore

[<Fact>]
let ``unit and Unit are not types, and the fix writes ()`` () =
    let source = "def f: unit -> list(Unit) = { _ -> [()] }"
    Assert.Equal<(string * string) list>(
        [ "unit", "def f: () -> list(Unit) = { _ -> [()] }"; "Unit", "def f: unit -> list(()) = { _ -> [()] }" ],
        notTypes source)
    let result = Compiler.compile "def f: unit -> int = { _ -> 0 }"
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal("The type of `()` is written '()', not 'unit'", diagnostic.Message)
    // A value may still be named `unit`, and a module may define a type `Unit`.
    compileClean "def unit = 1
def g = { unit -> unit + 1 }
def h = g(unit)" |> ignore
    compileClean "type Unit = #metre | #foot
def u: Unit = #metre" |> ignore

[<Fact>]
let ``A type the module defines with a capitalised name is that type`` () =
    compileClean "type Set(a) = (items: list(a))\ndef Set.size = { (s: Set(int)) -> s.items.length }" |> ignore
    compileClean "type Int = (value: int)\ndef Int.get = { (i: Int) -> i.value }" |> ignore

[<Fact>]
let ``An imported module's capitalised type names are the types in the importer`` () =
    let result = compileImporting "module mod\nexport def List.triple = { (xs: list(int)) -> xs ++ xs ++ xs }" "import mod\ndef n = list.triple([2])"
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``A definition attached to a name that is not a type is an error`` () =
    let diagnostic = Assert.Single((Compiler.compile "def Option.x = { n -> n }").Diagnostics)
    Assert.Equal(DiagnosticCodes.UnknownAttachedType.Code, diagnostic.Code)
