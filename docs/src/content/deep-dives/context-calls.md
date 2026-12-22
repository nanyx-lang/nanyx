---
title: "Context calls"
description: "What a call to a function that requires contexts compiles to"
order: 5
---

This page says what a call to a function that requires contexts compiles to. What a user sees, that a function's
contexts are part of its type and passed where it's called, is in [Contexts](../language-guide/contexts).

# Summary

A function that requires contexts takes each of their members as a closure, and calls them through the function
table. Most calls pass members that are known when the call is compiled: the ambient `Console`, or an instance built
from attached definitions, whose members are top-level functions. So a closure over a top-level function is static
data, and passing one allocates nothing. A function is specialised on the members known at its call, so it calls them
directly and is not passed the ones it never reads. The [inliner](./inlining) then folds small functions such as
`println` into their callers.

`println` is an ordinary function, `[Console, ToString(a)] a -> ()`, that writes `toString(value)` through `Console`'s
`write`; it is not a member of `Console` because a context member can't be generic with a requirement of its own: a
member is passed as a closure, and a closure has no `ToString` to take. Every member it needs is known where it is
called, so the call passes only the value, to `println#string$known`, which calls `string.toString` and `write`
directly. The inliner then folds all of it into the caller: hello world's start function writes the string itself,
with no function table and no closures (`Nanyx.Compiler.Wasm.Tests/E2E/twentythree/expected.wat`). A member that is
not known is passed as a closure over the wrapper of a function, and called with `call_indirect`.

## Functions that require contexts as values

