---
title: "Official style linter"
description: "Style-focused diagnostics from the official Nanyx linter"
order: 1
---

Nanyx keeps compiler errors focused on correctness, while style and convention checks are handled by linters.

The **official Nanyx style linter** enforces recommended coding conventions, including guidance around exported definitions.

Linters run during compilation and emit diagnostics. The official Nanyx style linter is the package `nanyx.lint`, which the compiler ships, so it runs offline with nothing downloaded. It is turned on in a project by an entry in its manifest's `linters`, `(package = "nanyx.lint")`, and in a script by a `::linter nanyx.lint` directive (see [Linters](./linters#configuring-linters)). `nanyx new` turns it on for you. It is written in Nanyx against the same contract as any linter, so you can read its rules in `packages/nanyx.lint`, and [write a linter of your own](./linters#writing-a-linter) the same way. The [playground](./playground) runs it too, for a program that turns it on with `::linter nanyx.lint`.

Each rule's diagnostics have the code `default/<rule>`, such as `default/unusedBindings`. That is the name to use in [`@allow`](#suppressing-a-rule-in-one-place); in a manifest's `settings` and in a `::lint` directive, a rule is named on its own, `unusedBindings`. Many rules come with a fix, which the editor offers as a quick fix.

The rules that report code which is unused or can never run also tell the editor so, and it draws that code faint, as well as showing the warning: `unusedBindings`, `unusedImports`, `unusedPrivateDefinitions`, `unusedContexts`, `unreachableArms` and `unreachableCode`, marked *faint* in the table below. `redundantTypeName` reports code that is redundant rather than unused, and `undefinedPayloadArm` code that can't run but is no mistake: each is a hint, drawn faint with no warning. An exported definition is never drawn faint, whether or not anything uses it, since an export is part of what its package offers. Turning a rule off turns off its faint drawing too.

