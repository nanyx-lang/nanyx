module Nanyx.Compiler.Tests.Features.Intervals

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// The prelude's `Interval(a)`: the values of an ordered type between two ends (see the Intervals and ranges page).

[<Fact>]
let ``An interval is made of any ordered type`` () =
    let source =
        normalized """def ints = Interval.of(1, 10)
def floats = Interval.between(0.0, 1.0)
def instants = Interval.after(Instant.epoch)
def strings = Interval.before("m")
"""
    Assert.Equal<string list>(
        [ "Interval(int)"; "Interval(float)"; "Interval(Instant)"; "Interval(string)" ],
        typesOf source [ "ints"; "floats"; "instants"; "strings" ])

[<Fact>]
let ``An interval's length is its type's delta`` () =
    let source =
        normalized """def ints = Interval.of(1, 10) \Interval.length
def instants = Interval.between(Instant.epoch, Instant.epoch \shift(1d)) \Interval.length
"""
    Assert.Equal<string list>([ "#some(int) | #unbounded"; "#some(Time(int)) | #unbounded" ], typesOf source [ "ints"; "instants" ])

[<Fact>]
let ``A for loop counts through an interval of an Enumerable type, and not of any other`` () =
    Assert.Empty((Compiler.compile (normalized "for Interval.of(1, 3) | n -> println(n)\n")).Diagnostics)
    let code, message, _ = onlyDiagnostic (normalized "for Interval.of(0.0, 1.0) | x -> println(\"a step\")\n")
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Contains("Enumerable(float)", message)

[<Fact>]
let ``An interval of a type with no step can be counted through in steps of its delta`` () =
    let source =
        normalized """def floats = Interval.of(0.0, 1.0) \Interval.by(0.25)
def instants = Interval.between(Instant.epoch, Instant.epoch \shift(1d)) \Interval.by(15min)
"""
    Assert.Equal<string list>([ "seq(float)"; "seq(Instant)" ], typesOf source [ "floats"; "instants" ])