A top-level function that requires contexts can be passed as a value where they are all available, as in
`[1, 2] \list.map(println)` or `apply(say, "hi")`. Its value's type requires its contexts without parameters, such as
`Console`, those a def that doesn't write its type was inferred to require among them (`carryPlainContexts` in
`CodeGenContexts.fs`), and each call passes their members, as it does to any function value whose type requires contexts
([#836](https://github.com/nanyx-lang/nanyx/issues/836), see [below](#function-values-that-require-contexts)). It is
passed as a closure over its wrapper
that takes those members after its other parameters and captures the members of its parameterised contexts, found
where it is named; the wrapper calls the function with its arguments and them all
(`Lowering.WrapperCalling`, lowered in `CoreIrLowerLifted.fs`). The captured members are found as a call finds them: the type checker records
where a function named as an argument of a call, by its name or qualified (`math.max`), finds each parameterised
context, once that call has settled its type (`resolveReferenceInstances` in `ContextInstances.fs`), so `println` at
`int` is passed `ToString(int)`, `math.max` passed to `fold` over a `list(int)` is passed `Ord(int)`, and at a type
variable `a` of a function that requires `ToString(a)`, that function's member. One whose type the call leaves open, and
whose context is not in scope by its members' names, finds its instance once something settles the type, as such a
call does: once the def around it is inferred if that def doesn't write its type, and otherwise once the module is, as
in `def u: Point = apply(des, "ab")`, where only the type `u` writes settles `des`'s `Decode(a)`
([#2017](https://github.com/nanyx-lang/nanyx/issues/2017)). One whose type is still open then finds none
(`InferState.PendingReferences`), as at a type nothing constrains (below). So is a function named point-free as
a def's value, at the type the def writes (`resolveValueInstances`): `def g: [Console] int -> () = println`, and so
is one a record or tuple literal there holds, at its field's type, as `use Log(log = println)` gives `println` as a
`string -> ()` with `ToString(string)` ([#2323](https://github.com/nanyx-lang/nanyx/issues/2323)). Such a
def is not run in the contexts it writes, as a lambda is: its value is a function that requires them, so they are
part of its type, as they are of `def k = say` (`Contexts.extractDefContexts`, which the backend reads too). A context
it requires at a type nothing constrains, as `dbg(twice)` names `twice: [Show(a)] a -> string`, needs no instance:
when a parameter of the value is of such a type, the value is never called, since no value of that type is ever made,
so the closure captures a stand-in for each such member, which crashes (`CoreIrLowerInstances.neverCalled`,
[#599](https://github.com/nanyx-lang/nanyx/issues/599)). A def that doesn't write its type and names such a function
point-free, as `def f = println` does, is read as the lambda that calls it, `{ __p0 -> println(__p0) }`
(`ContextInstances.pointFreeAsLambda`, recorded in `ReadAs`), so it requires the context at its own type as any
function that calls one does ([below](#function-values-that-require-contexts),
[#807](https://github.com/nanyx-lang/nanyx/issues/807)). At the top level it is then an unannotated function, which
infers the ambient contexts it uses, not a script's value ([#1389](https://github.com/nanyx-lang/nanyx/issues/1389)).

A function with a context variable, such as `apply: [c] ([c] a -> b), a -> b`, is specialised on the members of the
contexts the variable stands for at each call, which it takes after its other parameters and passes to the function
value it calls. So `apply(say, "hi")` and `apply(double, 2)` call two specialisations of `apply`, one of which takes
`Console`'s members.

A name that a member in scope has calls that member, unless the type checker found it to name one of the module's own
top-level defs, declared in the file the name is written in (`LowerInput.TopLevelReferences`): a script's `def write = ...` shadows `Console`'s `write`, and
its calls run the def, though the script's statements run in `Console`
([#1278](https://github.com/nanyx-lang/nanyx/issues/1278)).

### Function values that require contexts

A function value whose type requires contexts ([Parametric contexts](../tour/contexts#parametric-contexts))
takes their members as parameters after its others, and each call passes them: the IR type `IrFunction` lists them,
by key, contexts without parameters sorted by name, then instances of parameterised ones sorted by key, and each
context's members in its layout's order ([#836](https://github.com/nanyx-lang/nanyx/issues/836)). A context without
parameters is passed as it is in scope where the call is. Its members are keyed by the context and the member
(`Console_write`), so two such contexts with a member of the same name are kept apart: a call of a member by its own
name is of the context the type checker found it to name (`LowerInput.MemberContexts`), and a member a callee requires
is the one of its key in scope, else the one a `use` of a record binds by its name, else the ambient instance's, else
the one member of that name of another context without parameters, which serves for it
(`CodeGenContexts.contextArguments`, [#3480](https://github.com/nanyx-lang/nanyx/issues/3480)). A parameterised one
is required at the types the value is called with, and its members are keyed by that instance (`Show_Point_show` for
`show` of `Show(Point)`): each call passes the instance the type checker found for it there, as a call to a top-level
function does ([#1368](https://github.com/nanyx-lang/nanyx/issues/1368)). So:

- A lifted lambda takes the members of the contexts its type requires as parameters, a parameterised context's
  instance among them where the lambda uses it ([#4007](https://github.com/nanyx-lang/nanyx/issues/4007)). It still
  captures the members of the others its scope supplies, those of an instance it loads itself with `use`: those of the
  def around it that it may call, by their parameters, and those each `use` in scope loads that it may call, by the
  locals lambda lifting evaluates the `use`'s bindings into, which it loads again with a `use` of its own
  ([#778](https://github.com/nanyx-lang/nanyx/issues/778)). It may call a member it names, by its key or its own name,
  in its body or a lambda inside it, and every member when it names a function that requires contexts
  ([#934](https://github.com/nanyx-lang/nanyx/issues/934)).
- A local function that requires a parameterised context, written, as in
  `def f: [Show(b)] b -> string = { x -> describe(x) }`, or inferred, as for `def f = { x -> describe(x) }`
  ([#550](https://github.com/nanyx-lang/nanyx/issues/550)), takes the context's members as a lambda takes those of a
  context without parameters. Its body calls a member by the key of the context as its type writes it, or by the
  member's own name, as a top-level function's does, where no other context it requires has a member of that name
  (`CoreIrLowerInstances.aliases`, [#1574](https://github.com/nanyx-lang/nanyx/issues/1574)). The def may be in one that writes its type or not, and its value may run in a context
  without parameters too, as `def f = { x -> println(x) }` runs in `Console`
  ([#807](https://github.com/nanyx-lang/nanyx/issues/807)). Passed as an argument, as in `xs \list.map(f)`, it is read
  as the lambda that calls it, `{ __p0 -> f(__p0) }`, once the call has settled its type, so that the lambda's call
  finds the instance there (`localFunctionArguments` in `Infer.fs`,
  [#1390](https://github.com/nanyx-lang/nanyx/issues/1390)). The type may be settled as a variable of the def around
  it, which then requires the context, as `apply(f, v)` does at `v`'s type; at a type left open otherwise it is passed
  as it is, as `dbg(f)` does. A lambda that names such a function captures the members of the def around it, as one
  that names a top-level function that requires contexts does (`requiresContexts` in `CodeGenLowering.fs`,
  [#1397](https://github.com/nanyx-lang/nanyx/issues/1397)). The type checker keeps such a context out of the function's type (it records it beside
  it, `TypedModule.ContextTypes`), so the backend puts it into the type of the function's lambda, in the lambda's own
  type variables (`localContexts` in `CodeGenLowering.fs`). It does the same for a context without parameters that
  the function writes, as in `def body: [Db] () -> int = { run() }`: each call passes its members, and the function
  captures none of them from around its `def` ([#4315](https://github.com/nanyx-lang/nanyx/issues/4315)). And it does
  so for a context variable of the def around it that the function writes, as in `def go: [c] int -> int` inside a
  `[c]` def: the type checker records the variable as the def around it's
  (`InferState.LocalContextVariables`), so the members it stands for at each call of that def are passed to the local
  function ([#2465](https://github.com/nanyx-lang/nanyx/issues/2465)). A function generic in variables of its own has a closure for each
  type it is used at (`GenericLocal`), each taking the members of the instances at that type. A call to the function
  finds each context where the type checker found it at the call, by its place among those the type writes
  (`CoreIrLowerInstances.foundAt`): an instance built from attached definitions (one whose single member requires
  contexts of its own, as `Queue.==` requires `Eq(a)`, is an `InstanceDerived` whose instances the type checker finds
  as for a call to the definition, `ContextInstances.synthesizeInstance`,
  [#1668](https://github.com/nanyx-lang/nanyx/issues/1668)), one derived from a type's parts, or
  one in scope, such as the def around the call's own or a `use`'s. It finds each member's type there too, from the
  context's declaration at the call's types, so that a generic member, such as the compiler's own `==` of `Eq(int)`,
  is passed at that type ([#2809](https://github.com/nanyx-lang/nanyx/issues/2809)). In its body, the function has each member by the
  key the type writes too (`Show_b_show`), or that the type checker writes for one it inferred
  (`TypedModule.LocalContexts`), which the calls in it find it by. A lambda inside it captures them from it by those
  keys, as a lambda inside a lambda captures the members that one is passed, so that it can call a function that
  requires the context at the function's own variable, as `{ t -> eq(s, t) }` does in
  `def outer = { s -> { t -> eq(s, t) } }` (`passedMembers` in `CodeGenLowering.fs`,
  [#2813](https://github.com/nanyx-lang/nanyx/issues/2813)). A lambda whose type requires a context at a variable of the
  function it is written in, as a `list.build` block's `[c, Emit(a)]` does in a function generic in `a`, has the members
  each call passes it by the key of the context at that variable's name too (`Emit_a_emit`,
  `CoreIrLowerInstances.namedKeys`), so that a lambda inside it captures them by that key
  ([#3755](https://github.com/nanyx-lang/nanyx/issues/3755)). So a lambda captures members from the innermost function
  around it that has them: the top-level def, a lambda, or a local function. A local function inside another captures
  them from that one, which captured them from the function around it in turn. An inferred local function that calls a
  function that requires a well-known context, such as `Eq`, at a variable of its own requires the context too, as it
  does any other (`ContextInference.resolveLocal`), and so does one that uses a well-known context's operator on one of
  its variables, as `a == b` or `a < b`: the operator then calls the member of the instance the function is passed, as
  a top-level def's does (`EqualityOperators.callMembers`), so that a type's own `==` or `compare` is the one used
  ([#2809](https://github.com/nanyx-lang/nanyx/issues/2809)). An operator on a structure of its variables, as
  `[a] == [b]`, makes it require the context of each variable it compares, and the def around it derives the
  structure's instance from those, as it does for its own (`InferState.LocalStructureInstances`,
  [#3055](https://github.com/nanyx-lang/nanyx/issues/3055)); `<` on a structure of a variable is ordered that way in a
  top-level def that writes no type too. Only the rest of a union it compares, as `r` in `#none | r`, is compared by the
  compiler's own at each type the function is specialised at (`InferState.LocalComparisons`). A generic local function used in another one, at that one's own
  variables, as `eq` is in `def twice = { v -> eq(v, v) }`, is used at each type the other is used at: its closure is
  made at those types where it is defined, and the other's closure captures it at them
  (`CoreIrLowerLocals.usesWithBindings`), however deep the local functions are nested. Inlining makes these members
  direct calls where they are known, as it does any closure's.
- A top-level function named as a value is a closure over a wrapper that takes the members its value's type requires
  and captures the others, found where it is named. Named at a structure of the variables the signature around it
  writes, as `hashOf` is at `(k, v)` in a `[Hash(k), Hash(v)]` def, it captures the instance derived from theirs, as a
  call there does (`ContextInstances.resolveInstancesAt`, [#3614](https://github.com/nanyx-lang/nanyx/issues/3614)).
- A def with context variables, such as `[c]` in `run: [c] ([c] () -> string) -> string`, is specialised on the
  members of the contexts they stand for at each call (`CoreIrLower.callee`), and takes those members after the ones
  it declares. A parameterised one is passed from the instance the type checker finds for it at the call, as for a
  context the def declares (`ContextInstances.resolveVariableInstances`, `InstanceForVariable`): one in scope, or one
  built from the type's attached definitions, as `ToString(int)` for `c` in `show(ToString(int).toString, 5)` is.
  A context's member named as a value, `ToString(int).toString`, is a closure that calls the member it is passed
  where it is called, so it needs no instance in scope where it is named
  ([#4007](https://github.com/nanyx-lang/nanyx/issues/4007)).
- A function value given where one requiring other contexts is expected, as an argument, a context member, a `use`
  binding, a list element, a branch of an `if` or a `match` (`CoreIrLower.Branch`), or a def's result, is adapted
  (`CoreIrLowerMembers.coerce`), and so is a value of a type generic in contexts that carries fewer than expected. A
  def's result is adapted to the type it declares, a generic def's once its type arguments are in, even where a
  parameter's type still has a variable ([#1872](https://github.com/nanyx-lang/nanyx/issues/1872)). A function is
  adapted to a closure over an adapter that
  holds it, drops the members it doesn't take and captures the ones it needs that the expected type doesn't pass, as
  they are where it is given. That is how `use Console(write = { s -> write(...) })` calls the outer `write`, and how a
  builder's `try`, whose context variable no call binds, takes a continuation that prints. A member of an instance the
  expected type requires at other types, the same member of the same context, is passed on rather than captured
  (`ContextMemberKey.passedFor`): a builder's block that requires `Emit(H(#x | #y))`, given to a builder at
  `Emit(H(Msg))`, emits into that builder, not into the builder whose block it is written in.
- A member of a context without parameters that is generic in type variables of its own (`ret: a -> #some(a) | r`)
  is made once, at its `use`, and called at many types, so its context's layout has the values of those variables
  boxed (`IrBox`: a closure whose function returns the value), and so does the lambda a `use` binds to it. A call
  boxes what it passes and unboxes what it is given back, rebuilding a tag's cell, a record or a list around the parts
  it converts, and a function passed to the member or returned by it is adapted the same way (`CoreIrLowerBoxes`,
  [#1160](https://github.com/nanyx-lang/nanyx/issues/1160)). Such a member takes one value even when a call has its
  variable at a tuple, so `ret((x, y))` passes the tuple whole and `ret(x, y)` passes one made of its arguments, where
  a function whose input is a tuple takes the tuple's elements (`CoreIrLowerArguments.takesOneValue`,
  [#2413](https://github.com/nanyx-lang/nanyx/issues/2413)).
- A member of a context without parameters that is generic in a context variable of its own, as `Proc`'s `try` is in
  `[c] ((#some(a) | r), ([c] a -> #some(b) | r)) -> #some(b) | r`, is laid out twice: once with the variable holding no
  context, and once, its version that waits (`WaitingMember`, `Proc_try_waits`), with it holding `Async`
  (`CoreIrLowerTypes.waitingMemberType`). A continuation that waits can't be held as one that doesn't, since whatever
  calls it would not wait for it. So a function that requires the context takes both versions, and a call of the member
  calls the version that waits where the type it is called at waits where the other doesn't
  (`CoreIrLowerTypes.waitsWhereNot`), as `try` does in a `proc` whose rest calls a function that waits. A `use` binds
  both: lambda lifting evaluates the binding into a second local marked `__waiting` (`ClosureSyntax.waitingOf`), which
  lowers the lambda again with its own context variables holding `Async`, a specialisation of its own
  ([#3506](https://github.com/nanyx-lang/nanyx/issues/3506)). Only a member the module calls with a function that can
  wait, one that requires `Async` or a context variable of the def the call is in, has the version that waits
  (`CodeGenContexts.membersCalledWaiting`), so a program whose workflows never wait makes no state machine for one.

So a lambda that uses a context may leave the scope that supplies it, and a function may be named as a value where
its contexts aren't available. A lambda that leaves still requires the context where it is called, as its type says.

# Design

## Closures over top-level functions are static data

A closure over a top-level function captures nothing,
so it is laid out once in the data segment, as a closure on the heap is laid out, with a reference count of 0. String
literals work this way too: `retain` and `release` leave a count of 0 alone, so the closure is never freed. A call
site passes a constant address.

This is not specific to contexts. Lowering makes every closure that captures nothing an atom, `AStaticClosure`
(`closureOver` in `CoreIr.fs`), rather than a `MakeClosure`: a context member passed at a call, a top-level function
passed as a value (`list.map(xs, double)`), and a lambda that captures nothing, which lambda lifting made a top-level
function. An atom is never a variable, so reference counting gives it no dup or drop, as it gives a string literal
none. The module lays out one block for each such function after its string literals (`staticClosureData` in
`DataSegments.fs`): a count of 0, an info word of 0, since nothing ever drops it, and the function's table slot.
The tests are in `Features/Memory/StaticClosureTests.fs`.

## Specialising on known members

The monomorphiser specialises a generic definition on its type arguments (`println#string`), and a definition that
requires contexts on its context members too (`CoreIrLowerKnown.fs`):

- A specialisation's key is the definition, its type arguments, and, for each context member, either what it is known
  to be (a top-level function, a top-level value or a constant) or "unknown". A member is known when the call finds it
  as a closure over a top-level function's wrapper (the ambient instance, an instance built from attached
  definitions), as a top-level definition's value, or bound by a `use` to a top-level function that is not generic and
  requires no contexts, or to an int or bool literal: `use Counter(bump = addThree, limit = 1000003)` makes both
  members known ([#1299](https://github.com/nanyx-lang/nanyx/issues/1299)). So does a `use` of a lambda: one that
  captures nothing is a static closure over its lifted function (`KnownLambda`), and one that captures values is known
  as a function only (`KnownLambdaOver`), since its closure differs from call to call
  ([#1877](https://github.com/nanyx-lang/nanyx/issues/1877)). A `use` of a generic function, of a cell's value or of
  any other expression leaves the member unknown. A `use l` of a name a lambda gives an instance, where nothing loaded
  since the lambda's body began has shadowed it, changes nothing and is left out (`InferState.UnchangedLoads`), so a
  lambda inside it calls the def's members as one that captures them does, known where they are
  ([#4007](https://github.com/nanyx-lang/nanyx/issues/4007)).
- A member that is a closure over a definition that requires contexts of its own, derived from the parts of a type or
  attached to it, is known when every member of those contexts is known where the type checker found them, and the
  definition has no context variables (`KnownDerived`, `CoreIrLowerMembers.knownDerived`). `Iterable`'s `step` for
  `Interval(int)` is `Interval.step`, which requires `Enumerable(int)`, whose `next` is `int.next`: a `for` over an
  interval of ints calls `Interval.step` specialised on `int.next` and `int.compare`, which are inlined, rather than
  passing it closures over them ([#3639](https://github.com/nanyx-lang/nanyx/issues/3639)). An instance with such a
  member among others, as `Iterable(PriorityQueue(p, v))`, whose `step` requires `Ord(p)`, is `InstanceDerived` with a
  node for each member whose definition finds instances of its own. Where the member is used as a value, its closure
  captures the members' values, as a derived member's closure always did.
- A member of an instance built from attached definitions whose definition has a context variable that the instance's
  type fixes is not known: `seq.step: [k] ([k] seq(a)), …`, as `Iterable`'s `step` for a
  `[Console] seq(int)`, needs `Console`'s members, which a call that steps it is passed, as the instance's associated
  context `effect` ([#3997](https://github.com/nanyx-lang/nanyx/issues/3997)). Its closure is over the wrapper at the instance's types,
  contexts and all, and captures those members there, as a function named as a value captures its parameterised
  contexts' (`CoreIrLowerMembers.capturedByMember`, [#3998](https://github.com/nanyx-lang/nanyx/issues/3998)).
- In a specialisation, a known member is not a parameter. A call to it is a direct `call` or `return_call`. A call that
  passes it on passes it as known, so the callee is specialised on it too. The exception is a lambda that captures
  values: the specialisation still takes its closure, as the lambda's environment, and a call through it is a direct
  call to the lambda with the closure first (`KnownMember.isPassed`). Inlined, the lambda reads what it captures from
  the closure, which the function borrows.
- A lambda whose type requires a context, as a `memory` block's does `effect` in a function generic in `Iterable`,
  is passed its members where it is called. In a specialisation that knows them as definitions, a parameterised
  context's instance members, which are the same wherever the lambda is called, it is specialised on them as it is on
  the members it captures. A member a `use` gives is not, since a call under another `use` passes that one's, and nor
  is a local function generic in variables of its own (`knownPassed` in `CoreIrLower`'s closures, `NoteKnownParameter` in
  `CoreIrLowerLifted.liftedCapturing`), so that a `for` loop in the block over the function's collection calls the
  collection's known `step` and makes nothing for an element. The scope names a generic function's members by its own
  keys, `Iterable_c_…`, where the lambda takes them at the call's types, `Iterable_Countdown_…`: the one member in
  scope that is the same member at other type arguments is it.
- A member that is not known stays a closure parameter: a member that a function not specialised on it passes on.
- A known member that the specialisation never reads is not passed.
- Specialisations on members count towards the limit on specialisations per definition (`maxSpecialisations`).
- Debug and release builds specialise alike, since specialising changes no behaviour.

Hello world's `println#string$known` calls `string.toString` and `write` directly, and its call passes only the
value. The cost is code size: a definition called with several instances has a specialisation for each, which is the
trade monomorphisation already makes for types. A specialisation on known members is named with `$known`
(`greet$known`). A definition that declares contexts is not exported, since no host could pass it the members, and
its own form, which takes all its members, is lowered only where a call asks for it: a function value, or a caller
that does not know the instance (`CoreIrLower.calleeKnowing`). So each such definition is emitted once for each way
it is called, not as an exported plain copy beside its `$known` one
([#1269](https://github.com/nanyx-lang/nanyx/issues/1269)).

A def that doesn't write its type and infers an ambient context, such as `def greet = { name -> println(name) }`,
takes the context's members as one that writes `[Console]` does
([#1245](https://github.com/nanyx-lang/nanyx/issues/1245)). An `@entry`, and a script's statements, are called by the
host's `run` with the members of the `Console` the host `use`s. The host's `run` is inlined into the start function,
and so is the entry, whatever its size, since the module calls it once
([#1883](https://github.com/nanyx-lang/nanyx/issues/1883)), so the closures over those members are known there, and the simplifier and the inliner turn `println`'s call of
`write` into a direct one ([#1469](https://github.com/nanyx-lang/nanyx/issues/1469), see [Inlining](./inlining)).

How it is built:

- A call works out which of the members it finds are known (`CoreIrLowerMembers.knownMembers`, from what
  `LowerInput.ContextArguments` finds) before it lowers its arguments, and asks for the callee by a key that names them
  (`SpecKey.Known`). It passes the others as closures.
- The specialisation binds each known member to a local, not a parameter. A call through that local is a direct call to
  the function the member wraps (`CallValue`), with its arguments arranged as the wrapper would arrange them
  (`directArguments`). A call that passes the local on to a function that requires the context finds it known, so the
  callee is specialised on it too.
- A lambda that captures the local is specialised on the member in turn, as a function a call passes it on to is
  (`CoreIrLowerKnown.knownCaptures`): the lambda is lowered once for the members it captures that the function knows,
  binds each to its value rather than reading it from its environment, and so calls it directly. Those it captures
  after its other captures are not captured at all, so a lambda that captured only known members, such as `list.sum`'s
  `{ total, x -> total + x }` at `int`, is a static closure, made once, and adds with `int.+` itself
  ([#2311](https://github.com/nanyx-lang/nanyx/issues/2311)). A local function generic in variables of its own keeps
  its captures, since it finds them by keys of its own.
- Anywhere else the local is read, it is a value: it is passed to `list.map`, say. Only then is
  the local given the member's value, a closure over the wrapper or the top-level value, at the top of the function
  (`WithKnownValues`, which looks for the locals the body names with `usedOf`). A member that is a generic top-level
  value, such as `list.default: list(a)`, is that value at the member's type where the callee takes it
  (`CoreIrLowerKnown.knownValue`), as a generic function member is the function at that type
  ([#1794](https://github.com/nanyx-lang/nanyx/issues/1794)).
- Lambda lifting turns each binding of a `use` into a local `def`, so a `use`'s member is a local. A `def` whose value
  is a top-level function named as a value, a literal, a lambda, or a local known already records its local as known
  (`FunctionLowering.NoteDefinedKnown`): such a local never changes, as a cell is a `def` of `mut(...)`. A call that
  finds a member in scope in such a local finds it known, and a call through the local is a direct call.

This is what Rust does for generic functions, as against `dyn` trait objects, and what GHC's specialisation does for
type class dictionaries.

## Associated types

A context's [associated types](../language-guide/contexts#associated-types) are its last parameters, which a signature
doesn't write. `AssociatedTypes.fs` writes the module that way before inference: `context Iterable(c) = (elem: type, ...)`
declares `Iterable(c, elem)` (`TypeDefModifier.AssociatedTypes`, `TypeDefInfo.AssociatedTypes`), `[Iterable(c)]` in a
signature is `[Iterable(c, elem)]` over a type variable of the signature named `elem` (or `Iterable(c).elem` where another
context in scope has one of that name), `Iterable(c, elem = string)` is `Iterable(c, string)`, and a context written as a type,
as a `use Iterable(Bag)(...)` writes it, is given a `_` for each. The type checker then needs little that is new: an
instance is chosen by the arguments but its associated types, and fixes those (`ContextInstances.nearestOf`); one built
from attached definitions fixes them by its members' types, as `int.fromString` fixes the `failure` of `FromString(int)`, or by
an attached alias, `type Bag.elem = int`, and leaving one unfixed or fixing it two ways is an error.

A type is written back for a reader with each associated type it uses bound by name in its context, never bare: a
signature's `[Iterable(c)] c, elem -> elem` is written `[Iterable(c, elem = a)] c, a -> a`, as the bare `elem` would read as a
type's name. Given the module's type definitions (`Unifier.tyToDisplayStringIn`, `Signatures.typesWithContexts`),
`Unifier.associatedRenaming` gives a signature's variable named after an associated type, where the type uses it
elsewhere too, the next Latin letter the type doesn't use, as `displayRenaming` names a variable in `Source`, whatever the
notation; one inference leaves open is named with the rest, `[Num(α, fraction = β)] α, α -> β`. Each variable gets its
own name, so two `Iterable`s bind two. The printer (`TypePrinting.printTy`) writes each associated argument by name,
`Iterable(c, elem = string)`, but for a variable of that associated type's name, which is then one the type uses nowhere
else, so it is left out: `[Iterable(c)] c -> int`. Source can still write the bare `elem` and `Iterable(c).elem`; only the
printed form changes. Hover, the info view (its Context flow too, which names a def's contexts together with its type),
`nanyx check`, the type lenses, the stdlib reference and the refactorings that write a type do so, and so does a
diagnostic (`Unifier.messageText`, `Unifier.typeText`): a
mismatch found when the module's constraints are solved is written once its type definitions are known, and a message
inference makes is written with the type definitions it has so far. A message made without them, as by a check that has
no state to hand, still writes the arguments positionally.

A diagnostic writes its types as hover does, in the same notation, so a variable is `α` in the error and in the hover
beside it. A message is a function of a printer, `(Ty -> string) -> string`, and the types it names are renamed
together: `messageText` runs it once with a printer that collects them, names them all at once as
`tysToDisplayStringsIn` does, and runs it again with a printer that writes each by those names. So a variable in two of
them has one name, `'α' vs '#some(α)'`, and none is written by the number the compiler gave it, `t17`. A message about
one type writes it with `typeText`. A variable a signature names keeps its name. `Unifier.tyToString`, which writes
made-up variables by their numbers, is left for the backend's names and for tests that compare types.

A function's type need not write its associated types, as `elem` in `countAll: [Iterable(c)] c -> int`, though its body has
values of them, whose layout depends on what they are. So the type checker records what each one is at each call, by
the name the callee's signature gives it (`TypedModule.AssociatedArguments`), or, for one the signature fixes,
`[Iterable(c, elem = int)]`, by the context's name for it, and keeps those names on the variables when the constraints
are solved (`InferState.AssociatedVariables`). The backend binds the callee's variables of those names, in its body's
types, in the associated types its own calls pass on and in its context members' types, to them where it specialises
it (`CoreIrLowerCallee.withAssociatedArguments`), so `countAll` at a `Bag` of ints reads the `int` in
the `elem` its `step` gives, and a member known at the call, such as the generic `list.step` for `Iterable(list(int))`, is called
at the type the call fixes. A body need have no value of an associated type it passes on: `{ b, e -> b ** e }` on
`[Num(a)]` passes its `fraction` on to `__pow`, which divides with it. A context member's type that names an
associated type nothing binds is boxed, as a member's own type variables are (`coreIrContextParameters` in `CodeGenContextParameters.fs`).
One the signature leaves out, `item` in `[Each(c)] c -> int`, is the variable of that name in the body's types, the
lambdas lifted out of it included, as a member called in a `memory` block is in one, so each call binds it
([#3603](https://github.com/nanyx-lang/nanyx/issues/3603)), or in the associated types a call in it passes on, as
`[Iterable(c)] c -> ()` passes its `cursor` on to `loop`, though it has no value of one.

Another of a function's contexts may name an associated type, as `ToString(elem)` does in
`[Iterable(c), ToString(elem)] c -> ()`: it is determined, since the instance of `Iterable` fixes it
(`Contexts.ensureContextTypesDetermined`), and at a call the contexts are read with one variable for each name across
them (`ContextInstances.contextArgTysAtCall`), so the `ToString` found is for the `elem` the `Iterable` fixed. The
callee's signature is read there as its own module writes it, so a type of its module that an aliased import makes the
caller write as `m.K` is still read by its name `K`. For a def that doesn't write its type, it is the signature
inference gives it (`ContextInference.annotation`), which writes a nominal type's arguments,
`[Eq(a)] Obj(a), Obj(a) -> bool`: `Obj` alone would be read at the type's own parameters, which an imported type
numbers by its own module, as the caller numbers its variables ([#2695](https://github.com/nanyx-lang/nanyx/issues/2695)).

### Associated contexts

An [associated context](../language-guide/contexts#associated-contexts), a member of kind `context`, is one of those last
parameters too (`TypeDefModifier.AssociatedContexts`, `TypeDefInfo.AssociatedContexts`), a context variable where the
members write it. `AssociatedTypes.fs` reads `effect` in a context list as that variable, and a function type that requires
the context and names the variable nowhere else, in its list, its inner type or by fixing it, has it added to its own
contexts (`withUnwritten`), so a call requires what the instance requires. A list written as a context's argument,
`effect = [Console]`, is a union of those contexts, as a context variable is solved to one (`WrittenContexts.argument`);
`[]` is `undefined`, so a call doesn't read it as an argument that never gives a value
(`AssociatedContexts.typeArguments`).

An instance built from attached definitions fixes it as everything its definitions require in its place
(`AssociatedContexts`, called from `ContextInstances.synthesizeInstance`). The members are read with a variable of their
own at the associated context, and each member that writes it gets one of its own, which matching its definition solves
to the definition's context variables there; what the definition writes is added, as worked out for an instance's other
contexts (`beyondMember`, [#3997](https://github.com/nanyx-lang/nanyx/issues/3997)). Their union is the associated context:
the call's variable is solved to it, and a list the signature fixes must have room for it (NYX0269). The members are then
taken to declare the union, so none of it is also required where the instance is found.

The backend binds the variable at each call from `TypedModule.AssociatedArguments`, by the name the callee's signature
gives it, which `LowerInput.AssociatedContextVariables` lists, so the callee is specialised on the members of the contexts
it stands for (`CoreIrLowerCallee.contextVariables`). A member whose definition requires the contexts its type requires there,
written as `Loud.second: [Console] Loud -> int` or through a context variable as `Stream.first: [k] ([k] Stream) -> int`, is a
closure over the definition's wrapper at a type that requires them, so its callers pass their members on to it, as to a
function value; it is not called as a known member, which would pass none (`CoreIrLowerKnown.wrappedAt`, `passesMembersOn`).

## Type arguments

A [type argument](../language-guide/type-arguments) chooses an instance as any argument whose type mentions a type
variable does. A parameter that takes one is written with the built-in type `Type(a)` (`TypeValues.fs`), and the
expression `type Point` is a `TypeValue`, of type `Type(Point)` (`TypeArguments.infer`). `TypeArguments.rewrite` runs
before `AssociatedTypes`: for each named parameter `into: Type(into)` of a def's signature, whose type names the
field's own name, it writes `into` wherever the def writes it as a type, in its signature and in the types written in
its value (`type into` among them), as the type variable it is; `into: Type(a)` needs nothing, since `a` is a type
variable already. The old forms, `type a` as a positional parameter (a `TypeArgument` type, read as `Type(a)`) and
`into: type` as a named one (written as `into: Type(into)`), still compile for one release, and `TypeArguments.rewrite`
gives each a warning whose fix rewrites it (NYX0282). `AssociatedTypes` then reads the type in a `type Iterable(c).elem` or
`type elem` as it reads any type written in a def's value, so an associated type is a type argument too. It also reports a type parameter declared wrongly (NYX0270), and
a `Type` value chosen with `if` or `match` or held in a list with another type's (NYX0272), each read then as the
first, so that inference has no conflict among them to report again.

A call that leaves out a type argument (`TypeArguments.LeavesOut`, next to `NamedArguments.check`) gives back its
callee's result type all the same, without checking its arguments, so the code around it fixes the type it should have
passed; `TypeArguments.report` reports it (NYX0271) once the module's constraints are solved, naming that type. A
`Type` value holds nothing at run time: the backend lays out `Type(a)` as unit and lowers `type Point` to `()`.

The prelude's `Typed(a) = (typeOf: Type(a))` has an instance of the compiler's own for every type with no type
variable in it (`TypeValues.passesBuiltIn`, checked in `ContextInstances` after an instance in scope and before
synthesis from attached definitions): `InstanceSynthesized`, whose `typeOf` is the prelude's `__typeOf: Type(a) = type
a`, specialised at the type as any generic value is. A type variable's `Typed` is required, as any context of one is.

After specialising, the [inliner](./inlining) folds small functions such as `println` into their callers, and makes
the members of a `use` it brings into the same function as their calls known.
