/// A test build's module (see `NyxCompiler.Package.testResult`): its program, whose entry point runs the test at the
/// index its host gives it, with each test listed at its index in the `nanyx.tests` section (see `WasmBinary.withTests`),
/// so that the runtime can choose one by its name, and say where it is.
module Transpiler.Wasm.TestBuild

open NyxCompiler
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend

/// The module each test build's root was last assembled into, by the options it was compiled with, kept while the root is
/// when builds are (see `LastBuild`): a test run of a program nobody has edited since the last is given the very root
/// (see `NyxCompiler.Package.testResult`), and so the very module, which the runtime has compiled already (see
/// `Nanyx.Runtime.WasmTester`).
let private assembled =
    System.Runtime.CompilerServices.ConditionalWeakTable<TypedModule, WasmOptions * Result<byte array, Diagnostic>>()

/// The module, in the binary format, of a test build whose root `typed` is, compiled with `options`, its `dbg`s and
/// crashes given to the runtime, listing the root's `Tests`, each test's place from 1 and its file named as
/// `options.SourceRoot` names files (see `PackageModules.shownFile`); or what the backend can't compile, at its place
/// in the source, a doc test's in its doc comment (#4005).
/// `options` as a test build is compiled with them: the runner takes each `dbg` a test reaches, and keeps it with what
/// the test prints, and a crash's message, which it reports (see `Nanyx.Runtime.WasmTester`).
let private asBuilt (options: WasmOptions) = { options with DbgToEmbedder = true; CrashToRuntime = true }

/// For each test of `typed.Tests`, in their order, its stamp: the number of the last build, of those this process has
/// made of these tests with `options`, that changed a function the test can reach (see `TestChanges`). A test whose
/// stamp is the one it last ran with runs what it ran then. None unless builds are kept from one to the next, as
/// `--watch` keeps them, and `assemble` has built `typed`.
let stamps (options: WasmOptions) (typed: TypedModule) : int64 list option = TestChanges.stampsOf (asBuilt options) typed

let rec assemble (options: WasmOptions) (typed: TypedModule) : Result<byte array, Diagnostic> =
    let typed = RootProgram.ofModule typed
    match assembled.TryGetValue typed with
    | true, (earlier, result) when LastBuild.Enabled && earlier = options -> result
    | _ ->
        let result = assembleAfresh options typed
        if LastBuild.Enabled then assembled.AddOrUpdate(typed, (options, result))
        result

and private assembleAfresh (options: WasmOptions) (typed: TypedModule) : Result<byte array, Diagnostic> =
    let typed = RootProgram.ofModule typed
    let shown = NyxCompiler.PackageModules.shownFile options.SourceRoot
    // The text is assembled from its pieces, and a process that keeps its builds never joins them.
    tryTranspilePiecesWith (asBuilt options) typed
    |> Result.mapError DocTests.originalDiagnostic
    |> Result.map (fun pieces ->
        WasmBinary.assembleEditedPieces pieces
        |> WasmBinary.withTests (
            typed.Tests
            |> List.map (fun test ->
                { Module = test.Module
                  Name = test.Name
                  File = shown test.Span.File
                  Line = test.Span.StartLine + 1
                  Column = test.Span.StartColumn + 1
                  Io = test.Io
                  Crashes = test.Crashes
                  Row = test.Row })))
