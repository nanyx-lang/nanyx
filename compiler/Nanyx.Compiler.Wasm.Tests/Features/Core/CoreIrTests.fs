module TranspilerWasmTests.Features.Core.CoreIr

open System.Text.RegularExpressions
open Xunit
open Transpiler.Wasm.LowerReads
open NyxCompiler
open Parser.Program
open Transpiler.Wasm
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

let private typedModule (source: string) =
    let result = Compiler.compile source
    let errors = result.Diagnostics |> List.filter (fun d -> d.Severity = Severity.Error)
    Assert.True(errors.IsEmpty, $"Unexpected errors: %A{errors}")
    result.Typed.Value

/// `source` compiled without inlining, since these tests are about how it is lowered. The report names a definition
/// of the source's own as the source writes it, without the package and module the backend knows it by (see
/// `ownDefinition`): what these tests read is which functions there are.
let private compileWithReportWith (options: WasmOptions) (source: string) =
    let own (name: string) = if name.StartsWith(ownDefinition "") then name.Substring((ownDefinition "").Length) else name
    let wat, report = transpileTypedModuleWithOptions options (typedModule source)
    wat, { report with Functions = report.Functions |> List.map own; Specialisations = report.Specialisations |> List.map (fun (name, definition) -> own name, own definition) }

let private compileWithReport (source: string) = compileWithReportWith { WasmOptions.Default with Inline = false } source

/// A release build's, where a function borrows what it only reads (see `CoreIrCounting.inferOwnership`).
let private compileReleaseWithReport (source: string) = compileWithReportWith { WasmOptions.Default with Inline = false; Release = true } source

/// The diagnostic the backend gives `source`, which type-checks but which it cannot compile.
let private backendError (source: string) =
    match tryTranspileTypedModuleToWat (typedModule source) with
    | Ok _ -> failwith "Expected the backend to fail"
    | Error diagnostic ->
        Assert.Equal(DiagnosticCodes.UnsupportedByBackend.Code, diagnostic.Code)
        diagnostic.Message

[<Fact>]
let ``Every function goes through the core IR`` () =
    let source =
        normalized """def add: int, int -> int = { x, y -> x + y }

def classify = { n ->
  def doubled = add(n, n)
  if doubled > 10 then #big(doubled) else #small
}

def size = { n ->
  match classify(n)
    | #big(d) -> d
    | #small -> 0
}
"""
    let _, report = compileWithReport source
    Assert.Equal<string list>([ "add"; "classify"; "size" ], report.Functions)

[<Fact>]
let ``A type that holds itself at other type arguments is a compile error`` () =
    let source =
        """
type Nest(a) = #leaf(a) | #deeper(Nest(list(a)))

def depth: Nest(int) -> int = { t -> 1 }
"""
    Assert.Equal(
        "It can't compile 'Nest(int)', a nested type, which holds itself at larger type arguments, yet",
        backendError (source.ReplaceLineEndings "\n"))

/// The functions in `report` but the printers `dbg` prints through.
let private withoutPrinters (functions: string list) = functions |> List.filter (fun name -> not (name.StartsWith "__dbg_"))

[<Fact>]
let ``A generic function is emitted once per instantiation`` () =
    let source =
        normalized """def id = { x -> x }

def main = {
  def a = id(1)
  def b = id(a + 1)
  def s = id("text")
  def t = id(#ok)
  b
}
"""
    let wat, report = compileWithReport source
    Assert.Equal<string list>([ "id#int"; "id#string"; "id#tags_ok"; "main" ], report.Functions)
    Assert.Equal(1, countOccurrences "(func $script/main:id#int " wat)
    Assert.Equal(1, countOccurrences "(func $script/main:id#string " wat)
    Assert.Equal(1, countOccurrences "(func $script/main:id#tags_ok " wat)
    Assert.Equal(2, countOccurrences "call $script/main:id#int\n" wat)
    // A generic definition exists only as its specialisations.
    Assert.Equal(0, countOccurrences "(func $script/main:id " wat)
    Assert.Equal(0, countOccurrences "(export \"id\"" wat)

