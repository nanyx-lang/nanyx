---
title: "Proposal: Context variables passed as one value"
description: "Compiling a function generic in a context variable once, rather than once for each set of contexts it stands for"
order: 44
---

> **Status: planned.** Nothing on this page is built yet. How a context variable is compiled today is in
> [Context calls](../deep-dives/context-calls#functions-that-require-contexts-as-values).

# Why

A definition with a context variable, such as `nanyx.fs`'s
`overlay: [c, FileSystem] ([c, FileSystem] () -> a) -> a`, is specialised on the members of the contexts `c` stands for at each call (`CoreIrLowerCallee.knowing` puts them in the
specialisation's key), and takes them as parameters after its own. A function value of type `[c, FileSystem] () -> a`
takes them too, one parameter for each, so every function value, lambda and closure in the definition's body has a
calling convention that depends on what `c` is. examples/tidy calls `overlay` with `c` as `[Log]` and as the console's
contexts, so `overlay` and each lambda in it are lowered and emitted twice, about 1,200 lines of WAT each.

But a definition can't call a member of `c`: it doesn't know what `c` holds. All it does with them is pass them on, to
a function value it calls or to another definition generic in a context variable. In tidy's test build, the functions
that differ only in the members their context variables stand for are 46 functions and 12% of the module's code
(measured at `072c72f`, with `--no-inline`).

# Design

**A context variable's members travel as one value, its bundle.** In a definition generic in `c`, `c` stands for a
context of one member, `__bundle_c`, whose value is the record of the members `c` stands for at the call, boxed
(`IrBox`), so that the definition, which can't know the record's layout, holds, passes on and drops it as one
reference. So the definition, and every lambda and function type in it that requires `c`, is lowered once, whatever
`c` stands for:

- **A call from code that knows `c`** to a definition generic in it builds the record of the members `c` stands for
  there, boxes it, and passes it as the one member. A `c` that stands for no contexts passes nothing, as today.
- **A function value given where `c` is a bundle**, as `body` given to `overlay`, is adapted (`CoreIrLowerMembers.coerce`)
  to a closure over an adapter that takes the bundle, unboxes it at the record type the giver knows, and calls the
  function with its fields as members. A lambda written at the call is lowered with that adapter as its entry.
- **Code generic in `c` that calls a function value requiring `c`** passes the bundle it holds as the one member.
- **A context variable bound to another and more**, as `c'` to `[c, Console]` in a call from inside a `[c]` definition,
  is a record of the `Console` members and `c`'s bundle, boxed: the adapter that unpacks it unpacks the inner bundle in
  turn.
- **Whether `c` can wait stays in the key.** A `c` that holds `Async` makes the functions that require it wait, and a
  function that waits is lowered as a state machine (see [Async](../deep-dives/async)), so a definition is still
  lowered once for a `c` that can wait and once for one that can't. A context variable's members' types beyond that
  are not in the key.

**Known members.** A call whose `c` members are all known today calls a specialisation that calls them directly, and
the inliner folds them in (`CoreIrLowerKnown`). A bundle hides them. Two choices:

1. Keep specialising on known members: a call that knows every member `c` stands for asks for the `__known`
   specialisation as today, and only a call that doesn't passes a bundle. This keeps hello world's start function as it
   is, and every `.wat` fixture, but leaves tidy's copies where `use Log(...)` binds lambdas the call knows.
2. Bundle always, and rely on the inliner: a small definition generic in `c` is inlined where `c` is known, and the
   unboxing adapter with it.

The plan is to build 2 behind a switch, measure code size and the generated-code benchmarks against 1, and keep
whichever wins; the fixtures tell where they differ.

# What changes

- `CoreIrLowerCallee.knowing`: the context arguments in a specialisation's key are a context variable's `waits` only.
- `CoreIrLowerTypes.toIrTypeIn` and `contextMembersOf`: a context variable bound to its bundle lowers to the one member
  `(BundleMember c, IrBox)`, a new `ContextMemberKey` case.
- `CoreIrLowerMembers.coerce`: adapting a function value between a bundle and the members it holds, both ways.
- Lambda lifting and captures: a lambda that captures `c`'s members captures the bundle.
- `CoreIrLowerKnown`: the choice above.

# Open questions

- An associated context variable, as `effect` in `[Walk(c)] c -> int`, which an instance fixes: is it a bundle too, or
  left specialised?
- A context variable that only the returned function requires (`CoreIrLowerCallee.returnedVariables`): the returned
  closure takes the bundle when it is called.
- What it costs at run time: one allocation for each call that builds a bundle from members that aren't static, and an
  unbox where a member is finally called. A bundle of static closures can be static data, as a closure over a top-level
  function is.
