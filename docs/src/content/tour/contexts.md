---
title: "Contexts"
description: "What a function needs from its surroundings: printing, mutation, and capabilities of your own"
order: 7
---

A context is something a function needs from wherever it is called: a way to print, to change memory, to read a file, to log. A function's type lists the contexts it requires in square brackets, and the members of those contexts are then in scope in its body.

Contexts are the only way a function does anything impure: printing, changing memory and reaching the outside world all come through one. So a function that requires no contexts is known to be pure, from its type alone: given the same arguments it gives the same result, and it does nothing else.

This page is the short version; [Contexts](../language-guide/contexts) in the Language guide has every rule.

# Requiring a context

`println` needs the `Console` context, so a function that calls it requires `Console` too:

```nanyx
def sayHello: [Console] () -> () = {
  println("Hello, world!")
}
```

A function whose type lists no contexts requires none, so calling `println` in one is an error (`NYX0211`). A function's type says what it can do, and a function that does more than its type allows doesn't compile.

A function that doesn't write its type has its contexts inferred, as its other types are, which is why the examples so far could print without saying so.

# Where a context comes from

A program's entry point is given its first contexts by its [host](../standard-tools/hosts), which is what runs the program. The console host, which runs command-line programs, provides `Console`, so `println` works in `main` with no setup.

Every other context is loaded with `use`. Here `Log` is a context of our own, with one member, and `main` says what logging means:

```nanyx
context Log = (log: string -> ())

def greet: [Log] string -> () = { name ->
  log("hello {name}")
}

def main = {
  use Log(log = { message -> println(message) }) -- main requires Console here
  greet("world")
}
```

`greet` knows nothing of `Console`: it asks for a `Log`, and whoever calls it decides what that is. Another caller can load a `Log` that writes to a file, or, in a [test](./testing), one that keeps the messages to check them. Nothing is passed by hand: the instance loaded by the nearest `use` is the one a call is given.

A context is declared like a record type, with the `context` keyword, but it is not a type, and an instance is not a value: it is only ever loaded with `use`.

# Handlers

A function that loads a context and runs a block under it is called a _handler_. It is how an instance is reused:

```nanyx
context Log = (log: string -> ())

def withConsoleLog: [Console] ([Log] () -> a) -> a = { f ->
  use Log(log = { m -> println(m) }) in f()
}

def main = {
  withConsoleLog { log("hello") }
}
```

`use ... in` loads the context for one expression. The block passed to `withConsoleLog` is a lambda whose type requires `Log`, which is why `log` is in scope inside it ([Contextual lambdas](#contextual-lambdas)).

# Contextual lambdas

Higher-order functions can accept lambdas that require a context. This lets APIs parameterize the capability available inside the callback.

```nanyx fragment
memory: [c] ([Memory, c] () -> a) -> a
```

In the type above, the callback runs with a `Memory` context, so it can make and change [`mut` cells](../language-guide/memory), and `memory` gives back what it returns. (`c` is a context variable, explained [below](#parametric-contexts): the callback may use the caller's contexts too.)

```nanyx fragment
def total: list(int) -> int = { xs ->
  memory {
    mut sum = 0
    for xs | x -> sum := sum + x
    sum
  }
}
```

This pattern is called a **contextual lambda**: the higher-order function decides which context to provide, while the lambda body uses that context implicitly. `memory` is a handler, like `withConsoleLog` above, so mutation is a context too: `total` requires nothing, since the mutation can't be seen from outside the block. See [Memory](../language-guide/memory).

`list.select` takes a contextual lambda too: it runs the lambda for each element with the prelude's `Emit` context, and gives back every value the lambda emits, none or several for each element. Each of its statements that isn't `()` is emitted, as if written `emit(...)` ([Building a collection](../language-guide/sequences-and-queries#building-a-collection)):

```nanyx
def names = ["Ann", "", "Bo"] \list.select { name ->
  if name != "" then name
}

println(names)
```

# Parametric contexts

A function's type says which contexts it requires where it is called, and a lambda's type says which ones it uses: `{ n -> println(n) }` is a `[Console] int -> ()`. A function that requires no contexts is pure, and a pure function can be given wherever one that requires contexts is expected, but not the other way round.

So what context does a function such as `list.map` run its callback in? It could be pure, but it could also print or change memory. To take all of these, `list.map` has a parametric context:

```nanyx fragment
list.map: [c] list(a), ([c] a -> b) -> list(b)
```

`c` is a context variable, written as a single lowercase letter (just like an automatically introduced type variable, which must also be one character). It stands for whatever contexts the callback requires, and a call to `list.map` requires them too. The callback can be pure, or require `Console`, or anything else, depending on the caller's needs. The prelude's higher-order functions all take one.

```nanyx
def f: list(int) -> list(int) = { numbers ->
  -- Error NYX0211: the lambda calls `println`, which requires [Console], and `f` does not declare it
  numbers \list.map { n ->
    println(n)
    n + 1
  }
}
```

If `list.map` were written with a concrete context instead, like `[Console]`, every lambda passed to it would have to be allowed `Console`, and a call to it would require `Console` even with a pure lambda. Written with no context at all, it couldn't be given a lambda that prints. That's why parametric contexts matter for higher-order functions.

```nanyx
def f: list(int) -> list(int) = { numbers ->
  -- Ok, because the lambda passed to `list.map` is pure (it has no context requirements)
  numbers \list.map { n ->
    n + 1
  }
}
```

```nanyx
def f: [Console] list(int) -> list(int) = { numbers ->
  -- Also okay, because `f` declares the [Console] that `list.map` requires of its lambda here
  numbers \list.map { n ->
    println(n)
    n + 1
  }
}
```

A function that returns a function can leave a context variable to the function it returns, which binds it where it is called. Composition works this way: `f >> g` is a call to a function of type `([c] a -> b), ([c] b -> d) -> [c] a -> d`, so making the composition requires nothing, and calling it requires whatever `f` and `g` require, there. Only the returned function may call `f` and `g`; the function that makes it would need `[c]` in its own contexts to call them itself.

A higher-order function that doesn't write its type gets a context variable for each function it calls or passes on, so `def apply = { f, x -> f(x) }` is `[c] ([c] a -> b), a -> b`. One that writes its type without one only takes pure functions:

```nanyx
def runPure: (int -> int) -> int = { g ->
  g(5)
}

def main: [Console] () -> int = {
  -- Error NYX0227: this lambda requires [Console], and `runPure` only takes a pure function
  runPure { n ->
    println(n)
    n
  }
}
```

# Contexts over types

A context can take a type parameter, and then it says what a type can do, as a typeclass or a trait does in other languages. The prelude's `Add(a)` is the context of types with a `+`, so this function adds any type that has one:

```nanyx
def sum3: [Add(a)] a, a, a -> a = { x, y, z ->
  x + y + z
}
```

The prelude has contexts for equality, ordering, hashing, printing and more, and a type of your own joins one by attaching the functions it needs; see [Contexts as typeclasses](../language-guide/contexts#contexts-as-typeclasses).

# Where to go next

- [Workflows](../language-guide/workflows) for contexts whose members are keywords, such as `try` and `yield`.
- [Async](../language-guide/async) and [Hosts](../standard-tools/hosts) for the contexts that wait and that reach the outside world.
