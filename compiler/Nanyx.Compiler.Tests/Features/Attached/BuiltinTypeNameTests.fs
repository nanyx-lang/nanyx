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
let ``Int64, Float64 and Boolean are the types int, float and bool name`` () =
    let typed =
        compileClean
            """def Int64.double = { (n: int) -> n * 2 }
def a = Int64.double(3)
def b = int.double(3)
def c: Int64 = 3 \double
def total: Int64, int -> Int64 = { x, y -> x + y }
def half: Float64 = 0.5
def Float64.twice = { (x: Float64) -> x * 2.0 }
def d = float.twice(half)
def yes: Boolean = true
def flags: List(Boolean) = [yes, false]
def show = Int64.toString"""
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

[<Theory>]
[<InlineData("I8", "Int8")>]
[<InlineData("I16", "Int16")>]
[<InlineData("I32", "Int32")>]
[<InlineData("I64", "Int64")>]
[<InlineData("U8", "UInt8")>]
[<InlineData("U16", "UInt16")>]
[<InlineData("U32", "UInt32")>]
[<InlineData("U64", "UInt64")>]
[<InlineData("F32", "Float32")>]
[<InlineData("F64", "Float64")>]
let ``A sized number type's former name is an error whose fix writes its name`` (former: string, name: string) =
    let source = $"def same = {{ (x: {former}) -> x }}"
    let diagnostic = Assert.Single((Compiler.compile source).Diagnostics)
    Assert.Equal(DiagnosticCodes.NotABuiltInType.Code, diagnostic.Code)
    Assert.Equal(Severity.Error, diagnostic.Severity)
    Assert.Equal($"'{former}' is the former name of '{name}': write '{name}'", diagnostic.Message)
    let fix = Assert.Single(diagnostic.Fixes)
    Assert.Equal($"Write `{name}`", fix.Title)
    Assert.Equal($"def same = {{ (x: {name}) -> x }}", applyFix source fix)

[<Fact>]
let ``A sized number type's former name is an error before a dot and named on its own`` () =
    let source =
        """def I32.twice = { (n: Int32) -> n + n }
def a = U8.toInt
def b: list(F32) = []
def c = I8""".ReplaceLineEndings "\n"
    Assert.Equal<(string * string) list>(
        [ "I32", source.Replace("def I32.twice", "def Int32.twice")
          "U8", source.Replace("U8.toInt", "UInt8.toInt")
          "F32", source.Replace("list(F32)", "list(Float32)")
          "I8", source.Replace("def c = I8", "def c = Int8") ],
        notTypes source)

[<Fact>]
let ``A program that writes a sized number type's former name reports only that, and reads it as the type`` () =
    let result = Compiler.compile "def n: U8 = 200\ndef m = I32.toInt"
    Assert.Equal<string list>([ DiagnosticCodes.NotABuiltInType.Code; DiagnosticCodes.NotABuiltInType.Code ], result.Diagnostics |> List.map _.Code)

[<Fact>]
let ``A conversion called by its former name is not the conversion`` () =
    let diagnostic = Assert.Single((Compiler.compile "def a = int.toI8(5)").Diagnostics)
    Assert.Equal(DiagnosticCodes.UnknownFunction.Code, diagnostic.Code)
    Assert.Contains("toI8", diagnostic.Message)

[<Fact>]
let ``A definition of a type of the program's own named as a former conversion is left alone`` () =
    let typed =
        compileClean
            """type Foo = (n: int)
def Foo.toI8 = { (f: Foo) -> f.n }
def x = Foo.toI8(Foo(n = 1))"""
    Assert.Equal(TyPrimitive "int", typed.Types.["x"])

[<Fact>]
let ``The sized number types' names are their types, and errors print them`` () =
    let typed = compileClean "def small: UInt8 = 200\ndef wide: Float64 = 0.5\ndef half: Float32 = 0.5\ndef n = Int32.toInt"
    Assert.Equal(TyPrimitive "UInt8", typed.Types.["small"])
    Assert.Equal(TyPrimitive "float", typed.Types.["wide"])
    Assert.Equal(TyPrimitive "Float32", typed.Types.["half"])
    Assert.Equal(TyFunc(TyPrimitive "Int32", TyPrimitive "int", []), typed.Types.["n"])
    let diagnostic = Assert.Single((Compiler.compile "def small: UInt8 = \"a\"").Diagnostics)
    Assert.Contains("UInt8", diagnostic.Message)

