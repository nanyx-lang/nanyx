---
title: "Resuming handlers"
description: "How a context's member that takes the rest of the block is checked, and how a use that handles one is compiled"
order: 20.5
---

A member of a context marked `@resumes` is a capturing one: a call of it stops the code that called it, and the
handler a `use` gives for it is called with the rest of that code as a function, its continuation. This page says how
they are checked and compiled: those that resume at most once, `@resumes(#once)` and `@resumes(#never)`, and those
that may resume more than once, `@resumes(#many)`. The design and what comes next are on
[Effect handlers](../work-in-progress/effect-handlers) in Work in progress.

A coroutine, whose handler keeps the continuation and gives it back to be resumed later:

```nanyx
context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] (string, ([c] () -> answer)) -> answer
)

type Step = #paused(string, ([Console] () -> Step)) | #done(int)

def work: [Coroutine, Console] () -> int = {
  println("working")
  pause("first")
  println("working again")
  pause("second")
  42
}

def drive: [Console] Step -> int = {
  | #done(n) -> n
  | #paused(why, next) ->
    println("paused: {why}")
    drive(next())
}

def begin: [Console] () -> Step = {
  use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
}

println(drive(begin()))

-- working
-- paused: first
-- working again
-- paused: second
-- 42
```

A member that never resumes ends the handled code with its handler's value, from however deep it is called:

```nanyx
context Fail = (
  answer: type
  @resumes(#never)
  fail: [c] (string, ([c] () -> answer)) -> answer
)

def checked: [Fail] int -> int = { n ->
  if n < 0 then fail("{n} is negative")
  n
}

def total: list(int) -> string = { numbers ->
  use Fail(fail = { why, k -> "stopped: {why}" })
  def sum = numbers \list.map({ n -> checked(n) }) \list.fold(0, { sum, n -> sum + n })
  "total {sum}"
}

println(total([2, 4, 6]))
println(total([2, -3, 6]))

-- total 12
-- stopped: -3 is negative
```

A member that may resume more than once gives every way the handled code can go on. The handler below resumes it once
for each option, and joins what each run gives:

```nanyx
context Choose = (
  answer: type
  @resumes(#many)
  choose: [c] (list(int), ([c] int -> answer)) -> answer
)

def pick: [Choose] () -> int = {
  choose([1, 2, 3])
}

def pair: [Choose] () -> string = {
  def a = pick() * 10
  def b = pick()
  "{a + b}"
}

def all: () -> list(string) = {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) }) in [pair()]
}

println(all())

-- [11, 12, 13, 21, 22, 23, 31, 32, 33]
```

# How it's checked

