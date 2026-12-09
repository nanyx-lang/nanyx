/// A foreign function declared with `@extern` is an import of the module, called directly (#1424, see
/// docs/src/content/deep-dives/foreign-functions.md).
module TranspilerWasmTests.Features.Hosts.Externs

open Xunit
open NyxCompiler
open Nanyx.Runtime
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A test host's source: its imports, `writeStdout` (see `hostWriteStdout`), then `body`.
let private host (body: string) =
    "module test.host\n\nimport (\n  nanyx/host\n  nanyx/host\n)\n\n" + hostWriteStdout + "\n" + body

/// A host that calls WASI's `args_sizes_get` twice, and writes what it returned each time: 0, for success.
let private argsSizes =
    host
        """
@extern("wasi_snapshot_preview1", "args_sizes_get")
def argsSizesGet: [HostRuntime] (Int32, Int32) -> Int32

def sizes = { -> argsSizesGet(0, 4) }

writeStdout("{sizes()} {argsSizesGet(0, 4)}")
"""

[<Fact>]
let ``An extern is one import of the module, however many places call it`` () =
    let wat = hostWatWith WasmOptions.Default argsSizes
    Assert.Equal(1, countOccurrences "(import \"wasi_snapshot_preview1\" \"args_sizes_get\"" wat)
    Assert.Contains("(func $args_sizes_get (param i32 i32) (result i32))", wat)
    Assert.Contains("call $args_sizes_get", wat)

[<Fact>]
let ``A host calls an extern of a WASI function, which the CLI's runtime provides`` () =
    Assert.Equal(Ok "0 0", runHost [ "test" ] (hostWatWith WasmOptions.Default argsSizes))

[<Fact>]
let ``An extern is passed as a function value, and called through it`` () =
    let source =
        host
            """
@extern("wasi_snapshot_preview1", "args_sizes_get")
def argsSizesGet: [HostRuntime] (Int32, Int32) -> Int32

def call: [HostRuntime] ([HostRuntime] (Int32, Int32) -> Int32) -> Int32 = { f -> f(0, 4) }

writeStdout("{call(argsSizesGet)}")
"""
    let wat = hostWatWith WasmOptions.Default source
    Assert.Equal(1, countOccurrences "(import \"wasi_snapshot_preview1\" \"args_sizes_get\"" wat)
    Assert.Equal(Ok "0", runHost [ "test" ] wat)

[<Fact>]
let ``An extern takes and returns each of the value types`` () =
    let source =
        host
            """
@extern("test", "numbers")
def numbers: [HostRuntime] (Int32, Int64, Float32, Float64) -> Float64

@extern("test", "nothing")
def nothing: [HostRuntime] () -> ()

nothing()
writeStdout("{numbers(1, 2, 3.0, 4.0)}")
"""
    let wat = hostWatWith WasmOptions.Default source
    Assert.Contains("""(import "test" "numbers" (func $import_test_numbers (param i32 i64 f32 f64) (result f64)))""", wat)
    Assert.Contains("""(import "test" "nothing" (func $import_test_nothing))""", wat)
    // The module is valid: it fails only because nothing provides the imports.
    match runHost [ "test" ] wat with
    | Error(Trapped(message, _)) -> Assert.Contains("test", message)
    | other -> failwith $"Expected a failure to instantiate, got %A{other}"

[<Fact>]
let ``An extern the runtime doesn't provide fails when the module is instantiated, naming the import`` () =
    let source =
        host
            """
@extern("elsewhere", "missing")
def missing: [HostRuntime] () -> Int32

writeStdout("{missing()}")
"""
    match runHost [ "test" ] (hostWatWith WasmOptions.Default source) with
    | Error(Trapped(message, _)) -> Assert.Contains("elsewhere", message); Assert.Contains("missing", message)
    | other -> failwith $"Expected a failure to instantiate, got %A{other}"

[<Fact>]
let ``A runtime function that throws stops the program with the exception's type and .NET stack`` () =
    let source =
        host
            """
@extern("nanyx:http", "start")
def start: [HostRuntime] (Int32, Int32) -> Int32

writeStdout("{start(-8, 16)}")
"""
    match runHost [ "test" ] (hostWatWith WasmOptions.Default source) with
    | Error(Trapped(message, _)) ->
        Assert.Contains("ArgumentOutOfRangeException", message)
        Assert.Contains("HttpImport", message)
    | other -> failwith $"Expected the runtime's exception, got %A{other}"

[<Fact>]
let ``An extern of a function the runtime imports, with another type, is an error that says the runtime's`` () =
    let source =
        normalized
            """module test.host

import nanyx/host

@extern("wasi_snapshot_preview1", "fd_write")
def fdWrite: [HostRuntime] Int32 -> Int32

dbg(fdWrite(1))
"""
    let consoleHostFile = System.IO.Path.Combine(ShippedPackages.directoryOf Hosts.consolePackage, "src", "cli.host.nyx")
    let result = Compiler.compileFrom Linters.none (SourceFile consoleHostFile) source
    Assert.Empty(result.Diagnostics)
    match tryTranspileTypedModuleToWat result.Typed.Value with
    | Error diagnostic ->
        Assert.Equal(DiagnosticCodes.ConflictingExterns.Code, diagnostic.Code)
        Assert.StartsWith("""A foreign function imports "fd_write" from "wasi_snapshot_preview1" with another type than the runtime's: declare it as `""", diagnostic.Message)
    | Ok _ -> Assert.Fail "Expected the backend to report the conflicting import"