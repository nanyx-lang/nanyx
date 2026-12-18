module Nanyx.Compiler.Tests.Features.Tooling.Evaluation

open Xunit
open NyxCompiler

// Evaluating at a breakpoint: a local rebuilt from the text the frame wrote for it, or refused by name.

let private rebuilt ty text = Evaluation.rebuild (fun _ -> Some "T") "x" ty text

[<Fact>]
let ``A local reads back as a literal of its type, with braces escaped and the floats that have no literal divided`` () =
    Assert.Equal(Evaluation.Literal("x", Some "T", "\"a \\{b\\}\""), rebuilt (Some(TyPrimitive "string")) "\"a {b}\"")
    Assert.Equal(Evaluation.Literal("x", Some "T", "[(0.0 / 0.0), (1.0 / 0.0), (-1.0 / 0.0)]"), rebuilt (Some(TyPrimitive "float")) "[NaN, Infinity, -Infinity]")
    Assert.Equal(Evaluation.Literal("x", Some "T", "\"NaN \\{not\\}\""), rebuilt (Some(TyPrimitive "string")) "\"NaN {not}\"")
    Assert.Equal(Evaluation.Literal("x", None, "1"), Evaluation.rebuild (fun _ -> None) "x" None "1")

[<Fact>]
let ``A local that can't read back as it is is refused, saying why`` () =
    let reason ty text =
        match rebuilt ty text with
        | Evaluation.Refused("x", reason) -> reason
        | other -> failwith $"{text} gave {other}"
    Assert.StartsWith("its value was written cut short", reason None "[1, 2, …")
    Assert.StartsWith("it is a function", reason None "<function int -> int>")
    Assert.StartsWith("it is a mutable array", reason (Some(TyApply("MArray", [ TyPrimitive "int" ]))) "<value of MArray(int)>")
    Assert.StartsWith("it holds a value no printer writes", reason None "<value of Handle>")
