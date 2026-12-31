/// Writing a module's functions on many threads (see step N3, in The compiler's architecture), to the text they have
/// when they are written one after another.
///
/// A function's text is made from the function, the module's settings, and what the module answers the questions its
/// emit asks (see `EmitCache`). Most answers are the same whenever they are asked. Three kinds of question number
/// something the first time it is asked: a record layout, a function's slot in the table, and the type of an indirect
/// call. What they number follows from the order the functions are written in, but no function's text does: a layout
/// and a slot are named in it by token (see `DataAddresses`), and a type by its name.
///
/// So the functions are written in two passes. In the first, on many threads, each is written with a context that
/// numbers nothing, and writes down the questions that would have, in order. In the second, on one thread, those
/// questions are asked of the module in the order the functions come in, which numbers everything as writing the
/// functions one after another does. The tokens are put in their places with the data's, once the module is laid out.
///
/// A module with probes is written one function after another: a probe's number is the next in the module, and is
/// written into the text as it is.
module internal Transpiler.Wasm.ParallelEmit

open System
open System.Threading
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrEmit
open Transpiler.Wasm.CodeGenModule

/// A question that numbers something the first time it is asked.
type private Asked =
    | Layout of string list
    | Slot of string * int
    | Closure of string * int
    | Indirect of (string list * string)

/// A function asked what can't be answered apart from the functions before it.
exception private NotApart

/// How many modules were written on many threads, for the tests.
let mutable Modules = 0

/// Whether functions are written on many threads where they can be: off only for a test that compares the two ways.
let mutable Apart = true

/// The fewest functions worth starting threads for.
let private fewest = 64

/// `context`, numbering nothing, with each question that would have written down in `asked`.
let private asking (context: EmitContext) (asked: ResizeArray<Asked>) : EmitContext =
    { context with
        RecordLayoutId =
            fun fields ->
                asked.Add(Layout fields)
                DataAddresses.token (DataAddresses.RecordLayout fields)
        FunctionSlot =
            fun name arity ->
                asked.Add(Slot(name, arity))
                DataAddresses.token (DataAddresses.TableSlot name)
        StaticClosure =
            fun name arity ->
                asked.Add(Closure(name, arity))
                DataAddresses.token (DataAddresses.StaticClosure name)
        IndirectCall = fun signature -> asked.Add(Indirect signature)
        ProbeId = fun () -> raise NotApart }

/// The text of each of `functions`, in order, as `render` writes it with the context and the place for its notes it is
/// given, and what each noted: the texts `render context` gives them written one after another, with what `context`
/// numbers numbered as that numbers it. None, with nothing numbered, where they are to be written one after another:
/// for too few functions to be worth it, and where one can't be written, which the caller then finds and reports.
let render (context: EmitContext) (render: EmitContext -> Emission -> Function -> string) (functions: Function list) : (string * Emission) list option =
    let functions = Array.ofList functions
    if not Apart || functions.Length < fewest || Environment.ProcessorCount < 2 then None
    else
        let written: (string * Emission) array = Array.zeroCreate functions.Length
        let asked: Asked array array = Array.zeroCreate functions.Length
        let failed = [| 0 |]
        let next = [| -1 |]
        // Each thread has the stack an emit needs, and takes the next function until none is left.
        Nanyx.LargeStack.onThreads (min functions.Length Environment.ProcessorCount) (fun () ->
            let mutable going = true
            while going do
                let index = Interlocked.Increment &next[0]
                if index >= functions.Length || Volatile.Read &failed[0] <> 0 then going <- false
                else
                    try
                        let questions = ResizeArray<Asked>()
                        let noted = KeptTail.noted ()
                        written[index] <- render (asking context questions) noted functions[index], noted
                        asked[index] <- questions.ToArray()
                    with _ -> Volatile.Write(&failed[0], 1))
        if failed[0] <> 0 then None
        else
            for questions in asked do
                for question in questions do
                    match question with
                    | Layout fields -> context.RecordLayoutId fields |> ignore
                    | Slot(name, arity) -> context.FunctionSlot name arity |> ignore
                    | Closure(name, arity) -> context.StaticClosure name arity |> ignore
                    | Indirect signature -> context.IndirectCall signature
            Interlocked.Increment &Modules |> ignore
            Some(List.ofArray written)
