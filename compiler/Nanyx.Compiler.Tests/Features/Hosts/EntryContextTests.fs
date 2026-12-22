/// The host fixes the contexts its entry point has, as a written type fixes a def's: an entry point that writes no type
/// and needs a context the host doesn't provide is told so at each call that needs it, not at `@entry`.
module Nanyx.Compiler.Tests.Features.Hosts.EntryContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// A module with a scoped context, `Tx`, private to its module block, and `entry` after it.
let private withTx (entry: string) =
    $"module main\n\nmodule transactions =\n  export scoped context Tx = private ()\n\nimport transactions\n\n{entry}"

[<Fact>]
let ``A call in an entry point that needs a context the host doesn't provide is the error, at the call`` () =
    let source =
        withTx "@entry\ndef main = {\n  def writeToDb: [Tx, Console] string -> () = { item -> println(\"Wrote {item}\") }\n\n  writeToDb(\"Hi\")\n}\n"
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.Equal(
        "'writeToDb' requires the context 'Tx', which the host 'nanyx.cli.host/cli.host' doesn't provide to the entry point 'main': make the call inside a call that supplies 'Tx'",
        message)
    Assert.Equal("writeToDb", text)

[<Fact>]
let ``The error at the call points back at @entry, with the contexts the host provides`` () =
    let source = withTx "def writeToDb: [Tx] () -> () = { () }\n\n@entry\ndef main = {\n  writeToDb()\n}\n"
    let diagnostic = Assert.Single((Compiler.compile source).Diagnostics)
    let span, note = Assert.Single(diagnostic.Related)
    Assert.Equal("@entry", textAt (normalized source) span)
    Assert.Equal("'main' is the entry point, which the host runs with [Async, Clock, Console, Env, FileSystem, Http, MemoryCache, Random, Tcp]", note)

[<Fact>]
let ``Each call that needs the context is an error, through a def that writes no type too`` () =
    let source =
        withTx "def writeToDb: [Tx] () -> () = { () }\n\ndef save = { writeToDb() }\n\n@entry\ndef main = {\n  save()\n  writeToDb()\n}\n"
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.EntryDoesNotFitHost.Code, "save"; DiagnosticCodes.EntryDoesNotFitHost.Code, "writeToDb" ],
        reportedAt source)

[<Fact>]
let ``A call to a local def that writes no type is where the entry point needs what the def does`` () =
    let source =
        withTx "def writeToDb: [Tx] () -> () = { () }\n\n@entry\ndef main = {\n  def twice = {\n    writeToDb()\n    writeToDb()\n  }\n\n  twice()\n}\n"
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.StartsWith("'twice' requires the context 'Tx'", message)
    Assert.Equal("twice", text)

[<Fact>]
let ``An entry point of another shape is still the error at @entry`` () =
    let source = withTx "def writeToDb: [Tx] () -> () = { () }\n\n@entry\ndef main = { name: string -> writeToDb() }\n"
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.StartsWith("It doesn't fit the host 'nanyx.cli.host/cli.host'", message)
    Assert.Equal("@entry", text)

[<Fact>]
let ``An entry point whose type writes a context the host doesn't provide is still the error at @entry`` () =
    let source = withTx "def writeToDb: [Tx] () -> () = { () }\n\n@entry\ndef main: [Tx] () -> () = { writeToDb() }\n"
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.Contains("it doesn't provide 'main.transactions.Tx'", message)
    Assert.Equal("@entry", text)