The rules are in `Resumes.fs` ([#4128](https://github.com/nanyx-lang/nanyx/issues/4128)):

- **The attribute and the declaration's shape** are checked with the other attributes of a context's members
  (`Attributes.fs`): the member's last parameter is its continuation, a function, and the member's result is the
  continuation's ([NYX0059](../standard-tools/errors#nyx0059), [NYX0060](../standard-tools/errors#nyx0060)). A
  context's definition keeps the attribute with its member, as it keeps `#collect`'s, so an imported context's member
  is capturing where it is imported.
- **A member in scope by its name has the type it is called at** (`Resumes.inScopeAs`), without its continuation,
  wherever a context's members are bound: in a def or a lambda that requires the context, after a `use`, and as
  `C(T).member`. A call that passes the continuation gives one argument too many
  ([NYX0304](../standard-tools/errors#nyx0304)).
- **A `use` gives its handler's answer** (`Contexts.answersOfUse`): the handled code's value is checked against the
  result each capturing member declares, at what the instance makes it, and that is the type of the `use ... in` or of
  the block. So the handled code fixes `answer`.

## A `use` is read as a block run under a prompt

A `use` of an instance written out with a capturing member is not inferred as written. The
type checker reads it as calls of the prelude (`ResumingUses.ofUseIn` for `use ... in`, `ofBlock` for a `use`
statement, whose handled code is the statements after it), records what it read (`InferState.ReadAs`), and the
backend compiles that (`ExpressionRewrites.writeAsRead`). `use Coroutine(pause = h) in body` is read as:

```nanyx fragment
__tying({ __tied ->
  def __handler_pause = __handler1(__tied, __continuation, h)
  __handle(__tied, { __prompt ->
    def __member_pause = __resuming1(__prompt, 1, __handler_pause)
    __handled(use Coroutine(pause = { __a0, __k -> __member_pause(__a0, __retied(__k)) }) in body)
  })
})
```

Each function is in `stdlib/nanyx/prelude-contexts.nyx`, and its type is what makes the rules hold:

- **`__handle` runs the handled code under a prompt,** a number of its own that it passes to the code, and gives the
  code's value, or the value of a handler that took the code over.
- **`__handler1` closes the handler outside the handled code** (`__handler0` to `__handler3`, by how many arguments
  the member takes besides its continuation). A handler requires the contexts of the code around the `use`, not of the
  code it handles, and it runs after that code has stopped, so it is made into a function of its arguments and the
  runtime's continuation where the `use` is. Its second argument makes the function the handler is given of the
  runtime's continuation: `__continuation` for a member that resumes at most once, and `__continuationAgain`
  (`ResumesSyntax.continuationOf`) for a `#many` member, whose function can be called again.
- **`__resuming1` makes the member as it is called** (`__resuming0` to `__resuming3`): a function of the member's
  arguments that captures up to the prompt and has the block's runner call the handler. Its second argument is 1 for a
  member that resumes and 0 for one that never does.
- **`__tying` ties the continuation's contexts to the handled code's.** Its function is given `__tied`, a function
  that does nothing, of type `[c] () -> ()`. `__handle` takes it beside the handled code, of type `[Resuming, c] int ->
  w`, and `__handler1` beside the handler, whose continuation is `[c] r -> w`. So `c` is what the handled code
  requires, and a continuation requires it too: a handler that keeps its continuation at a type that requires less is
  an error at the handler ([NYX0227](../standard-tools/errors#nyx0227)), and a continuation of code that waits is a
  function that waits. A continuation kept in a local def that writes such a type isn't caught by the checker yet, and
  the backend refuses it ([#4138](https://github.com/nanyx-lang/nanyx/issues/4138)). The made calls pass their arguments as the parser does, as one tuple, since the type checker
  fits the arguments of a call it reads as a list one at a time, which would leave `c` to each.
- **`__handled` requires `Resuming`,** a context of the prelude with no members that only `__handle` supplies, so that
  the function the handled code is in is one whose type says it can stop.
- **The instance's member is a function that calls the made one,** which the type checker checks against the member's
  declared type, so the handler's parameters and the answer come from the declaration. `__retied` is the declared
  continuation without its contexts, whose variable is the declaration's own. The backend puts the made member there
  itself (`ResumingUses.rewritten`).

A `use` whose instance has only capturing members of more than three arguments is inferred as written, and a call of
such a member isn't compiled (below).

# How it's compiled

Capturing is built on the state machines a function that waits is compiled to
([Async](./async#how-tasks-are-compiled)), in `WasmHandlers.fs`
([#4129](https://github.com/nanyx-lang/nanyx/issues/4129)). No stack is switched and no code jumps: a capture
stops each function it is in as a wait does, and resuming calls them again.

```mermaid
sequenceDiagram
    participant U as the use (__handle)
    participant B as handled code
    participant M as member (__resuming1)
    participant H as handler
    U->>B: run under prompt p
    B->>M: pause("first")
    M-->>B: stop, asking for p
    B-->>U: stopped, in a frame
    U->>H: call with the frames as k
    H-->>U: the answer, which may hold k
    Note over U,H: later, k(())
    H->>B: resume the frames, outermost first
    B-->>H: the code's value, or another stop
```

- **A capturing member is laid out as it is called.** A function that requires the context is passed the member as a
  function of its arguments alone (`Resumes.calledAs`, `CoreIrLowerTypes.capturingMemberLayout`), which requires
  `Resuming`, so a call of it is a split point and every function that calls one is a state machine
  (`ContextLayouts.canStop`, `CoreIrSplitPoints`).
- **A capture records what it asks for and stops.** `__nanyx_capture` sets the prompt it is for, whether its member
  resumes, and the function to call with the continuation, in globals, and sets `__nanyx_suspending`. Each function
  between the call and the `use` saves its variables in a frame and returns, as for a wait.
- **The block's runner takes the stop if it is for its prompt** (`__nanyx_handle_step`). It makes the frames a
  continuation, a counted object that holds the running block, and calls the function the capture gave with it, whose
  value is the block's answer. A stop for anything else, a wait or a capture for a prompt further out, stops the
  runner too, in a frame of its own, so a wait inside handled code reaches the scheduler and a capture in a task
  reaches the handler in that task.
- **Resuming a continuation resumes its frames, outermost first,** and then runs the block on as its runner did, so
  the handler is in force until its block ends, and the block can be captured again. What the continuation is called
  with is what the member's call gives.
- **A `#once` member's continuation resumes once.** It gives up its block when it is resumed, and a continuation of a
  `#never` member never holds one, so a second resume, or any resume of a `#never` member's, crashes with a stack:
  "This continuation can't be resumed: it was resumed already, or its member never resumes".
- **A `#many` member's continuation resumes a copy when something else holds it**
  ([#4130](https://github.com/nanyx-lang/nanyx/issues/4130)). `__continuationAgain` resumes with
  `__nanyx_resume_again`, which is given the continuation to keep or drop. When its reference is the only one,
  nothing can resume it again, so its frames run in place, as a `#once` member's do. Otherwise the frames are copied
  ([Copying a frame](./async#how-tasks-are-compiled)), the copy runs under a block of its own with the same prompt
  and handler, and the continuation keeps the frames as they stopped. A closure that dies in a tail call is given to
  the function it calls ([Closures have two entries](./memory-management)), so a handler whose last call is the
  resume, `{ options, k -> k(7) }`, copies nothing; one that does something with what the resume gives, `k(7) + 1`,
  holds the continuation across the call, and copies.
- **A copy shares what the frames keep.** Each value a frame keeps gets a reference for the copy, so what the
  resumptions build apart is copied on its first change, as any shared value is. A reuse token is not shared: the copy
  starts without one and allocates.
- **A continuation dropped without being resumed frees its frames,** through each frame's drop function
  ([Dropping a frame](./async#how-tasks-are-compiled)), which a module that handles a capturing member always emits
  (`WasmOptions.FrameDrops`). That is how a member that never resumes unwinds: nothing holds its continuation once the
  handler returns. A frame stopped in a loop's body keeps what the next turn reads of what is bound outside the loop,
  and of what the body binds only what the rest of the turn reads: a value the body made and gave away is not the
  frame's to drop (`CoreIrSplitPoints`).
- **A handler is not a state machine of the handled code.** A handler that resumes its continuation at once, as
  `{ why, k -> k(()) }` does, runs the rest of the code inside its own call, so each capture so handled nests one call
  deeper until the code ends.

# Resuming more than once

What starts once and ends once can't be resumed twice, and what is one place has to stay one place:

- **A `#many` capture can't cross a call that supplies a scoped context**
  ([NYX0341](../standard-tools/errors#nyx0341), `ScopedCalls.leave`). A `memory` block frees its region when it ends,
  and `Async.concurrent` waits for its tasks, so where the block of such a call requires a context with a `#many`
  member it is an error at the call. A handler loaded inside the block is fine: every resumption runs within the one
  call. A `#once` member may capture across the block.
- **A cell is one cell for every resumption.** A cell that no lambda captures is otherwise a WebAssembly local, which
  a copied frame would have a copy of, while a captured one is a box they would share. So a cell that the code under
  a `use` of a capturing member names is a box, wherever it is declared (`ExpressionRewrites.writeCells`): each
  resumption sees what the ones before it left, as it would with an `MRef`.
- **Code after a capture runs once for each resumption,** what a workflow defers included: `defer! close()` is a call
  of the workflow's `defer` member with the rest of the block, and each resumption of that rest returns to the member,
  which runs the cleanup. Cleanup that must run once belongs to a scoped context, which the rule above guards.

# What it doesn't compile yet

Each is reported as not supported yet ([NYX0301](../standard-tools/errors#nyx0301)), where it is written:

- **A call of a capturing member of more than three arguments,** which the prelude has no function for.
- **A def that requires a context with a capturing member, given by its name as a function value,** as in
  `list.map(checked)`. The instance is found where the def is named, so the value's type doesn't say that a call of it
  can stop. A lambda that calls it, `{ n -> checked(n) }`, requires the context and is compiled.
- **A lambda that calls a capturing member,** but for one under a `use` that calls a def that requires the member's
  context ([#4146](https://github.com/nanyx-lang/nanyx/issues/4146)). A block given to `list.map` that calls the
  member itself, and any lambda in a def that requires the context, is refused, some as an internal error
  ([NYX0302](../standard-tools/errors#nyx0302)). Until then a `#many` capture can't reach a `memory` block through a
  function generic in its block's contexts either, which the scoped-context rule doesn't follow yet.
