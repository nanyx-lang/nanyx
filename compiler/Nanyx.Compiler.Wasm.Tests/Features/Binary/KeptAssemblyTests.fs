[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Binary.KeptAssembly

open Xunit
open NyxCompiler
open Transpiler.Wasm
open Transpiler.Wasm.Backend

// A process that keeps its builds (`LastBuild`) assembles a module after the one before it: a function written as that
// module wrote it is not read or written again (`WatSyntax.readKeeping`, `WasmBinary.assemble`), and the module is the
// one assembling the text afresh gives, byte for byte.

/// A module of three functions, the last of which calls the others: `before` is fields written ahead of them, `first`
/// the first's body, and `signature` the type `$binary` names.
let private moduleOf (before: string) (signature: string) (first: string) =
    $"""(module
  (type $binary (func {signature}))
  (import "env" "log" (func $log (param i32)))
  (table $table 2 funcref)
  (global $count (mut i32) (i32.const 0))
  {before}
  (func $first (param $x i32) (result i32)
    {first})
  (func $second (type $binary)
    (i32.add (local.get 0) (global.get $count)))
  ;;@name third third
  (func $third (export "third") (result i32)
    (local $kept i32)
    ;;@ main.nyx:3:1
    (local.set $kept (call $first (i32.const 1)))
    (call $log (local.get $kept))
    (block $out (result i32)
      (call_indirect $table (param i32 i32 i32) (result i32) (i32.const 1) (i32.const 2) (i32.const 3) (i32.const 0))))
  (elem (i32.const 0) $first $second)
)
"""

let private plain = moduleOf "" "(param i32 i32) (result i32)" "(local.get $x)"

/// What assembling each of `texts` in turn gives while builds are kept, having checked each against the text assembled
/// afresh, with how many fields and bodies were given from those kept for each.
let private assembledInTurn (texts: string list) : (int * int) list =
    let afresh = texts |> List.map WasmBinary.assemble
    LastBuild.Enabled <- true
    try
        (texts, afresh)
        ||> List.map2 (fun text expected ->
            let fields, bodies = WatSyntax.FieldsKept, WasmBinary.BodiesKept
            // A copy, as the binary of a text assembled before, the same object, is kept whole.
            Assert.Equal<byte array>(expected, WasmBinary.assemble (System.String(text.ToCharArray())))
            WatSyntax.FieldsKept - fields, WasmBinary.BodiesKept - bodies)
    finally
        LastBuild.Enabled <- false

[<Fact>]
let ``Kept assembly - a function written as before is neither read nor written again`` () =
    let edited = moduleOf "" "(param i32 i32) (result i32)" "(i32.mul (local.get $x) (i32.const 2))"
    match assembledInTurn [ plain; edited ] with
    // The module's other seven fields, and the bodies of its other two functions.
    | [ _; kept ] -> Assert.Equal((7, 2), kept)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept assembly - a function whose callee has another index is written again`` () =
    let shifted = moduleOf "(func $new (result i32) (i32.const 7))" "(param i32 i32) (result i32)" "(local.get $x)"
    match assembledInTurn [ plain; shifted ] with
    // `$third` calls `$first`, which is one further on; the other two call nothing.
    | [ _; (fields, bodies) ] ->
        Assert.Equal(8, fields)
        Assert.Equal(2, bodies)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept assembly - a function whose type is written with another parameter is written again`` () =
    let wider = moduleOf "" "(param i32 i32 i32) (result i32)" "(local.get $x)"
    match assembledInTurn [ plain; wider ] with
    // `$second` is of the type; `$third` writes out a type that is now the module's first, not its last.
    | [ _; (_, bodies) ] -> Assert.Equal(1, bodies)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept assembly - text that is not one module is read as it always was`` () =
    LastBuild.Enabled <- true
    try
        Assert.Throws<WasmBinary.WasmAssemblyError>(fun () -> WasmBinary.assemble "(func)" |> ignore) |> ignore
        Assert.Throws<WatSyntax.WatSyntaxError>(fun () -> WasmBinary.assemble "(module (func $f (i32.const 1)" |> ignore) |> ignore
    finally
        LastBuild.Enabled <- false

let private textOf (source: string) : string =
    match CodeGen.tryTranspileTypedModuleWith { WasmOptions.Default with Places = true } (Compiler.compile source).Typed.Value with
    | Ok text -> text
    | Error diagnostic -> failwith diagnostic.Message

[<Fact>]
let ``Kept assembly - a program assembled after an edit is the program assembled afresh`` () =
    let program (body: string) = $"def double = {{ x -> x * 2 }}\ndef shown = {{ x -> \"got \" + toString(double(x)) }}\ndef main = {{ -> {body} }}\n"
    let texts =
        [ program "println(shown(1))"
          program "println(shown(2) + \"!\")"
          program "println(toString([1, 2, 3].map(double)))"
          program "println(shown(1))" ]
        |> List.map textOf
    let kept = assembledInTurn texts
    // Most of each program is the library's functions, written as before.
    Assert.All(List.tail kept, fun (_, bodies) -> Assert.True(bodies > 5, $"%A{kept}"))