[<Fact>]
let ``A specialisation specialises the generic functions it calls`` () =
    let source =
        normalized """def wrap = { x -> #some(x) }

def orElse = { o, fallback ->
  match o
    | #some(v) -> v
    | #none -> fallback
}

def roundTrip = { x, fallback -> orElse(wrap(x), fallback) }

def main = {
  def n = roundTrip(1, 2)
  def s = roundTrip("a", "b")
  n
}
"""
    let wat, report = compileWithReport source
    for name in [ "wrap#int"; "wrap#string"; "orElse#int"; "orElse#string"; "roundTrip#int"; "roundTrip#string" ] do
        Assert.Contains(name, report.Functions)
        Assert.Equal(1, countOccurrences $"(func ${ownDefinition name} " wat)
    Assert.Contains("call $script/main:wrap#string\n    local.get $fallback\n    return_call $script/main:orElse#string", wat)

[<Fact>]
let ``Records, tuples and nominal values go through the core IR`` () =
    let source =
        normalized """type Person = (name: string, age: int)

type Money = private int

def make = { n -> Person(name = "Ada", age = n) }

def older: Person -> Person = { p -> p with (age = p.age + 1) }

def swapped: (int, int) -> (int, int) = { t ->
  match t
    | (a, b) -> (b, a)
}

def pence: Money -> int = { m ->
  def Money(p) = m
  p
}

def add: (int, int) -> int = { a, b -> a + b }

def stepped: (int, step: int) -> int = { a, step -> a * 10 + step }

def main = {
  def pair = (1, 2)
  def named = stepped(1, step = 2)
  older(make(3)).age + pence(Money(250)) + add(pair) + named + swapped(pair).0
}
"""
    let _, report = compileWithReport source
    Assert.Equal<string list>([ "make"; "older"; "swapped"; "pence"; "add"; "stepped"; "main" ], report.Functions)

[<Fact>]
let ``Strings, lists and intrinsics go through the core IR`` () =
    // In `main`, a list literal in front of `++` is put in front of the rest cell by cell; a list that is not one is
    // copied.
    let source =
        normalized """def greet: string -> string = { name -> "Hello, " ++ name }

def differ: (string, string) -> bool = { a, b -> a != b }

def isNone: #none -> bool = { o -> o == #none }

def heads: list(int) -> int = { xs ->
  match xs
    | [] -> 0
    | [a] -> a
    | [a, b, ...rest] -> a + b
}

def word = { s ->
  match s
    | "yes" -> 1
    | _ -> 0
}

def size: string -> int = { s -> s.length }

def main = heads(([1, 2] ++ []) ++ [3]) + word("yes") + size(greet("Ada"))
"""
    let wat, report = compileReleaseWithReport source
    // Its own `isNone` keeps its name beside the prelude's, which is `nanyx/prelude:isNone` (#3221).
    Assert.Equal<string list>([ "greet"; "differ"; "isNone"; "heads"; "word"; "size"; "main" ], report.Functions)
    Assert.Contains("call $__nanyx_string_equals\n    i32.eqz", wat)
    Assert.Contains("call $__nanyx_list_concat", wat)
    Assert.Contains("call $__nanyx_equals_tags_none", wat)

[<Fact>]
let ``Interpolated strings and dbg go through the core IR`` () =
    let source =
        normalized """def pick = { n -> if n > 0 then #yes else #no }

def describe: int -> string = { n -> "n is {n}, positive {n > 0}, pick {pick(n)}" }

def nested: string -> string = { s -> "outer {"inner {s}"} end" }

def debugs: int -> int = { n ->
  dbg(n)
  dbg("text")
  dbg(#ok)
  dbg(#some(n))
  dbg(pick(n))
  n
}
"""
    let wat, report = compileWithReport source
    Assert.Equal<string list>([ "pick"; "describe"; "nested"; "debugs" ], withoutPrinters report.Functions)
    // A string inside another's hole keeps to its own hole locals.
    Assert.Contains("local.set $__interp_hole_1_0", wat)
    // Each value is printed through the printer of its type.
    for printer in [ "__dbg_show_int"; "__dbg_show_string"; "__dbg_show_tag_ok"; "__dbg_show_tag_some_int"; "__dbg_show_tags_yes_no" ] do
        Assert.Contains(printer, report.Functions)

[<Fact>]
let ``Lambdas, closures and function values go through the core IR`` () =
    let source =
        normalized """def apply = { f, x -> f(x) }

def double: int -> int = { n -> n * 2 }

def compose = { f, g -> { x -> g(f(x)) } }

def countdown: int -> int = { n ->
  rec loop = { i, acc -> if i == 0 then acc else loop(i - 1, acc + i) }
  loop(n, 0)
}

def main = {
  def offset = 10
  def both = compose(double, { x -> x + offset })
  apply({ x -> x + offset }, 1) + apply(double, 4) + both(1) + countdown(4)
}
"""
    let wat, report = compileWithReport source
    // A lambda written in a generic function is specialised with it; one written in `main` keeps its own name.
    for name in [ "compose#int#int#int"; "compose$lambda0#int#int#int"; "countdown$rec0_loop"; "main$lambda0"; "double$fn"; "main" ] do
        Assert.Contains(name, report.Functions)
    // Calls through function values, and closure blocks holding a table slot and what they capture.
    Assert.Contains("call_indirect (type $ctx_fn_2_i32_i64_to_i64)", wat)
    Assert.Contains("call $__nanyx_alloc", wat)

