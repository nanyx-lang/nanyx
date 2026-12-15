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

/// How many names `name` builds.
let private built (name: unit -> string) =
    let before = IrType.nameCount ()
    name () |> ignore
    IrType.nameCount () - before

[<Fact>]
let ``A type's name is built once, and a type around it builds only its own`` () =
    // A group of its own, whose names no other test has built.
    let group = makeGroup ()
    // The group, each of its six records, their unions, and the lists in them.
    Assert.Equal(19L, built (fun () -> IrType.mangle group))
    Assert.Equal(0L, built (fun () -> IrType.mangle group))
    // A list of the group is a name around the group's: only the list's own is built.
    Assert.Equal(1L, built (fun () -> IrType.mangle (IrList group)))
    Assert.Equal(19L, built (fun () -> IrType.show group))
    Assert.Equal(0L, built (fun () -> IrType.show group))
    // The names are kept with the instance, which is alive to here.
    System.GC.KeepAlive group

[<Fact>]
let ``A type's name is the same kept as built`` () =
    let group = makeGroup ()
    // A copy is another instance, whose name is built afresh.
    Assert.Equal(IrType.mangle group, IrType.mangle (makeGroup ()))
    Assert.Equal(IrType.show group, IrType.show (makeGroup ()))

[<Fact>]
let ``A type whose name would be long is named by a hash of it, and a short one is written out`` () =
    // Every name that holds a type's, and every call to it, is written out in the module's text, which each pass after
    // emitting reads again: a handler's state, its union of tags and its contexts made names of hundreds of characters.
    let tags (names: string list) = IrTags (names |> List.map (fun name -> name, Some IrString))
    let long = tags [ "alreadyExists"; "cancelled"; "isDirectory"; "notDirectory"; "notFound"; "permissionDenied" ]
    let other = tags [ "alreadyExists"; "cancelled"; "isDirectory"; "notDirectory"; "notFound"; "permissionDeniedd" ]
    Assert.Equal("list_string", IrType.mangle (IrList IrString))
    Assert.True(IrType.mangle long |> String.length <= IrType.mangledLimit)
    Assert.StartsWith("h_", IrType.mangle long)
    Assert.NotEqual<string>(IrType.mangle long, IrType.mangle other)
    // A type around a long one names it by its hash too.
    Assert.Equal($"list_{IrType.mangle long}", IrType.mangle (IrList long))
