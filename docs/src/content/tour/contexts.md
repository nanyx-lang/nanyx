---
title: "Contexts"
description: "What a function needs from its surroundings: printing, mutation, and capabilities of your own"
order: 5.5
---

A context is something a function needs from wherever it is called: a way to print, to change memory, to read a file, to log. A function's type lists the contexts it requires in square brackets, and the members of those contexts are then in scope in its body.

Contexts are the only way a function does anything impure: printing, changing memory and reaching the outside world all come through one. So a function that requires no contexts is known to be pure, from its type alone: given the same arguments it gives the same result, and it does nothing else.

This page is the short version; [Contexts](../advanced/contexts) in the Advanced section has every rule.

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

A program's entry point is given its first contexts by its [host](../advanced/hosts), which is what runs the program. The console host, which runs command-line programs, provides `Console`, so `println` works in `main` with no setup.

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

`use ... in` loads the context for one expression. The block passed to `withConsoleLog` is a lambda whose type requires `Log`, which is why `log` is in scope inside it ([Contextual lambdas](./lambdas-and-higher-order-functions#contextual-lambdas)).

# Mutation is a context

The standard library's `memory` is a handler too. Its block runs with the `Memory` context, where `mut` declares a cell and `:=` changes what it holds:

```nanyx
def sum: list(int) -> int = { xs ->
  memory {
    mut total = 0
    for xs | x -> total := total + x
    total
  }
}
```

`sum` requires nothing, since the mutation can't be seen from outside the block. See [Memory](../advanced/memory).

# Contexts over types

A context can take a type parameter, and then it says what a type can do, as a typeclass or a trait does in other languages. The prelude's `Add(a)` is the context of types with a `+`, so this function adds any type that has one:

```nanyx
def sum3: [Add(a)] a, a, a -> a = { x, y, z ->
  x + y + z
}
```

The prelude has contexts for equality, ordering, hashing, printing and more, and a type of your own joins one by attaching the functions it needs; see [Contexts as typeclasses](../advanced/contexts#contexts-as-typeclasses).

# Where to go next

- [Contextual lambdas](./lambdas-and-higher-order-functions#contextual-lambdas) for functions that take a block which requires a context, and context variables such as `[c]`.
- [Workflows](../advanced/workflows) for contexts whose members are keywords, such as `try` and `yield`.
- [Async](../advanced/async) and [Hosts](../advanced/hosts) for the contexts that wait and that reach the outside world.