[<Fact>]
let ``Functions that require contexts, and their callers, go through the core IR`` () =
    let source =
        normalized """context Ask = (ask: () -> int)

context Show(a) = (show: a -> string)

type Point = (x: int, y: int)

def Point.show: Point -> string = { p -> "point" }

def twice: [Ask] () -> int = { ask() + ask() }

def plain: [Show(a)] a -> string = { value -> show(value) }

def main = {
  def p = Point(x = 1, y = 2)
  def s = plain(p)
  use Ask(ask = if s == "" then { 1 } else { 21 })
  twice()
}
"""
    let wat, report = compileWithReport source
    // `plain` is specialised for `Point`, and on the instance built from `Point.show`, which it calls directly.
    for name in [ "twice"; "plain#rec_x_int_y_int$known"; "main" ] do
        Assert.Contains(name, report.Functions)
    Assert.DoesNotContain("Point_show$fn", report.Functions)
    Assert.Contains("""(func $script/main:plain#rec_x_int_y_int$known (param $value i32) (result i32)""", wat)
    Assert.Contains("""return_call $script/main:Point_show""", wat)
    // A member that is not known, such as a `use` of a lambda chosen as the program runs, arrives in a parameter of its
    // own, after the function's own parameters.
    Assert.Contains("""(func $script/main:twice (param $__ctx_Ask_ask i32) (result i64)""", wat)

[<Fact>]
let ``Floats, pipes, guards and for loops go through the core IR`` () =
    let source =
        normalized """def area: float -> float = { r -> r * r * 3.14 }

def size = { n ->
  match n
    | > 100 -> 2
    | < 0 -> 0
    | _ -> 1
}

def double: int -> int = { n -> n * 2 }

def total: list(int) -> int = { xs ->
  for xs | n -> size(n \double)
  for 1..3 | i -> dbg(area(1.5))
  0
}
"""
    let wat, report = compileWithReport source
    Assert.Equal<string list>([ "area"; "size"; "double"; "total" ], withoutPrinters report.Functions)
    Assert.Contains("loop $__for_next_0", wat)
    Assert.Contains("f64.mul", wat)

[<Fact>]
let ``The start function and errors deferred to run time go through the core IR`` () =
    // A module with a type error is still compiled: the expression that failed writes the error and stops the program
    // when it is reached.
    let source =
        normalized """def broken: int -> string = { n -> n ++ "x" }

def fine: int -> int = { n -> n + 1 }

dbg(fine(1))
dbg(broken(2))
"""
    let result = Compiler.compile source
    let wat, report = transpileTypedModuleWithOptions { WasmOptions.Default with Inline = false } result.Typed.Value
    // The script's statements are its entry point, run by the console host's `run`, which the module has too.
    let functions = withoutPrinters report.Functions
    Assert.Equal<string list>([ ownDefinition "broken"; ownDefinition "fine" ], functions |> List.filter (fun name -> name = ownDefinition "broken" || name = ownDefinition "fine"))
    Assert.Equal("__nanyx_start", List.last functions)
    Assert.Contains("call $__nanyx_crashed\n    unreachable", wat)
    Assert.Contains("(start $__nanyx_start)", wat)

[<Fact>]
let ``A generic function imported from another module is specialised where it is called`` () =
    // `List.map` comes from the prelude, inlined into the module with the types its own module gave its nodes.
    let source =
        normalized """def doubled: list(int) -> list(int) = { xs -> list.map(xs, { x -> x * 2 }) }

def positives: list(int) -> list(bool) = { xs -> list.map(xs, { x -> x > 0 }) }
"""
    let _, report = compileWithReport source
    let mapSpecialisations = report.Specialisations |> List.filter (snd >> (=) "nanyx/prelude:list_map") |> List.map fst
    // Named by its annotation's variables in order, `a` then `b`.
    Assert.Equal<string list>([ "nanyx/prelude:list_map#int#int"; "nanyx/prelude:list_map#int#bool" ], mapSpecialisations)
    Assert.Contains("doubled", report.Functions)
    Assert.Contains("positives", report.Functions)

