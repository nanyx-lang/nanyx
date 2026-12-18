---
title: "Proposal: Pull iteration"
description: "Iterable as a cursor that is stepped, with the contexts a collection needs as an associated context, effect"
order: 43
---

> **Status: decided in outline; associated contexts and the cursor built.** The maintainer chose the shape on this
> page: a pull-based `Iterable` with members named `begin` and `step` (`begin`, not `start`, which is the name a task is
> started by), and the contexts a collection needs as an associated context named `effect`, with no default. The
> stages:
>
> 1. Associated contexts, [#4024](https://github.com/nanyx-lang/nanyx/issues/4024): built
>    ([Associated contexts](../language-guide/contexts#associated-contexts)).
> 2. `Iterable` gives a cursor, `begin` and `step` in place of `loop`, [#4025](https://github.com/nanyx-lang/nanyx/issues/4025):
>    built ([Lazy sequences](../deep-dives/lazy-sequences#taking-anything-that-can-be-iterated)).
> 3. A `for` loop steps a cursor for each collection, [#4026](https://github.com/nanyx-lang/nanyx/issues/4026).
> 4. `seq.fromIterable` is lazy, and two `Iterable`s can be zipped, [#4027](https://github.com/nanyx-lang/nanyx/issues/4027).
> 5. Whether the `seq` functions take any `Iterable`, [#4028](https://github.com/nanyx-lang/nanyx/issues/4028): to decide.
>
> What else is open is listed [at the end](#open-questions). How `Iterable` works now is in
> [Lazy sequences](../deep-dives/lazy-sequences#taking-anything-that-can-be-iterated); this page keeps the design and
> what is still to build on it.

Before stage 2, a collection was `Iterable` by attaching a `loop`, which calls a function on each element. That caused
two problems, which stages 3 and 4 finish solving.

- **Two collections can't be walked side by side.** `loop` pushes: the collection drives, and the function it is
  given can't stop to wait for another collection's next element. So a `for` loop over two collections of a type the
  def leaves open, and `seq.fromIterable`, collect each one into a list first (`__toSeq`, `Loops.inferFor`). That
  reads all of it before the loop starts, runs its effects up front, and never ends for one that is endless. They
  still do, until stages 3 and 4 step cursors instead.
- **A sequence that needs contexts wasn't `Iterable`.** `Iterable` stood for a sequence only when it was pure, through
  `seq.loop: [k] seq(a), …`. With `effect`, a `[Console] seq(int)` is `Iterable`, with `effect = [Console]`.

# Pulling instead of pushing

A collection gives where a walk starts, a cursor, and a step from a cursor to the element there and the next cursor:

```nanyx fragment
export context Iterable(c) = (
  elem: type
  cursor: type
  effect: context
  begin: [effect] c -> cursor
  step: [effect] (c, cursor) -> #next(elem, cursor) | #done
)
```

A caller holds the cursor, so it can hold two, and step each in turn. This is external iteration, as Rust's
`Iterator` is, but nothing changes in place: a cursor is a value, and stepping the same one twice gives the same
answer, as a `seq` does.

The cursor is apart from the collection, so it can be just a position: `step` is given both. Instances fix `elem`,
`cursor` and `effect` from their definitions' types, as instances fix associated types now:

```nanyx fragment
export def list.begin: list(a) -> list(a) = { xs -> xs }

export def list.step: list(a), list(a) -> #next(a, list(a)) | #done = { _, cursor ->
  match cursor
    | [] -> #done
    | [x, ...rest] -> #next(x, rest)
}

export def array.begin: array(a) -> int = { _ -> 0 }

export def array.step: array(a), int -> #next(a, int) | #done = { xs, i ->
  match xs(i)
    | #some(x) -> #next(x, i + 1)
    | #notFound -> #done
}
```

A list's cursor is the rest of the list and an array's an index; neither makes anything to start. A sequence is one
instance among the others, its cursor the sequence itself:

```nanyx fragment
export def seq.begin: ([k] seq(a)) -> [k] seq(a) = { s -> s }

export def seq.step: [k] ([k] seq(a)), ([k] seq(a)) -> #next(a, [k] seq(a)) | #done = { _, cursor ->
  cursor.next()
}
```

The member is `step`, not `next`, which is `Enumerable`'s member and `Sequence`'s field.

# The contexts a collection needs: `effect`

`effect` is an associated context: what calling the instance's `begin` and `step` requires, which the instance fixes,
as it fixes `elem`. It is written in brackets, as a list of contexts is everywhere else.

| Instance | `effect` |
|---|---|
| `list`, `Array`, `set`, `map`, `Interval` | `[]` |
| `MArray`, `MList` and the other mutable collections | `[Memory]` |
| `[k] seq(a)` | `[k]`, the sequence's own: `Iterable([Console] seq(int), effect = [Console])` |

- **An instance's effect is everything its definitions require.** Each member may require less: `seq.begin` pulls
  nothing and requires nothing, and `seq.step` requires the sequence's contexts. So associated contexts are not fixed
  by unifying each definition with its member in turn, as associated types are, which would make `begin` fix it as
  `[]` and `step` then disagree.
- **There is no default.** An instance whose definitions require nothing has the effect `[]` by the rule above, so a
  default would only repeat it. This keeps the rule associated types have (NYX0265): an instance never gets
  something its author didn't write or imply.
- **A signature that doesn't name it accepts any instance, and requires its effect where it is called**, as a
  signature that doesn't name `elem` accepts any element type. A function that steps the collection runs its effect
  where it is called:

  ```nanyx fragment
  def firstOf: [Iterable(c)] c -> #some(elem) | #none = { xs ->
    match step(xs, begin(xs))
      | #next(x, _) -> #some(x)
      | #done -> #none
  }
  ```

  `firstOf([1, 2])` requires nothing, `firstOf(file.lines(path))` requires `FileSystem`, and `firstOf(marr)` requires
  `Memory`, so it is checked inside a `memory` block.
- **Named, it is a context variable.** `effect`, or `Iterable(c).effect` where two contexts have one, as `elem` is
  named. Written only in the result, it goes there, and the call doesn't require it, as `seq.map`'s `d` does. That is
  how a lazy function says that pulling its result runs the collection's effect:

  ```nanyx fragment
  def seq.fromIterable: [Iterable(c)] c -> [effect] seq(elem) = { xs ->
    def from = { cursor ->
      Sequence(
        next = {
          match step(xs, cursor)
            | #next(x, rest) -> #next(x, from(rest))
            | #done -> #done
        }
      )
    }
    from(begin(xs))
  }

  def seq.zip
    : [Iterable(c), Iterable(d)] c, d
    -> [Iterable(c).effect, Iterable(d).effect] seq((Iterable(c).elem, Iterable(d).elem))
  ```

  `seq.fromIterable(marr)` inside a `memory` block is a `[Memory] seq(int)`, so it can't leave the block, as a
  sequence that reads a `mut` can't today.
- **Fixed, it restricts.** `[Iterable(c, effect = [])]` takes only pure collections, and
  `[Iterable(c, effect = [Console])]` one that needs `Console`.

## Why an associated context

The other form considered was a context generic in contexts, as a type can be, `context Iterable(c) = [k] (…)`. Its
declaration mirrors `type Thunk(a) = [k] protected (…)`, but what it declares is different:

- **A type's contexts are a parameter; an instance's are fixed by its type.** Two `Thunk(int)`s can need different
  contexts, so the contexts are part of the value's type. There is one instance of `Iterable([Console] seq(int))`, and
  its effect comes with it when it is found, as `elem` does. That is what an associated member is.
- **Every way of naming it already exists:** `effect`, `Iterable(c).effect` and `Iterable(c, effect = […])`. The
  generic form needed a new one, `[[k] Iterable(c)]`.
- **It leaves a member's own context variable alone.** A member that takes a function, such as a `loop`, keeps its own
  `[k]`, made fresh at each use, and requires `[effect, k]`. In the generic form `[k]` in a member would be the
  context's.
- **Its unwritten meaning follows `elem`.** A plain `[Iterable(c)]` accepts any collection. In the generic form, to
  read as types do, it would accept only pure ones, and the commonest signature would need the long form.

Types generic in contexts stay as they are, written `[Console] seq(int)`, which reads like the function type
`[Console] () -> int` it holds. A type's contexts and an instance's are both called its effect in these docs. A type
can't take an associated context as a field instead, `(k: context, get: [k] () -> a)`: nothing looks a value up by its
type, so the field would have to be written in the type at each use, as a parameter is, or hide its type, which is an
[existential type](existential-types).

# `for` loops

A `for` loop over any `Iterable`, one or several, holds a cursor for each, steps each in turn, and stops when the first
gives `#done`. It requires the effect of each where it is written, as it runs there. Specialised on a known instance
([Context calls](../deep-dives/context-calls#specialising-on-known-members)), `begin` and `step` are direct calls the
inliner can fold in, and case-of-case leaves the `#next` they give unmade
([Inlining](../deep-dives/inlining#simplifying)): a list's loop should be the match it is now, and an array's
the loop by index. Whether the backend's own lowering of lists, arrays and ranges written in place
(`CoreIrLowerLoops`) can go is to be measured against them, in fuel and allocations. A `for` over an `Interval(int)`
value would count, as [#3627](https://github.com/nanyx-lang/nanyx/issues/3627) asks.

A `for` over collections of a type the def leaves open steps them as any other: nothing is collected first.

# Trees, queues and heaps

A collection that is a tree gives a cursor that holds the subtrees still to walk. The library already walks them that
way, since it doesn't recurse outside tail position:

| Type | What its `loop` keeps today | Its cursor |
|---|---|---|
| `SortedMap`, `SortedSet` | the tree and a list of the entries and right subtrees still to come (`loopFrom`) | the same pair |
| `map`, `set` | the list `toList` gives, made first | that list, or a stack over the store |
| `PriorityQueue` | the heap, popped with `mergePairs` | the heap |
| `Queue`, `Deque` | the front, then the reversed back | the list still to walk, and the back |
| `Stack` | its list | its list |

So pulling costs them what pushing costs now, and they need no context of their own. A visitor, a context that pushes as
`loop` does, was considered for them and isn't needed. It would still be what a collection that holds a resource
needs, a file that must be closed when the walk ends or stops: a cursor that is dropped halfway has no cleanup hook,
as a `seq` has none ([Lazy sequences](../deep-dives/lazy-sequences#representation)).

# What changes

Each stage above is an issue with what it changes and when it is done. Built: every instance attaches `begin` and
`step` in place of `loop`, which **broke code** that attached a `loop` for `Iterable`, and `loop` stays a function,
written once in the prelude over them (#4025). To come: `for` loops step cursors, and `__toSeq`, `__iterating` and `__forEach` go
(#4026); and `seq.fromIterable` is lazy (#4027).

# Open questions

- **Do the `seq` functions take any `Iterable`?** With `effect`, `seq.map: [Iterable(c)] c, ([d] elem -> b) -> [effect, d] seq(b)`
  takes a list as well as a sequence, so `\list.toSeq` goes from call sites. It is longer to read in the reference,
  and it changes every `seq` function at once.
- **Does `for` keep its special cases?** The lowering of lists, arrays and ranges written in place stays until the
  specialised instances match it.
- **A shorter way to write a parameter any `Iterable` can be passed to**
  ([#2775](https://github.com/nanyx-lang/nanyx/issues/2775)) now applies to the new form.
- **How hover and errors show an effect.** A type shows its associated context in brackets, and the variable in its
  list, as `[Walk(c, effect = [a]), a] c -> int` for a signature that writes `[Walk(c)] c -> int`. Leaving both out
  where the signature may, as an associated type is left out, is not done yet.
- **Is a pushing context wanted for resources?** Only if a collection that must be closed is made `Iterable`; none is
  now.
