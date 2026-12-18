---
title: "Proposal: Effect handlers"
description: "Contexts whose members a handler runs at once or captures: Emit's pushing builders, capturing members marked @resumes(#never | #once | #many) that declare their continuation, and what two spikes showed"
order: 7
---

This page is about effect operations in the sense of Koka: calls to a member of a context whose handler, the
instance a `use` loads, runs the code after the call at once (a pushing, or tail-resumptive, operation) or captures it
to run later. It is the "effect handlers in general" question on
[Concurrency and crash boundaries](./concurrency-and-crash-boundaries#open-questions). Two cases are in hand:

- **Pushing: `Emit(a)`.** Built ([#2566](https://github.com/nanyx-lang/nanyx/issues/2566)): the builders push
  through a prelude context, described in [Lazy sequences](../deep-dives/lazy-sequences#pushing-with-emit).
- **Capturing: members marked `@resumes`.** Designed with the maintainer on 2026-11-24, and its declarations
  changed on 2026-12-14 to write the continuation; the checker has it, the backend not yet
  ([below](#capturing-members-that-take-the-rest-of-the-block)): a member may capture the rest of the block, resumed
  once or many times, on async's state machines. `yield` is the first such member
  ([#2426](https://github.com/nanyx-lang/nanyx/issues/2426), with what is left of
  [#2427](https://github.com/nanyx-lang/nanyx/issues/2427)).

Contexts are already handlers of the first kind: a member is passed to the functions that require it, as Koka passes
its handlers ("evidence passing"), and it runs on top of the caller's stack and returns. What capturing adds is the
continuation, `k`: the rest of the handled code, from just after the call up to the `use` that loaded the handler.
What a handler can do with `k` is a ladder, each rung needing more of the compiler:

| What the handler does with `k` | For | Needs |
|---|---|---|
| Calls it once, as its last act | `Console`, `Log`, `Emit`, any member today | nothing: it is a plain call |
| Never calls it | early exit, `list.selectOne` | leaving the handled code, and dropping what it held |
| Calls it once, later | lazy sequences, tasks, coroutines | the rest of the code kept somewhere else than the stack |
| Calls it more than once | sequences pulled twice, backtracking, every answer to a search | that, copied |

# Why

Today `yield` has one meaning. A builder's block with a `yield` in it, `seq { ... }`, is rewritten, before type
inference, into a lazy sequence: `yield x` with the rest `k` is `seq.cons(x, { k })` ([Lazy sequences](../deep-dives/lazy-sequences#yield)).
That has three costs:

- **Builders paid for laziness they never used.** `list.build`, `list.select`, `Array.build` and the others pulled
  the whole sequence at once, but each value yielded still cost a sequence step and a closure: `list.select` made
  about seven blocks for each value it yielded, where building the list by hand makes one. `Emit` fixed that.
- **`yield` must be written in the lambda itself.** A recursive tree walk can't yield from the functions it calls,
  since the rewrite only sees one lambda.
- **It is a special case.** The `#yield` keyword kind writes calls to the prelude's `seq.cons`, `__seqLast`,
  `seq.flatMap`, `seq.append` and `seq.delay` (`WorkflowDesugaring`), so a user's own `#yield` keyword can only ever
  make a `seq`. Nanyx should let a library define what a keyword does, without parts that only the standard types get.

Giving one `yield` two meanings, chosen by what the lambda is passed to, doesn't work: the rewrite runs before
inference, so the choice would need desugaring driven by types, and `xs \select { ... }` finds its `select` by the
type of `xs`.

# Pushing: `Emit(a)`

Built in [#2566](https://github.com/nanyx-lang/nanyx/issues/2566): the prelude's `Emit(a) = (emit: a -> ())`, and the
builders that take a function requiring it and run it under a handler that appends. How it works is on
[Lazy sequences](../deep-dives/lazy-sequences#pushing-with-emit). What is left:

- **No keyword yet.** `emit! x` would need a keyword kind for a plain call, which is undecided.
- **One builder still writes its instance's type,** `text.nyx`'s `use Emit(string)(emit = ...)`. Since
  [#2550](https://github.com/nanyx-lang/nanyx/issues/2550) a `use` finds its members once its type is settled, and the
  list, array and mutable list builders write `use Emit(emit = ...)`, so its `(string)` can go too.
- **`seq { }` stays lazy,** and its block keeps the type `[c] () -> [d] seq(a)` the `#yield` rewrite gives it. It
  becomes `[Yield(a)] () -> ()` when `seq` is a capturing handler of `Yield`
  ([#2426](https://github.com/nanyx-lang/nanyx/issues/2426)).

# Capturing: members that take the rest of the block

Designed with the maintainer on 2026-11-24. Members that resume at most once are built
([below](#what-is-built)); those that resume more than once are not. `yield` is its first user; the language's other
capturing operations, `Async`'s waits, are hard-wired today and become its second. It is built beside
[workflows](../language-guide/workflows), not in their place: a workflow's keyword costs a closure and needs nothing of the
backend, and a capture costs a frame for each function it stops in. The prelude's contexts use it first, and a
user's own once the questions about `#many` [below](#open-questions) are settled; the prelude uses nothing a user's
context couldn't, so that opening it is lifting a restriction.

## Declaring one

A member that captures says so with an attribute, and says how many times its continuation may be resumed. Its type
writes the continuation, as a workflow's `#bind` member does: its last parameter is the rest of the handled code, a
function of what the member gives back, and its result is that function's, the answer of the `use` that handles it
(2026-12-14; before, the declaration left the continuation out and the handler was given it as an extra parameter,
so the two didn't match):

```nanyx fragment
export context Yield(a) = (
  answer: type
  @resumes(#many)
  yield: [c] (a, ([c] () -> answer)) -> answer
)

context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] ((), ([c] () -> answer)) -> answer
)

context Stop(a) = (
  answer: type
  @resumes(#never)
  stop: [c] (a, ([c] () -> answer)) -> answer
)
```

- **A capturing member has the shape of a `#bind` member.** What differs is who makes the continuation: for a `#bind`
  keyword the parser does, from the rest of one block, and for a capturing member the compiler does, from the frames
  saved up to the `use`. So the instance a `use` gives is checked against the declaration as any member's is.
- **The answer is an [associated type](../language-guide/contexts#associated-types),** which each `use` fixes from what its
  handler gives back, and which a function that calls the member never writes. As a type variable of the member it
  would be chosen afresh at each call, so a handler could only pass on what `k` gives, as `Proc`'s `try` does; one
  that builds the answer, as a sequence's does, is then a type mismatch ([the spike](#declared-continuations)).
- **A member of any other shape is an error at the attribute**
  ([NYX0060](../standard-tools/errors#nyx0060)): its last parameter must be a function, and its result that
  function's.

- **No attribute:** a plain member, as every member is today. It runs and returns, and costs a call.
- **`@resumes(#never)`:** the handler is given `k` and may not resume it (2026-12-14), as Koka's `final ctl`. No frame
  is saved: the capture is an unwind to the `use`, dropping what the functions it leaves hold. Early exit and
  `list.selectOne` are this, and so would a `try` inside a lambda be, which a workflow can't have. Resuming it is a
  crash, with its stack.
- **`@resumes(#once)`:** the handler is given `k`, and may resume it once or not at all. Resuming it a second time is a
  crash, with its stack.
- **`@resumes(#many)`:** `k` may be resumed any number of times, within the rule [below](#many-and-scoped-contexts).

It is per member, not per context, so a context can mix them: a `Choose` with a capturing `choose` and a plain one.
The attribute is a union case, as `@customKeywordType` is, so it needs no grammar, and could become a keyword before the
member later.

## Calling one

Code that calls a capturing member doesn't pass the continuation: `walk: [Yield(int)] Tree -> ()` calls `yield(x)`,
with every parameter but the last, and the call's value is what the continuation takes, `()` here. That is the one
new typing rule, and it is at the call, where the compiler makes the continuation. Inference adds `Yield(int)` to the
function's type as it adds `Console`. There is no `await` and no new function type. Hover and the generated reference
show a capturing member as it is called, `yield: a -> ()`, beside its declaration. A function that requires a context with a capturing member is compiled to a state machine, as one that
requires `Async` is ([Async](../deep-dives/async#how-tasks-are-compiled)), and a call of the member is a split point.
Whether a function is a state machine is read from its type after inference, as `IrFunction`'s `waits` is.
Context-generic code is unchanged: `list.map` over a function that yields is `list.map` specialised with
`c = Yield(int)`, as `list.map` over `http.get` is today.

## Handling one

At a `use`, a capturing member's implementation is a function of the member's type, so it takes the member's
parameters and then `k`, as the declaration says. `seq` becomes a library function:

```nanyx fragment
export def seq: ([Yield(a), c] () -> ()) -> [c] seq(a) = { body ->
  seq.fromStep {
    use Yield(a)(yield = { x, k -> #next(x, seq.fromStep(k)) }) in
      body()
      #done
  }
}
```

- **`k` is a function, of the type the declaration gives it.** It takes what the member gives back, `()` here, and
  gives what the whole `use ... in` gives, the instance's `answer`, here a sequence's step. It requires the contexts
  the rest of the handled code needs besides the one handled, `[c]` here, so a sequence's steps need them where it is
  pulled, as `[c] seq(a)` says today. `seq` needn't write `answer` in its type: the `use` fixes it.
- **`k` may outlive its `use`,** as a sequence's does. Resuming it runs the rest of the handled code under the same
  handler, wherever it is resumed.
- **No return clause.** Koka's handlers have one, to turn the body's value into the handler's; in Nanyx that is the last
  line of the `in` block, `#done` above. So the value of a `use ... in`, or of a block after a `use` statement, has
  the instance's `answer` as its type, and what the handled code gives must fit it.
- **Deep.** When `k` runs the rest of the block and that calls `yield` again, the same `use` handles it, as its scope
  says.
- **A handler that resumes at once** is written as any other, `{ sides, k -> k(n) }`. Calling `k` once as its last
  act needs no capture: the member can run as a plain call and return `n`, since the caller checks whether it stopped
  after the call anyway. That is an optimisation for later, which changes nothing a program writes (2026-12-14).
- **Not resuming** is not calling `k`: `list.selectOne` is a handler that keeps the first value and drops `k`. Dropping
  `k` gives up what its frames hold, as dropping any value does.
- **The handler an operation reaches** is the innermost `use` of its context, as for any member. A stop goes up
  through the frames of every function between the call and its `use`, and through any `use` of another context
  (a wait inside a sequence, a sequence inside a task); each stop is marked with the handler it is for.

## Once and many

A continuation resumed more than once runs the rest of the code twice from the same point, so the frames saved at the
capture must outlive the first run. On the state machines, resuming `k` runs its frames in place when the reference
count says nothing else holds it, and copies them first when something does. So a sequence pulled once never copies,
with nothing to prove, and a step pulled twice costs one copy of a few frames. Each state of a state machine compiled
for a `#many` member gets a copy function beside its drop function; one compiled only for `#once` members needs only
the drop function.

Why both, and not one:

- **Sequences are pure.** Pulling a step twice gives the same answer, and runs its effects again
  ([Lazy sequences](../deep-dives/lazy-sequences)). Today's rewrite gets that for free, since the rest of the block is
  a lambda. Keeping `yield` that way needs `#many`; making it `#once` would mean storing each step when it is first
  pulled, which changes what a sequence is to suit how it is compiled.
- **Tasks are one-shot.** Nothing resumes a wait twice. WebAssembly's stack switching gives only one-shot continuations:
  the proposal's `resume` consumes its continuation, a second `resume` traps, and there is no instruction to copy one
  ([Explainer](https://github.com/WebAssembly/stack-switching/blob/main/proposals/stack-switching/Explainer.md), read
  2026-11-24). So `Async`'s waits are `#once`, and moving tasks onto stacks
  ([#2164](https://github.com/nanyx-lang/nanyx/issues/2164)) changes no promise the language makes. A `#many` member
  stays on the state machines whatever the host.
- **The type says which.** A reader who sees `[Choose]` in a function's type can find that its code may run more than
  once.

## `#many` and scoped contexts

What starts once and ends once can't be resumed twice: a `memory` block would end its region twice, and a scope would
await its tasks twice. Those are the scoped contexts, `Memory` and `TaskScope`. So a `#many` member can't capture
across one: where the block of a function that supplies a scoped context (`memory`, `Async.concurrent`) would require
a context with a `#many` member, it is an error at the call, naming the block. It is the check `ScopedCalls` already
makes, from the other side.

```nanyx fragment
def bad: [Yield(int)] () -> () = {
  memory {
    mut n = 0
    yield(n)  -- error: yield's continuation may be resumed more than once, so it can't cross this block's end
    n := 1
  }
}

def fine: [Yield(int)] () -> () = {
  def total = memory {
    mut n = 0
    n := 5
    n
  }
  yield(total)
}
```

A `#once` member may capture across them; its continuation then keeps the regions of the blocks it is in, as a task
keeps those of its own today ([Async](../deep-dives/async#tasks-and-scopes)).

## What `yield` becomes

- **A lambda with `yield` in it is not a sequence by itself:** it requires `Yield(a)`, and `seq { }`, a library
  function, makes it a sequence. A `yield` outside a builder's block is already an error, so code written today keeps
  working. Builders that took a lambda that yields take one that emits
  ([#2566](https://github.com/nanyx-lang/nanyx/issues/2566)).
- **It works from any depth,** so a recursive walk yields from inside its recursion.
- **The rewrite's limits go:** a `yield` in a `while` loop, and a `return` in a sequence's block.
- **The `#yield` keyword kind goes,** with its hard-wired calls to `seq.cons`, `__seqLast` and the rest.

## What is built

Members marked `#once` and `#never` are checked, compiled and run
([#4128](https://github.com/nanyx-lang/nanyx/issues/4128), [#4129](https://github.com/nanyx-lang/nanyx/issues/4129)):
a `use` runs its block under a prompt, a call of the member stops each function up to it as a wait does, and the
handler is called with the frames as its continuation. [Resuming handlers](../deep-dives/resuming-handlers) in Deep
dives says how, and what isn't compiled yet. A `#many` member is checked as the others are, and a call of one is
refused by the backend ([NYX0301](../standard-tools/errors#nyx0301)) until a frame can be copied.

Hover shows a capturing member at the type it is called at where it is called, and its declaration as written. The
generated reference has no capturing member to show until the prelude declares one.

## Diagnostics

- A `#once` continuation resumed twice, or a `#never` one resumed: a crash at run time, with its stack.
- A `#many` capture across a scoped context: a compile error at the call.
- A capturing member whose type doesn't end with its continuation, or whose result isn't the continuation's: a
  compile error at the attribute.
- A call of a capturing member that passes its continuation: one argument too many
  ([NYX0304](../standard-tools/errors#nyx0304)) at the call.
- `@resumes` with anything but `#never`, `#once` or `#many`: a compile error at the attribute
  ([NYX0059](../standard-tools/errors#nyx0059)).
- `@resumes` on anything but a member of a `context` declaration: a compile error at the attribute.

## Stack switching

What stack switching would change is how a `#once` capture is compiled, not what it means: a task, or a coroutine,
runs on a stack of its own, and a capture is a switch. Every function is then compiled once, with no check after its
calls and no state-machine copy of each function generic in contexts, and a deep recursion that waits costs one
switch, not a frame saved for each level. It won't serve `#many`, and a stack for each small sequence costs more than
its few frames, so the state machines stay, and a backend chooses per host behind `TaskLowering`. As of 2026-11-24
the proposal is at phase 3; Wasmtime's implementation is experimental, on x86-64 only, and off by default in its C
API, which the runtime's .NET package builds on; and no browser ships it without a flag. Running .NET host functions
on a stack Wasmtime switched to may hit the problem that stopped
[#1901](https://github.com/nanyx-lang/nanyx/issues/1901). That stays [#2164](https://github.com/nanyx-lang/nanyx/issues/2164).

# What the spikes showed

## Declared continuations

A spike on 2026-12-14 asked whether a capturing member can declare its continuation, with the answer an associated
type, on the checker as it is. It can: the programs below compile and run on main, with no change to the compiler.
Nothing captures yet, so each caller is written the way the compiler would compile it, passing the rest of its code
as a function.

One declaration, one caller, and three handlers, which resume once, resume for every face, and never resume. Each
`use` fixes `answer` at another type, a `string`, a `list(int)` and an `int`, and `attack` names none of them:

```nanyx
context Dice = (
  answer: type
  roll: [c] (int, ([c] int -> answer)) -> answer
)

def attack: [Dice, c] ([c] int -> answer) -> answer = { k ->
  roll(20, { a -> roll(6, { b -> k(a + b) }) })
}

def faces: int -> list(int) = { sides ->
  seq[1..sides] \seq.toList
}

def highest = use Dice(roll = { sides, k -> k(sides) }) in attack({ n -> "at most {n}" })

def outcomes = use Dice(roll = { sides, k -> faces(sides) \list.flatMap { n -> k(n) } }) in attack(
  { n -> [n] }
)

def refused = use Dice(roll = { sides, k -> 0 }) in attack({ n -> n })

println(highest)
println(outcomes.length)
println(refused)

-- at most 26
-- 120
-- 0
```

A handler that keeps `k` to run later, after its `use` has returned, is a lazy sequence. Its answer's type carries the
contexts the rest of the block needs, so the stream of a block that prints is a `[Console] Stream(int)`:

```nanyx
type Stream(a) = [k] protected (next: [k] () -> #next(a, ([k] Stream(a))) | #done)

context Give(a) = (
  answer: type
  give: [c] (a, ([c] () -> answer)) -> answer
  zero: answer
)

def stream
  : ([Give(a, answer = #next(a, ([c] Stream(a))) | #done), c] () -> #next(a, ([c] Stream(a))) | #done)
    -> [c] Stream(a)
  = { block ->
    Stream(
      next = { use Give(a)(give = { x, k -> #next(x, Stream(next = k)) }, zero = #done) in block() }
    )
  }

def toList: [c] ([c] Stream(a)) -> list(a) = { s ->
  match s.next()
    | #next(x, rest) -> [x, ...toList(rest)]
    | #done -> []
}

def items = stream {
  println("one")
  give! 1
  println("two")
  give! 2
}

println("made")
println(toList(items))

-- made
-- one
-- two
-- [1, 2]
```

- **The `use` fixes the answer, and callers stay generic in it.** A handler function's own type needn't write it
  either: `def outcomes: ([Dice] (int -> list(int)) -> list(int)) -> list(int)`, whose body loads the instance, checks
  and runs.
- **The continuation takes a context variable,** `[c]`, as a workflow member's does. Without it, a continuation that
  rolls again is `NYX0227`.
- **A member-generic answer can't build one.** With `roll: [c] (int, ([c] int -> r)) -> r` and no associated type, the
  handler `{ sides, k -> k(sides) }` checks, and `{ sides, k -> [k(1), k(sides)] }` is `NYX0201`, `r` against `list(r)`.
- **The second program is an ordinary workflow,** with `give` a `#bind` keyword, and it is lazy: the code after a
  `give!` runs when the stream is pulled that far, under the handler its lambda carries. What a workflow can't do
  is a loop: with `for [1, 2, 3] | n -> give! n` in the block, the continuation `give` is passed is the rest of the
  loop's body, which gives `#__nextItem` where the handler needs the rest of the stream (`NYX0201`), so no `for`
  member can make the loop lazy. That, not the builder's context, is what the `#yield` rewrite is for today
  ([Lazy sequences](../deep-dives/lazy-sequences#yield)), and what a capture replaces.
- **Not tried:** two capturing contexts handled around one block.

## Capturing on async's lowering

An earlier spike, on the branch `richard/effect-handlers-spike` (not for merging; its programs are in
`spike/effect-handlers`), tested the lowering. A memberless `Gen` context in the backend's waiting set, an intrinsic
`gen.yield` that stops as a wait does, and two intrinsics that run and resume a block and hand back the frame it
stopped in, made `generate { ... }` a lazy sequence in about 120 lines, with no change to the state-machine lowering
itself.

- The code after a `gen.yield` runs only when the sequence is pulled that far.
- A loop that yields is a loop, not a `seq.flatMap`.
- A recursive `walk: [Gen] Tree -> ()` that yields between its recursive calls gives an in-order walk of a tree, which
  `seq.take` stops partway. Today's rewrite can't express it.

Summing `1..300000`:

| | allocations | per element | bytes allocated |
|---|---|---|---|
| the range alone | 1,200,004 | 4 | 21.6 MB |
| today's `seq { for 1..n \| i -> yield i }` | 3,000,010 | 10 | 51.6 MB |
| the spike's `generate { for 1..n \| i -> gen.yield(i) }` | 2,100,007 | 7 | 44.4 MB |

The spike's three extra blocks per element are frames, allocated at each stop and freed at each resume; a frame that
stops again as soon as it is resumed could keep its block.

It did not measure a yield from deep in a recursion, where every function between the `yield` and its `use` stops and
is entered again for each element. A wait is the nearest thing main has, so on 2026-12-14 the program of
[#2561](https://github.com/nanyx-lang/nanyx/issues/2561), 20,000 tasks awaited one at a time from a loop `d` calls
deep, was run again with `nanyx run --memory`:

| Depth `d` | allocations | per wait |
|---|---|---|
| 0 | 200,001 | 10 |
| 10 | 200,011 | 10 |
| 100 | 200,101 | 10 |

A function keeps its frame between stops now, so depth costs one frame for each level once, not at each wait, where
the issue measured 110 allocations a wait at depth 100. What is left for each level is a return and a call: 400,000
waits at depth 1,000 took about 2 seconds longer than at depth 0, some 5 ns a level for each wait, timed roughly
through the CLI. So a deep yield is not what decides when the `#yield` rewrite can go.

The same spike measured pushing, before `Emit` was built: as built in
[#2566](https://github.com/nanyx-lang/nanyx/issues/2566), over 300,000 elements emitting 1.5 values each,
`list.select` and `list.build` make 450,005 blocks beyond the input, as many as building the list with an `MList` by
hand, where `list.select` with `yield` made 3,150,015.

# Plan

| Step | Issue | Stage |
|---|---|---|
| A `use` whose instance's type is settled after it finds its members | [#2550](https://github.com/nanyx-lang/nanyx/issues/2550) | done |
| `Emit(a)`, and the builders pushing through it | [#2566](https://github.com/nanyx-lang/nanyx/issues/2566) | done |
| A builder inside a `use` of `Emit` at another type finds its own handler | [#2570](https://github.com/nanyx-lang/nanyx/issues/2570) | done |
| A frame can be dropped: a drop function for each state, beside its resume entry, from the types the emitter knows where it saves the variables | [#2426](https://github.com/nanyx-lang/nanyx/issues/2426) | done; `WasmOptions.FrameDrops` is on in a module that handles a capturing member ([Dropping a frame](../deep-dives/async#how-tasks-are-compiled)) |
| `@resumes(#never \| #once \| #many)` in the checker: the attribute, the declaration's shape, and a call that leaves the continuation out | [#4128](https://github.com/nanyx-lang/nanyx/issues/4128) | done ([Resuming handlers](../deep-dives/resuming-handlers#how-its-checked)) |
| `#once` and `#never` in the backend: split points for capturing members, a delimiter at each `use`, `k` given to the handler, and each stop marked with the handler it is for | [#4129](https://github.com/nanyx-lang/nanyx/issues/4129) | done ([Resuming handlers](../deep-dives/resuming-handlers)) |
| A frame can be copied, for `#many`: a copy function for each state, a resume that copies only when the frames are shared, and the scoped-context rule | [#4130](https://github.com/nanyx-lang/nanyx/issues/4130) | proposed |
| `seq` as a handler of `Yield`, and the `#yield` rewrite deleted | [#2426](https://github.com/nanyx-lang/nanyx/issues/2426), [#2427](https://github.com/nanyx-lang/nanyx/issues/2427) | Planning |
| A frame that stops again as soon as it is resumed keeps its block | | proposed |
| `#once` captures, tasks first, on stack switching, behind `TaskLowering` | [#2164](https://github.com/nanyx-lang/nanyx/issues/2164) | Planning |

The drop functions come first: without them a sequence abandoned partway leaks the frames of every call it stopped in
(the spike's tree walk, cut by `seq.take(4)`, left 15 blocks), and a handler that never resumes can't be written.

# Open questions

- **Reuse tokens and `#many`.** A frame can hold a reuse token, which its drop function frees; a copied frame needs a
  rule for it.
- **A keyword for a plain call.** Whether `emit! x` becomes a keyword, with a keyword kind for a member that is called
  and returns. The same kind would keep `yield x` written without brackets once it is a member.
- **`defer` and `#many`.** `defer` is a `#bindF` keyword, not a scoped context, so the rule above doesn't reach it, but
  a continuation resumed twice would run its cleanup twice.
- **Mutable cells and `#many`.** A cell kept in a WebAssembly local is copied with its frame, and a captured cell's box
  is shared, so two resumptions would see them differently. Today a cell can't outlive its `memory` block, which the
  rule above keeps a `#many` capture inside; check there is no other way to hold one across a capture.
- **Which handler a lambda's operations reach.** A lambda requires its contexts where it is called. If a higher-order
  function loaded its own handler of a context and called a lambda that requires it, the lambda's operations must
  reach the caller's handler, not the function's (Koka's "accidental handling"). Check how specialisation decides it.
- **Named functions as handlers' callers.** A def that requires `Emit(int)`, passed as a value where
  `[Emit(int), c] a -> ()` is expected, is `NYX0205` at the call: a function named as a value requires its contexts
  where it is named. A visitor written as a named def would need `{ x -> visit(x) }`. Should a parameter whose type
  supplies a context accept it? A def that requires a context with a capturing member has the same shape and a
  harder answer: named as a value, `list.map(checked)`, its type no longer says that a call of it can stop, so the
  backend refuses it ([Resuming handlers](../deep-dives/resuming-handlers#what-it-doesnt-compile-yet)).
- **A handler that resumes at once nests a call for each capture.** `{ x, k -> k(x) }` runs the rest of the handled
  code inside the handler's call. A handler whose last act is to resume could run it in the runner's loop instead,
  with no change to what is written.
- **Code size.** Every function generic in contexts gets a state-machine copy where it is specialised for a capturing
  context, as `list.map` over `http.get` does today.
- **Users' own capturing handlers of `Async`.** Whether a library may write a scheduler. `#once` allows it; nothing
  needs it yet.
