---
title: "Tail calls"
description: "How the compiler keeps the tail-call guarantee"
order: 7
---

A call in tail position uses no stack. The guarantee and the rules for tail position are in
[Tail recursion](../tour/functions#tail-recursion), why it is a guarantee in
[Compiler optimisations](../meta/compiler-optimisations#optimisation-model), and the linter's rule in
[Recursion not in tail position](../standard-tools/official-linter#recursion-not-in-tail-position). This page says how
the compiler keeps the guarantee, and how it makes [recursion that builds a list](#recursion-that-builds) use no stack
either. `@tailrec` is still open ([#2723](https://github.com/nanyx-lang/nanyx/issues/2723)).

# Code generation

The rules for tail position apply to the program after workflows are desugared, so a workflow block needs no rule of
its own: it becomes `builder({ ... })`, with each keyword's continuation a closure holding the rest of the block.

A call in tail position is a `return_call`, and a call through a closure or a context member a `return_call_indirect`.
A function's call of itself is neither: the function's body is a `loop`, and the call writes the parameters that change
and jumps back to its start (`CoreIrEmitSelfCalls.fs`). That saves the engine setting up the function's frame each time
round. A def that starts tasks is the exception, since its locals are kept in its task's frame: its call of itself is a
`return_call`.

The core IR keeps tail position in its shape: lowering an expression in tail position (`Tail` in `CoreIrLower.fs`)
leaves its last call at the end of the function's body, and emitting (`CoreIrEmit.fs`) writes a call there as a tail
call. A call to a function that needs contexts passes them as extra arguments, which changes nothing. A lambda with no
parameters is lifted into a function of its own, like any lambda, so its body's tail calls are that function's.

A call in tail position has the type of the function it is in, so a tail call always returns what its caller returns.
The module's start function, which runs top-level expressions and returns nothing, makes no tail calls. Calls to
runtime helpers and host functions stay plain calls; they do not recurse into Nanyx code.

The guarantee holds in browsers too, in the [playground](../standard-tools/playground) and the tour's examples:
`return_call` is in Chrome, Edge and Firefox, and in Safari from 18.2. A browser without WebAssembly tail calls gets a
message saying so, not a program that runs out of stack ([Playground](./playground#the-page)).

# Recursion that builds

A function that puts the result of a call of itself straight into a new object isn't tail-recursive, since the object is
made after the call returns:

```nanyx
def double: list(int) -> list(int) = {
  | [] -> []
  | [x, ...rest] -> [x * 2, ...double(rest)]
}
```

The compiler makes the object first, with a hole where the result goes, and lets the call fill the hole (`CoreIrTailCons.fs`).
This is known as tail recursion modulo cons. The function becomes two:

- `double` makes the first cell, calls the second version with the address of the cell's tail, and gives back the cell.
- `double$into` takes that address as a parameter more. Where `double` gives a value, it writes the value there. Where
  `double` makes a cell around a call of itself, it makes the cell, writes it there, and calls itself with the address of
  the new cell's tail. That is a tail call, so it is a jump.

So the list is built front to back in one walk. It works for a tag or a record as it does for a list: in `#node(left, x,
insert(right, y))` the hole is the last field of the payload. It applies when the call is the last thing evaluated but for
making the objects around it, so `#node(double(left), double(right))` fills only its right side, and the left call uses stack.

The pass runs on the core IR before [inlining](./inlining), so the first version, which no longer calls itself, can be
inlined, and before reference counting, so a list held only here has its cells rewritten in place as any other `match` does. It
runs with inlining off too, since the standard library relies on it.

Nothing else can see an object with a hole, but a function that can stop part way (see [Async](./async)) may be dropped
with one. A hole in a list holds the empty list until it is filled, so what was made so far is dropped as any list is. A
function that can stop and builds anything else is left as it is. So would a function that can be resumed more than once have to
be, as it would fill the same hole twice, but no such call compiles yet ([Resuming handlers](./resuming-handlers)).

This is an optimisation, not part of the guarantee: the rules for tail position don't change.

# Reference counting

[Perceus](./memory-management) inserts a `drop` after a variable's last use. A drop placed after a call takes the call
out of tail position, so:

- **Drops go before a tail call.** A variable that dies at a tail call is dropped before the call, not after.
- **Arguments to a tail call are owned.** If the callee only borrowed an argument the caller owns, the caller would
  have to keep it alive until the call returns. So an argument passed in a tail call that the caller owns makes the
  callee own that parameter, in a release build. In a development build every function owns its parameters
  ([Memory management](./memory-management#inserting-counts)), so no caller has to make one.
- **A closure that dies at a tail call is passed owned.** A function called through a closure borrows its
  environment, so the caller would have to drop the closure after the call. A tail call of a closure that dies there
  calls the function's owning entry instead (see "Closures have two entries" in
  [Memory management](./memory-management#inserting-counts)).

# Running out of stack

Recursion that is not in tail position can still exhaust the stack. `nanyx run` then reports an error that names the
function, and exits with 1. The runner (`WasmRunner.trapped` in `Runner.fs`) reads a trap whose code is
`StackOverflow` as `RunError.StackOverflow`, with the innermost function on the stack that the source names: it reads
the name the backend gave the function back to the source's, without a specialisation's type arguments (`count#int`
is `count`) and with a local `rec`'s own name (`count$rec0_go` is `go`), and passes over lambdas and runtime helpers,
whose names start with `__`. A library function keeps its module's prefix (`list_fold`). The CLI writes the message
(`ReportRunError` in `RunProgram.cs`). A host other than the CLI reads the trap in its own runtime.

A program may use 512 KiB of stack (`ProgramStack.guestStack` in `ProgramStack.fs`). Wasmtime runs it on the native
stack of the thread that calls into it, and traps once the program has used that much, but only if the thread has that
much left: otherwise the program reaches the end of the thread's stack first, which Linux and macOS turn into the same
trap but which on Windows stops the whole process ([#2708](https://github.com/nanyx-lang/nanyx/issues/2708)). So the
runner, the server (for a program whose host answers HTTP requests, each request's) and the componentizer each run a
program on a thread of its own, of 8 MB
(`ProgramStack.threadStack`), whichever thread called them: Windows gives its main thread 1 MB.

# Code at the end of a scope

A construct that runs code when its scope ends runs it after the last call in its body, so that call is no tail call.
Nanyx has no `defer`; these are the constructs, each with a test in `RunTailCallTests`, `StackOverflowTests` or
`RunScopeTailCallTests`:

- **A `memory { ... }` block** frees its region when its body is done (see `CoreIrRegions`), so a call last in the body
  is not a tail call.
- **A def that starts tasks** waits for them before it returns, so a call last in it is not a tail call, but for a call
  of another def that starts tasks in the same module, whose tasks join the caller's scope and which stays a tail call
  (see `TaskScopes`).
- **`use C(...) in body`** runs nothing when it ends: the instance is only in scope for `body`, so `body` is in tail
  position.
- **Reference counting** drops a variable after its last use, but never after a tail call (see above).

# Checking tail position

The official linter's `nonTailRecursion` rule reports a function that calls itself other than in tail position. It
applies the backend's rules to the syntax (`tailCalls` in `nanyx.lint`'s `lint.recursion`), so a call it does not
report is one the backend lowers to a tail call, or one that [fills a hole](#recursion-that-builds) in a list or a tag
(`fillingCalls`). It can't tell that a function can stop, so it doesn't report one that builds a tag and waits, though that
one uses stack. It looks at one function at a time, so a call from a lambda written in the function,
and mutual recursion, are not reported. A `memory` block's lambda is the exception: the block runs in the function, so a
call in it is reported, as no tail call.

# The standard library

Every standard-library function that walks a collection is stack-safe: `default/nonTailRecursion` reports nothing in
`stdlib/nanyx`, which a test checks. Most functions that build a list, such as `list.map` and `list.filter`, are written
as plain recursion, which the compiler [makes a loop](#recursion-that-builds). The others build it in reverse with an
accumulator and reverse the result. `++` on lists copies the cells of its left operand in a loop, writing each new cell's tail once
the next cell exists.
