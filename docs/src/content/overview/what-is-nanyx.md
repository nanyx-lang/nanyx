---
title: "What is Nanyx?"
description: "An overview of Nanyx"
order: 1
---

Nanyx is a statically-typed, functional-first programming language designed for expressive workflows, clean syntax, and strong type safety. It combines the best ideas from functional programming with practical features for real-world development, featuring Hindley-Milner type inference, context-based effects, powerful pattern matching, and a pipeline operator for composable transformations. It's designed to be modern, with some advanced type system features, but also practical and easy to use.

It compiles to WASM, making it ideal for web development but also great for general-purpose programming. Whether you're building a web app, a CLI tool, or a server, Nanyx has you covered.

# What Nanyx feels like

- **Expression-oriented**: Everything returns a value. No statements, just composable expressions.
- **Records and tags**: Carry the structure of your data with precision and clarity.
- **Pipelines**: Keep data flow obvious with the `\` operator for readable transformations.
- **Type inference**: Rarely write types, but get strong static guarantees, and no null values.
- **Pattern matching**: Exhaustive matching on records, tag unions, and more.
- **Immutable values**: Predictable code that's easy to reason about, with [mutation kept to a scope](/docs/language-guide/memory) when you need it.
- **No garbage collector**: Memory is freed by [reference counting](/docs/deep-dives/reference-counting) as soon as nothing refers to it, and reused in place where it can be.
- **Friendly errors**: Helpful compiler messages that guide you to a fix. An error doesn't stop a debug build from running, so you can try the parts of a program that do check while you fix the parts that don't ([Deferred errors](/docs/tour/error-handling#deferred-errors)).

# Key features at a glance

## Pipeline operator
The `\` operator lets you chain transformations in a readable, left-to-right manner:
```nanyx fragment
data \parse \validate \transform \save
```

## Context-based effects
Manage side effects explicitly through contexts, providing algebraic effect handlers without the complexity:
```nanyx
context Log = (writeLog: string -> ())

def greet: [Log] string -> () = { name ->
  writeLog("Hello, {name}!")
}
```

## Powerful pattern matching
Exhaustive pattern matching on records, tag unions, literals, and more:
```nanyx fragment
match result
  | #some(value) -> process(value)
  | #invalid(reason) -> logError(reason)
```

## Strong static typing with inference
Full Hindley-Milner type inference means you rarely need to write type annotations, but you can when it improves clarity.

# Who is Nanyx for?

Nanyx is designed for developers who want the safety guarantees of a statically-typed language without sacrificing developer experience. It aims to be familiar to developers coming from Python or TypeScript, and takes its ideas from languages like F#, Haskell, OCaml, and Elm ([Inspirations](/docs/meta/inspirations)). Whether you're building CLI tools, web services, or data pipelines, Nanyx provides the tools you need.

```nanyx
-- Your first taste of Nanyx
println("Welcome to Nanyx!")
```

The values behind the language's design are on the [Principles](/docs/meta/principles) page.

Ready to get started? Let's [install Nanyx](/docs/getting-started/installation) and write your first program.
