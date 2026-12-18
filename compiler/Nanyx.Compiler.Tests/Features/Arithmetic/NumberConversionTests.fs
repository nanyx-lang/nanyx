module Nanyx.Compiler.Tests.Features.NumberConversions

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A conversion that keeps every value gives the value, and any other an option of it`` () =
    let source =
        """
def widened = Int32.toInt
def unsigned = UInt8.toInt16
def narrowed = int.toUInt8
def signChanged = Int8.toUInt64
def float = UInt64.toFloat
def single = int.toFloat32
"""
    Assert.Equal<string list>(
        [ "Int32 -> int"
          "UInt8 -> Int16"
          "int -> #some(UInt8) | #outOfRange"
          "Int8 -> #some(UInt64) | #outOfRange"
          "UInt64 -> float"
          "int -> Float32" ],
        typesOf source [ "widened"; "unsigned"; "narrowed"; "signChanged"; "float"; "single" ])

[<Fact>]
let ``A floating-point number converts to an int as a mode says, or to the other floating-point type`` () =
    let source =
        """
def whole = { (x: float) -> float.toInt(x, #round) }
def maybe = { (x: Float32) -> Float32.tryToInt(x, #floor) }
def single = float.toFloat32
def double = Float32.toFloat
"""
    Assert.Equal<string list>(
        [ "float -> int"; "Float32 -> #some(int) | #outOfRange"; "float -> Float32"; "Float32 -> float" ],
        typesOf source [ "whole"; "maybe"; "single"; "double" ])
