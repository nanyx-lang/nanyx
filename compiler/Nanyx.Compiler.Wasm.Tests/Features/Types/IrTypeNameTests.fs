/// A type's name, as `IrType.mangle` and `IrType.show` write it, is built once for each type: it is as long as all of its
/// parts', and a large program asks for the names of its types again and again, as it names each drop function and
/// specialisation. `nanyx.lint`'s lint build spent a fifth of its compile building them (#3276).
module TranspilerWasmTests.Features.Types.IrTypeNames

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.CoreIr

/// A group of six recursive types, each a record of an id and a union over the others, as a syntax tree's are: a new
/// instance each time.
let private makeGroup () =
    let body i =
        IrRecord [ "id", IrInt
                   "kind", IrTags [ "leaf", Some IrInt; "one", Some(IrSelf(0, (i + 1) % 6)); "many", Some(IrList(IrSelf(0, (i + 2) % 6))) ] ]
    IrRecursive(0, List.init 6 body)

let private group = makeGroup ()

/// How many names `name` builds.
let private built (name: unit -> string) =
    let before = IrType.nameCount ()
    name () |> ignore
    IrType.nameCount () - before

[<Fact>]
let ``A type's name is built once, and a type around it builds only its own`` () =
    Assert.True(built (fun () -> IrType.mangle group) > 0L)
    Assert.Equal(0L, built (fun () -> IrType.mangle group))
    // A list of the group is a name around the group's: only the list's own is built.
    Assert.Equal(1L, built (fun () -> IrType.mangle (IrList group)))
    Assert.True(built (fun () -> IrType.show group) > 0L)
    Assert.Equal(0L, built (fun () -> IrType.show group))

[<Fact>]
let ``A type's name is the same kept as built`` () =
    // A copy is another instance, whose name is built afresh.
    Assert.Equal(IrType.mangle group, IrType.mangle (makeGroup ()))
    Assert.Equal(IrType.show group, IrType.show (makeGroup ()))