[<Fact>]
let ``A generic function over an open union, and a list's length, go through the core IR`` () =
    // `mapSome` takes any union with `#some`: its rest is the tags of the union it is called with. `xs.length` is a
    // call to `List.length` the type checker recorded as a property.
    let source =
        normalized """def bump: #some(int) | #none -> #some(int) | #none = { o -> mapSome(o, { v -> v + 1 }) }

def count: list(int) -> int = { xs -> xs.length }
"""
    let _, report = compileWithReport source
    Assert.Contains("bump", report.Functions)
    Assert.Contains("count", report.Functions)
    Assert.Contains("nanyx/prelude:mapSome", report.Specialisations |> List.map snd)
    Assert.Contains("nanyx/prelude:list_length", report.Specialisations |> List.map snd)

[<Fact>]
let ``A type variable that nothing constrains is unit in the core IR`` () =
    // The element of `[]` is fixed by nothing: no value of it can be made or inspected.
    let source = "def none: () -> int = { list.length([]) }\n"
    let _, report = compileWithReport source
    Assert.Contains("none", report.Functions)
    Assert.Contains("nanyx/prelude:list_length#unit", report.Functions)

[<Fact>]
let ``A guard's predicate is inlined with the value matched in a local, in the core IR`` () =
    let source =
        normalized """def limit = 10

def size: int -> int = { n ->
  match n
    | { >= limit * 2 } -> 2
    | { >= limit } -> 1
    | else -> 0
}
"""
    let wat, report = compileWithReport source
    Assert.Contains("size", report.Functions)
    // The value matched is given to the predicate on the stack, not set in the guard's local and read back (see
    // `WatPeephole`).
    let instructions =
        (functionText "size" wat).Split '\n' |> Array.map _.Trim() |> Array.filter (fun line -> not (line.StartsWith ";;")) |> String.concat "\n"
    Assert.Matches(@"local\.(get|tee) \$\S+\ncall \$script/main:limit\n(?s:.*)i64\.mul\n(?s:.*)local\.get \$__checked_\d+\ni64\.ge_s", instructions)

[<Fact>]
let ``A function that reads a field of any record is specialised for each layout it is given`` () =
    let source =
        normalized """def nOf = { r -> r.n }

def main = {
  def small = (n = 1)
  nOf(small) + nOf((a = 2, n = 3)) + nOf((a = 4, b = 5, n = 6)) + nOf((n = 7))
}
"""
    let wat, report = compileReleaseWithReport source
    // One specialisation per layout, named by the record's other fields.
    Assert.Equal<string list>([ "nOf#int#rec_"; "nOf#int#rec_a_int"; "nOf#int#rec_a_int_b_int"; "main" ], report.Functions)
    // Each reads `n` from where its layout puts it, rather than looking the field up at run time.
    for name, load in [ "nOf#int#rec_", "i64.load"; "nOf#int#rec_a_int", "i64.load offset=8"; "nOf#int#rec_a_int_b_int", "i64.load offset=16" ] do
        Assert.Contains($"(func ${ownDefinition name} (param $r i32) (result i64)\n    local.get $r\n    {load}\n  )", wat)
    let specialisations = wat.Substring(wat.IndexOf "(func $script/main:nOf#")
    Assert.DoesNotContain("call $__nanyx_open_field", specialisations)

