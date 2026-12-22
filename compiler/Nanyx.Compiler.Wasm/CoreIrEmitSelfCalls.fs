/// A function's calls of itself in tail position, written as a jump back to its start (see "Code generation" in
/// `docs/src/content/deep-dives/tail-calls.md`). A `return_call` would do the same, but the engine then sets up the
/// function's frame again each time round and moves every parameter to where the calling convention has it.
module internal Transpiler.Wasm.CoreIrEmitSelfCalls

open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrEmitLocals

/// The label of the loop that is the body of a function that calls itself so.
let private label = "$__again"

/// The code of a call of the function whose parameters are `parameters`, in tail position in itself, given each argument
/// with the code that leaves its value on the stack. Every argument is worked out before a parameter is written, since
/// one may read a parameter another writes. A parameter passed on as it is isn't written.
let jump (parameters: Var list) (arguments: (Atom * string) list) : string list =
    let changed =
        List.zip parameters arguments
        |> List.filter (fun (parameter, (argument, _)) ->
            match argument with
            | AVar var -> var.Id <> parameter.Id
            | _ -> true)
    [ yield! changed |> List.map (fun (_, (_, code)) -> code)
      yield! changed |> List.rev |> List.map (fun (parameter, _) -> $"local.set ${localName parameter}")
      $"br {label}" ]

/// The body `code` of a function whose result is a `result`, as the loop its `jump`s go back to the start of.
let loop (result: string) (code: string) : string =
    $"(loop {label} (result {result})\n    {code}\n    )"
