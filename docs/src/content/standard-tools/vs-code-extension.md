---
title: "VS Code extension"
description: "Installing and configuring the Nanyx extension for Visual Studio Code"
order: 3
---

The Nanyx extension for Visual Studio Code highlights `.nyx` files and package manifests, `.nyxp` files, which are Nanyx too (the type in a definition attached to a built-in type, `def string.shout`, is coloured as a type, the escapes in a double-quoted string, such as `\n` and `\{`, are coloured as escapes, a [triple-quoted string](../tour/numbers-and-strings#triple-quoted-strings), `"""` or `'''`, is coloured as a string to its closing quotes, across lines and around any run of fewer quotes, with no escapes and with the holes of a `"""` one coloured as code (needs extension 0.9.70 or later), a [doc comment](../tour/comments#doc-comments) is coloured as one throughout its lines, only [Nanyx's operators](../tour/operators#the-operators) are coloured as operators, every word the language reserves is coloured as a keyword (`pattern`, which declares a [custom pattern](../language-guide/custom-patterns), among them), as are `scoped` before `context`, `dimension` before a dimension's name and `unit` before a unit's name and its colon ([Units of measure](../language-guide/units-of-measure)), and a script's [directives](../getting-started/files-and-projects#directives), such as `::install acme.util ../util`, have their name coloured as a keyword and their package names, versions, directories, tags and numbers each coloured as what they are) and runs the compiler as a language server (`nanyx lsp`), which gives you:

- errors and warnings as you type, each shown as its headline (`Missing context 'Console'`) with the details on the
  next line, and each compiler error's code (such as `NYX0201`) a link to its section of [Compiler errors](./errors). An error in a file the document imports is shown in that file, and the import that
  brings the file in gets one diagnostic linking to each of its errors. A change to a file, in the editor or on disk,
  checks again the open files that import it. Code the [official linter](./official-linter) reports as unused or as
  never running, such as an unused local, parameter or import, an unused private definition, code after a `crash` or
  `return`, or a match arm that can never match, is drawn faint as well as underlined; an export never is
- every name coloured by [what it is](#semantic-highlighting): a function, a parameter, a variable, a field, a tag, a type, a context or a module, as your theme colours other languages' names, the names of [nominal types](#nominal-types) in italics, and a name that names nothing in scope as an error
- the inferred type of whatever is under the pointer, on hover, after the name on a name (`def name: [Console] string -> ()`, `n: int`), with the doc comment of the name there: on a record's field, as `x` in `p.x`, or a union's tag, as `#circle`, the one its type's definition gives it. On a built-in type's name it says what the type is, and on a shorthand what it stands for, in a type or before a dot: `type byte = UInt8` on `byte`, `type list(a) = List(a)` on `list`, `ok = #some()` on `ok`. On any other type's name it shows the type's definition, and for a nominal type whether it is protected or private and which module declares it, naming the [module block](../tour/modules#nested-modules) too if one does; a private type's shape is left out, in its own module too, as `type UserId = private ...`. A definition is named as it is declared, and the types and contexts in what hover shows as the code under the pointer writes them: after `import transactions` of a `module transactions =` block, its `Tx` is `Tx`, not `transactions.Tx`. On a module's name, in its `module` line, an import (its path or its alias) or an alias that qualifies a name (`m` in `m.foo`), hover shows the module's doc comment, the `--|` comment before its `module` line. A name an import lists, `Shape` in `import shapes as shapes & (Shape, area)`, is what it names: hover shows the type, context or def, and Go to Definition goes to its declaration. On a [dimension](../language-guide/units-of-measure), plain or derived, in a type or its own declaration, it shows the dimension's declaration and the units that make values of it, from the smallest to the largest, the default storage and display units marked, with how each is declared, as `ms = 1_000us` or `kmh = 1km / 1hr`; so does a measured value's type, as `def timeout: Time(int)`. On the unit of a number with a unit, `ms` in `500ms`, or a unit's declaration, it shows the unit's declaration, how many of its dimension's default storage units it is, and the dimension's units. Either ends with its doc comment, as a hover on any name does. On a built-in type's name in a type, such as `int`, `Int64`, `char` or `List`, it says what the type is, with a link to its docs page, and its other name where it has one: `int` is another name for `Int64`, `float` for `Float64`, and `List` is `list`. On a lambda's opening `{` or its parameters, it says what the lambda captures, in the order it uses them: "Captures `x`, `total` (allocates a closure)", with a captured `mut` cell marked as one, or "Captures nothing: no allocation" for a lambda that is a static closure. A definition's own lambda, a `for` loop's and a guard's are not closures, and say nothing. On a `_` in a type, as in `def xs: list(_) = [1, 2]`, it shows what the `_` was inferred to be; on a `???`, the type that goes in its place and the names in scope that would fill it, when the code around it says ([Unimplemented code](../tour/error-handling#unimplemented-code)); and on an operator that calls a definition, such as a `+` a type defines, it shows that definition. While a file has type errors, hover and the type hints still show what did check, with `???` where an error left a type unknown; while it does not parse, they show what the compiler knew the last time it did, or, in a file that hasn't parsed since it was opened, what it knows of the definitions around the mistake, as the compiler reads past it
- inferred types in a lens above each top-level definition that does not write its type, and as inlay hints after locals, lambda parameters and pattern variables; and, when you turn them on, inlay hints naming the parameter before a call's literal arguments (`nanyx.inlayHints.parameterNames`)
- signature help while a call's arguments are written, opened by `(` and moved on by `,`: the signature of the def, the context's member or the type's constructor called, as hover writes it, with its parameters' [defaults](../tour/functions#defaults) and `?`, the parameter the cursor is in highlighted, and the named parameters still to give, those with no default first. A piped value, `xs \join(`, is the first argument. It reads the call from what you are writing and what it calls from the last time the file type-checked. Needs compiler 0.70.0 or later
- go to definition (from a name, or from a `` [`name`] `` link in a doc comment), find references (in every file of the package, for a file in one, and, with compiler 0.71.0 or later, in every file of each package under the workspace folders that depends on it, directly or through others), both on a [dimension](../language-guide/units-of-measure) where a type, a `unit` line or a derived dimension names it, and on a unit where a number is written with it, `km` in `2km`, or another unit's definition names it, the outline view, which lists a file's dimensions and units too, and **Go to Symbol in Workspace** (Ctrl+T), which finds a def, type, context, dimension, unit or `module name =` block in any `.nyx` file under the workspace folders, open or not (outside `bin`, `obj`, `node_modules` and hidden folders), from the files as they are written, so a file with type errors still has its symbols
- **Go to Implementations** (Ctrl+F12) on a context's name lists where it is given: each type whose attached definitions make its instance (`def Point.compare` for `Ord`), then each `use` that loads it; on one of its members, each type's definition of that member. It searches every file of the package, for a file in one, and the standard library for one of its own contexts, such as `Ord`. **Go to Type Definition** on a value (a def, a parameter, a pattern variable, a field access) goes to the definition of its type, and for a type with arguments, `list(Point)`, to each type in it that has one. Needs compiler 0.71.0 or later
- links: in a source file, each import's module path or file links to the module's file, a module of the package, one of a dependency's in the package cache once it is restored, or the standard library's read-only copy of its source, as go to definition opens it; in a manifest, a dependency found by its path, `from = #path("../lib")`, links to that package's manifest, and one from the package index, by its name, to its page on [packages.nanyx.dev](https://packages.nanyx.dev/). Ctrl+click one to open it. Needs compiler 0.71.0 or later
- folding, from the file's syntax, so it works while the file has type errors, and, while it doesn't parse, as the last text that did, less what was edited since: the imports at the top of a file or a `module name =` block, which **Fold All Imports** folds; a doc comment, shown folded as its first sentence, and a run of two or more comment lines, which **Fold All Block Comments** folds; and each def, type and `module name =` block, `match` and match arm, lambda, record, list or table literal and string that spans lines. A closing bracket on a line of its own stays in sight. Needs compiler 0.71.0 or later
- the occurrences of the name under the cursor highlighted in the file, as find references finds them: a local shadowed by another of the same name lights up only its own uses, a record's field only that type's field, and a tag only that tag, never a word in a string or comment that is spelt the same. The declaration, a field where a record type or a record writes it, and a cell's name before `:=` are highlighted as writes, the other uses as reads. While a file doesn't type-check, they come from the last time it did, and an item edited since has none. Needs compiler 0.71.0 or later
- **Show Call Hierarchy** (Shift+Alt+H) and **Peek Call Hierarchy** on a top-level def, a local function or a context's member, each shown with its type: its incoming calls are the defs whose bodies call it, in every file of the package and of each package under the workspace folders that depends on it, and its outgoing calls the defs and members its body calls, each with where the calls are written. A pipe, `x \f`, calls `f`, and so does passing `f` as a value, `xs \map(f)`, since that is where it gets called from; a call inside a local function is that function's. A standard library def is shown, but the calls into and out of it are not looked for. Needs compiler 0.71.0 or later
- completion of names, record fields, module members and import paths, each name and field with its doc comment and each module with the module's, and of a script's package versions. The names include the members of the contexts the code is given, by a def's signature, a lambda's type or a `use`, each with its context's name beside it. What fits the type expected where you are writing comes first: in `apply(|)`, the names of the type of `apply`'s parameter, then the functions that give one, then the rest. After a dot, the fields of the type expected come first. After `#`, the tags the code there expects: in a match arm's pattern, the tags of the value matched that no earlier arm matches, in the order its type writes them; where a value goes, as an argument or a def's annotated value, the tags of the type expected; anywhere else, every tag the file writes or its types declare. Each is written with a placeholder for each part of its payload, `#some(value)` or `#moved(x = x, y = y)` for a record payload, and shows the union it is one of, its payload's type and its doc comment. After `with`, where the name of a field to update goes (`p with (|`, or `p with (x = 1, |`), the fields of the record it updates are offered. Where a named argument or field goes, first in a call's brackets or a literal's of a named type, or after a comma there (`join(xs, |`, `Options(|`, or `def o: Options = (url = "x", |`), the named parameters or fields it doesn't give yet come before any name, as `x = `: those with no default first, then those with a [default](../tour/records#fields-with-defaults), which it shows, then those marked optional, as both `x = ` and `x? = ` (needs compiler 0.70.0 or later). On a script's `::install` or `::host` line, the packages the package index lists and those the compiler ships, the hosts on a `::host` line and the rest on a `::install`; picking one writes it with a space after it and asks for its versions (needs compiler 0.86.0 or later). After the package a `::install` or `::host` line names, the versions the package index lists, newest first. A manifest's `#version(` is completed the same way (see below). The names the standard library keeps for itself, those that start with `__`, are never offered outside it. VS Code's own suggestions of words already in a file come only from the file being edited (`editor.wordBasedSuggestions` is `currentDocument` for Nanyx), so a standard-library file you opened from go to definition does not fill completion with its words. A word, for those suggestions and for double-clicking, is a name, a number, or a name with a `#` (a tag) or `@` before it
- quick fixes, such as filling a `???` with a name in scope whose type fits, **Fill in `name`**; on a record literal or a call that leaves out a field or named parameter it must give, **Fill in the fields**, which writes each as `x = ???`, and **Fill in the fields, with their defaults**, which writes the [defaults](../tour/records#fields-with-defaults) of the others too; or importing an unknown name from the module that exports it. A name another module of the package exports offers **Import `Money` from `billing`**: the package's modules nearest the file first, then the public modules of the packages it depends on, then the standard library's. The fix adds the name to an import that selects names from that module, `import billing as (Invoice, Money)`; or adds the module to an `import ( ... )` block, in sorted order; or adds an import line. An import that would make a name the file uses ambiguous isn't offered, and the error says which name it would be
- [refactorings](#refactorings), in the light bulb menu and under **Refactor...**: on the name of a def or a lambda parameter that does not write its type, **Write the inferred type** writes it in, and on a `_` in an annotation it writes what the `_` was inferred to be; on a selected expression, **Introduce local** makes it a def of its own before the statement, and offers to replace the same expression later in the block too; on a selected expression or run of statements, **Introduce function** makes it a function of the locals it uses, a top-level def after the one it is in or a local one before the statement, and calls it; on a selected type, **Introduce type alias** makes it a `type` definition. Each starts renaming the name it makes up; on the name of a def or a use of it, **Inline** puts its value, or a function's body, in place of every use and removes the def, and **Inline this use** does it at one use; on the name of a call, **Convert to pipe** writes `f(x, y)` as `x \f(y)`, and on a pipe's name **Convert to call** writes it back, a chain of them as a whole; in a list of records, **Convert to table** writes it as a [table literal](../tour/collections#table-literals), and in a table **Convert to list of records** writes it back; in a record literal or a call that leaves out fields or named parameters with defaults, **Write out the defaults** writes each with its default, so what is filled in is written
- **Organize Imports** (Shift+Alt+O, or **Source Action...**) removes the imports nothing uses and the names of a selection nothing uses, and writes the rest as one sorted import; it is also a quick fix of an unused import. To run it on save, add `"editor.codeActionsOnSave": { "source.organizeImports": "explicit" }` to the `[nanyx]` settings
- **Format Document**, which formats the file as `nanyx format` does, and **Format Selection**, which formats the definitions the selection touches
- **Rename Symbol** (F2) on a local, a parameter, a pattern variable, a def, a type, a dimension, a unit, an import's alias, a context's member, a record's field, a module or a `module name =` block: it renames every use in every file of the package and, with compiler 0.71.0 or later, of each package under the workspace folders that depends on it (in the file alone, for a file in no package, where an exported name, a module or a block that exports names can't be renamed), renames a type's attached definitions' `Type.` part with it, a def, type or context where an import lists it (`area` in `import shapes as (area)`), from its declaration, a use or the list, a member where a `use` writes an instance of its context, a unit in every number written with it (`2km` to `2kilo`), refusing a name that is a unit already or that a number can't be written with, a field wherever a record of the same type writes it, a module in its `module` line and each import of it, with its file where the file is named for it, and a block in its `module` line, each import of it and each name written with it (`money.coins.penny`), and refuses, saying why, a new name that would change what any name refers to, or a field read from a record whose type isn't known. A name that names nothing, red as unresolved, can be renamed too: every use of the same unresolved name in its top-level definition is renamed with it, so renaming a loop's variable by hand and then its first use renames the rest
- **Expand Selection** and **Shrink Selection** (Shift+Alt+Right and Shift+Alt+Left), which grow the selection to the syntax around it, a name, then the call it is an argument of, the statement, the lambda, the def, and back
- an [info view](#info-view), a view in the secondary side bar that shows what the compiler knows at the cursor
- a [library browser](#library), which lists what the standard library exports, and a [search](#searching-the-library) of it by name and by type
- a run button, which runs the file as `nanyx run` does, and, for a file in a package, one that runs the package; a manifest has neither
- **Run** and **Debug** links above a program's entry point, which run or debug it ([Running from an entry point](#running-from-an-entry-point))
- the values a run's [`dbg`](../stdlib/console#dbg)s gave, at the end of their lines ([dbg values](#dbg-values))
- [live mode](#live-mode), which re-runs a program on every save
- the package's [tests](#testing) in VS Code's **Testing** view, with a **Run test** link above each one
- in a `.nyxp` manifest, the problems with it as you type, each at the field it is about, and formatting; hover on a field's name, which shows its type and its doc comment, as [`nanyx/manifest`](../stdlib/manifest)'s types declare them, as hover does on a field of a literal of a type; and completion, which offers the fields the record at the cursor may have and doesn't yet, each with its type, the settings a host takes, with their defaults, in its `host`'s `settings`, the severity tags, `#error` to `#off`, where a rule's severity goes, and, in a `from = #version(|)` of `dependencies`, `linters`, `host` or `formatter`, as a record or a table's row, the versions of the package it names, each as a string: the version the compiler ships first, if it ships the package, then those the package index lists, newest first, as for a script's `::install` line (needs compiler 0.72.0 or later)

All of the settings below are under **Nanyx** in VS Code's settings, or can be written in `settings.json`. Changing any of them restarts the language server.

# Finding the compiler

The language server is built into the `nanyx` binary, which is not bundled with the extension. When you open a `.nyx` file, the extension looks for it in this order:

1. The `nanyx.path` setting, if it is set.
2. A `nanyx` on your `PATH`.
3. A compiler the extension downloaded earlier.

If none is found, it offers to download the newest compiler release for your platform into its own storage, so nothing else on the machine is touched. While it runs a downloaded compiler, it checks for a newer release at most once a day and offers to update. You can also run **Nanyx: Download the compiler** from the command palette at any time.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.path` | empty | The path to the `nanyx` executable itself (`nanyx` or `nanyx.exe`). Empty means look on `PATH`, then use a downloaded compiler. |
| `nanyx.compilerVersion` | empty | Pins the release to download and use, such as `0.5.2`. The extension then never looks for a newer one. Empty means the newest release. |
| `nanyx.downloadUrl` | empty | Where to download the compiler from, for a mirror or an unpublished release. `${version}`, `${rid}` (such as `win-x64`) and `${ext}` (`zip` or `tar.gz`) are filled in. The extension cannot list the releases at a custom URL, so it downloads `nanyx.compilerVersion`, or its own minimum version if that is empty. |

# How types are shown

Hovers, lenses, inlay hints and completions write types the way the compiler infers them. A type variable the compiler made up is named with a Greek letter, and a record's other fields are written with an ellipsis:

```nanyx
def identity = { x -> x } -- α -> α
def name = { p -> p.name } -- (name: α, …) -> α
def keep = { p -> (p.name, p) } -- (name: α, …ω) -> (α, (name: α, …ω))
```

The other fields get a name, as `…ω` does in `keep`, only where the type uses them more than once: here, to say that `keep` gives back a record with the same fields it was given. The other tags of a union are named from the end of the alphabet in the same way, as in `#some(α) | ω, (α -> β) -> #some(β) | ω`. A context variable the compiler made up is named from `κ` on, as in `def apply = { f, x -> f(x) }`, shown as `[κ] ([κ] α -> β), α -> β`; with `nanyx.asciiTypes` on, it is named from `c` on, `[c] ([c] a -> b), a -> b`. A type variable you wrote in an annotation keeps the name you gave it, and a type alias is shown by its name.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.asciiTypes` | off | Write types in ASCII only: type variables are `a`, `b`, `c` and the other fields of a record are `...`, as you would write them in source. Needs compiler 0.20.0 or later. |

`nanyx.greekTypeVariables` is a deprecated name for this setting. It still works, but use `nanyx.asciiTypes` instead.

# Semantic highlighting

The language server tells the editor what each name is, from what the compiler resolved it to, as semantic tokens of
the standard types, so your colour theme colours Nanyx's names as it colours other languages':

| Token type | For | Modifiers |
|---|---|---|
| `function` | a def or local def whose value is a function, at its declaration and each use; an attached definition's own name (`parse` in `Email.parse`); a context's member that is a function | `declaration`, `defaultLibrary` |
| `parameter` | a lambda's parameter | `declaration`, `mutable` for one that takes a cell (`mut cell`) |
| `variable` | a def or local def that is not a function, a pattern variable | `declaration`, `readonly`, `defaultLibrary`, and `mutable` instead of `readonly` for a cell made with `mut` |
| `property` | a record's field: in a record type, a record, a field read and a record pattern | `declaration` in a type |
| `enumMember` | a tag, `#some` | |
| `type` | a type's name; the type's part of an attached definition's name (`Email` in `Email.parse`); a [dimension](../language-guide/units-of-measure)'s name, in its `dimension` line and wherever a type or a `unit` line names it, which is `nominal` and `private`, as a dimension is | `declaration`, `defaultLibrary`, `nominal`, `private` (see [Nominal types](#nominal-types)) |
| `interface` | a context's name | `declaration` |
| `namespace` | a module's name in its `module` line, an import's path and alias, and the alias before a name it qualifies | `declaration` |
| `operator` | an operator that calls a definition: an attached one, or a context's member | `defaultLibrary` |
| `keyword` | a workflow keyword, `try` or `return` | |
| `unit` | a unit of measure: its name in its `unit` line, and the unit part of a number written with it, `km` in `2km`, the number keeping its own colour | `declaration`, `defaultLibrary` |
| `unresolved` | a name that names nothing in scope, such as a misspelt one: an unknown value, function, field, type, context or module, and the type an attached definition is attached to if there is none | |

`unresolved` and `unit` are the extension's own token types, and `mutable`, `nominal` and `private` its own modifiers;
the others are standard. The extension maps `unit` to the scope `keyword.other.unit`, which themes colour as CSS's
`px`, and `unresolved` to `invalid.illegal`, which themes colour as an error, so an unresolved name is red in most themes, besides the squiggle and the error in the Problems view. To colour it otherwise,
write a rule for `"unresolved:nanyx"` under `editor.semanticTokenColorCustomizations`. A file with type errors still
has tokens for what did resolve; while a file does not parse, it keeps those of its last text that did,
outside what you have edited since. To colour one kind of name your own way, write a rule for it under
`editor.semanticTokenColorCustomizations` in `settings.json`, such as `"variable.mutable:nanyx": { "underline": true }`.

# Nominal types

A [nominal type](../language-guide/nominal-and-protected-types), one declared `protected` or `private`
(`type Email = protected string`), has a name written like any other type's. So that you can still tell it from an
alias of its shape, the language server marks each of its names, at its declaration, where a type names it, its
constructor, a pattern that takes it apart and the type's part of an attached definition's name (`Email` in
`def Email.parse`), as a semantic token with the `nominal` modifier. A private type's names also have the `private`
modifier. The extension shows them in italics, in any colour theme: it turns on semantic highlighting for Nanyx files
(`editor.semanticHighlighting.enabled`) and sets this default for `editor.semanticTokenColorCustomizations`:

```json
"editor.semanticTokenColorCustomizations": {
  "rules": {
    "*.nominal:nanyx": { "italic": true }
  }
}
```

To style them otherwise, such as giving private types a colour of their own, write your own rules in `settings.json`;
yours replace the default. `type.private:nanyx` selects the private ones. Needs compiler 0.28.0 or later.

# Type hints

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.topLevelTypeHints` | `codeLens` | Where to show the inferred type of a top-level definition that does not write its type: `codeLens` (in a lens above it), `inlayHint` (after its name, as for locals) or `off`. Hover still shows it when it is off. |
| `nanyx.inlayHints.localDefinitions` | on | Show the inferred type of each local `def` that does not write its type. |
| `nanyx.inlayHints.parameters` | on | Show the inferred type of each lambda parameter that does not write its type. |
| `nanyx.inlayHints.patternVariables` | on | Show the inferred type of each variable a pattern binds. |
| `nanyx.inlayHints.defaults` | off | Show what fills in the fields or parameters with [defaults](../tour/records#fields-with-defaults) that a record literal or a call leaves out, after it: `connect(url) timeout = 30`. Hover on a def or a type shows its defaults whether this is on or not. Needs compiler 0.70.0 or later. |
| `nanyx.inlayHints.parameterNames` | off | Name the parameter before each argument of a call that is a literal, a tag without a payload or `()`: `string.pad(s, width: 8, ' ')`. The name is the one the called definition's lambda gives the parameter. A definition written as arms, `{ \| ... }`, gives the name its arms use for the whole argument, when they agree on one. An argument that is a name, a parameter named by a single letter or made up for a shorthand lambda, the only argument of a definition of one parameter, the value a pipe passes, and an operator's operands get none. Needs a compiler newer than 0.70.0. |

Double-click an inlay hint to write its type into the file as an annotation: `def offset = 1` becomes `def offset: int = 1`, and `def apply = { f -> f(1) }` becomes `def apply = { f: ([c] int -> a) -> f(1) }`. What is written is source, whatever `nanyx.asciiTypes` says, so it type-checks to the same type. A pattern variable, or a name a destructuring `def (a, b) = ...` binds, can't be annotated, so its hint writes nothing; neither does a hint with `???` in it. Needs compiler 0.28.0 or later.

VS Code's own `editor.codeLens` and `editor.inlayHints.enabled` settings turn all lenses and inlay hints off. To change them, or any other editor setting, for Nanyx files only, put them under `"[nanyx]"`:

```json
{
  "[nanyx]": {
    "editor.inlayHints.enabled": "offUnlessPressed",
    "editor.formatOnSave": true
  }
}
```

# Formatting

**Format Document** formats a `.nyx` file with the [standard formatter](./formatter). **Format Selection** formats only the top-level definitions the selection touches, and leaves the rest of the file as it is. A file that does not parse is left as it is. To format every time you save, set `editor.formatOnSave` to `true`, as in the example above.

The lines that formatting would change are marked as you type, with a hint (three dots under the start of the first line) on each block of them, even while the file has type errors. Each has two quick fixes: **Format these lines** formats that block alone, and **Format the document** formats them all. A file that does not parse has no marks.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.formattingHints` | on | Mark the lines that `nanyx format` would change. |

# Refactorings

The refactorings change the code without changing what it does. Each one checks its result: where it can't keep the
program's meaning, it is shown in the menu disabled, with the reason, rather than offered. One that has to compile its
result to know is checked when you pick it, so moving the cursor stays fast; refused then, it changes nothing and shows
the reason as a message. What it writes is formatted
as `nanyx format` would format it. One that makes up a name, such as introducing a local, starts renaming the name
straight away, so you can type the one you want.

| Refactoring | Where | What it does |
|---|---|---|
| **Write the inferred type** | the name of a def or a lambda parameter that does not write its type | Writes the type the compiler inferred, as double-clicking its inlay hint does: `def add = { a, b -> a + b }` becomes `def add: [Add(a)] a, a -> a = { a, b -> a + b }`. |
| **Write the inferred type of this `_`** / **of every `_`** | a `_` in an annotation, or the name of a def whose annotation writes one | Replaces the `_` with what the compiler inferred it to be, or every `_` in the annotation: `def reduce: [Default(a)] list(a), _ -> a` becomes `def reduce: [Default(a)] list(a), (a, a -> a) -> a`. A type variable the annotation names keeps its name, and a new one takes the next free letter. |
| **Introduce local** | a selected expression | Makes it a def before the statement it is in, and uses the def in its place. A second offer replaces the same expression later in the block too, unless it calls something that requires a context or reads a cell, where each could give something different. |
| **Introduce function** | a selected expression, or a run of whole statements | Makes it a function, taking the locals it uses as parameters and giving back the ones the code after it uses, and calls it. One offer makes a top-level def after the one the selection is in, another a local function before the statement. |
| **Introduce type alias** | a selected type, in an annotation or a type definition | Makes it a `type` definition before the item it is in, inside the module block if the item is in one, and uses the alias in its place: `def keep: list(#some(int) \| #missing) -> int` becomes `type Extracted = list(#some(int) \| #missing)` and `def keep: Extracted -> int`. Its type variables are the alias's parameters, `type Extracted(a) = list(a)`. A second offer replaces every type written the same in the module, up to the names of their variables. The alias is exported where an exported def's signature uses it. It isn't offered for a type variable or a built-in type's name alone, a `_`, or a context in a list of contexts. |
| **Inline** | the name of a def, or a use of it | Puts the def's value, or a function's body, in place of every use and removes the def. **Inline this use** does it at one use. Arguments are bound by defs where putting them in would run them more or fewer times. |
| **Inline** a type alias | the name of a `type` alias, or a use of it | Puts the type it stands for in place of every use and removes the alias, its parameters replaced by each use's arguments: `Pair(int)`, for `type Pair(a) = (a, a)`, becomes `(int, int)`. **Inline this use** does it at one use. Refused for a `protected` or `private` type, which isn't an alias, and for an alias that names itself; an exported alias is inlined only a use at a time, since another module may use it. |
| **Convert to pipe** / **Convert to call** | the name of a call, or of a pipe | Writes `f(x, y)` as `x \f(y)`, and back. A chain converts as a whole: `list.filter(list.map(xs, f), g)` becomes `xs \map(f) \filter(g)`. |
| **Convert to table** / **Convert to list of records** | a list literal whose items are all records with named fields, or a [table literal](../tour/collections#table-literals) | Writes `[(name = "Alex", age = 22), (name = "Sam", age = 28)]` as a table, with its columns lined up, and back. Every record must name the same fields in the same order, and each value must be written on one line without a `\|`, as a cell is. A comment among the items is refused, as a table has no line for it. |
| **Convert to shorthand lambda** / **Convert to lambda with parameters** | a lambda | Writes `{ x -> x * 2 }` as `{ * 2 }` and `{ a, b -> a + b }` as `{ + }`, and back, as it does `{ .name }` and `{ \f }`, naming the parameters `x` and `y` and starting a rename. Offered where the body is one operator applied to the parameters in order, each used once. Refused where a parameter writes its type, which a shorthand can't. |
| **Convert to if** / **Convert to match** | the `match` or `if` keyword | Writes `match ready \| true -> a \| false -> b` as `if ready then a else b`, and a match whose arms are each a literal or a tag, then `_`, as an `if ... else if ...` chain comparing with `==`: `match n \| 1 -> "one" \| _ -> "many"` becomes `if n == 1 then "one" else "many"`. Back, an `if` chain comparing one value with literals or tags becomes a match on it, and any other `if` a match on `true` and `false`. Refused where an arm binds a variable or has a guard, which an `if` has no place for, where an `if` condition's `is` tests bind names for its `then` branch, which a match on `true` and `false` has no place for, where the conditions compare different values, and where a chain would evaluate a value other than a name more or fewer times. |
| **Convert to interpolated string** / **Convert to concatenation** | anywhere in a `++` chain of strings, or in an interpolated string (the smaller, where one is in the other) | Writes `"Hello, " ++ name ++ "! You are " ++ age \toString ++ "."` as `"Hello, {name}! You are {age}."`, and back. A `toString` call becomes a hole on its argument, as interpolation converts with `ToString`; back, a hole that isn't a string gets `\toString`. A string's escapes are kept. Where an operand is a [triple-quoted string](../tour/numbers-and-strings#triple-quoted-strings) or a string of several lines, the result is a `"""` string, across lines if its text is, with as many quotes as its text needs; back, a `"""` string's texts are written with escapes. Refused for a raw (single-quoted) string, which can't interpolate, and, for a `"""` result, a text that holds a `{`. Needs compiler 0.71.0 or later for triple-quoted strings. |
| **Implement** a context | the name of a `type` definition | Offers each context in scope that the type does not attach every member of, its member definitions being how a type gets a context. Picking one writes a stub for each missing member after the type's last attached definition: `def Point.compare: Point, Point -> #less \| #equal \| #greater = { a, b -> ??? }`. Fill in each `???`. A context the type attaches some of is offered first; one it attaches all of is shown disabled. A type with parameters is not offered. |
| **Make protected** / **Make private** | the name of a `type` definition whose type is structural | Writes `protected` or `private` before its shape, `type Email = protected string`, and adds `def Email.of: string -> Email`, which makes one from its shape and is exported if the type is, unless the module has an `Email.of` already. For an exported type, each place another file of the package gives a value of the shape where an `Email` is expected becomes a call to `Email.of`. Refused for a type whose shape is a type variable, for an exported type in a file in no package, whose users can't be found, and where another file reads the shape of a type made private. |
| **Move to** another module | the name of a top-level def or `type` in a package's file | Offers each other module of the package, as **Move `double` to `shapes`**. Picking one moves the def, with its doc comment and attributes, or the type with the definitions attached to it, to the end of that module's file. There it imports what it used of its old module and of its old module's imports. Each file that used it imports it from its new module, its old module too if it still uses it, and an import of the old module that selected it stops selecting it. Refused for a definition attached to a type of its module, which moves only with the type; where it uses a def its module doesn't export; where the other module has the name already; where its old module still uses it and it isn't exported; where a file uses it through an alias of its old module; and where the imports would make a cycle. |
| **Make named** / **Make positional** | a parameter of a def whose value is a lambda, in its signature or its lambda | Names the parameter in the signature, by the lambda's name for it, and passes it by name at every call: `def pad: string, int -> string = { s, width -> ... }` becomes `def pad: (string, width: int) -> string`, and `pad("x", 3)` becomes `pad("x", width = 3)`. Back, the parameter goes after the positional ones, in the signature, the lambda and each call. Every call in the package changes. Only the last positional parameter can be made named, since a signature lists positional parameters first. Refused for a def's only parameter, a def with no signature, a def passed as a value, whose type would change for whatever takes it, a parameter a pipe passes, as a pipe's value is positional, or a call passes as a trailing lambda, a named parameter with a default value, and an argument that would move past another where either calls a function that requires a context. |
| **Import** a name | a name that is not in scope, from the **Refactor...** menu | Offers each import its error's quick fixes offer, as **Import `Money` from `billing`** or **Add `import nanyx/math`**. |
| **Organize Imports** | anywhere (Shift+Alt+O) | Removes the imports nothing uses, and the names of a selection nothing uses, and writes the rest as one sorted import. |
| **Rename Symbol** | a name (F2) | Renames it and every use of it, in every file of the package and of the packages in the workspace that depend on it. |
| **Moving a file** | a `.nyx` file or a folder, moved in the explorer | Rewrites each import of a moved script by its path, `import "../shapes" as shapes`, in every `.nyx` file under the workspace folders, and the moved files' own imports by path, from their new folder, keeping `./` and `.nyx` where they were written. An import by module name needs nothing, so moving a file of a package within it changes no import. Refused, with a message, for a move onto a file that is there and two files moved to one place; the files are moved all the same. |
| **Expand Selection** / **Shrink Selection** | anywhere (Shift+Alt+Right, Shift+Alt+Left) | Grows the selection to the syntax around it, and back. |

A refactoring is refused, among other cases:

- where it would move code that runs only sometimes, such as a branch of an `if` or a match arm, to where it always runs;
- where the code uses `try` or `return`, whose meaning depends on the block they are in;
- where a name would refer to something else afterwards, because a new name hides another or is hidden by one;
- where the result would not compile.

Inlining also refuses a recursive def and a def that is a cell or reads one. Introduce function refuses statements
with a `use`, an import or a type definition, which the statements after them may need. Organize Imports leaves the
imports alone where there are comments among them, which it would lose.

# Info view

The info view follows the cursor and shows what the compiler knows there. It lives in VS Code's secondary side bar (the
side bar on the opposite side from the Explorer, where Chat is), under a **Nanyx** tab, so it stays beside the code
while editors open and close. **Nanyx: Show info view** (Ctrl+Shift+Enter, or Cmd+Shift+Enter on a Mac, in a `.nyx`
editor) opens the secondary side bar if it is closed, shows the view and moves the focus to it; click back in the
editor, or press Ctrl+1, to carry on typing. You can drag the **Nanyx** tab to the primary side bar or to the panel,
and VS Code remembers where you put it. The extension needs VS Code 1.106 or later.

It is organised by scope, innermost first, with a rule between one scope and the next: the cursor line's messages, if
it has any, the expression or type you selected or the one at the cursor, the definition the expression calls, each lambda around the cursor, each definition
around it (a local one as well as a top-level one), the `type`, `context`, `dimension` or `unit` declaration around it,
and the module. Each scope's heading names it by its code and links to it: the expression by its text,
`expression x + 1`, on one line and cut with `…` when it is long; a lambda by its parameters and line,
`lambda { message -> … } (line 4)`, or, for a shorthand lambda, as it is written, `lambda { * 2 } (line 4)`; a `for`
loop's body as the loop is written, `for words | word -> … (line 4)`; a `memory` block by the `Memory` it names,
`memory { context m -> … } (line 4)`, or `memory { … } (line 4)`; a definition by its name, `def greet`; a type's
declaration as it is declared, `context Iterable(c)`; the module by its name.
Click the heading's arrow to open or close a scope. The module starts closed, and so does every scope after the third,
not counting the messages, the expression or type, and the definition it calls, since the side bar is narrow. A `use` is part of the
scope it is in.

The view shows nothing twice. An item that repeats one a scope further down shows, the same text naming the same thing
at the same place, is left out, and the one further down is kept, where it has its context. With the cursor on a
definition's name, its signature shows once, in the definition's own scope, with its doc comment. The called
definition's scope is always shown whole, since it says what this call finds.

Types and contexts are named as the code at the cursor would name them, so a signature reads as you would write it:
inside `module Points`, which declares `Point`, it is `Point`, not `Points.Point`; elsewhere in the file it is `Point`
after `import Points` and `q.Point` after `import Points as q`. Where a type can be named more than one way, the view
uses the name with the fewest dots.

A signature too long for the view is laid out as the formatter lays out a definition's, at the view's width: the name
on its own line, then its type on the next, after `: `, broken where it is still too long: its parameters one per
line, its result's union one case per line, and its contexts on a line of their own
([Definitions](formatter#definitions)). It is laid out again when you resize the view. A line still too long for the
view, such as a long parameter's, wraps.

- **Messages**, only when the cursor's line has an error or warning: each one in full, as `nanyx run` prints it in a
  terminal, with more than the Problems panel shows. First its severity and code, such as `error NYX0201`, the code
  linking to its entry in the [errors reference](errors), and its headline, `Type mismatch`, linking to where it is
  reported. Under that, its notes, such as `= 'float' vs 'int'`, and the advice after `help:`; each other place that
  explains it, such as where a name was first defined, linked; and a button for each of its fixes, which makes the fix
  as its quick fix does. With no message on the line, the view starts at the expression, or the innermost scope.
- **The expression**, headed by its text, `expression x + 1`: its **Type**, the type of what you selected or clicked
  on, as hover writes it, as a definition has its signature. Select an expression to read its type: selecting `x + 1`
  in `def f = { x -> x + 1 }` shows `int`, with the spaces around the selection left out. A selection that is not a
  whole expression, such as `x +`, or that runs across two statements, shows nothing here. With nothing selected it is
  the innermost expression at the cursor, as hover finds it: on `x`, `int`. A name's doc comment shows under it.
- **The called definition**, below the expression when it is a function's name, or a call or pipe of one, from this
  file, another or the standard library. The expression's type has this call's types filled in; this scope shows the
  definition as declared. It is headed as the definition's own scope is, `def apply`, and links to its declaration.
  Its **Signature** is the generic one, `apply: a, (a -> b) -> b`, with its doc comment. **At this call** says what the
  call fills in each of its type variables, by the signature's names, `a = int` and `b = string`; a definition that
  isn't generic leaves it out. Its **Contexts** are those it requires, at the call's types, `Eq(int)`, each with where
  the call finds it, as the context flow says: a `use`, a signature, `attached`, `derived` or `built in`. A parameter
  or a pattern variable has no definition to show, and inside a definition, as at a recursive call, its own scope
  shows it.
- **The type**, in place of the expression when the cursor is on a type, or a type is selected. On a type's name, in an
  annotation, a signature or a type's definition, or on the name a declaration declares, the scope is headed as the
  type is declared, `type Point`, `context Iterable` or `dimension Distance`, with its **Definition** as hover writes it,
  linked to where it is declared, and its doc comment; a built-in type such as `int` shows what hover says of it. A
  selected type, such as `list(Point)` in an annotation, is headed by its text, `type list(Point)`, with its **Type** as
  the compiler reads it; the selection is chosen as an expression's is, so `list(` shows nothing. A type variable, such
  as `a` in `def twice: [Num(a)] a -> a`, is headed `type variable a`, links to its first use, and lists the
  **Contexts** the signature requires of it, `Num(a)`.
- **A lambda**: its type, with the contexts it carries, such as `[Log] int -> ()`; its parameters, locals and pattern
  variables, each with its type, nearest first; and each `use` in it, with the context it gives. A `memory` block is
  one too: its cells and other locals, and the `Memory` it names, `m: Memory`.
- **A definition**: its signature, with its doc comment; its parameters and locals; its contexts, each with where it comes from (its signature, inference, or a
  `use` in it); and, in the innermost definition, its **Context flow**: each context its signature writes or it was
  inferred to need, each `use` in it, and each instance the compiler builds for a call in it, from the definitions
  attached to the type (`attached Point.show`), derived from the type's parts (`derived`), or its own (`built in`), with
  the calls each one serves under it. A `use` that serves no call is marked `unused`.
- **A type's declaration**, with the cursor anywhere in a `type`, `context`, `dimension` or `unit` declaration: its
  **Definition** as hover writes it, with its doc comment; its **Parameters**, each with the contexts it is bounded by,
  and a context's associated types, marked `associated type`; and the definitions **Attached** to it, such as
  `Point.norm: Point -> int`, each with its type and linked, whether it is declared beside the type or elsewhere in the
  module.
- **The module**: its doc comment, the top-level definitions and imports in scope, the file's own first, its **Types**,
  each type and context it declares with its kind, `type`, `context`, `protected type` or `private type` say, and the
  contexts the runtime supplies (`Console`, `Env` and `FileSystem`, from the host's prelude).

A link to the docs site, such as a message's code, opens in VS Code's built-in Simple Browser, in a tab beside the
editor, so you can read what an error means without leaving it. A link to a place in a file opens there, and any other
link opens as VS Code opens links.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.infoView.openDocsIn` | `editor` | Where a link to the docs site opens: `editor` in a Simple Browser tab, or `browser` in the system browser. If the Simple Browser extension is disabled, `editor` opens it in the system browser too. Hover's links, and a Problems entry's code, are opened by VS Code itself, so they always open in the system browser. |

A [custom pattern](../language-guide/custom-patterns.md) is written as it was declared, `pattern string -> #Num(float) | _`,
marked `pattern`, among the names of the scope it is declared in, and its own scope is headed by its tags,
`pattern #Num`. Hover shows it the same way, on its declaration and on a tag a match arm uses, and the outline names it
by its tags.

While the view is visible and not pinned, it also highlights in the editor how contexts flow: with the cursor on a
`use`, or on a context in a definition's signature, the calls it serves are highlighted; with the cursor on a call,
the `use` or signature context it draws on is. Of a `use`, only the keyword and the context's name are
highlighted, `use Log` in `use Log(log = ...)`, however long the instance is.

It can also join them with lines. A line runs down the left margin from the first highlighted line to the last, and
from it a line runs across to each highlight. A highlight with only spaces before it is met halfway up its line;
one further along a line, such as a context in a signature, is underlined, so the line does not strike through the
text before it.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.infoView.contextLines` | `full` | `full` (**Full context lines**) draws the line down and a line across to each highlight. `stubs` (**Context line stubs**) draws the line down with a short tick at each highlighted line. `highlight-only` (**Highlight only**) draws no lines. |

The lines are drawn in the `nanyx.contextLine` theme colour, which you can change under
`workbench.colorCustomizations`. VS Code has no API for drawing in the editor, so the extension draws them with
decorations and CSS, as extensions that draw indent guides do. They do not follow a wrapped or folded line.

Under each item that has one comes its [doc comment](../tour/comments#doc-comments), as hover shows it: a name's own, a
field's or a tag's as its type's definition gives it, an import's module's, a context's own, or, for a context a `use` gives, that of the definition the `use` names if it has one. A doc comment of
more than one paragraph shows its first; click it to show the rest, and again to cut it back. Its links go where the
names they name are declared.

The code it shows, in the headings and the items, is highlighted as the editor highlights it: with the extension's
grammar and the token colours of the current colour theme, with your `editor.tokenColorCustomizations` on top, in the
editor's font. It follows the theme when you change it. Messages are prose and are not highlighted.

Only the names in the code are links, and they look like the rest of the code until you hover over them. Click one to go
to it: a definition's, local's or parameter's name to where it is declared, a definition's name in its signature to the
definition, a context's name to the `use` or signature that gives it, a call in the context flow to the call, and the
name of a type or context with a definition, wherever the code writes it, to that definition (`Point` in
`#some(Point)`). A type with no name to follow, such as `int -> string`, has no link. **Pin**
keeps the view on the cursor's current position, and the selection there, while you move around and edit elsewhere;
**Unpin** follows the cursor again. The pinned position and selection move with your edits, as the text they are on
does: a line added above them, or text typed before them on their line, leaves the view on the same expression. Text
typed at the end of the selection goes after it. Deleting the text the position is on unpins the view; deleting the
text at either end of the selection leaves the view on the position alone. After an edit, the view catches up when the compiler has checked the new text, without the cursor moving. While
the file does not parse, the view shows what the compiler knew the last time it did. It needs a compiler
newer than 0.23.0.

# Library

The **Library** view, under the info view in the **Nanyx** tab, lists the standard library's public modules, the ones a
program imports, `nanyx/prelude` first, each with the first line of its doc comment. Open a module to see what it
exports, what it re-exports included (`nanyx/collections` lists `Stack`, `Queue`, `Trie` and the rest), grouped into
functions, values, types and contexts, and then the definitions attached to each type under the type's name
(`string.trim` under `string`). Each export shows its signature, a [nominal](../language-guide/nominal-and-protected-types)
type or context marked `protected ·` or `private ·` before it, since a private type's definition leaves its shape out;
hover over it for its doc comment and the import it needs.

After the standard library come the packages the active `.nyx` file can use, each with its version and its public
modules, which open as the library's do. First are the packages its build depends on: a package's dependencies, at the
versions its lockfile locks, or the packages a script's `::install` lines name. Then come the libraries the compiler
ships that the build doesn't depend on, marked **shipped**, such as `nanyx.fs`, which any package can add to its
dependencies and any script can install. Only a build's direct dependencies are listed, since those are the ones its
files can import. With no `.nyx` file open, or one in no package, only the shipped libraries are listed. The list
follows the active file, and is read again when a manifest is saved. Listing packages needs compiler 0.66.0 or
later.

Click an export to open its declaration in its source, as go to definition does: a re-exported name's is in the file of
the module that declares it, such as `nanyx/stack.nyx`, and a package's is in the package's own file. The **+** button
beside an export that needs an import adds it to the active `.nyx` file, where the quick fix for a missing import would put it. It adds nothing if the
file imports the module already, and nothing while the file does not parse. It needs a compiler newer than 0.28.0, and
0.66.0 or later to list the public modules and what they re-export.

## Searching the library

**Nanyx: Search library by type**, or the search button at the top of the **Library** view, searches the standard
library as you type, and the packages the build of the Nanyx file last active depends on, path dependencies and the
libraries the compiler ships among them. Type a name (`trim`), a type written as a def's annotation is (`bool -> string`), or both, with
a colon between them (`trim: string -> string`). A type finds the functions whose types can be made equal to it: its
variables stand for any type, a function's inputs may come in any order, and a definition attached to a type takes
that type as its first input. `bool -> string` finds `bool.toString` first, then `ToString(a).toString`. Each match
shows its signature, the import it needs and the contexts it still needs at the types it matched, such as
`needs ToString(a)`. A context the matched type has an instance of is not needed, whether the instance is the
compiler's own, made of definitions attached to the type, or derived from its parts as the compiler derives one:
`list(int) -> string` finds `ToString(a).toString` needing nothing. The best matches come first. Choose one to insert its name at the cursor and add its import to
the file, a dependency's import included. With no `.nyx` file open, it opens the match's declaration instead.
`nanyx search` gives the same results on the command line, for the standard library. It needs a compiler newer than 0.28.0.

# Running a file

The run button at the top right of a `.nyx` editor, or **Nanyx: Run the current file** from the command palette, saves the file and runs it with [`nanyx run`](./command-line#nanyx-run). The program runs in a terminal of its own in the panel, so it can read what you type, and Ctrl+C stops it. Running the file again uses the same terminal.

The program's working directory is the workspace folder the file is in, or the file's own folder when it is in none. The file runs as a script, even when it is part of a package. In [development mode](#working-on-the-compiler), it runs with `--timings`, so the terminal also shows how long each module took to check.

## Running a package

A `.nyx` file in a package, one with a `.nyxp` manifest in its folder or a folder above it, also has a **Run the current package** button, beside the run button. It, or **Nanyx: Run the current package** from the command palette, saves the package's open files and runs the package of the nearest manifest above the file, as `nanyx run` does given the package's folder, so its program runs whichever of its files is open. The program runs in the package's folder, in a terminal of its own, with its [`dbg` values](#dbg-values) in the editor, as a file's run does.

Neither command has a keyboard shortcut. To give one a shortcut, look for it in **Keyboard Shortcuts**.

## Running from an entry point

Above a def marked `@entry` are two links, **Run** and **Debug**. So there are above the first def in a file that is
marked as [the program's host names its parts](./hosts#naming-its-entry-points), as `@model`, `@update` and `@view` are
under the browser host. **Run** runs the program: in a
package, the package, as **Run the current package** does, and otherwise the file, as the run button does. **Debug**
debugs the same program with the [debugger](#debugging), in the package's folder for a package. A script whose
statements are its entry point has no `@entry` to put them above, so it is run with the run button, and debugged with F5.
VS Code's `editor.codeLens` setting hides them, as it hides the other lenses.

## dbg values

A run started from the editor shows what each [`dbg`](../stdlib/console#dbg) gave at the end of the `dbg`'s line, in
faint text, rather than in the terminal, which keeps only what the program prints: `⦚ 84`, or, for a `dbg` reached
several times, how many times and the last value, `⦚ ×3, last #shipped`. The `nanyx.live.dbgMarker` setting changes the
`⦚` that starts each one. A value longer than a line is cut short there.
Hovering the `dbg` shows the value whole, or each value in the order they came, numbered, the first 200 of them, and
**Nanyx: Show dbg values**, on the `dbg`'s line, lists every one, to copy one. A place keeps its latest 1000 values,
and counts them all, so a `dbg` in a loop reached a million times says `⦚ ×1000000` and lists the last 1000. The
values come as the program runs: the run is given [`nanyx run --dbg-to`](./command-line#nanyx-run) a file of its own,
which the extension reads as it grows and deletes once the run ends.

The values of a file stay until the next run that reaches one of its `dbg`s, which replaces them, or until the file is
closed. Once the file is edited they fade, and each stays on its `dbg`'s line as lines above it are added or taken
away: the language server matches each `dbg` of the file as it was when the run gave its values with the one it is
now, by the definition it is in and its text, so a `dbg` that is deleted loses its value. A value a live run showed
that no `dbg` gave (see [Live mode](#live-mode)) moves to the nearest line with the text its line had, and is lost when
there is none. While the file doesn't parse, the values stay where they were.

A test run from the [Testing](#testing) view shows its tests' `dbg` values the same way, from `nanyx test`'s `dbg`
lists, and what the tests printed, `dbg`s too, is still in **Test Results**. A `nanyx run` in a terminal of your own
writes each `dbg` to standard error, as always.

## Live mode

Live mode re-runs a program, and its tests, every time you save, like a notebook: its [`dbg` values](#dbg-values)
update in the editor as each run writes them. It runs a script, or a package's program, as a VS Code task,
**Nanyx live: <name>**, that runs [`nanyx run --watch`](./command-line#nanyx-run): one `nanyx` that stays up and runs the
program again, in the same warm process, each time a `.nyx` file of the script's directory or of the package, or its
manifest, changes, so a save is not kept waiting while a new process starts. It needs compiler 0.72.0 or later, the
first with `--watch`. What it prints is in the task's terminal,
each run marked off by a line that says what started it and, once it ends, how it ended and how long it took. The
terminal is brought to the front when you start live mode, not on every save; the Live mode view's **Show live mode's
terminal** button (and the command of that name) brings it forward any time. A live run is also
[`--files-in-memory`](./command-line#nanyx-run): it reads the real files, and keeps what it writes, appends, makes and
deletes in memory, so a save never changes a file on disk, and each run starts again from the real files. It is given
no input, so `readLine` sees the end of input at once. Needs compiler 0.72.0 or later. A run after the first is given
what the last run read, the clock and HTTP responses among it, as `nanyx run --watch` gives it, going on live where the
changed code reads something else, and the terminal says what that replay cost.

Live mode never starts by itself, and has two switches for each script or package, each started and stopped on its
own:

- **Live run** re-runs the program, its `@entry` or the script, on every save, in its task **Nanyx live: <name>**.
  **Nanyx: Start live run** and **Nanyx: Stop live run** switch it for the active file's script or package.
- **Live tests** re-runs the tests a save reaches, in their task **Nanyx live tests: <name>** (below).
  **Nanyx: Start live tests** and **Nanyx: Stop live tests** switch them, as does the Testing view's continuous run,
  which is the same switch ([Running continuously](#running-continuously)).

So in a file with both an `@entry` and tests, **Nanyx: Start live tests** starts only the tests, and **Nanyx: Start live
run** only the program. **Nanyx: Start live mode** starts both, each where there is something to run: on a file with
tests and no entry point, such as a library's module or a package's test file, it starts the tests alone and brings
their terminal to the front. A switch that is on already has its task's terminal brought to the front instead of
starting another. Live mode's tasks are in VS Code's own list of running tasks, so **Tasks: Terminate Task**, or the
trash button of a task's terminal, stops one, which turns off that task's switch alone, and says so. **Nanyx: Stop live
mode** turns both switches off for every script and package, stops every live task, and says what it stopped. The
extension remembers each switch for the workspace, and starts their tasks again when the workspace opens; one switch
an older extension remembered for live mode becomes both. A live run of a program that needs more than `Console`, `Async` and `FileSystem`, such as
`Http` or `Env`, uses those for real, as in a terminal; its files are still in memory.

The **Live mode** view in the Nanyx sidebar, beside the Info view and the Library, shows the active file's script or
package: whether live run is on, the contexts its entry point needs, that its files are in memory and its input
empty, what it shows, and what it runs for real; and whether live tests are on, with how many tests there are and how
their last live run went. Each switch's row has its own Start or Stop button, and the buttons at the top of the view
start or stop both. A file of a package that marks no entry point shows the package once one that does
has been opened. A program made of parts in several files shows the contexts of those in the file you opened.

A live run shows what each `dbg` writes, or, once switched, every value the program's own code binds or gives: each
`def` that isn't a function, at the `def`, and each statement whose value isn't `()`, a block's last among them, as
`= 84` at the end of its line, or `= ×3, last 84`, beside its `dbg`s' `⦚` values. The view's **Shows** line, and
**Nanyx: Toggle showing every value**, switch it, which sets `nanyx.live.show`, and start the program's task again. A value of
a type no `dbg` could write is shown by its type, `<value of MArray(int)>`, and a sequence always is,
`<sequence of int>`, so that showing it never runs it. It is
[`nanyx run --show-values`](./command-line#nanyx-run), and shows only the values of the script or the package's own
files, not of the library's. Once such a run ends, the functions of those files it never entered are faded, as a
[replayed trace](#traces) fades them, until live mode stops or a run shows only `dbg`s; this needs compiler 0.66.0 or
later.

The values, a live run's, a test's or a [replayed trace](#traces)'s, are drawn in the `nanyx.valueForeground` and`nanyx.valueBackground` theme colours, an inlay hint's unless your theme sets them, so that they stand apart from comments; change them under `workbench.colorCustomizations`. Values from before an edit to the file are faded.

A save while a run is still going stops it and starts another. A program that never ends runs until the next save, or
until you stop its task.

Live tests re-run [tests](../tour/testing) on a save, in a task of their own,
**Nanyx live tests: <name>**, that runs [`nanyx test --watch --impacted`](./command-line#coverage) on the whole script
or package. Each save re-runs every test of it that the change reaches, wherever the test is written: a test that ran
a function you changed, or that ran in a file where you changed something else, such as a type or an import, and any
new test. The tests the change doesn't reach don't run, and keep their results. The tests run as the
[Testing](#testing) view runs them, so their results update there and each test's `dbg` values show in the editor,
with their [coverage](#coverage) marks, and the task's terminal shows each test's outcome. The task starts when you
start live tests, or live mode, on a file of a script or package with tests, or turn the Testing view's continuous run
on. With `nanyx.testing.coverage` off, or a
compiler older than 0.79.0, nothing tells what a change reaches, so the task is the saved file's, **Nanyx live tests: <file>**, and runs the tests
written in that file alone. Tests are
safe to re-run by themselves, so they do while live tests are on for the script or package: every test
runs with a `Console` whose output is kept and whose input is empty, a seeded `Random` and `Async`, and a live run keeps
a `@test(#io)` test's files in memory over the real ones ([`nanyx test --files-in-memory`](./command-line#nanyx-test)),
so it reads the real files and writes none, while its `Env` is only read. The view says how many tests the script or
package has, how the last live run of them went, and that its `#io` tests' files are in memory. A save while they are still running
stops the run and starts another, and a test that runs longer than `nanyx.live.timeLimit` seconds is stopped and fails.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.live.timeLimit` | 10 | How many seconds each test may run, in live mode's task for tests, before it is stopped and fails (`nanyx test --timeout`). |
| `nanyx.live.show` | `dbg` | What a live run shows in the editor: `dbg`, what each `dbg` writes, or `every`, every value its code binds or gives as well. |
| `nanyx.live.dbgMarker` | `⦚` | What starts each `dbg`'s value at the end of its line, as in `⦚ 84`. A shown value starts with `=` whatever this is. |

# Debugging

The extension adds a `nanyx` debug type, run by the [debugger](./debugger), `nanyx run --debug`, which the extension
starts with the `nanyx` it [found](#finding-the-compiler). Press F5 in a `.nyx` editor, or choose **Debug** from the run
button at the top right of the editor, or **Nanyx: Debug the current file** from the command palette, and the active
file is debugged with no `launch.json`. Breakpoints are set in the gutter of a `.nyx` file. The Run and Debug view then
steps the program, shows its stack and a frame's variables, and stops where it crashes. Where it stopped, the Debug
Console and the Watch view evaluate an expression, and hovering over a local shows its value
([Evaluating at a breakpoint](./debugger#evaluating-at-a-breakpoint)).

The program runs in a terminal of its own in the panel, so it reads what you type there and writes there, as a run
does. The debugger listens on a port of 127.0.0.1 that the system chooses (`nanyx run --debug --dap-port 0`), and the
session connects to it. With `"console": "debugConsole"`, what the program writes is in the Debug Console instead, and
its input is empty. Where there is no terminal to run it in, as in VS Code for the web, it runs that way, and the Debug
Console says so. If the debugger doesn't start, because the program doesn't compile, say, a notification gives the
compiler's first error, and its **Show Output** button shows the terminal, with all it wrote. A served
program, such as one under the HTTP host, is served under the debugger, its address in its terminal, until you stop the
session: each request is a thread in the Call Stack view, named by its method and path, answered one at a time
([A served program](./debugger#a-served-program)).

A `launch.json` configuration of type `nanyx` names what to debug. Its snippets, **Nanyx: Debug the current file** and
**Nanyx: Debug a package**, write one:

```json
{
  "type": "nanyx",
  "request": "launch",
  "name": "Debug the package",
  "program": "${workspaceFolder}",
  "args": ["--verbose"],
  "stopOnEntry": false
}
```

| Attribute | What it does |
|-----------|--------------|
| `program` | The script, or a package's directory, to debug. Without it, the active file. |
| `args` | The program's command-line arguments. |
| `stopOnEntry` | Stops the program at its first statement. |
| `console` | Where the program reads and writes: `integratedTerminal`, a terminal of its own, which is the default, or `debugConsole`, the Debug Console, with no input. |
| `cwd` | The directory the program runs in. Without it, the script's directory, or the package's. |
| `record` | Records the run to this file, as [`nanyx run --record`](./recording) does: everything the program reads, in full. Needs compiler 0.56.0 or later. |
| `replay` | Replays the recording in this file, made by `nanyx run --record` of the same program: the session reads what the recorded run read, and the toolbar's **Step Back** and **Reverse** buttons step and continue backwards ([Stepping backwards](./debugger#stepping-backwards)). Needs compiler 0.56.0 or later, and 0.58.0 or later to step backwards. |
| `step` | Debugs the recorded step of a browser app's timeline in this file, which **Debug this update** writes: its update runs once, on the model before the step and its message, as `nanyx run --debug --step` runs it, and can step backwards ([A browser app's update](./debugger#a-browser-apps-update)). `program` is the app's package. Needs compiler 0.74.0 or later. |

How breakpoints move to a line with a statement, how stepping goes, and which locals a frame further out shows are on
the [Debugger](./debugger) page.

## A browser app's timeline

A browser app that `nanyx run` serves, or live mode's task, keeps a timeline of each message `update` was given and the
model after it ([The timeline](./hosts#the-timeline)). The **Timeline** view, in the Run and Debug sidebar,
shows it while the app's page is open in a browser: a slider with a mark for each step, and the list of messages, after the
start. The **Timeline model** view below it shows the selected step's model as a tree, expanding as the debugger's
Variables view does, with each part that differs from the step before's marked, a part the step before didn't have marked
as added, and a value whose parts changed marked with a dot. A list of more than 100 elements is shown 100 at a time.

While the app runs, the view follows it, its newest step selected. Choosing a step, by dragging the slider or clicking a
message, pauses the app and shows that step's view in the page at once, with nothing run again; while it is paused, what
you click in the page goes nowhere. **Pause** pauses it at its newest step, **Resume** carries on from where it was, and
**Resume from here** carries on from the selected step, dropping the steps after it.

**Debug this update**, a button of the view and the command **Nanyx: Debug this update**, runs the selected step's
`update` under the debugger, given the model before the step and its message, with breakpoints, stepping and stepping
backwards, its effects answered from what the step recorded ([A browser app's update](./debugger#a-browser-apps-update)).
It asks the page for the step, writes it to a file, and starts a `nanyx` debug session with `"step"` naming it, for the
app live mode serves, or else the active file's package. The first step, the start, has no update to debug. It needs
compiler 0.74.0 or later.

When `nanyx run` builds the app again, the page reloads keeping the app's model, or making it again from the timeline's
messages where its type changed so that it no longer reads ([Reloading an app](./hosts#reloading-an-app)).
**Replay from start**, a button of the view and the command **Nanyx: Replay from start**, reloads the page making the
model again from the messages even when its type is unchanged: after fixing a bug in `update`, the model kept is still
the one the bug made. The timeline starts again from the replayed messages.

**Save**, a button of the view and the command **Nanyx: Save the app's timeline**, saves the timeline to a
`.nyxtimeline` file you choose, which `nanyx run --replay <file>` opens again, paused at its last step
([Saving a timeline](./hosts#saving-a-timeline)). Needs extension 0.9.75 or later.

The editor can't reach the page, so it reaches the timeline through the server: `nanyx run` relays the view's commands
to the page and the page's answers back. The view asks the address in `nanyx.timeline.address`, or, with that empty, the
address live mode's task serves the app at, or else `http://localhost:3000/`, the browser host's. **Nanyx: Set the
address of the Timeline's app** sets it, as for an app whose manifest gives another port. It needs compiler 0.74.0 or
later.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.timeline.address` | empty | The address `nanyx run` serves the app at whose timeline the Timeline view shows. Empty, it is the one live mode's task serves at, or else `http://localhost:3000/`. |

# Testing

The **Testing** view lists the [tests](../tour/testing) of each package in the workspace, and of each `.nyx`
file open outside one, as [`nanyx test --list`](./command-line#nanyx-test) lists them: the package, or the file, then
its modules, then each module's tests in the order they are written. The language server lists them, from a check of
the package's test build in its own process, which reuses the modules it has checked already, so no process is started
and listing again after a save checks only what changed; a file open outside a package is listed from its last
compile. A package in a hidden directory, such as a worktree under `.claude` or `.git`, or in `node_modules`, isn't
listed, nor is one that `files.exclude` hides. When a `.nyx` or `.nyxp` file is saved, made or deleted, only the
package it is in, or the file, is listed again; the whole list is made again when the compiler changes and from the
view's refresh button. Two packages are listed at once, and a newer listing cancels those still running. A test marked
`@test(#io)` has the tag `io`, and one
marked `@test(#crashes)` the tag `crashes`, so `@io` or `@crashes` in the view's filter shows only those.

A test marked [`@test(#cases(rows))`](../tour/testing#tests-from-a-table) has a child for each row, labelled with
its number, `[2]`, with the row's values beside it, `(input = 21, expected = 42)`. Running or debugging the test runs
every row; running a row runs it alone. A row that fails says its values above the `assert`'s message.

A package whose tests can't be listed, as when its manifest names a host or a linter at a version this compiler
doesn't ship (`NYX0029`) or a host by its old name (`NYX0054`), is still shown, marked errored: its first error is
beside its name, and every error, each with its place, is in the item's message. Clicking it opens the manifest at the
first error, which the editor marks there as it does any error in an open manifest. A package that lists with no
tests isn't shown.

A test, a module or a package runs from its play button in the view, and a test from the **Run test** link above it
in the editor. Each runs `nanyx test --format json`, with `--test` or `--module` for less than a package, and shows
each test's result as it finishes. A test that fails is marked where it failed, at the `assert` or the `crash` and the
column it is at, with the message, and the stack in the failure's **Call Stack**. A failed `assert(a == b)` shows what was
expected beside what came back as a diff in the peek, from the failure's `expected` and `actual` (needs compiler 0.73.0
or later; with an older one, the message alone). One that ran too long, finished when
it was meant to crash, or crashed with another message says that. What a test printed is in the **Test Results**
panel, under the test, and the run's seed is at the top, for `nanyx test --seed`. When the tests can't be built, every
test the run would have run is marked errored, with the build's errors. Stopping the run stops `nanyx test`. A run is
sent to the [compile server](./command-line#the-compile-server), which keeps the compiler warm between runs, as a
`nanyx test` in a terminal is: the first run starts it, and the runs after it are quicker. Set `NANYX_SERVER` to `0` in
VS Code's environment to run each in a process of its own.

## Running continuously

The view's **Turn on continuous run** button, the eye beside the play button, on the whole view, a package, a module,
a file's test or a single test, keeps the tests running: once at the start, and then on every save of a file of
their script or package. It is the same switch as live mode's live tests ([Live mode](#live-mode)): turning the eye
on turns live tests on, starting their task, **Nanyx live tests: <name>**, which runs
[`nanyx test --watch --impacted`](./command-line#coverage) on the whole script or package, or using it if it is
running already; and turning the eye off turns live tests off. Turning live tests off another way, with **Nanyx: Stop
live tests**, **Nanyx: Stop live mode** or by stopping the task, ends the continuous run. Each save runs the tests the
change reaches, its results show in the view, and [coverage](#coverage) marks in the editor, as for any run. When a
save leaves the tests unable to build, no change can be told, so every test the run reports is marked errored, with
the build's errors.

**Nanyx: Start live tests**, and **Nanyx: Start live mode** where there are tests, turn the eye on for the script's or
package's tests, as clicking it does, through a command of VS Code's own that isn't part of its published API
(`testing.startContinuousRunFromExtension`); **Nanyx: Stop live tests** turns it off. Where VS Code has no such command,
or doesn't start the continuous run within a few seconds, live tests start all the same, and the eye stays off; the
results show in the view either way.

A continuous run on less than the package, such as one test or one module, reports only the tests it was turned on
for, those under it as the view lists them when the run starts, a test added since included. The task still runs every test the change reaches, so the coverage marks of the others are kept up to date, but
their results in the view stay as they were. The Run profile and **Run with Coverage** can each run continuously;
Debug can't. With `nanyx.testing.coverage` off, or a compiler older than 0.79.0, which can't tell what a change
reaches, each save runs every test of the script or package.

## Coverage

A run of tests from the Testing view, or from live mode, records which lines each test runs
([`nanyx test --coverage`](./command-line#coverage)), and marks each line in the gutter:

- a **green** bar beside a line that only passing tests ran;
- a **red** bar beside a line that a failing test ran;
- a **grey** bar beside a line that can run and that no test ran;
- a red **cross** at the line where a test failed, at its `assert` or its crash, or, for one that ran too long, at the
  last line it ran. Hovering on the cross shows the test and its failure.

A line with nothing to run, such as a comment or a type, has no mark. A line is marked by the innermost places on it a
test may run: the arm of a `match` on it, not the `match` around it. The marks show what each test's latest run that
recorded coverage ran, so after a run of one test, the other tests' marks stay as they were. While you edit a file, its marks are stale: they show what the tests ran before the edit, so they're drawn
hatched, striped across, and move with the text, a line you replace losing its mark. Hovering a line with a hatched
mark says so. They're drawn afresh when the next run reports the file, as live tests' run does on save. VS Code shows
a mark's hover over the line's text, not over the gutter. A run gives every test's last coverage, as the project keeps it, moved with its code, so a test that
didn't run again keeps its marks where its code is now (needs compiler 0.79.0 or later; with an older one, only the
tests that ran since a file's code changed mark it). **Nanyx: Show or hide test coverage** shows or hides the marks.

**Run with Coverage**, the Testing view's coverage button, runs the tests as the play button does and fills VS Code's own
coverage view too: the **Test Coverage** view, with how much of each file the tests ran, and coverage in the editor,
where VS Code marks each place a test ran, or, filtered by a test, the places that test ran. VS Code's coverage knows
only whether a place ran, not whether the test that ran it passed, which is why the extension draws marks of its own.

Recording costs a test run little: 2 to 4% more code, and no time that can be measured on the examples' tests
([Test coverage](../deep-dives/test-coverage#what-it-costs)). `nanyx.testing.coverage` turns it off for the play
button and live mode. Needs compiler 0.79.0 or later; with an older one, tests run as before, without marks.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.testing.coverage` | on | Record which lines each test runs, when tests run from the Testing view or in live mode, and mark them. Live mode then re-runs, on each save, the tests of the whole script or package that the change reaches; off, it re-runs the saved file's own tests. **Run with Coverage** records it whatever this says. |

## Traces

The **Traces** view, in the Nanyx sidebar, lists the traces each project in the workspace keeps of its functions'
calls, as [`nanyx traces list`](./command-line#nanyx-traces) lists them: each function, then its traces, newest first,
each by what made it, a test's run or a request, and when. A project is a package, or a script's directory, at any depth
of the workspace's folders, but not in a hidden directory or `node_modules`, as for the [Testing](#testing) view; with
more than one, each function says which project's it is. Each test that runs keeps one, and so does each request a
program `nanyx run` serves answers, so the view fills as you run your tests and use your server; it is listed again as
traces are made and deleted, and by its refresh button.

Click a trace to pick it: it is replayed through the code as it is now (`nanyx traces replay`), with what the traced
call read answered from the trace, and every value its code binds is shown at the end of its line, as live mode's
"every value" shows them. While it is picked, it is replayed again each time a file of its project is saved, so an
edit's effect on that call shows as you save. A replay that reaches a call the trace doesn't have, such as reading a
file the traced call didn't, stops there, and its line is marked **not in the trace**, with the call; the values up to
there are shown. A request's trace is replayed the same way, the request answered by the handler as it is now, and
what the replay printed, with a request's response, is in the **Nanyx traces** output. The view's stop button unpicks
the trace, clearing its values, its **not in the trace** mark and its fading. A trace's pin button keeps it whatever newer ones come, and its unpin button lets it go. Needs compiler
0.58.0 or later, and a request's trace compiler 0.66.0 or later.

Every function of the project's own files that the replay never entered is faded, as the editor fades unused code, so
the code the request or test went through stands out: a handler's branch that passes a lambda nobody called, a helper
it didn't reach, the tests a request's replay never runs. A def fades from the start of its line, and a lambda from
where it is written; one inside a function that faded fades with it. It is what the replay entered, not what showed a
value, so a function that only printed, and showed none, isn't faded. The fading is of the code itself, where values
from before an edit fade only their text at the end of the line; a file's fading goes once you edit it, and comes back
at the next replay, on save. Unpicking the trace stops it. Needs compiler 0.66.0 or later.

# Commands

| Command | What it does |
|---------|--------------|
| **Nanyx: Run the current file** | Saves the file and runs it in a terminal. See [Running a file](#running-a-file). |
| **Nanyx: Run the current package** | Saves the package's open files and runs the package of the active file in a terminal. See [Running a package](#running-a-package). |
| **Nanyx: Debug the current file** | Debugs the active file with the debugger. See [Debugging](#debugging). |
| **Nanyx: Debug this update** | Runs the update of the step selected in the Timeline view under the debugger. See [A browser app's timeline](#a-browser-apps-timeline). |
| **Nanyx: Save the app's timeline** | Saves the timeline of the browser app the Timeline view shows to a file, which `nanyx run --replay` opens. See [A browser app's timeline](#a-browser-apps-timeline). |
| **Nanyx: Set the address of the Timeline's app** | Sets the address of the browser app whose timeline the Timeline view shows, `nanyx.timeline.address`. See [A browser app's timeline](#a-browser-apps-timeline). |
| **Nanyx: Show dbg values** | Lists every value the `dbg` on the cursor's line gave in the last run, in order, or else the value shown there, and copies the one you choose. See [dbg values](#dbg-values). |
| **Nanyx: Start live run** | Starts live run for the active file's script or package: its program re-runs on every save. See [Live mode](#live-mode). |
| **Nanyx: Stop live run** | Stops live run for the active file's script or package. See [Live mode](#live-mode). |
| **Nanyx: Start live tests** | Starts live tests for the active file's script or package: the tests a save reaches re-run, in the Testing view. See [Live mode](#live-mode). |
| **Nanyx: Stop live tests** | Stops live tests for the active file's script or package, and the Testing view's continuous run of them. See [Live mode](#live-mode). |
| **Nanyx: Start live mode** | Starts both live run and live tests for the active file's script or package, each where there is something to run, or brings a running task's terminal to the front. See [Live mode](#live-mode). |
| **Nanyx: Stop live mode** | Stops every live task, and both switches of live mode for every script and package. See [Live mode](#live-mode). |
| **Nanyx: Show live mode's terminal** | Brings the terminal of the active file's live task to the front. See [Live mode](#live-mode). |
| **Nanyx: Toggle showing every value** | Switches a live run between showing its `dbg`s' values and every value, `nanyx.live.show`. See [Live mode](#live-mode). |
| **Nanyx: Show or hide test coverage** | Shows or hides the marks beside each line of which tests ran it. See [Coverage](#coverage). |
| **Nanyx: Show info view** | Shows and focuses the view that shows what the compiler knows at the cursor. See [Info view](#info-view). |
| **Nanyx: Refresh traces** | Lists the workspace's traces again. See [Traces](#traces). |
| **Nanyx: Stop replaying the trace** | Unpicks the trace the Traces view replays at each save, and clears what its replay shows. See [Traces](#traces). |
| **Nanyx: Search library by type** | Searches the standard library by name or type, and inserts the match you choose with its import. See [Searching the library](#searching-the-library). |
| **Nanyx: Download the compiler** | Looks for the newest compiler release straight away and downloads it. |
| **Nanyx: Restart the language server** | Stops the server and starts it again. |

# Working on the compiler

To try a change to the compiler in the editor, set `nanyx.path` to your build, such as `compiler/Nanyx.Compiler.Cli/bin/Debug/net10.0/nanyx.exe`, and turn on `nanyx.developmentMode`.

| Setting | Default | What it does |
|---------|---------|--------------|
| `nanyx.developmentMode` | off | Runs the server from a copy of the build `nanyx.path` points at, so `dotnet build` can overwrite the build while the server runs, and restarts the server with a fresh copy whenever the build changes. Also starts the server with `--timings`, so the output channel shows how long each module took to check in each compile, not only how long the compile took, and runs a file with `nanyx run --timings`, so the run terminal shows the same tree. Needs `nanyx.path`. |

# Releases and what changed

The extension is released apart from the compiler: merging a change to the version in `editors/vscode/package.json` publishes it to the Visual Studio Marketplace and Open VSX, and tags it `extension/<version>` on GitHub. What changed in each release is listed in the extension's **Changelog** tab, in VS Code and in the Marketplace, and in its GitHub release's notes. Both are written when the extension is built, from the pull requests that changed the extension's directory, `editors/vscode/` (`extension/` before it moved), between one `extension/` tag and the next, one line each with a link, so nothing is kept by hand.

Most of what the editor shows, its errors, hovers, completions and formatting, comes from the `nanyx` compiler the extension runs, not from the extension, so each release's notes end with a link to the [compiler's changelog](../meta/changelog).

# Troubleshooting

The **Nanyx** output channel logs how the extension found or downloaded the compiler, the server's start-up, how long each compile of a file took, and any errors.

- **"nanyx.path is set to ..., but no file exists there"**: fix the path, or clear the setting to go back to `PATH` and the downloaded compiler.
- **"Could not reach github.com to download the Nanyx compiler"**: you are offline, or a proxy is in the way. Connect and run **Nanyx: Download the compiler**, or install the compiler yourself.
- **"No compiler release was found at ..."**: there is no release for that version. Set `nanyx.compilerVersion` to one that exists, `nanyx.downloadUrl` to where it is, or `nanyx.path` to a compiler you have.
- **No errors appear**: check the output channel, then run **Nanyx: Restart the language server**.
- **A setting has no effect**: some settings need a newer compiler than the one you have. Update it with **Nanyx: Download the compiler**.