/// What the core IR lowers from `typed`, with no contexts, records or lifted functions.
let private lowerInput (typed: TypedModule) : CoreIrLowerInput.LowerInput =
    { Definitions =
        typed.Module |> List.choose (function Kind (Def (ValueDef(_, name, _, expr))) -> Some (name, expr) | _ -> None)
      Externs = Table.ofMap "Externs" Map.empty
      ExprTypes = Table.ofMap "ExprTypes" typed.ExprTypes
      CalleeTypes = Table.ofMap "CalleeTypes" typed.CalleeTypes
      AssociatedArguments = Table.ofMap "AssociatedArguments" Map.empty
      AssociatedContextVariables = Table.ofMap "AssociatedContextVariables" Map.empty
      DefinitionTypes = Table.ofMap "DefinitionTypes" typed.Types
      ContextParameters = Table.ofMap "ContextParameters" Map.empty
      ContextArguments = fun _ _ _ _ -> Ok []
      VariableArguments = fun _ _ _ -> Map.empty
      FoundMember = fun _ _ _ _ -> None
      LocalCallees = Table.ofMap "LocalCallees" Map.empty
      ContextLayouts = { Plain = Map.empty; Parameterised = Map.empty; Waiting = Set.empty; Capturing = Set.empty }
      AmbientMembers = Table.ofMap "AmbientMembers" Map.empty
      UseKeys = Table.ofMap "UseKeys" Map.empty
      UseBindingContexts = Table.ofMap "UseBindingContexts" Map.empty
      MemberContexts = Table.ofMap "MemberContexts" Map.empty
      BuiltInHoles = TableSet.ofSet "BuiltInHoles" Set.empty
      TopLevelReferences = Table.ofMap "TopLevelReferences" Map.empty
      DefinitionSpans = Table.ofMap "DefinitionSpans" Map.empty
      RecordConstructors = TableSet.ofSet "RecordConstructors" Set.empty
      ShapeWrappers = TableSet.ofSet "ShapeWrappers" Set.empty
      Lifted = Table.ofMap "Lifted" Map.empty
      UnreadMembers = TableSet.ofSet "UnreadMembers" Set.empty
      TopLevel = []
      Exported = []
      NamedTypes = Table.ofMap "NamedTypes" Map.empty
      Dbg = CoreIrLowerInput.PrintedFrom None
      Probes = false
      Units = None
      DimensionPrinters = Table.ofMap "DimensionPrinters" Map.empty
      TypeIds = CoreIrTypeIds.TypeIds()
      TypeDefinitions = Table.ofMap "TypeDefinitions" Map.empty
      UnitOf = fun _ -> null
      ShownOf = fun _ -> None
      NamedOf = fun _ -> None
      PrintedOf = fun _ -> None }

[<Fact>]
let ``Every intermediate value in the core IR is named`` () =
    let input = lowerInput (typedModule "def f = { x, y -> (x + 1) * (y - 2) }\n")
    let lowered = CoreIrLowerModule.lowerModule input (fun _ -> []) id
    let func, _ = lowered.Roots.["f"]
    let printed = CoreIr.Print.func func
    let expected =
        normalized """fn f(x: int, y: int): int =
  let __t3: int = x + 1
  let __t4: int = y - 2
  __t3 * __t4"""
    Assert.Equal(expected, printed)

[<Fact>]
let ``A function of 2,000 statements compiles on a 1 MB stack`` () =
    let statements =
        [ for i in 1 .. 1000 do
              $"  def v{i} = v{i - 1} + 1"
              $"  dbg(\"{{v{i}}}\")" ]
    let source = String.concat "\n" ([ "def main = {"; "  def v0 = 0" ] @ statements @ [ "  v1000"; "}"; "" ])
    let typed = typedModule source
    let _, report = Nanyx.LargeStack.runWithStack (1024 * 1024) (fun () -> transpileTypedModuleWithReport typed)
    Assert.Contains(ownDefinition "main", report.Functions)

[<Fact>]
let ``A script of 2,000 top-level statements compiles on a 1 MB stack`` () =
    let source = String.concat "\n" [ for i in 1 .. 2000 do $"dbg(\"line{i}\")"; "" ]
    let typed = typedModule source
    let wat = Nanyx.LargeStack.runWithStack (1024 * 1024) (fun () -> transpileTypedModuleToWat typed)
    Assert.Contains("line2000", wat)

[<Fact>]
let ``A broken invariant in the emitter is an internal error, said once, that asks for a bug report`` () =
    let input = lowerInput (typedModule "def f = { x -> x + 1 }\n")
    // An emitter that finds the core IR broken, as `CoreIrEmit` does when a temporary is never used.
    let lowered = CoreIrLowerModule.lowerModule input (fun _ -> []) (fun _ -> CoreIr.internalError "a temporary in the core IR is never used")
    match lowered.Failures with
    | [ "f", failure, span ] ->
        let diagnostic = lowerFailureDiagnostic failure span
        Assert.Equal(DiagnosticCodes.BackendInternalError.Code, diagnostic.Code)
        Assert.Equal(
            "The compiler broke one of its own rules (a temporary in the core IR is never used): report it at https://github.com/nanyx-lang/nanyx/issues",
            diagnostic.Message)
    | failures -> Assert.Fail $"Expected one failure in f, got %A{failures}"