| Rule | Default | Reports |
|------|---------|---------|
| [`unannotatedExports`](#exported-annotations) | warning | an exported def that does not write its type |
| [`resultOnlyTypeVariable`](#type-variable-only-in-the-result) | warning | a function whose result has a type variable that only a context names, which no parameter fixes |
| [`unusedBindings`](#unused-local-value) | warning, faint | a local, a lambda's argument or a pattern variable that is never used |
| [`unusedImports`](#unused-import) | warning, faint | an import nothing uses |
| [`unusedPrivateDefinitions`](#unused-private-definition) | warning, faint | a definition the module does not export and does not use |
| [`unusedContexts`](#unused-context) | warning, faint | a context a def's signature requires that its body does not use |
| [`unreachableArms`](#unreachable-match-branch) | warning, faint | a match arm the arms before it already cover |
| [`undefinedPayloadArm`](#arm-for-a-tag-that-holds-undefined) | hint, faint | a match arm for a tag whose payload is `undefined`, which no value has |
| [`noTagInCommon`](#comparison-that-is-always-false) | warning | `==` or `!=` on two unions with no tag in common |
| [`useInBraces`](#use--in-with-a-body-in-braces) | warning | `use ... in { ... }`, whose body is a function, not a block |
| [`strayDocComments`](#doc-comment-that-documents-nothing) | warning | a doc comment that documents nothing |
| [`unmarkedDocExamples`](#example-in-a-doc-comment-neither-a-test-nor-a-fragment) | warning | an example in a doc comment fenced ```` ```nanyx ```` alone, neither a test nor a fragment |
| [`unreachableCode`](#unreachable-code-path) | warning, faint | statements, or a call's arguments, after one that never gives a value or a `return` |
| [`redundantTypeName`](#redundant-type-name-in-a-pipe) | hint, faint | a pipe's type name, as in `xs \list.map`, that the piped value's type already says |
| [`nonTailRecursion`](#recursion-not-in-tail-position) | info | a function calling itself other than in tail position |
| [`unusedResults`](#unused-return-value) | error | a statement whose value is thrown away |
| [`unawaitedTask`](#task-that-is-never-awaited) | warning | a started task whose result is never read |
| [`uselessExpressions`](#expression-that-does-nothing) | error | a pure statement whose value is thrown away |
| [`shadowedPreludeNames`](#name-that-hides-a-prelude-member) | warning | a name that hides one the prelude brings into scope |
| [`semicolons`](#statements-separated-by-) | warning | statements separated by `;` |
| [`unconstructibleType`](#exported-type-no-one-can-get) | error | an exported nominal type nothing its module exports gives out |
| [`duplicateItems`](#item-written-twice-in-a-set-or-map) | error | an item written twice in a set literal, or a key in a map literal |
| [`repeatedPulls`](#sequence-with-effects-pulled-more-than-once) | warning | a sequence whose steps require contexts pulled more than once |
| [`linterFailed`](#when-the-linter-fails) | warning | the linter could not check a module |

# Why it matters

The style linter helps teams keep APIs predictable and readable by flagging patterns such as:

- Exported definitions missing type annotations
- Convention or naming issues
- Other style-oriented recommendations that do not block compilation

# Rules 

## Exported annotations

```nanyx
-- Linter warning: Exported definition without a type annotation 'add': write `: [Add(a)] a, a -> a` after its name
export def add = { a, b -> a + b }
```

The rule (`unannotatedExports`) reports an exported top-level def that does not write its type, including one a `module name =` block exports. Other modules use it by its type, so the type belongs where a reader finds it rather than left to inference. Its fix writes the type the def was inferred to have after its name, as hover shows it, with the contexts it requires separated by `,`: `export def add: [Add(a)] a, a -> a = { a, b -> a + b }`. A destructuring def, `export def (low, high) = ...`, has no one name to write a type after, and is not reported.

## Type variable only in the result

```nanyx
context Decode(a) = (decode: string -> a)

-- Linter warning: Type variable only in the result 'parse': take it as a type argument, `Type(a)`, ...
def parse: [Decode(a)] string -> a = { json ->
  decode(json)
}
```

The rule (`resultOnlyTypeVariable`) reports a top-level function whose result has a type variable that a context it requires names, but that no parameter fixes. Nothing at a call then says which type the variable is but a type written on the result, `def p: Person = parse(s)`, and a value whose type only a later use would fix is an error. A [type argument](../language-guide/type-arguments) says it at the call: `def parse: [Decode(a)] (Type(a), string) -> a`, called as `parse(type Person, s)`, or a named one, `into: Type(into)`. A type argument written the old way, `type a` or `into: type`, fixes its variable too. A parameter fixes a variable its type has, and so does a context that also names one a parameter fixes, as `[Iterable(c, elem = a)] c -> a` fixes `a` through `c`. A def that requires `Typed` is not reported. It has no fix, since taking a type argument changes every call.

## Unused local value

```nanyx
def total =
  def taxRate = 0.2 -- Linter warning: Unused binding 'taxRate'
  100
```

The rule (`unusedBindings`) reports a local def, a lambda's argument or a variable a pattern binds that is never used. A name starting with `_` is not reported, so `_rate` says a binding is unused on purpose. Its fix removes an unused local, or renames an unused argument or pattern variable to `_`.

## Unused function argument

```nanyx
-- Linter warning: Unused binding 'title': the parameter is never used
def greet: string, string -> string = { name, title ->
  "Hello, {name}!"
}
```

## Unused pattern variable

```nanyx fragment
match response
  | #some(value) -> "Success" -- Linter warning: Unused binding 'value'
  | #failed(msg) -> "Failed" -- Linter warning: Unused binding 'msg'
```

## Unused import

```nanyx
import (
  nanyx/math as m
  nanyx/random as r -- Linter warning: Unused import 'r'
)

def x = m.sqrt(16.0)
```

The rule (`unusedImports`) reports an import that nothing in the module uses. A value, type or context it brings in counts as a use, whether it is written through the import's alias (`m.sqrt`, `m.Shape`) or unqualified, and a type named only in an annotation counts too. The prelude, which every module imports, is never reported, and neither is the import `@entry` adds for you, nor an alias starting with `_`. Its fix removes the import: the whole `import` line when it is the only one there, or just that module's line from an `import (...)` group. In an editor, **Organise imports** is offered as a fix too: it removes every import nothing uses at once, and writes the rest as one sorted import.

## Unused private definition

```nanyx
module shapes

def scale = 2 -- Linter warning: Unused private definition 'scale'
type Corner = (x: int) -- Linter warning: Unused private definition 'Corner'
export def area = { w, h -> w * h }
```

The rule (`unusedPrivateDefinitions`) reports a top-level def, type or context that the module does not export, and a member of such a context, when nothing in the module uses it. Only the module can name what it does not export, so an unused one is dead code. A use from within the definition itself, such as a function calling itself or a type naming itself, does not count. In a `module name =` block, the defs the block does not export are private to it, and are reported in the same way.

It is a rule of its own, apart from `unusedBindings`, so a project can keep one and turn the other off. It leaves alone a def marked as the program's entry point, with `@entry` or an attribute its host names, such as `@view`, which the host calls; a definition attached to a type that an instance picks up, such as a `Point.toString` that string interpolation uses; and names starting with `_`. It has two fixes: one removes the definition's lines, and the other exports it, writing `export` before its `def`, `type` or `context`, for when another module is meant to use it. An unused context member has no fix, since removing it means editing the context's type.

## Unused context

```nanyx
context Log = (log: string -> ())

def greet: [Log] string -> () = { name ->
  log("Hello, {name}")
}

def answer: [Log] () -> int = { () -> 42 } -- Linter warning: 'Log' is required but not used by 'answer'
```

The rule (`unusedContexts`) reports a context written in a def's signature that nothing in the def's body uses: the
body reads none of its members, an operator among them, and calls nothing that requires it. Every caller must supply
the context all the same, for nothing. It is reported at the context, which an editor draws faint, and its fix removes
it, with the `[` `]` around it when it is the only one. Only a def whose value is a function is looked at, a local one
too. An exported def is not reported: what it requires is part of what its module offers, and may be there for a later
version to use. A context variable, such as the `c` of `[c]`, is not a context.

## Unreachable match branch

```nanyx fragment
match n
  | _ -> "always"
  | 0 -> "never reached" -- Linter warning: this arm can never match: an arm before it matches every value it does
```

The rule (`unreachableArms`) reports an arm that the arms before it already match every value of: one after a catch-all such as `_` or a name, one after an arm that matches everything it does (`#some(5)` after `#some(_)`, `5` after `1..10`), and one after arms that between them match every value it does: every tag of a union, both booleans, every length of list, every int of a range (`3..8` after `1..5` and `6..10`), or every combination of the values a match is on. It reports the whole arm, its patterns and its value, and points at the arms that cover it; its fix removes the arm. An arm with a guard (`{ > 0 }`) never counts as covering another, since whether it matches depends on more than the value's shape.

## Arm for a tag that holds `undefined`

```nanyx
def items = []

def size = match items \head
  | #empty -> 0
  | #some(x) -> 1 -- Linter hint: this arm can never match: `#some` would hold a value of type `undefined`, of which there is none
```

The rule (`undefinedPayloadArm`) reports an arm for a tag whose payload is [`undefined`](../tour/types#top-and-bottom-types). No value has such a tag, so the value's type leaves it out: the head of `items`, a `list(undefined)`, is only ever `#empty`, and the match needs no arm for `#some`. An arm for it is no mistake in the types, only code that can't run, as code after a `crash` is, so it checks, and this rule is a hint: the editor draws the arm faint and shows no warning, and its fix removes the arm. An arm for a tag the value's type has nowhere, such as `#none` on a list's head, is an error the type checker reports.

## Comparison that is always false

```nanyx
def isRed: (#red | #green) -> bool = { c ->
  c == #blue -- Linter warning: '#red | #green' and '#blue' have no tag in common, so this is always false
}
```

The rule (`noTagInCommon`) reports `==` or `!=` on two values whose types are closed tag unions that share no tag. The comparison type-checks, since `==` accepts any two tags it can join into one union, but it can never be true (or, with `!=`, never false). A comparison with an open union, such as `o == #none` where `o` can be any tag, is not reported.

## `use ... in` with a body in braces

```nanyx fragment
def total = use Counter(next = { n -> n - 1 }) in { counted(3) } -- Linter warning: The braces make this a function of no arguments, not a block run with the context loaded
```

The rule (`useInBraces`) reports `use ... in` whose body is a lambda of no arguments written as `{ ... }`. Braces make a function, not a block, so the statements in them are not run: `total` is a function. Put the statements on the lines after `in`, indented, to run them with the context loaded (see [Contexts](../language-guide/contexts#loading-a-context)). A lambda written with its argument, `{ () -> ... }` or `{ n -> ... }`, says it means a function, and is not reported.

## Doc comment that documents nothing

```nanyx
def f = {
  --| The total. -- Linter warning: This doc comment documents nothing
  42
}
```

The rule (`strayDocComments`) reports a [doc comment](../tour/comments#doc-comments) that isn't followed by something it can document: a definition, a type or context, a member of a context, a field, a tag, a dimension or a unit, or the module itself at the top of the file. Its fix makes it an ordinary `--` comment.

## Example in a doc comment neither a test nor a fragment

An example in a doc comment is either a test, fenced ```` ```nanyx test ````, which `nanyx test` runs, so that it stays
true ([Tests in doc comments](../tour/testing#tests-in-doc-comments)), or a fragment, fenced
```` ```nanyx fragment ````, which isn't run, for an example that uses names it doesn't define. The rule
(`unmarkedDocExamples`) reports a doc comment with a block fenced ```` ```nanyx ```` alone, which is neither, and its
fixes fence each such block in the comment ```` ```nanyx test ```` or ```` ```nanyx fragment ````. `nanyx stdlib-docs`
warns about one in the standard library or a package the compiler ships, and a test keeps them free of any.

## Unreachable code path

```nanyx
def f: int -> int = { x ->
  crash("bad input")
  x + 1 -- Linter warning: this code never runs: `crash` never returns
}
```

The rule (`unreachableCode`) reports the statements of a block that come after one that never gives a value: a statement whose type is [`undefined`](../tour/types#top-and-bottom-types), such as a call to `crash`, a call to a function you have annotated to return `undefined`, or an `if` whose every branch is one of those, and those after a [`return`](../language-guide/workflows), which ends the whole block. A `return` in a branch of an `if` or `match` ends the block only on that branch, so it makes nothing after the branch unreachable. It reports the first statement that never runs, through the end of the block, and points at the statement that stops the block. Its fix removes the statements that never run, unless the statement before them is a def, since a block can't end with a def.

Arguments are evaluated left to right, so in `f(crash("a"), g())` neither `g()` nor the call to `f` ever runs. The rule reports the arguments of a call that come after one whose type is `undefined`, once per call, and points at the argument that stops it; in a pipe, `crash("a") \f(g())`, the piped value is the first argument. It has no fix, since leaving the arguments out would change the call.

## Redundant type name in a pipe

```nanyx
type Person = (name: string)

def people: list(Person) = [Person(name = "Ada")]

def names = people \list.map { p -> p.name } -- Linter hint: `map` is found from the piped value's type, which is a `list`: `list.` can be left out
```

The rule (`redundantTypeName`) reports the type's name in a pipe to a definition [attached](../language-guide/attached-definitions) to that type, where the piped value's type already finds it: `people \map { ... }` calls the same `list.map`. It is a hint, so the editor draws `list.` faint and shows no warning, and its fix removes it. It reports only where leaving the name out calls the same definition: not where the piped value's type is a type variable or a union, not where the value's type has a definition of that name of its own, not for a name written through a module's alias, as in `t.string.trim`, and not where a definition of the bare name, such as a local `map`, is in scope, where the type's name tells a reader which one is meant.

## Recursion not in tail position

```nanyx
def length: list(a) -> int = {
  | [] -> 0
  | [_, ...tail] -> 1 + length(tail) -- Linter info: `length` calls itself here, but not in tail position: its result is an operand of `+`
}
```

A [tail call](../tour/functions#tail-recursion) uses no stack, but any other call keeps a stack frame until it returns, so a function like this runs out of stack on a long enough list. The rule (`nonTailRecursion`) reports a function's calls to itself that are not in tail position, and says why each one is not. Calls from a lambda written inside the function are not checked, and neither is a call whose result goes straight into a list or a tag the function gives back, `[x * 2, ...double(rest)]`, which the compiler [makes a loop](../deep-dives/tail-calls#recursion-that-builds).

It is `info` by default, since recursion that is not in tail position is often fine: a walk over a tree only recurses as deep as the tree. A project that wants every loop to be stack-safe can raise it:

```nanyx fragment
linters = [(package = "nanyx.lint", settings = (rules = (nonTailRecursion = #warning)))]
```

## Unused return value

```nanyx
def compute: [Console] int -> int = { n ->
  readLine() -- Linter error: The result of `readLine`, of type 'string', is never used
  42
}
```

The rule (`unusedResults`) reports a statement of a block, other than its last, whose value is thrown away though it is not `()`: a call made for its effects, whose result nobody reads. A `for` loop is `()` and throws away what its body gives, so it also reports the value a loop's body ends with, `for names | name -> printGreeting(name)`, and in each arm of an `if` or a `match` the body ends with. It is an error by default. Bind the value to a name, or pass it to [`ignore`](../stdlib/prelude#ignore) to say you don't need it, which is what its fix does: `ignore(readLine())`.

It leaves alone a statement whose type is `()`, such as a call to `println`; the last statement of a block, which is the block's value; a workflow keyword's statement, such as `try check(args)` in a `proc` block, whose value the workflow takes; a call of the built-in `dbg`, `dbg(xs)` or `xs \dbg`, written on a line of its own to print a value; a statement whose type is [`undefined`](../tour/types#top-and-bottom-types), which `unreachableCode` is about; a pure statement, which `uselessExpressions` reports; and a [task](../language-guide/async), which `unawaitedTask` is about.

## Task that is never awaited

```nanyx fragment
def main: [Async, Console] () -> () = {
  start! compute(21) -- Linter warning: This task gives back a 'int', which is never read: await it, or start it for what it does, giving back `()`
  println("done")
}
```

The rule (`unawaitedTask`) reports a [task](../language-guide/async) that is started and then dropped though what it gives back is not `()`: a `start!` written as a statement of its own, or a call that gives back a `Task` whose value is thrown away. The task still runs, since the def that started it waits for it before it returns, but nothing reads what it gives back, which usually means an `await` left out. It is a warning by default. Await the task, bind it to a name and await it later, or, if it is started for what it does, have it give back `()`. `unusedResults` leaves such a statement alone, so it is reported once.

## Expression that does nothing

```nanyx
def next: int -> int = { n ->
  n + 1 -- Linter error: This value, of type 'int', does nothing and is never used
  n
}
```

The rule (`uselessExpressions`) reports a statement that `unusedResults` would, but which is pure: neither its type nor any call in it requires a [context](../language-guide/contexts), so it can do nothing but give its value, and that is thrown away. Usually it is a mistake: a `def` left out, an `==` meant as a binding, or an operand split from the line above. It is an error by default, and its fix removes the statement. A value a `for` loop's body ends with is reported too, but gets a fix only where it is one of several statements of the body's block. A call of a function that requires no context is pure too. One of a function whose contexts are a variable, such as `list.map`'s `[c]`, is not, since the variable may stand for any context.

## Name that hides a prelude member

```nanyx
def pow = { (x: int) -> x * x } -- Linter warning: Definition hides a prelude member 'pow': the prelude's 'pow' can't be named where it is in scope

def total: list(int) -> int = { xs ->
  def ignore = 0 -- Linter warning: Definition hides a prelude member 'ignore': the prelude's 'ignore' can't be named where it is in scope
  list.sum(xs) + ignore
}
```

The rule (`shadowedPreludeNames`) reports a top-level def, a local def, a lambda's argument or a variable a pattern binds whose name is one the prelude brings into scope, such as `ignore`, `crash`, `pow` or `memory`. Wherever the new name is in scope, the prelude's can't be named, so a later reader who expects the prelude's gets yours. It is a warning by default, and has no fix: rename the definition.

Only the names the prelude brings into scope unqualified count. A definition attached to a type, such as `list.map`, is named through the type, so a `def map` of your own hides nothing; nor does a `def toString` outside a def that requires `ToString`, where the context's member isn't in scope. The standard library's own modules, which define the prelude's names, are not reported.

## Statements separated by `;`

```nanyx
def total = { n ->
  def tax = n // 5; n + tax -- Linter warning: Put each statement on a line of its own, rather than separating them with `;`
}
```

The rule (`semicolons`) reports every `;` that separates two statements on one line (see [Variables](../tour/variables#several-statements-on-one-line)). One statement per line is the house style, so it is a warning by default. Where the statements are lines of a block, as here, its fix puts the statement after the `;` on a line of its own, at the block's indent. A one-line body, such as a match arm's or a lambda's, `{ x -> log(x); x + 1 }`, has no block lines to split it into, so it gets no fix. Turn the rule off to write short sequences on one line:

```nanyx fragment
linters = [(package = "nanyx.lint", settings = (rules = (semicolons = #off)))]
```

## Exported type no one can get

```nanyx
module noms =
  -- Linter error: 'UserId' is private, and nothing 'noms' exports returns one, so no code outside 'noms' can get a 'UserId'
  export type UserId = private int

  export def UserId.toString: UserId -> string = { id -> "user" }
```

Only its home module can make a value of a [nominal type](../language-guide/nominal-and-protected-types). When nothing that module exports gives one out, every other module can name the type but never get a value of it, which is almost always an oversight: the author meant to export a `UserId.parse` or a `UserId.of` and forgot. The rule (`unconstructibleType`) reports an exported `protected` or `private` type like this, at its name. It is an error by default.

An exported def gives the type out when the type is in an output position of the def's type: a function's result, however deep in it (`string -> #some(UserId) | #invalid`, `() -> list(UserId)`); a value of the type, or of one that holds it; an argument of a callback the caller passes (`withUser: (UserId -> a) -> a`); or a field of a protected type the module gives out, since anyone can read that. A def that only takes the type, as `UserId.toString` does, doesn't count. A type the module doesn't export, an ordinary structural type and a context are never reported.

Its fix adds an exported `of` after the type, which takes the type's representation and wraps it: `export def UserId.of: int -> UserId = { value -> UserId(value) }`.

The linter sees one module at a time, so a type that another module of the same package gives out is reported too. Write `@allow(default/unconstructibleType)` before the type for it, and for a type with no values on purpose, such as a marker used only as a type argument.

## Item written twice in a set or map

```nanyx
type FileFlag = #read | #write | #append

def open: (string, options: Set(FileFlag) = []) -> string = { path, options -> path }

def log = open("app.log", options = [#append, #append]) -- Linter error: `#append` is in this set already, and a set holds it once
```

A set holds each item once, so an item written twice in a [set literal](../stdlib/prelude-maps) is there once, and the second is usually a slip for another item. In a map literal, `["ada" => 36, "ada" => 37]`, a key written twice has one value, the later one, and the earlier entry is thrown away. The rule (`duplicateItems`) reports both, at the later item or key, and points at the one before it. It is an error by default.

A square-bracket literal is a set's or a map's by its type, so the rule reports `[#append, #append]` where a `Set` is expected, but not where a `list` is, which may hold an item twice. Only constants are compared: string, number and boolean literals, tags with no payload, and tags whose payload is a constant, such as `#small(1)`. Items that aren't constants, even the same name written twice, as in `[x, x]`, are never reported, since telling whether two of them are equal would take running the program. Items on either side of a spread are compared, but not the items of what is spread.

Its fix in a set removes the later item. In a map, it removes the earlier entry, the one whose value is thrown away, so the map is what it was.

## Sequence with effects pulled more than once

```nanyx
context Log = (log: string -> ())

def numbers: [Log] () -> [Log] seq(int) = { () ->
  seq.map(seq[1..3]) { x ->
    log("making {x}")
    x
  }
}

def main: [Log] () -> () = { () ->
  def xs = numbers()
  def count = seq.length(xs)
  for xs | x -> log("{x} of {count}") -- Linter warning: 'xs' is pulled again here, and its steps, which require Log, run again
}
```

A [sequence](../deep-dives/lazy-sequences) is a recipe: pulling it again runs its steps again from the start. When
its steps require contexts, as a `[Log] seq(int)`'s or a `[FileSystem] seq(string)`'s do, that repeats their effects:
it logs again, reads the file again, and may give other elements the second time. The rule (`repeatedPulls`) reports
a local, a parameter or a pattern variable holding such a sequence that is pulled more than once on some path through
a def, at the second pull, and points at the first.

What pulls a sequence is worked out from types, so a function of your own counts as one of the standard library's
does. A `for` loop over it pulls it, and so does passing it to a function that takes a `seq`, or anything `Iterable`,
and gives back something that is not a `seq`, such as `seq.toList`, `seq.fold` or `seq.length`. A function that gives
back a `seq`, such as `seq.filter` or `seq.map`, makes a new sequence from it, and pulling that one pulls it too, as a
`for` loop whose body `yield`s does. Passing it anywhere else, such as into a record, doesn't count.

Pulls in different arms of a `match` or an `if` are on different paths, so pulling it once in each is fine. A pull in a
loop's body counts as many. A pull inside any other lambda counts once, where the lambda is written, since how often
the lambda runs isn't known. A pure sequence, `seq(int)`, is not reported: pulling it again costs time but gives the
same elements. Nor is one whose contexts are only a variable, the `c` of `[c] seq(a)`, which may stand for none.

Two limits, which may be tuned later, follow from these rules. A pull inside a lambda that runs more than once is
counted once, so `list.map(xs, { x -> seq.length(lines) })` pulls `lines` once for each element but isn't reported,
and nor is a local function that pulls it and is called twice. A sequence whose contexts are a variable isn't
reported either, though the variable may stand for contexts where the function is called.

The fix, for a local whose type isn't written, pulls the sequence once into a list, `def xs = numbers() \seq.toList`,
and passes the list on as a sequence, `\list.toSeq`, where a use of it needs a `seq`.


## When the linter fails

If the linter itself fails on a module, a bug in the linter, the module still compiles: the failure is reported as one `default/linterFailed` diagnostic, a warning, and the linter's other diagnostics for that module are left out. Like any rule, it can be given another severity, or turned off.

# Suppressing a rule in one place

A project's manifest turns a rule off everywhere. To let one definition break a rule, write `@allow` before it, naming the rules it may break: their diagnostics inside that def, a local one too, or that top-level type, are left out.

```nanyx fragment
def total: () -> int = { ->
  @allow(default/unusedBindings)
  def draft = { ->
    def rate = 2 -- not reported
    100
  }
  draft()
}
```
## `@allow` that suppresses nothing

```nanyx
-- Linter warning: `default/unusedBindings` reports nothing in this definition
@allow(default/unusedBindings)
def total: () -> int = { 100 }
```

An `@allow` that suppresses nothing is reported under `lint/unusedAllows`, for each rule it names that reports nothing in the def after it, so that an `@allow` doesn't outlive the code it was written for. It also reports a rule or linter there is none of. The check isn't one of this linter's rules but the linter host's own, since only the host sees every linter's diagnostics, so it runs whenever any linter does. It is a warning by default. When the `@allow` names only that rule, its fix removes the `@allow`.

Its severity is set apart from any linter's rules, in the manifest's `lint`, and in a script by a `::lint` line that names it by its code, which needs no `::linter` above it:

```nanyx fragment
lint = (unusedAllows = #off)
```

```nanyx fragment
::lint lint/unusedAllows #error
```

# Learn more

For the full linter model (diagnostic levels, configuration, and custom linters), see [Linters](./linters).
