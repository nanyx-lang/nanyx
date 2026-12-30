[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.FunctionMemo

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A function `name` that gives `value`.
let private giving (name: string) (value: int64) : CoreIr.Function =
    { Name = name
      Source = name
      TypeArguments = []
      Params = []
      Result = CoreIr.IrInt
      Body = CoreIr.Expr.make (CoreIr.Atom(CoreIr.AInt value)) CoreIr.IrInt
      Place = None }

[<Fact>]
let ``A pass kept with each function makes it once, and gives back the same object for the same function`` () =
    let mutable made = 0
    let renamed = FunctionMemo.Memo(fun f -> made <- made + 1; { f with Name = f.Name + "_2" })
    let f = giving "f" 1L
    let first = renamed.Of f
    Assert.Same(first, renamed.Of f)
    Assert.Equal(1, made)
    // An equal function that is another object is another function to the memo: it makes it again.
    let again = renamed.Of(giving "f" 1L)
    Assert.Equal(first, again)
    Assert.NotSame(first, again)
    Assert.Equal(2, made)

[<Fact>]
let ``A pass kept for a context makes the function again for another context, and a context that hasn't changed is the same object`` () =
    let mutable made = 0
    let named = FunctionMemo.MemoFor(fun (suffix: string list) f -> made <- made + 1; { f with Name = f.Name + String.concat "" suffix })
    let interned = FunctionMemo.Interned<string list>()
    let f = giving "f" 1L
    let context = interned.Of [ "_a" ]
    let first = named.Of(context, f)
    // Worked out afresh, an equal context is given back as the one before, which finds what was made for it.
    Assert.Same(first, named.Of(interned.Of [ "_a" ], f))
    Assert.Equal(1, made)
    let other = named.Of(interned.Of [ "_b" ], f)
    Assert.Equal("f_b", other.Name)
    Assert.Equal(2, made)

[<Fact>]
let ``A pass kept for the facts it read makes the function again only when they change`` () =
    let mutable made = 0
    let counted = FunctionMemo.MemoWhen<int list, CoreIr.Function>()
    let f = giving "f" 1L
    let count (facts: int list) = counted.Of(f, facts, fun () -> made <- made + 1; { f with Name = $"f{facts}" })
    let first = count [ 1; 2 ]
    // Facts worked out afresh, equal but another object, find what was made for them.
    Assert.Same(first, count [ 1; 2 ])
    Assert.Equal(1, made)
    Assert.NotSame(first, count [ 1; 3 ])
    Assert.Equal(2, made)

[<Fact>]
let ``A program compiled again after an edit, with each pass kept with its functions, is the program compiled afresh`` () =
    let program (step: string) =
        $"""def double = {{ n: int -> n * 2 }}

def step = {{ n: int -> {step} }}

def label = {{ n: int -> if n > 10 then #big("<{{n}}>") else #small(n) }}

def describe = {{ n: int -> match label(step(double(n))) {{ #big(text) -> text; #small(k) -> "{{k}}" }} }}

def main = {{ -> println(describe(3)) }}
"""
    let options = { WasmOptions.Default with Places = true }
    let afresh = transpileWatWith options (program "n + 100")
    LowerCache.Enabled <- true
    InlineCache.Enabled <- true
    EmitCache.Enabled <- true
    try
        transpileWatWith options (program "n + 1") |> ignore
        transpileWatWith options (program "n + 1") |> ignore
        Assert.Equal(afresh, transpileWatWith options (program "n + 100"))
        // And again, the functions the edit didn't touch being the objects they were: none is written again, and the
        // module is the one written before (see `KeptTail`).
        let fast, written = KeptTail.Fast, KeptTail.Written
        Assert.Equal(afresh, transpileWatWith options (program "n + 100"))
        Assert.Equal((fast + 1, written), (KeptTail.Fast, KeptTail.Written))
    finally
        LowerCache.Enabled <- false
        InlineCache.Enabled <- false
        EmitCache.Enabled <- false

[<Fact>]
let ``The passes after lowering give a function back as the object they gave before, for the same function`` () =
    // Each pass keeps what it made of a function by the function itself, so one pass that makes a new object of a
    // function it was given before has every pass after it make that function again, on every build.
    // Without inlining, whose own cache finds a function by its value and so hides a pass before it that doesn't.
    let functions = [ giving "f" 1L; giving "g" 2L ]
    let optimised () =
        let definitions, _, _, _ = CodeGenCoreIr.optimised { WasmOptions.Default with Inline = false } Set.empty [ "f"; "g" ] functions None
        definitions
    let first = optimised ()
    let again = optimised ()
    Assert.Equal<string list>([ "f"; "g" ], first |> List.map _.Name)
    Assert.Equal(first.Length, again.Length)
    List.iter2 (fun (before: CoreIr.Function) (after: CoreIr.Function) -> Assert.Same(before, after)) first again