[<Fact>]
let ``The check between passes names the pass that left the core IR broken, and checks nothing when it is off`` () =
    // `let __t2 = 1 in 2`: a temporary that is never used, which the emitter refuses.
    let t: CoreIr.Var = { Id = 2; Name = "__t2"; Kind = CoreIr.Temp; Type = CoreIr.IrInt }
    let atom value = CoreIr.Expr.make (CoreIr.Atom(CoreIr.AInt value)) CoreIr.IrInt
    let broken: CoreIr.Function =
        { Name = "g"; Source = "g"; TypeArguments = []; Params = []; Result = CoreIr.IrInt; Body = CoreIr.Expr.make (CoreIr.Let(t, atom 1L, atom 2L)) CoreIr.IrInt; Place = None }
    let was = CoreIrCheck.Enabled
    try
        CoreIrCheck.Enabled <- false
        Assert.Equal<CoreIr.Function list>([ broken ], CoreIrCheck.after "inlining" [ broken ])
        CoreIrCheck.Enabled <- true
        let error = Assert.Throws<CoreIr.InternalError>(fun () -> CoreIrCheck.after "inlining" [ broken ] |> ignore)
        Assert.Equal("a temporary in the core IR is never used, in 'g' after inlining", error.Data0)
    finally
        CoreIrCheck.Enabled <- was

[<Fact>]
let ``A function value that can stop where its type says it can't is an internal error, not wrong code`` () =
    // A caller knows that a function value can stop only from its type (#2558). No program type-checks to this, so it is
    // made in the core IR: `waiting` calls a function value that waits, and `maker` makes a closure over it.
    let waitingTy = CoreIr.IrFunction(CoreIr.IrInt, CoreIr.IrInt, [], true)
    let f: CoreIr.Var = { Id = 1; Name = "f"; Kind = CoreIr.Param; Type = waitingTy }
    let func name parameters result body : CoreIr.Function =
        { Name = name; Source = name; TypeArguments = []; Params = parameters; Result = result; Body = body; Place = None }
    let waiting = func "waiting" [ f ] CoreIr.IrInt (CoreIr.Expr.make (CoreIr.CallClosure(f, [ CoreIr.AInt 1L ], CoreIr.Borrowing)) CoreIr.IrInt)
    let maker (closureTy: CoreIr.IrType) = func "maker" [] closureTy (CoreIr.Expr.make (CoreIr.Atom(CoreIr.AStaticClosure("waiting", 1, closureTy))) closureTy)
    CoreIrSplitPoints.checkFunctionValues "start" [ waiting; maker waitingTy ]
    let error =
        Assert.Throws<CoreIr.InternalError>(fun () ->
            CoreIrSplitPoints.checkFunctionValues "start" [ waiting; maker (CoreIr.IrFunction(CoreIr.IrInt, CoreIr.IrInt, [], false)) ])
    Assert.Equal("the function value `waiting` can stop where it waits, but its type `(int -> int)` says it can't", error.Data0)

[<Fact>]
let ``A temporary read after a call that waits is kept in a local`` () =
    // `let t = 1 in do f(t) in t`, where `f` waits: `t` is read after the state machine stops at the call, so it is kept
    // in a local, as the list a `for` loop over an expression walks is when its body waits (#3511).
    let waitingTy = CoreIr.IrFunction(CoreIr.IrInt, CoreIr.IrInt, [], true)
    let f: CoreIr.Var = { Id = 1; Name = "f"; Kind = CoreIr.Param; Type = waitingTy }
    let t: CoreIr.Var = { Id = 2; Name = "__t2"; Kind = CoreIr.Temp; Type = CoreIr.IrInt }
    let call = CoreIr.Expr.make (CoreIr.CallClosure(f, [ CoreIr.AVar t ], CoreIr.Borrowing)) CoreIr.IrInt
    let body =
        CoreIr.Expr.make
            (CoreIr.Let(t, CoreIr.Expr.make (CoreIr.Atom(CoreIr.AInt 1L)) CoreIr.IrInt, CoreIr.Expr.make (CoreIr.Do(call, CoreIr.Expr.make (CoreIr.Atom(CoreIr.AVar t)) CoreIr.IrInt)) CoreIr.IrInt))
            CoreIr.IrInt
    let func: CoreIr.Function = { Name = "g"; Source = "g"; TypeArguments = []; Params = [ f ]; Result = CoreIr.IrInt; Body = body; Place = None }
    let plan = (CoreIrSplitPoints.plan Set.empty false func).Value
    Assert.Equal<int list>([ t.Id ], plan.Saved.[1] |> List.map _.Id)
    Assert.Contains(t.Id, plan.StoredTemps)