[<Fact>]
let ``byte is UInt8, in a type and before a dot`` () =
    let typed =
        compileClean
            """def byte.double: byte -> byte = { b -> b + b }
def a: UInt8 = byte.double(4)
def b = UInt8.double(a)
def c = a \byte.toInt
def xs: array(byte) = [1, 2]
def show = byte.toInt"""
    Assert.Equal(TyFunc(TyPrimitive "UInt8", TyPrimitive "UInt8", []), typed.Types.["UInt8.double"])
    Assert.Equal(TyPrimitive "UInt8", typed.Types.["b"])
    Assert.Equal(TyPrimitive "int", typed.Types.["c"])
    Assert.Equal(TyApply("array", [ TyPrimitive "UInt8" ]), typed.Types.["xs"])
    Assert.Equal(TyFunc(TyPrimitive "UInt8", TyPrimitive "int", []), typed.Types.["show"])

[<Theory>]
[<InlineData("byte")>]
[<InlineData("seq")>]
let ``A local value named as a shorthand is the value before a dot`` (name: string) =
    let typed =
        compileClean (normalized $"""def parameter = {{ ({name}: (size: int, go: int -> int)) -> {name}.size + {name}.go(1) }}
def arm = {{ (pair: ((size: int), int)) ->
  match pair
    | ({name}, n) -> {name}.size + n
}}
def local = {{ x: int ->
  def {name} = (size = x)
  {name}.size
}}""")
    for def in [ "parameter"; "arm"; "local" ] do
        match typed.Types.[def] with
        | TyFunc(_, result, _) -> Assert.Equal(TyPrimitive "int", result)
        | other -> failwith $"Expected a function, not %A{other}"

[<Fact>]
let ``A definition attached to UInt8 is called by byte where a value is named byte`` () =
    let typed = compileClean "def toNumber = { byte: byte -> byte.toInt(byte) + UInt8.toInt(byte) }\ndef sizes = { seq: seq(int) -> seq.toList(seq) }"
    Assert.Equal(TyFunc(TyPrimitive "UInt8", TyPrimitive "int", []), typed.Types.["toNumber"])
    Assert.Equal("seq(int) -> list(int)", Unifier.tyToString typed.Types.["sizes"])

[<Fact>]
let ``A function attached to nothing is an error on the value named byte`` () =
    let diagnostic = Assert.Single((Compiler.compile "def f = { byte: byte -> byte.nope(1) }").Diagnostics)
    Assert.Equal(DiagnosticCodes.UnknownFunction.Code, diagnostic.Code)
    Assert.Contains("'byte' is a value", diagnostic.Message)

[<Fact>]
let ``An error for Int is the only one when the alias would check`` () =
    let result = Compiler.compile "def n: Int = 3"
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.NotABuiltInType.Code, diagnostic.Code)
    Assert.Equal("A built-in type's name is in lower case: write 'int'", diagnostic.Message)

[<Fact>]
let ``map and set are former names of Map and Set, an error whose fix writes Map or Set`` () =
    let source =
        """def Map.twice = { (m: Map(string, int)) -> m }
def map.size = { (m: Map(string, int)) -> Map.length(m) }
def m: map(string, int) = ["a" => 1]
def s: set(int) = [1]
def e = set.fromList([1])
def n = map.size(m)""".ReplaceLineEndings "\n"
    Assert.Equal<(string * string) list>(
        [ "map", source.Replace("def map.size", "def Map.size")
          "map", source.Replace(": map(string, int) =", ": Map(string, int) =")
          "set", source.Replace(": set(int)", ": Set(int)")
          "set", source.Replace("set.fromList", "Set.fromList")
          "map", source.Replace("map.size(m)", "Map.size(m)") ],
        notTypes source)
    Assert.DoesNotContain((Compiler.compile source).Diagnostics, fun diagnostic -> diagnostic.Code <> DiagnosticCodes.NotABuiltInType.Code)
    let diagnostic = Assert.Single((Compiler.compile "def s: set(int) = [1]").Diagnostics)
    Assert.Equal("'set' is the former name of 'Set': write 'Set'", diagnostic.Message)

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
