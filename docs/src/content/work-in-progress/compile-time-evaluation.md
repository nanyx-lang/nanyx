---
title: "Compile-time evaluation"
description: "Running pure Nanyx code while the program compiles: refused literals as errors, and constants as data"
order: 46
---

> **Status: proposal.** Nothing here is built. The stages are at the end, with the questions still open.
>
> Code in plain blocks is proposed syntax, which the compiler does not read.

Some values are known in full when a program is written: a regular expression, a URL, a date, a table of keywords. Today
each is checked and built when the program runs. A pattern that isn't a regular expression is found only when that line
runs, and a pattern that is one is compiled again by every run.

```
match Regex.parse('(\d+')
  | #some(range) -> ...
  | #invalidPattern(e) -> ...    -- a typo in the literal ends up here, at run time
```

This page proposes running such code when the program is compiled. Nanyx is well placed for it. A function that
requires no context is pure, from its type alone ([Contexts](../tour/contexts)): given the same arguments it gives the
same result, and it does nothing else. So the compiler already knows which code is safe to run early. C++ and Rust need
functions marked `constexpr` or `const fn` to learn that, and Nanyx doesn't.

# What the compiler does today

The optimiser already works some things out ([Inlining: simplifying](../deep-dives/inlining#simplifying)). A variable
bound to a literal is read as that literal, and `CoreIrConstants.operator` works out an operator whose operands are
literals: `not`, `and`, `or`, the comparisons, and arithmetic on ints. An `if` on a known `bool` and a `match` on a known
literal take their branch, and an interpolation whose holes are all known is one string literal. So
`println(isVowel("A"))` writes the literal `"false\n"`.

That is a small evaluator over the core IR, and it stops early on purpose:

- It works out only primitives: ints, `char`s, `bool`s and strings. No records, lists or tags it would have to build.
- It works out only what the inliner has brought together. It never calls a function to see what it gives.
- What would stop the program, an int that overflows or a division by zero, is left to stop it when it runs. It is never an
  error when the program compiles.

None of that changes. This page is about something it can't do: running a whole Nanyx function, such as
`Regex.parse`, on a constant, and keeping what it gives.

# What is proposed

Three parts, each usable without the next:

1. **An evaluator.** The compiler can run a closed, pure expression (one that reads no local variable of a function
   and requires no context) and get its value.
2. **Places where the language asks for a constant.** There, a value the code refuses is an error at the code that
   gave it, when the program compiles.
3. **Constants as data.** The value worked out is put in the program's data segment, so it is never built when the
   program runs.

The opt-in is explicit. The compiler doesn't run every pure call it could: that would make how long a build takes, and
which errors it reports, depend on what the optimiser happened to see.

## Where a constant is asked for

### Literals of any type

The [Text proposal](./text-and-literals#literals-of-any-type) lets a type say how it is made from a string literal,
with an attached `fromLiteral`. A `fromLiteral` that can fail gives back a tag that says why, and a literal it refuses
is an error at the literal. Its open questions ask how that can be reported when the program compiles. The evaluator
is the answer:

```
-- in nanyx.regex
def Regex.fromLiteral = { pattern -> Regex.parse(pattern) }

-- in a program
def digits = Regex'\d+'      -- compiled when the program is, and kept as data
def range = Regex'(\d+'      -- error at the literal, with the RegexError that Regex.parse gave
```

A literal is always a constant, so `fromLiteral` needs no marker. This is the first place the evaluator would be
used, and it needs no new syntax beyond the Text proposal's.

### Constant parameters

A literal names one function, its type's `fromLiteral`. The same check is useful for any function whose argument is
nearly always written in the source: a URL, a date, a format, a unit, a SQL query. A parameter can ask for a
constant:

```
def Regex.compile: (@const pattern: string) -> Regex = { pattern ->
  match Regex.parse(pattern)
    | #some(r) -> r
    | #invalidPattern(e) -> crash("not a regular expression: {e.message}, at column {e.column}")
}

def digits = Regex.compile('\d+')    -- worked out when the program compiles
def range = Regex.compile('(\d+')    -- error at the argument, with the crash's message
def r = Regex.compile(input)         -- error: 'pattern' needs a constant, and 'input' is known only when the program runs
```

A constant is a literal, a collection literal of constants, a top-level value that requires no context, or a pure
call whose arguments are constants. The call is run when the program compiles. If it crashes, the crash's message is
an error at the argument, and the stack inside the evaluated code is the error's notes, as a
[crash's stack](../deep-dives/crash-stacks) is when the program runs.

`fromLiteral` is then the first function with a constant parameter. A literal `Regex'...'` and the call
`Regex.fromLiteral('...')` are checked the same way.

### Constant values

A top-level value is built once today, on its first read (`CoreIrCachedValues`, in
[Memory management](../deep-dives/memory-management)). Marked `@const`, it is worked out when the program compiles
instead, and is data:

```
@const def keywords = Set.fromList(["def", "match", "type", "if", "then", "else"])
```

A crash, or running out of fuel, is an error at the value. Without the mark, a value is built at run time as it is
today. Whether the optimiser may also work out unmarked values that are cheap is an open question.

## How it is evaluated

**By running the compiled code.** The compiler builds a small program whose entry gives the constant, reaching only the
functions the constant calls, and runs it. Debugging already does this: an expression typed at a breakpoint is compiled
into a copy of its module and run as a program of its own, and it is refused if it requires a context
([Evaluating at a breakpoint](../deep-dives/debug-probes#evaluating-at-a-breakpoint)). Running the code the backend
generated means a constant can never come out different from what the same call gives at run time. An interpreter
over the core IR would be a second meaning for every construct, and would drift from the first.

**Through a runner given to the compiler.** The compiler's core doesn't reference the backend or the runtime, so it
can't run WebAssembly itself. Linters have the same problem, and it is solved: the compiler takes a `LintRunner`, which
the CLI gives with Wasmtime and the browser's compiler with the browser's WebAssembly engine
([Lint builds](../deep-dives/lint-builds)). Compile-time evaluation takes a runner of the same shape. A compile with no
runner, such as `Script.compileSourceIn` today, reports that it couldn't check a constant rather than passing it.

**With fuel, not a clock.** A linter is stopped after ten seconds (`Linting.defaultTimeout`, an epoch deadline). That is
fine for a linter, whose failure is one warning, but a constant's failure is an error, and a program must not compile on
a fast machine and fail on a slow one. So the evaluator counts work with Wasmtime's fuel, which the tests already use
(`WasmProgram.Work`), and gives every constant the same budget, with a limit on memory as well. Zig does the same with
its branch quota, which `@setEvalBranchQuota` raises.

**Once for each constant.** Evaluating costs a build of the small program and a run. The result is kept, keyed by the
constant's expression and the code it reaches, so a build, and the language server as you type, evaluates only what
changed. What would make the speed work worse is evaluating at all, so a program that asks for no constant runs no
evaluator.

## Keeping the result

The value is read from the evaluating program's memory, by its type, and written into the compiled program's data
segment. Static data is already there: string literals, closures that capture nothing and the constant items of a
collection literal ([Memory management](../deep-dives/memory-management)). Each object has a count of 0, which marks
it immortal: `release` leaves it alone, and reuse never takes it over, since that needs a count of 1. So a constant needs
no new rule from reference counting, only more kinds of static data:

- **Records, tuples, tags with payloads, lists, arrays, maps and sets.** Each object is laid out as it is on the heap,
  with its pointers moved to where the object lands in the data segment.
- **Closures.** One that captures nothing is static data already. One that captures constants is a static closure
  whose environment is static data too, with the table slot of its function in the compiled program.
- **Not mutable objects.** A pure function can't give one back: a `memory` block gives back no mutable object
  ([Lazy values](./lazy-values) relies on the same rule). An `MArray` can't be a constant.
- **Lazy values.** A `Lazy(a)` is written in place the first time it is read, and data in the data segment can be
  written. Whether a constant may hold one is an open question.

The other way to get a value out is the debugger's: write it as text and read it back as source
(`Evaluation.rebuild`). That would reuse what exists, but the text is compiled again into code that builds the value
at run time, which loses the point, and it can't carry functions or values of a type private to another module.

# Purity, in detail

Requiring no context is what lets code run early, and a few things that need no context still need a rule:

- **`crash`** is pure by its type. When evaluating, it is how code refuses, and its message is the error.
- **`dbg`** needs no context but writes. When evaluating, its output could be dropped, or shown with the build's output.
  Shown seems more useful, as an aside rather than a diagnostic.
- **Contexts the compiler answers.** `Set.fromList` requires `Eq(a)` and `Hash(a)`, but at
  `Set.fromList(["def", "match"])` the compiler answers both for `string`, so the call requires nothing of the code
  around it. What counts is what the expression requires of where it is written, which the type checker already
  reports.
- **A context variable.** `list.map` requires `[c]`, which may stand for any context, so it is pure only where `c` is
  none. A constant is checked after inference, as the official linter's `uselessExpressions` checks a statement, so
  `list.map(xs, f)` is a constant when `f` is pure.
- **Looping forever** is pure too. Fuel stops it.
- **Floats** are WebAssembly's, and the evaluator runs the same instructions the program would, so a constant float
  is the float the program would have made.

# How other languages do it

- **Zig:** `comptime` runs ordinary Zig while it compiles, and a parameter marked `comptime` must be given a value
  known then. That is this page's `@const` parameter. Zig uses `comptime` for generics too, which Nanyx doesn't adopt
  ([Type descriptions](../deep-dives/type-descriptions)).
- **C++:** `constexpr` says a function may be evaluated while compiling, and `consteval` says it must be. A
  `consteval` call whose argument isn't constant is an error, as a `@const` parameter's is here.
- **Rust:** `const fn` marks a function the compiler may run, and a `const` item must be evaluated. Rust runs it with an
  interpreter over its MIR, a second engine beside the code generator. Its `regex` crate checks patterns at run time,
  and Clippy's `invalid_regex` lint checks a literal pattern in the linter. That is knowledge of one library in the
  linter, where this page puts it in the library.
- **D:** any function can be evaluated while compiling (CTFE) wherever a constant is required, with no mark on the
  function. That is closest to Nanyx, where purity is in the type and needs no mark either.
- **Swift:** a regex literal `/[a-z]+/` is checked while compiling, by a parser built into the compiler. The check is
  for regular expressions only. Here, any library gets it.

# Pros and cons

**For it:**

- **Errors move to where they are written.** A bad regular expression, URL, date or unit is a diagnostic with a span,
  not a crash on a line that may not run in testing.
- **Less work when the program runs.** A compiled regular expression, a lookup table or a parsed configuration is data,
  with no allocation and no build on first read.
- **One language.** Code run while compiling is ordinary Nanyx, so there are no macros, no build scripts and no
  second language to learn. A library gets the check by writing a function.

**Against it:**

- **Builds take longer**, and run code they didn't before. The cache and the explicit marker keep this to what asks for
  it.
- **A bigger binary.** A constant table is in the binary, where code that builds it may be smaller. A big, cheap value
  may be better as a [`Lazy`](./lazy-values).
- **Less predictable.** A constant has a cost that the build pays, and a limit a program can hit. The fuel limit has to
  be reported clearly, with the way to raise it.
- **More of the compiler needs a runner.** A compile without one can't check constants. Today that is the case for
  scripts compiled with `Script.compileSourceIn`.

# Stages

1. **Check literals.** The evaluator, with fuel, through a runner, and a `fromLiteral` refusal reported when the
   program compiles. The value is still built at run time, so nothing yet goes into the data segment. This needs the
   Text proposal's `fromLiteral` (its stage 3).
2. **Constants as data.** Records, tags, lists, arrays, maps, sets and closures as static data, and a literal's value
   kept as one.
3. **`@const` parameters**, with the error for an argument that isn't constant.
4. **`@const` values.**

# Open questions

- **How is a constant parameter written?** An attribute on the parameter, `@const pattern: string`, as above, matches
  the attributes Nanyx has. A keyword (`const pattern`) would be shorter, and a type (`Const(string)`) would let a
  function type say it, so that a function passed as a value keeps the requirement.
- **Must the argument be constant, or may it fall back?** The proposal makes a non-constant argument an error, as
  Zig and `consteval` do. Falling back to a run-time call would be friendlier, but a refactor that moves a literal into a
  parameter would then lose the check without a word.
- **How does a function refuse?** The proposal uses `crash`, which any function can call. `fromLiteral` instead gives
  back a tag, and the literal's type is the value's. A `@const` call that gives back `#some(r) | #invalidPattern(e)` is
  still that union to its caller, so it can't refuse that way unless the call's type depends on the value.
- **Should the optimiser work out unmarked pure values?** A top-level value that is a cheap, closed, pure call could be
  data without being marked. Its failures would fall back silently. It would be faster, but less predictable, and it is
  the step that turns this from a feature into an optimisation.
- **What is the fuel budget, and can a program raise it?** One budget for every constant is simplest. Raising it would
  need an attribute, `@const(fuel = ...)`, or a setting in the manifest.
- **Where does `dbg` write?** Dropped, shown once per evaluation, or shown only when it is new.
- **Can a constant hold a `Lazy`?** Forcing it while evaluating would make it a plain value. Refusing it is simpler.
- **Where does the cache live?** In memory for the language server and the compile server, but a package's constants
  could also be kept with its compiled form, so that a dependency's are not worked out again in every program.
- **What does the language server do without a runner?** It runs no linter then, and could check no constant either. It
  should report that, rather than say nothing.
