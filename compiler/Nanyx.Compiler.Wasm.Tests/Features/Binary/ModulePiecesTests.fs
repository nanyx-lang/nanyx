[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Binary.ModulePieces

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend

// The backend keeps a module's text in pieces, each of the program's functions and the rest (`ModulePieces`), so that
// what is made of a function's text, which is the object it was at the build before where the function is unchanged,
// is kept with it: the functions it refers to that may be left out, its text with its data's addresses, and what it
// reads as. The text is joined from them once, and is the text the whole made before.

let private first = "  (func $first (result i32)\n    (i32.const 1))"
let private second = "  (func $second (result i32)\n    (call $first))"

/// A module with a function of its own ahead of where `functions` go.
let private piecesOf (functions: string list) : ModulePieces.Module =
    { Rest = $"(module\n  (func $own (result i32)\n    (i32.const 7))\n\n{ModulePieces.functionsField}\n)"
      Functions = functions }

[<Fact>]
let ``Module pieces - the text is the rest with the functions where they go, a blank line between each two`` () =
    let pieces = piecesOf [ first; second ]
    let text = ModulePieces.join pieces
    Assert.Equal($"(module\n  (func $own (result i32)\n    (i32.const 7))\n\n{first}\n\n{second}\n)", text)
    Assert.Equal(Some pieces, ModulePieces.tryOf text)
    // Another text that reads the same was joined from nothing.
    Assert.Equal(None, ModulePieces.tryOf (System.String(text.ToCharArray())))

[<Fact>]
let ``Module pieces - a module assembled from its pieces is the one its text gives, and a function kept isn't read again`` () =
    let afresh = WasmBinary.assemble (System.String((ModulePieces.join (piecesOf [ first; second ])).ToCharArray()))
    LastBuild.Enabled <- true
    try
        Assert.Equal<byte array>(afresh, WasmBinary.assemble (ModulePieces.join (piecesOf [ first; second ])))
        let fields, bodies = WatSyntax.FieldsKept, WasmBinary.BodiesKept
        // The same two functions, the same objects, joined again into a new text.
        Assert.Equal<byte array>(afresh, WasmBinary.assemble (ModulePieces.join (piecesOf [ first; second ])))
        // The rest's two fields, its function and where the functions go, and the two functions kept apart, read the
        // build before; and the three functions' bodies, written then.
        Assert.Equal((4, 3), (WatSyntax.FieldsKept - fields, WasmBinary.BodiesKept - bodies))
    finally
        LastBuild.Enabled <- false

[<Fact>]
let ``Module pieces - a function's text keeps its addresses' text until its data moves`` () =
    let token = DataAddresses.token (DataAddresses.StringLiteral "kept apart")
    let text = $"  (func $f (result i32)\n    (i32.const {token}))"
    let mutable address = 64
    let addressOf (_: DataAddresses.DataAddress) = address
    let placed = DataAddresses.resolveKept addressOf text
    Assert.Equal("  (func $f (result i32)\n    (i32.const 64))", placed)
    Assert.Same(placed, DataAddresses.resolveKept addressOf text)
    address <- 72
    Assert.Equal("  (func $f (result i32)\n    (i32.const 72))", DataAddresses.resolveKept addressOf text)

[<Fact>]
let ``Module pieces - a drop function only a function kept apart refers to is not left out`` () =
    let dropOf (name: string) = $"  (func $__nanyx_drop_{name} (param i32))"
    let rest (drops: string list) =
        let written = drops |> List.map dropOf |> String.concat "\n\n"
        $"(module\n{written}\n\n{ModulePieces.functionsField}\n\n  (func $__nanyx_start)\n)"
    let caller = "  (func $caller\n    (call $__nanyx_drop_a (i32.const 0))\n    (call $__nanyx_alloc (i32.const 8)))"
    // What the caller refers to that may be left out: not the allocator, which never is.
    Assert.Equal<string array>([| "$__nanyx_drop_a" |], WatUnreferenced.referencesIn caller)
    Assert.Equal(rest [ "a" ], WatUnreferenced.pruneWith (WatUnreferenced.referencesIn caller) (rest [ "a"; "b" ]))
    // The same text with the caller in it is pruned the same.
    let whole (drops: string list) = (rest drops).Replace(ModulePieces.functionsField, caller)
    Assert.Equal(whole [ "a" ], WatUnreferenced.pruneWith Seq.empty (whole [ "a"; "b" ]))
