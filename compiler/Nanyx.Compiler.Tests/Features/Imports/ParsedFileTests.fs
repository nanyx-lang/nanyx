module Nanyx.Compiler.Tests.Features.ParsedFiles

open Xunit
open NyxCompiler

/// A path no other test reads, so that what is kept of it is this test's alone.
let private path () = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"parsed-{System.Guid.NewGuid():N}.nyx")

let private source = "module demo\n\nexport def one = 1\n"

[<Fact>]
let ``A file read twice from the same text is parsed once`` () =
    let file = path ()
    let first = ParsedFiles.read file source
    Assert.Same(first, ParsedFiles.read file source)

[<Fact>]
let ``A file read from other text is parsed again`` () =
    let file = path ()
    let first = ParsedFiles.read file source
    Assert.NotSame(first, ParsedFiles.read file (source + "\nexport def two = 2\n"))

[<Fact>]
let ``A check takes the parse a read kept, and the next to ask has another`` () =
    // A module's check owns its syntax: a second check of the file must have nodes with ids of their own.
    let file = path ()
    let read = ParsedFiles.read file source
    Assert.Same(read, ParsedFiles.take file source)
    Assert.NotSame(read, ParsedFiles.take file source)
    Assert.NotSame(read, ParsedFiles.read file source)

[<Fact>]
let ``A file parsed afresh is not the parse a read kept, which is let go`` () =
    let file = path ()
    let read = ParsedFiles.read file source
    Assert.NotSame(read, ParsedFiles.afresh file source)
    Assert.NotSame(read, ParsedFiles.take file source)
