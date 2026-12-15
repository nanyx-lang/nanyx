---
title: "Higher-order functions"
description: "Passing and returning functions"
order: 5
---

A higher-order function takes a function as an argument or returns one. Nanyx treats functions as values, so higher-order programming is idiomatic.

# Passing functions

The simplest higher-order pattern is passing a named function to another function. This keeps reusable logic (`add1`) separate from traversal logic (`map`) and makes call sites easier to scan.

```nanyx
def add1 = { x -> x + 1 }

def numbers = [1, 2, 3]

def biggerNumbers = numbers \map(add1)
```

# Trailing Lambdas

When the final argument is a function, Nanyx supports a trailing-lambda style. Use the full form when you want explicit types (see [Annotating lambda parameters](./functions#annotating-lambda-parameters)), and the inline form for short local transformations.

```nanyx fragment
-- Full lambda

def f = { (x: int): int -> x * 2 }

-- Inline lambda

def biggerNumbers = numbers \map { x -> x + 1 }
```

A trailing lambda is the call's last positional argument, however many arguments come before it in brackets. These two calls are the same:

```nanyx
def total = list.fold([1, 2, 3], 0) { acc, x -> acc + x }

def sameTotal = list.fold([1, 2, 3], 0, { acc, x -> acc + x })
```

# Shorthand lambdas

The shorthand form omits the parameter and lifts members into scope:

```nanyx fragment
def names = people \map { .name }

def increment = numbers \map { + 1 }
```

A lambda that starts with `\` pipes its argument into what follows, so `{ \math.abs }` is `{ x -> x \math.abs }`, and a chain of pipes can follow:

```nanyx
import nanyx/math as math

def sizes = [-1, 2] \map { \math.abs }
def firsts = [[1, 2], [3, 4]] \map { \take(1) \reverse }

println(sizes)
println(firsts)
```

This prints `[1, 2]` and `[[1], [3]]`.

A lambda written with no parameters, `{ ... }`, ignores its argument where a function of one parameter is expected, so it can stand for a function that doesn't need its input:

```nanyx
def zeros = [1, 2, 3] \map { 0 }

println(zeros)
```

This prints `[0, 0, 0]`. Where nothing says how many parameters it takes, `{ ... }` is a function of none, `() -> ...`. To say it takes unit, write `{ () -> ... }`.

# Pattern matching in lambdas

Lambdas can use pattern-matching syntax directly, which is useful when transforming tagged unions. This keeps branching logic close to the point where values are mapped.

```nanyx fragment
things \map {
  | #none -> 0
  | #some(_) -> 1
} \sum
```

With several parameters, each arm gives a pattern for each of them, in order:

```nanyx
def orElse = {
  | #some(v), _ -> v
  | #none, fallback -> fallback
}

def first = orElse(#some(1), 0)
def second = orElse(#none, 0)
```

The arms take the place of the parameters, so a lambda has one or the other: `{ o, fallback -> | ... }` is an error. To name the parameters and then match on them, write a `match` in the body: `{ o, fallback -> match o | ... }`.

An arm that gives the wrong number of patterns is an error.

A parameter can also be a pattern, which takes the argument apart as it is passed in:

```nanyx
type Email = protected string

def sums = [(1, 2), (3, 4)] \map { (a, b) -> a + b }
def address: Email -> string = { Email(s) -> s }

println(sums)
println(address(Email("ada@example.com")))
```

`Email(s)` takes apart a value of a [named type](./pattern-matching#named-types), binding `s` to the string it holds.

As with a [destructuring binding](./pattern-matching#destructuring-bindings), a pattern written as a parameter must be _total_: it must match every value the lambda can be given. To handle several cases, use the `| pattern -> ...` form above instead.

# Contextual lambdas

A higher-order function can give its lambda a [context](./contexts), as `memory { ... }` gives its block `Memory`, and can take a lambda that requires whatever contexts its caller has, as `list.map` does with a context variable, `[c]`. Both are on the next page: [Contextual lambdas](./contexts#contextual-lambdas) and [Parametric contexts](./contexts#parametric-contexts).
