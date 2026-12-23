---
title: "Lazy sequences"
description: "How seq(a) is represented, why there is one sequence type, how Iterable works, and how for loops and yield compile"
order: 19
---

What sequences do is described in [Sequences and queries](../language-guide/sequences-and-queries),
[Ranges](../tour/ranges), [Workflows](../language-guide/workflows#yield-and-sequences) and
[prelude: sequences](../stdlib/prelude-sequences). This page gives the design behind them and says how the compiler
builds them. What is still open is in issues: inferring `Iterable` for a def that loops over its parameter in a
sequence's block ([#3093](https://github.com/nanyx-lang/nanyx/issues/3093)), a shorter way to write such a parameter
([#2775](https://github.com/nanyx-lang/nanyx/issues/2775)), a range of chars
([#2731](https://github.com/nanyx-lang/nanyx/issues/2731)), a `for` over only unbounded ranges
([#2777](https://github.com/nanyx-lang/nanyx/issues/2777)) and fusing chains of `map` and `filter`
([#2773](https://github.com/nanyx-lang/nanyx/issues/2773)). Compiling `seq { }` on async's state machines is on
[Effect handlers](../work-in-progress/effect-handlers). Making `for` loops and `seq.fromIterable` step cursors, so that
two collections can be walked side by side without collecting either, is on
[Pull iteration](../work-in-progress/pull-iteration).

# One type

There is one lazy sequence type, `seq(a)`, attached to as `seq` or `Sequence`, as lists are `list` or `List`; the prelude
writes `seq.map`. The prelude declares it as `Sequence`, a type as a user's is, and `seq` is its alias (`Seqs`,
`BuiltinTypeNames`); it is shown as `seq(int)`.

There is no separate `gen(a)` for sequences that may be infinite. The type checker can't prove a sequence ends:
`takeWhile` and `unfold` may or may not stop, and a `while` loop inside `seq { ... }` could claim to be finite with
nothing to check it. A split would also mix finiteness with purity, and purity is what contexts track. So `seq[0..]` is a
`seq(int)`, like `seq[1..10]`, and what a `gen` type would have caught, a `for` over only `0..`, is an error of its own
(NYX0217, see [`for` loops](#for-loops)).

# Representation

A sequence is a function that, when called, gives back the first element and the rest of the sequence, or `#done`:

```nanyx fragment
export type Sequence(a) = [k] protected (next: [k] () -> #next(a, Sequence(a)) | #done)
```

`Sequence` is a nominal type, not a structural alias: attached definitions such as `seq.map` need a type of their own to
attach to, the recursion goes through a name, and since the library keeps the representation to itself it can change
it later (chunking, fusion) without breaking anyone. It is protected, so a sequence is made with the library's
functions, and read with `s.next()`. It is generic in contexts ([Types generic in
contexts](../language-guide/contexts#types-generic-in-contexts)), and its tail, `Sequence(a)` in its own body, is a `[k] seq(a)`
too, since a protected type can name itself.

It is a singly linked list whose tails are functions rather than cells. The closest prior art is OCaml's `Seq`
(`type 'a t = unit -> 'a node`, in the standard library since 4.07), whose functions were the list to start from:
`unfold`, `map`, `filter`, `take`, `zip`, `fold_left`, `uncons`. Haskell lists, Scala's `LazyList`, Clojure's
`lazy-seq` and Scheme streams have the same shape but store each tail once it has been worked out. Rust, C#, Java and
Python iterators are the other approach: a `next()` that changes the iterator.

What this representation gives:

- **It is pure.** There is no hidden position. Calling `next` on the same sequence twice gives the same answer,
  when its steps are pure.
- **Looking ahead and going back cost nothing.** Calling `next` moves nothing; you move on by keeping the rest.
  A parser can keep a position and come back to it, where a stateful iterator needs a separate peekable wrapper.
- **It reads like a list.** A function matches on `#next(x, rest)` and recurses; `zip` pulls from both.

What it costs:

- **An allocation per element**: the closure for the rest and the `#next` it is returned in, where a stateful iterator
  changes one object in place. Reference counting can't reuse these the way it reuses a list held once, since each is
  a new closure.
- **`filter` must not grow the stack.** Its `next` keeps pulling until an element passes, so it does that with a tail
  call. [Tail calls](./tail-calls) are guaranteed for closures, so a tail-recursive `filter` runs in constant stack.
- **Walking a sequence twice does its work twice.** Tails are not stored once worked out. Storing them would need a
  mutable cell in every node, and a sequence whose start is still held would keep every element worked out so far
  alive (the "holding onto the head" leak in Haskell and Clojure).
- **There is no cleanup hook.** A sequence over an open file that is abandoned halfway has no `Dispose`. Contexts help:
  a `[FileSystem] seq(string)` can't be pulled outside the scope that supplies `FileSystem`, so whatever opened the
  file is still there to close it.

# Effects

A sequence whose steps use a context says so in its type: reading lines gives a `[FileSystem] seq(string)`, which can
be pulled only where `FileSystem` is available, and a sequence whose steps wait would be an `[Async] seq(a)`, which is
what Kotlin calls a flow. No second sequence type is needed for impure sequences.

Pulling such a sequence again runs its steps, and their effects, again. Since its type says so, the official linter's
`repeatedPulls` rule warns when a def pulls one more than once on some path, and its fix pulls it once into a list
([Sequence with effects pulled more than once](../standard-tools/official-linter#sequence-with-effects-pulled-more-than-once)).
The rule is `repeatedPulls`, in `nanyx.lint`'s `lint.pulls`.

Because a lazy function runs its callback when the result is pulled, not when it is called, it moves the callback's
contexts into the type of its result, where an eager function requires them at the call:

```nanyx fragment
list.map: [c] list(a), ([c] a -> b) -> list(b)          -- runs f now: needs c now
seq.map:  ([c] seq(a)), ([d] a -> b) -> [c, d] seq(b)   -- runs f when pulled: the result needs c and d
seq.fold: [c, d] ([c] seq(a)), b, ([d] b, a -> b) -> b  -- runs now again
```

So a lambda given for `d`, a context variable that only the result carries, is checked as a constructor's field is:
outside the def or top-level value it is written in, which needn't have its contexts. A pure function, or a top-level
value, can make a `[Console] seq(int)` with `seq.map`, and whatever pulls it needs `Console`. Where a
`[Console] seq(int)` is expected, either of `[c, d]` may be the one that requires `Console`.

A sequence whose steps read a `mut` cell requires `Memory`, so it can't leave its `memory` block
([Memory](../language-guide/memory#values-cannot-escape-memory-scope)).

# Taking anything that can be iterated

Nanyx has no subtyping, so a `list(a)` is not a `seq(a)`. A function that only walks its argument doesn't need one: it
needs to be able to find where a walk starts and step it. The prelude's `Iterable` context says that:

```nanyx fragment
export context Iterable(c) = (
  elem: type
  cursor: type
  effect: context
  begin: [effect] c -> cursor
  step: [effect] (c, cursor) -> #next(elem, cursor) | #done
)
```

`begin(xs)` gives a cursor where a walk of `xs` starts, and `step(xs, cursor)` the element there and the cursor after
it, or `#done` at the end. A cursor is a value: stepping the same one twice gives the same answer, as a `seq` does, and
a caller can hold two and step each in turn. It is given apart from the collection, so it can be just a position: a
list's is the rest of the list and an array's an index.

| Type | Cursor | `effect` |
|---|---|---|
| `list`, `Stack` | the rest of the list | `[]` |
| `Array`, `Slice` | an index | `[]` |
| `[k] seq(a)` | the sequence still to pull | `[k]` |
| `Interval` of an `Enumerable` type | the next value, or `#last` past the last of its type | `[]` |
| `Queue`, `Deque` | the front still to walk, and the back | `[]` |
| `PriorityQueue` | the queue still to take off | `[]` |
| `SortedMap`, `SortedSet` | the entries still to come, each with the subtree after it | `[]` |
| `Map`, `Set` | the list `toList` gives | `[]` |
| `MList`, `MArray`, `MStack`, `MSlice` | the list `toList` gives, made by `begin` | `[Memory]` |

- **A type gets the context by attaching `begin` and `step`.** The compiler builds an instance from a type's attached
  definitions by member name, as it builds `ToString(a)` from an attached `toString`
  ([Context synthesis](../language-guide/contexts#context-synthesis)). It matches each definition against the member's type
  with the context's parameters made fresh, since the context was declared in another module whose variable ids can be
  ones this module has settled (`ContextInstances.contextMemberTypesFresh`). A definition that requires an instance of
  its own, as `PriorityQueue.step` requires `Ord(p)` and `Interval.step` `Enumerable(a)`, is passed the one a call to
  it would find (`InstanceDerived`).
- **The element and cursor types are [associated types](../language-guide/contexts#associated-types),** `elem` and
  `cursor`. An instance's definitions fix them by unification: `list.step: list(a), list(a) -> #next(a, list(a)) | #done`
  makes `Iterable(list(int)).elem` an `int`. A signature constrains only the container, and fixes the element type where
  it needs to, as in `[Iterable(c, elem = string)]`.
- **What the walk requires is an [associated context](../language-guide/contexts#associated-contexts),** `effect`: what
  `begin` and `step` require together. A function that steps a collection without naming it requires it where it is
  called, so `loop(marr, f)` needs `Memory` there and a walk of a `[Console] seq(int)` needs `Console`.
- **`loop` is a prelude function over them.** `loop(xs, f)` calls `f` on each element in order: `f` gives `#continue`
  to go on, and anything else stops the loop and is its result; a loop that reaches the end gives `#done`. Specialised
  on a known instance, `begin` and `step` are direct calls, so a loop over a list makes nothing for each element. Each
  collection keeps a `loop` of its own too, `list.loop` and the others, which code can call by name.
- **Why not a pushing `loop`, or a sequence.** The context had a `toSeq: c -> seq(elem)` member first, which made a
  closure and a `#next` for each element of a list, and then a `loop` member that called a function on each element.
  A `loop` pushes: the collection drives, so a caller can't walk two collections side by side, and the contexts its
  function needs were the member's own variable, so a sequence that needs contexts couldn't be `Iterable`. A cursor
  that is stepped allows both.
- **The `seq` functions take a sequence, not any iterable.** They keep their `([c] seq(a))` first parameter, so
  `file.lines` and every sequence whose steps need contexts work with them, and a list or a set goes into one through
  its `toSeq`: `[1, 2, 3] \list.toSeq \seq.map { * 2 }`. One function can't take both, since Nanyx has no overloading;
  whether they should take any `Iterable` is open ([#4028](https://github.com/nanyx-lang/nanyx/issues/4028)).
- **What takes `Iterable`** is a `for` loop, a spread in a collection literal, and any function written to:
  `[Iterable(c)] c -> ...` reads its argument's elements with `loop(xs, f)`, as `string.join` and `string.concat` do.
  Another of a function's contexts can name `elem`, so `[Iterable(c), ToString(elem)] c -> ()` prints each element.
- **A def that writes no type is inferred to require it.** In such a def's body, a `for` loop over a type nothing has
  settled reads it through `Iterable`, as `__toSeq(xs)` (`Loops.inferFor`), so
  `def walk = { items -> for items | item -> println("{item}") }` is
  `[Iterable(α, elem = β), ToString(β), Console] α -> ()`. Its type doesn't name `elem`, so generalising it quantifies
  the associated types of the contexts it is found to require along with its own variables, and requires `ToString` of
  `elem` too (`ContextInference.resolvePending`). An associated type the body fixes is written in the context:
  `{ xs -> for xs | x -> x + 1 }` requires `Iterable(c, elem = int)`. The backend finds an associated type in a def's
  body by the name its signature gives it (`TypedModule.AssociatedArguments`), so an inferred one is named after the
  context's own name for it, `elem`, as `[Iterable(c), ToString(elem)]` writes it. A sequence's step, checked outside the def it is written in,
  is carried from an unannotated def around it (`InferState.CarriedFrom`), which requires `Iterable` for it too. Where
  nothing can require `Iterable`, at the top level, a type nothing has settled is still a list, or in a sequence's block
  the sequence itself (`Loops.readsThroughIterable`).
  A loop over a list, an array, a sequence, a map or a set whose type is known where the loop is written still walks it directly;
  one whose type is settled only after the loop goes through `__toSeq`.

The compiler doesn't insert `toSeq` wherever a `seq(a)` is expected and a `list(a)` is given: unification has no
direction, so whether a conversion was inserted would depend on the order types become known; it would turn an eager
computation lazy without saying so; and it is subtyping by another name, which comes back as soon as someone wants a
`list(list(a))` to be a `seq(seq(a))`.

# Ranges

A range is an [interval](../stdlib/prelude-intervals): `a..b` is read as the prelude's `Interval.of(a, b)`, `a..<b` as
`Interval.between(a, b)` and `a..` as `Interval.from(a)` (`InferCalls.inferRange`, `Seqs`). One written as a `for`'s
input, or alone in `seq[...]`, is read as a sequence instead (`InferState.RangesAsSequences`): `seq.range(a, b)`,
`seq.until(a, b)` or `seq.from(a)`, of any type with an `Enumerable` (its `next`) and an `Ord`, and for `int`s the
prelude's `__intRange`, `__intUntil` or `__intFrom`, which count and are passed no instances. Each stops at its last value,
`int.maxValue` at most, before counting past it, as a `for` loop over a range of `int`s does ([#3732](https://github.com/nanyx-lang/nanyx/issues/3732)). `seq[a..b]` is read as
`__seqItself` of the range, so `seq[0..]` is pulled only as far as it is. The bounds are inferred once, before either call, which is checked with each bound by a name of its own
(`RangeSyntax.bound`), so a range in a range's bound is not inferred again for each call
([#2307](https://github.com/nanyx-lang/nanyx/issues/2307)).

# `for` loops

A `for` loop walks a `list`, an array, a `seq`, a `Map` or a `Set` as it is, and anything else through `Iterable`, so a
user's type can be walked by attaching `begin` and `step` (`Loops.inferFor`). A loop over one such collection, whose elements'
type has no variables, is read as the prelude's `__forEach(__iterating(xs), { x -> body })` (`Loops.runsThroughLoop`),
which calls the prelude's `loop` over the collection with the loop's own lambda,
giving `#continue` after each element (`ForSyntax.forEach`): nothing is made for an element, and the lambda's contexts
are required where the loop is, as `loop` passes them on. `__iterating(xs)` gives `xs` beside an empty list of its
elements' type, `(c, list(elem))`: its call finds the `Iterable` of `xs`, which fixes `elem`, before the lambda is
checked, so that a body that reads `p.x` takes the elements' own type, where an instance found only once the whole call
was checked would meet an open record `(x, …)`. The pair is made once for the loop, not for each element. A body that writes a `mut`
the function declares writes the cell the lambda captures, as `list.fromIterable`'s does. A `for` over an interval of
`int`s that sums into a `mut` went from 1,886 fuel and 5 allocations an element, when it was collected into a list and
walked as a sequence, to 335 and none ([#3521](https://github.com/nanyx-lang/nanyx/issues/3521)). A loop over elements
of a type the def leaves open, its own `elem` in `[Iterable(i)] i -> ...` or an unannotated def's parameter's, and one
that walks such a collection beside others, reads it as `__toSeq(xs)`, `[Iterable(c)] c -> seq(elem)`, which is
`seq.fromIterable(xs)`, its elements collected through `Iterable` (`ForSyntax.toSeq`), and pulls it in step with the
others. A loop rejects a range with no end written in place unless something that ends is walked beside it (NYX0217).

The backend walks a list, an array and a range of `int`s written in place with the core IR's `ForEach`, counting with
the range's bounds rather than making the sequence (`Loops.inferFor` keeps the range as it is written;
`CoreIrLowerLoops`). An array is walked by index (`OverArray`): its length is read once, since an `Array` can't change,
and each element is read where it is, so the loop makes nothing for it, where pulling `array.toSeq` made four blocks for
each element ([#2207](https://github.com/nanyx-lang/nanyx/issues/2207)). An array walked beside a sequence is walked as
the list `array_to_list` gives. A loop over a sequence value is a `while` loop instead (`CoreIrLowerLoops.forEachPulling`): each
time round it pulls the sequence, calling its function with the members of the contexts it carries, binds the element
and holds the rest for the next time round, so the body runs between pulls. A list or a range walked beside it is
walked in the same loop, and the loop ends when the first of them does.

Here is that loop pulling `seq.map(seq[1..n], f)`: the loop calls the map's step, which pulls the range's, and each
`#next` hands back the element and the rest to pull next time round. Past `n` the range's step gives `#done`, so the
map's does, and the loop ends.

```mermaid
flowchart TD
  loop(["for x in seq.map(seq[1..n], f)<br/>(CoreIrLowerLoops.forEachPulling)"]) --> pull["Call the sequence's next"]
  pull --> Map["The map's step pulls the range<br/>(seq.map)"]
  map --> range["The range's step gives #next(1, rest)<br/>(__intRange)"]
  range --> give["The map's gives #next(f(1), the map of rest)"]
  give --> body["The body runs on f(1), and the loop keeps the rest"]
  body -->|next time round| pull
```

# `yield`

A block with `yield` in it is a sequence, and `seq { ... }` makes one: the code after a `yield` doesn't run until the
next element is pulled. An ordinary workflow couldn't do all of it. Under the one desugaring rule `yield x` is
`yield(x, rest)`, and a member can keep `rest` and run it when the sequence is pulled, since the lambda carries the
builder's instance: a block of statements one after another is lazy that way
([Effect handlers](../work-in-progress/effect-handlers#declared-continuations)). But in a loop's body `rest` is the
rest of the body, which gives the builder's `for` member `#__nextItem`, not the rest of the sequence, so a loop can't
stop at a `yield` and carry on when pulled. So the
prelude's `Yield` context declares `yield` as a keyword of kind `#yield`, and a builder's block with one in it, `seq { ... }`,
is rewritten into the sequence itself (`WorkflowDesugaring`): `yield x` with the rest `k` is
`seq.cons(x, { k })`, the end of the block `seq.empty()`, and a `for` loop whose body yields
`seq.append(seq.flatMap(__toSeq(items), body), seq.delay({ k }))`. A `yield` in a lambda of its own is an error, as it is
outside `seq { ... }` in F#: a function that gives a sequence writes its body as a `seq` block, which `seq.delay`s it,
so none of it runs until the sequence is pulled and calling the function needs none of the contexts its steps do.
A `yield` or a loop the sequence ends after makes no
rest: the last `yield x` is `__seqLast(x)`, the sequence of `x` alone, and the loop is the `seq.flatMap` alone. A loop
whose body gives exactly one value each time round, one `yield e`, or an `if` or a `match` each of whose branches is
one, is `__seqMap(__toSeq(items), { item -> e })` instead, the prelude's `seq.map` under a name `EmitLambdas` reads
as the `yield` it was, which passes each element on through one sequence rather than through the body's and
`seq.flatMap`'s ([#2208](https://github.com/nanyx-lang/nanyx/issues/2208)). The loop's items are anything `Iterable`, as a
plain `for` loop's are: the checker reads `__toSeq(items)` as `__seqItself(items)`, the sequence as it is with whatever
its steps need, when the items are a sequence or a type nothing has settled (`Loops.walksAsSequence`), and through
their `Iterable` otherwise, so a list, an array, a set or a map is collected through it first. A step is checked outside the
def it is written in, but a parameterised context it requires of an unannotated def's own variables is the def's, so
`def again = { s -> seq { for s | x -> yield x } }` is `[Iterable(c, elem = e)] c -> seq(e)` and walks a list as well as a
sequence ([#3093](https://github.com/nanyx-lang/nanyx/issues/3093)). `seq` is an ordinary prelude
function, `seq.delay` by another name. Where the branches of an `if` join, a pure `seq.empty()` joins a branch whose sequence prints: the whole
carries what any branch's sequence does. There is no `yield` in a `while` loop: a `while` needs a cell, and a sequence
that reads one can't leave its `memory` block anyway.

So `seq { yield 1  yield 2 }` is built and pulled like this, a step at a time:

```mermaid
flowchart TD
  block(["seq { yield 1  yield 2 }"]) --> rewrite["Rewritten as seq of<br/>seq.cons(1, { __seqLast(2) })<br/>(WorkflowDesugaring)"]
  rewrite --> delay["Nothing runs yet<br/>(seq, seq.delay)"]
  delay --> first["First pull runs the block<br/>(seq.delay)"]
  first --> one["Gives 1 and the delayed rest<br/>(seq.cons)"]
  one --> second["Second pull runs the rest<br/>(seq.delay)"]
  second --> two["Gives 2 and the empty sequence<br/>(__seqLast)"]
  two --> done(["Third pull gives #done<br/>(seq.empty)"])
```

# Pushing with `Emit`

A builder that takes every value at once has no use for laziness, so it doesn't take a sequence. `list.build`,
`list.select`, `Array.build`, `MArray.build`, `MList.build`, `Set.build`, `Set.select`, `Map.build`, `Queue.build`,
`Stack.build` and `Slice.select` take a function that requires the prelude's `Emit(a)`, whose one member is
`emit: a -> ()`, and run it under a handler of their own:

```nanyx fragment
export def list.build: [c] ([c, Emit(a)] () -> ()) -> list(a) = { block ->
  memory {
    mut first = []
    -- Where the last cell keeps its tail, or 0 before there is one.
    mut hole: Int32 = 0
    def region = __nanyx_region_current()

    use Emit(
      emit = { y ->
        def cell = [y]
        def next = __nanyx_list_hole(cell)
        if hole == 0 then (first := cell) else __nanyx_list_fill_hole(region, hole, cell)
        hole := next
      }
    ) in block()

    first
  }
}
```

`emit(x)` is an ordinary context call: the handler runs and returns, and the block carries on. So a `for` loop around
an `emit` stays a loop, and a value costs what the handler makes for it, here one list cell. `list.select` is
`list.build { for xs | x -> f(x) }`, and the other builders are `list.build` and the collection's `fromList`, but for
`MList.build`, whose handler adds to the `MList` itself, and `string.build`, whose handler copies each piece it is
given into one buffer that doubles when it is full, and makes the string of the bytes written at the end
([#2597](https://github.com/nanyx-lang/nanyx/issues/2597)). The handler's cells are captured inside the builder's own
`memory` block, which is allowed, and can't leave it ([Memory](../language-guide/memory#values-cannot-escape-memory-scope)).

`Emit` is the pushing counterpart of `Yield`. Where `yield` makes the builder block it is in a sequence, and the code after it
waits to be pulled, `emit` hands the value over and runs on. `seq { ... }` and the `selectOne` functions, which stop
at the first value, keep taking a sequence. Nothing else about `Emit` is special: a function that requires it can be
passed around and called through other functions, and a user's own `use Emit(int)(emit = ...) in ...` handles it. A
builder's block that yields, `list.build { yield x }`, would be a mismatch between a sequence's record and
`()`; the checker reports it at the block's first `yield` instead, saying to write `x` or `emit(x)` (`EmitLambdas`,
called from `InferCalls` before the lambda is inferred against its parameter, #2571).

## Collected statements

`emit` is a `#collect` keyword (#4081), so a builder's block can write `x` for `emit(x)`
([Collecting statements](../language-guide/workflows#collecting-statements)). The checker does it, in `CollectStatements`,
because whether a statement is collected depends on its type. `Contexts.extendEnvForLambdaArgument`, which gives a
lambda the contexts its expected type requires, marks the lambda's statements when one of those contexts has a member
its declaration marks `#collect` (`TypeDefInfo.FieldAttributes`) and the lambda gives back `()`, and
`Infer.inferDefValue` does the same for the lambda of a def whose signature requires such a context
(`CollectStatements.markDef`): the block's expression statements, its last included,
and those of the `for` and `while` bodies and the `if` and `match` branches within them, but not those of another
lambda (`InferState.CollectPositions`). `inferExpr` hands a marked statement to `CollectStatements.infer`, which infers
it, then looks at its type. `()`, the bottom type and the error type leave it as it is; a variable nothing has settled
is NYX0340, unless a signature writes it or it is a number literal's; anything else makes a call of the member with a
node of its own, `emit(x)`, which is inferred with the statement's typed result taken from `InferState.Inferred`, so
the statement is inferred once. The call is recorded by the statement's node (`InferState.Collected`), and
`CollectStatements.writeCollected` puts it in the statement's place in the tree the backend reads, after
`ExpressionRewrites.writeAsRead`. The linters ask `isCollected` of a statement, so `unusedResults` and
`uselessExpressions` leave it alone.

# What a step costs

A sequence is persistent: pulling a step gives the element and a new sequence for the rest, and the step that was pulled
can be pulled again, doing its work again: a sequence walked twice runs its steps, and their effects, twice. There is
no `seq.cache` to store them, since a cache would need either `Memory` in the sequence's type or mutation hidden in a pure
one ([#2705](https://github.com/nanyx-lang/nanyx/issues/2705)); a finite sequence that is walked more than once is
`seq.toList`ed first. Each step is made on the heap, and the allocator counts it (`nanyx run --memory`). Pulling one
element of `seq[1..n]` makes four blocks: the `Sequence` record, the closure its `next` holds (capturing where the range is
and where it ends), and the `#next(x, rest)` it gives, a tag box and its payload tuple. Each stage of `seq.map` or
`seq.filter` makes two more per element, its own `Sequence` record and closure for the rest. The `#next` it gives costs
nothing: the stage's `match` arm takes the `#next` it pulled apart and builds its own of the same size, so it writes
into the same blocks ([Reuse in place](reference-counting#reuse-in-place)). `seq.range(1, n)`, which steps by
`Enumerable`'s `next` rather than counting as `seq[1..n]` does, makes no more: `int.next` is inlined into the step, so
the `#some(x)` it gives is never made ([Inlining](./inlining#inlining)). So `seq.range(1, n) \seq.toList` makes five
blocks per element, the list's cell included, and a `seq.filter` and a `seq.map` folded with `seq.fold` seven.

A `yield` block costs what its calls do. `seq { for 1..n | i -> yield i }` is a map, so it makes six blocks per
element, as `seq.map` over the range does: four for the range and two for the map's step. A loop whose body yields
more than once goes through `seq.flatMap`: four blocks for the range, two for the step of `seq.flatMap` that gives
each element, and four for each `__seqLast(x)` or `seq.cons(x, ...)`, though the `#next` it gives is reused by
`seq.flatMap`'s. `seq.flatMap` walks each inner sequence itself rather than through `seq.append`, and `seq.empty()` is
one sequence that every call shares.

What isn't reused, and why:

- **A step's `Sequence` record and closure.** Reuse in place works inside one `match` arm: the arm takes a block apart
  and makes one of the same size, a list cell, a tag or a record (`CoreIrReuse`). A step's new record and closure are
  made by another function, `seq.map(rest, f)`, while the old ones belong to the consumer, which calls the closure,
  lending it its environment, and frees both once it has the next step. A closure is never made in a reused block
  either. Reusing them would take closures that own their environment when they are called at a last use, and the
  next step's record and closure made where that environment is let go.
- **The `#next` a consumer takes apart.** `seq.fold`, `seq.toList` and a `for` loop take each `#next` apart and make
  nothing of its size: their next `#next` is made by the producer's closure, a function of its own.
- **The `#next` the first stage gets.** A step at the source, a range's or `__seqLast`'s, makes a new `#next`; only a
  stage that takes one apart, such as `seq.map`, `seq.filter` or `seq.flatMap`, reuses it.
