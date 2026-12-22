/// The stack the closures that don't escape are made on (see `CoreIrStackClosures`): a block of memory set aside just below
/// the heap, in a module that uses it.
module internal Transpiler.Wasm.ClosureStack

/// Ends a closure on the stack: `closure captured... ->`. Not a function: `CoreIrEmit` writes it out.
let endClosure = "__nanyx_stack_closure_end"

/// Not a function: the globals that say where the stack of closures has reached and where it stops.
let globals = "__nanyx_stack_closures"
let top = "$__nanyx_stack_closures_top"
let limit = "$__nanyx_stack_closures_limit"

/// How many bytes the stack of closures has. A closure that doesn't fit is made on the heap.
let stackBytes = 65536

/// The globals, for a stack that ends at `stackEnd`.
let globalsText (stackEnd: int) =
    $"(global {top} (mut i32) (i32.const {stackEnd - stackBytes}))\n(global {limit} i32 (i32.const {stackEnd}))"

/// How a closure that doesn't escape is made. The spike compares them, by `NANYX_SPIKE_CLOSURES`.
type Mode =
    /// As before the spike.
    | Heap
    /// In a block of the heap, with a count of 0, freed when its call is done.
    | Block
    /// On a stack in memory.
    | Stack

let mode =
    match System.Environment.GetEnvironmentVariable "NANYX_SPIKE_CLOSURES" with
    | "heap" -> Heap
    | "block" -> Block
    | _ -> Stack
