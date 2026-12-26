module TranspilerWasmTests.Features.Core.MachineCompiler

open System.Runtime.InteropServices
open Xunit
open Nanyx.Runtime
open TranspilerWasmTestHelpers

// Which of Wasmtime's compilers turns a program the compiler runs into the machine's code (see `ProgramStack.compiler`).

[<Fact>]
let ``A program the compiler runs is compiled by Winch on x86-64, and by Cranelift elsewhere or when asked`` () =
    let asked = System.Environment.GetEnvironmentVariable "NANYX_WASM_COMPILER"
    let expected =
        if RuntimeInformation.ProcessArchitecture = Architecture.X64 && not (System.String.Equals(asked, "cranelift", System.StringComparison.OrdinalIgnoreCase)) then ProgramStack.Winch
        else ProgramStack.Cranelift
    Assert.Equal(expected, ProgramStack.compiler)

[<Fact>]
let ``An engine that optimises and one that doesn't run a program to the same result`` () =
    // A loop of tail calls deeper than any stack, which Winch makes only where it is asked for them.
    let wat = """(module
  (func $count (param $n i64) (param $acc i64) (result i64)
    (if (result i64) (i64.eqz (local.get $n))
      (then (local.get $acc))
      (else (return_call $count (i64.sub (local.get $n) (i64.const 1)) (i64.add (local.get $acc) (i64.const 2))))))
  (func (export "run") (result i64) (call $count (i64.const 3000000) (i64.const 0))))"""
    let run (makeEngine: (Wasmtime.Config -> Wasmtime.Config) -> Wasmtime.Engine) =
        use engine = makeEngine id
        use ``module`` = Wasmtime.Module.FromText(engine, "counting", wat)
        use linker = new Wasmtime.Linker(engine)
        use store = new Wasmtime.Store(engine)
        let instance = linker.Instantiate(store, ``module``)
        ProgramStack.run (fun () -> instance.GetFunction<int64>("run").Invoke())
    Assert.Equal(6000000L, run ProgramStack.engine)
    Assert.Equal(6000000L, run ProgramStack.optimisingEngine)