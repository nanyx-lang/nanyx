---
title: "Operators"
description: "Operators as functions, and the list of them"
order: 18
---

Operators are ordinary functions with special names. Nanyx has a fixed list of them, each with its own precedence ([The operators](#the-operators)): you can give your own types any operator on the list, but you can't make up new ones.

# Defining operators

You define an operator by naming a function after it, encased in backticks:

```nanyx
def `<>`: string, string -> string = { a, b ->
  a ++ " " ++ b
}

def r = "one" <> "two"
```

An operator takes exactly two arguments, its left and right operands, so the lambda that defines one takes two parameters ([NYX0255](../standard-tools/errors#nyx0255)). An operand can be a tuple or a record, to pass more than one value on a side:

```nanyx
def `<+>` = { a, (b, c) -> a + b * c }

def r = 1 <+> (2, 3)
```

# Using operators as functions

Since operators are just specially-named functions, you can also use them in a non-operator way:

```nanyx
def `<>`: string, string -> string = { a, b ->
  a ++ " " ++ b
}

def r1 = "one" <> "two"
def r2 = `<>`("one", "two")
def f = `<>`
```

Also, lambda syntax supports an [operator-based shorthand](../tour/functions#shorthand-lambdas) for using operators:

```nanyx
def total = [1, 2, 3] \fold(0) { + }

println(total) -- 6
```

# Arithmetic and comparison

Core arithmetic (`+`, `-`, `*`, `/`, `//`, `%`, `**`) and comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`) are sugar for the members of contexts of the prelude: `x + y` reads through [`Add`](../language-guide/contexts#adda), `x - y` through [`Sub`](../language-guide/contexts#suba), `x == y` through [`Eq`](../language-guide/contexts#eqa), and `x < y` through [`Ord`](../language-guide/contexts#orda). On the built-in types they are the built-in operators: `1 + 2` adds two ints, and calls nothing. To give your own type an operator, attach a definition to it:

```nanyx fragment
def Vector.`+` = { a, b -> Vector(x = a.x + b.x, y = a.y + b.y) }

def c = a + b   -- resolves to Vector.`+` because `a` is a Vector
```

The operator is found by the type of its left operand, exactly as any other attached function is resolved by the type of its first argument. On a type of your own that attaches none, such as a `type Money = private int`, `a - b` is an error that says `Money` has no `-` and how to give it one. Where the type attaches functions that take the operands instead, the error names them: a `Stamp` that attaches `since(Stamp, Stamp)` but no `-` points `a - b` to `a \since(b)`. An attached operator's signature is the type's to choose, as `Instant`'s `-` gives the `Time` between two instants.

`-x` negates: it binds tighter than every infix operator, so `-x * y` is `(-x) * y`, and it is written against its operand. `-5` is a literal. On an `int` or a `float` it is the built-in negation (`-0.0` is negative zero); on any other type it is that type's `negate`, the member of [`Negate`](../language-guide/contexts#negatea). In a [shorthand lambda](../tour/functions#shorthand-lambdas), a leading `-` is still the infix operator, so `{ - x }` is `{ n -> n - x }`, and `{ -x }` is an error, as `n -x` would be.

`/` divides with a fraction on every number type, so `7 / 2` is `3.5`: two ints divide to a `float`. `//` divides to a whole number, rounding down, toward negative infinity, and `%` is what is left, with the sign of the right operand: `7 // 2` is `3`, `-7 // 2` is `-4` and `-7 % 2` is `1`, so that `x == (x // y) * y + x % y`. On an integer type, `x // 0` and `x % 0` stop the program. `//` is one operator, not a comment, which is `--`. See [Num(a)](../language-guide/contexts#numa) for what each gives on each number type.

`x ** n` is `x` to the power `n`: it binds tighter than every other infix operator and groups to the right, so `2 * 3 ** 2` is `2 * 9` and `2 ** 3 ** 2` is `2 ** 9`, 512. As prefix `-` binds tighter still, `-x ** 2` is `(-x) ** 2`. It is not a member of a context: `x ** n` is the prelude's `pow(x, n)`, `[Num(a)] (a, int) -> a`, so it works on any number type, and the exponent is an `int`. On a `float` a negative exponent is `1 / x ** -n`, so `2.0 ** -1` is `0.5`. On an `int`, or any integer type, it crashes with a message, since a negative exponent can't give an integer: `2 ** -1` stops the program, and its message says to write `1 / 2 ** 1`, which gives the fraction. For a fractional exponent, use `float.pow(x, y)`.

Generic code that needs an operator on an unknown type declares a context requirement instead, such as `[Add(a)]`, and the compiler synthesises the instance from the type's attached definitions (see [Contexts](../language-guide/contexts)). A function that does not write its type has the requirement inferred, so `def add = { x, y -> x + y }` is `[Add(a)] a, a -> a` (see [Operators find their context](../language-guide/contexts#operators-find-their-context)). A `use` can give an `Add` to a type that has none of its own, but it can't replace one a type has: `use Add(int)(...)` is an error, so `1 + 2` is always `3` (see [A type's own instance wins](../language-guide/contexts#a-types-own-instance-wins)).

Comparison is read through the standard library's contexts instead: `==` and `!=` through [`Eq(a)`](../language-guide/contexts#eqa), and `<`, `<=`, `>` and `>=` through [`Ord(a)`](../language-guide/contexts#orda), whose one member is `compare`. Numbers, strings, tuples and lists are ordered already; a nominal type is ordered by attaching a `compare`, and records and tags have no order. A function that orders values of one of its type variables requires `[Ord(a)]`. A `use` can't change what `<` or `==` means for a type that has its own order or equality; to order by something else, sort with `list.sortBy` and a key.

# Pipe and composition

Piping uses `\`, and composition uses `>>` and `<<`. `f >> g` is the function that applies `f` and then `g` to what `f` returns, and `g << f` is the same function:

```nanyx
def normalize = string.trim >> string.lowercase

def result = [" Ada ", "BOB"]
  \map(normalize)
  \map { s -> s ++ "!" }

@entry
def main = {
  println(result \string.join(" "))
}

-- ada! bob!
```

A pipe binds tighter than every binary operator, so an operator can follow it: `xs \length == 0` is `(xs \length) == 0`. It pipes only the operand just before it, so `a + b \f` is `a + (b \f)`; to pipe a whole expression, bracket it, as in `(a + b) \f`. A prefix operator is part of what it pipes: `-x \f` is `(-x) \f`.

```nanyx
def total = [1, 2, 3] \list.fold(0) { acc, x -> acc + x } * 2

def both = ([1] ++ [2, 3]) \list.length

@entry
def main = {
  println("{total} {both}")
}

-- 12 3
```

# The operators

An operator is written with a space on each side: `x + y`, not `x+y` or `x +y`. Without the spaces it is an error, which shows where the space is missing. A line break counts as a space, and so does the `{` of a shorthand lambda that starts with the operator, as in `{+ 1}` (which the formatter writes `{ + 1 }`). Prefix `-` and `not` are not binary operators: `-x` is written against its operand. Keeping operators apart from what is around them leaves their characters free for other uses later, such as a `?` at the end of a name.

These are all of Nanyx's operators, tightest first. An operator binds tighter than those below it, so `a + b * c` is `a + (b * c)`, `f >> g == h` is `(f >> g) == h`, and `a ?? 0 < n` is `(a ?? 0) < n`.

| Operators | Groups | Meaning |
|---|---|---|
| `-x` (prefix), `not` | | negation (`Negate`), logical not |
| `\` | left | [pipe](../tour/piping): `x \f(y)` is `f(x, y)` |
| `**` | right | power: `2 ** 3 ** 2` is `2 ** 9` |
| `*` `/` `//` `%` | left | multiplication, division, division to a whole number, remainder (`Num`) |
| `^` `<*>` | left | spare |
| `+` `-` | left | addition (`Add`), subtraction (`Sub`) |
| `<+>` | left | spare |
| `++` | right | concatenation |
| `<>` | right | spare |
| `>>` | left | forward composition |
| `<<` | right | backward composition |
| `??` | right | [unwrapping with a fallback](../tour/error-handling#falling-back-with-): `a ?? b` |
| `<` `<=` `>` `>=` | none | ordering (`Ord`) |
| `~` | none | spare |
| `..` | none | [range](../tour/ranges) |
| `==` `!=` | none | equality (`Eq`) |
| `>>=` | left | spare |
| `=<<` | right | spare |
| `is` | none | [pattern test](../tour/pattern-matching#tests-anywhere): `x is #some(v)` |
| `and` | left | logical and |
| `or` | left | logical or |
| `+=` | none | spare |

A **spare** operator has no built-in meaning: it means only what a definition of it gives it, one attached to the type of its left operand or one in scope, so `1 ^ 2` is an error. `+=` is the loosest of all, so `items += a + b` adds `a + b`: an `MList` attaches it to add to the end, `items += 5`. It is not assignment, so `count += 1` on a `mut` cell is an error: a cell changes with `:=`, `count := count + 1`. The others are built in, and you can attach them to your own types, as `` Vector.`+` `` above, but not redefine them globally. Defining an operator that is not on the list, such as `` `+++` ``, is an error.

An operator that groups to the left reads `a - b - c` as `(a - b) - c`, and one that groups to the right reads `a ++ b ++ c` as `a ++ (b ++ c)`. One that does not group can't be written twice in a row: `a < b < c` is an error, which asks for `a < b and b < c`, and so is `a == b == c`. Two operators of one precedence that group different ways can't be written side by side either: `f >> g << h` needs brackets around one of them.

Boolean operations are the keywords `and`, `or` and `not`. `&&` and `||` are not operators, and neither is a prefix `!`: the compiler tells you to write the keyword instead. `<<` and `>>` are composition only; bitwise operations on integers are named functions. Likewise, testing a value against a pattern uses the keyword `is`, as in `x is #some(v)`. That is a `bool` expression usable anywhere, which binds like an operator between `==` and `and` in the table above, and the names its pattern binds are in scope for the rest of an `and` chain after it (see [Tests anywhere](../tour/pattern-matching#tests-anywhere)).

`and` and `or` short-circuit: `a and b` evaluates `b` only when `a` is `true`, and `a or b` evaluates `b` only when `a` is `false`. So a test on the left guards what is on the right: here `10 // x` is never evaluated with `x` zero.

```nanyx
def safe: int -> bool = { x ->
  x != 0 and 10 // x > 1
}

@entry
def main = {
  println(safe(0))
}
```

The characters `|`, `&`, `?`, `#`, `@`, `$`, `:` and `\` are not operator characters; they are syntax (see below). `??` is built in, like `and` and `or`: its right operand runs only when it is needed, so it is not a function, and it cannot be defined or attached to a type. Neither can `is`, whose right side is a pattern, not a value.

## Reserved spellings

Some sequences built from operator characters are syntax, not operators, and cannot be defined or redefined:

| Token | Meaning |
|---|---|
| `--`, `---` | Line and block comments |
| `->` | Lambda, match arm, function type |
| `=` | Definition, named field |
| `\` | Pipe |
| `..` | Range |
| `...` | Spread and rest |
| `:=` | Assignment |
| `=>` | Map entry |
| `\|` | Match arm, or-pattern, union type |
| `&` | And-pattern, intersection type |
| `#` | Tag prefix |
| `@` | Attribute prefix |
| `:` | Type annotation |
| `???` | Unimplemented placeholder |
