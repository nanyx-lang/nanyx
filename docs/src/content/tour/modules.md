---
title: "Modules and imports"
description: "Organizing code with modules and import patterns"
order: 19
---

Modules in Nanyx help organize code into logical units. They provide namespaces for definitions and are the primary unit of encapsulation, controlling visibility.

The common case is that there is a 1:1 relationship between files and modules, but Nanyx also supports nesting modules inside a file or splitting a module across multiple files. The module system is flexible to accommodate different organizational styles.

Every module is inherently one of two kinds, decided entirely by its declaration: a **named module**, declared with `module name`, or a **script (anonymous) module**, with no module name at all. This is a property of the declaration itself, not of how the module happens to be imported elsewhere.

# Module declaration

Every Nanyx file optionally starts with a module declaration.

```nanyx
module main

@entry
def main = {
  println("Hello from MyApp!")
}
```

A named module like `main` above is imported by its module name; it cannot also be imported by file path (see [Importing modules by file path](#importing-modules-by-file-path)).

If the module declaration is omitted, the module is a script: it has no name, and can only be imported by file path, using an alias. Running a script, and the `::` directives it can start with, are covered in [Files and projects](../getting-started/files-and-projects#single-file-scripts).

```nanyx
-- No module name means this is a script module: it can only be imported by file path, and only with an alias

println("Hello from MyApp!")
```

# Module naming

Module names should be camel-cased and reflect the purpose of the code contained within:

```nanyx fragment
module userManagement

...
```

It is a commonly-used convention to use dots to create namespaced hierarchies of modules within a package:

```nanyx fragment
module collections.list

...
```

# Importing modules

Import other modules to use their exports:

```nanyx fragment
module main

-- Notice how we can import multiple modules in a single statement
import (
  userManagement
  dataProcessing as d
)

createUser(...) -- from userManagement
d.process(...) -- uses the alias `d` for dataProcessing
```

A plain import like `userManagement` above lifts every exported member of that module directly into scope, unqualified. This is deliberate, and pairs with private-by-default module members ([Exports](#exports)): a module only exports what it explicitly marks with `export`, so the exporting module — not the importer — controls what enters its public API. Because of that, it's safe for a plain import to be open by default; qualification via an alias, and selective imports, remain available whenever you want to be more explicit.

Note that most standard library functions are [attached definitions](../language-guide/attached-definitions) such as `list.map` or `string.split`, which are resolved by the type of the value piped into them (`xs \map(f)`) rather than imported as bare names. This is why importing several standard library modules at once rarely produces ambiguous names.

## Importing modules by file path

Script modules have no module name, so they can only be imported by file path. When importing a file path, you must use an alias to give the module a name in your current scope.

```nanyx fragment
-- If importing a file the module name must be qualified
import "./utils" as utils

utils.someHelper(...)
```

A named module cannot be imported this way, even if you know its file path:

```nanyx fragment
-- userManagement.nyx
module userManagement

export def createUser = { ... }
```

```nanyx fragment
-- Error: `userManagement` declares a module name, so it must be imported as `userManagement`, not by file path
import "./userManagement" as um
```

## Importing modules from other packages

When importing external packages (such as those installed from a package manager), the import includes the package name as a prefix. Dots separate levels within a module's own hierarchy; a single `/` separates the package name from the module name:

```nanyx fragment
-- Notice how the package name and module name are separated by a slash
-- We import the `http` and `json.deserialization` modules from the `nanyx.web` package
import (
  nanyx.web/http
  nanyx.web/json.deserialization
)
```

The standard library is available under the `nanyx` package and is available in all Nanyx programs; there's no need to install it:

```nanyx fragment
module main

import nanyx/collections
...
```

## Qualified imports

Access module members with the module name:

```nanyx
import nanyx/math as m

def result = m.sqrt(16.0) -- 4.0
def pi = m.pi
```

An aliased import brings nothing into scope unqualified, types included: a type the module exports is written with the alias too, as `m.Shape` or `m.Email`, and so are the definitions attached to it, as `m.Email.parse(...)`.

## Selective imports

Import specific items from a module using deconstruction syntax on the import:

```nanyx
import nanyx/math as (sqrt, pi, abs)

def result = sqrt(16.0) -- No need for an m. prefix
```

Only the names in the brackets come into scope. A selected name can be a definition or a type; a type brings the definitions attached to it along with it, so `import shapes as (Shape)` brings in `Shape.area` too. Naming something the module does not export is an error: `import nanyx/math as (sqrtt)` says that `nanyx/math` does not export `sqrtt`, and suggests `sqrt`. The names can also be written one per line, without commas.

It's even possible to both deconstruct and alias an import, although the need to do this is rare:

```nanyx
import nanyx/math as m & (sqrt, pi)

def a = sqrt(16.0)
def b = m.abs(-1)
```

## Ambiguous imports

If two imported modules both export the same unqualified name, referring to that name directly is ambiguous and is an error — Nanyx does not use import order, or any kind of overload resolution, to pick one:

```nanyx fragment
import (
  csvParser
  jsonParser
)

-- error NYX0105: Ambiguous name 'parse': it could be 'csvParser.parse' or 'jsonParser.parse'
def data = parse(input)
```

Resolve the clash explicitly, either by aliasing one or both imports, or by selectively importing only the name(s) you need from each:

```nanyx fragment
import (
  csvParser as csv
  jsonParser as json
)

def data = csv.parse(input)
```

## Importing in a block

An import can also be written in a block, such as a function's body. What it brings in is in scope from the import to
the end of its block, and nowhere else, so a module needed by one function can be imported where it is used:

```nanyx
def hypotenuse = { (a: float), (b: float) ->
  import nanyx/math as (sqrt)

  sqrt(a * a + b * b)
}

println(hypotenuse(3.0, 4.0))
```

In its block, a name the import brings in means the import's definition, even where an import at the top of the module
brings in another of that name. Outside the block, the name is an error
([NYX0121](../standard-tools/errors#nyx0121)), unless something else brings it in.

# Exports

Types and definitions are private to a module by default — this is what makes it safe for a plain import to lift a module's members directly into scope (see [Importing modules](#importing-modules)). Use `export` to make a definition part of a module's public API:

```nanyx fragment
module utils

-- Public
export def processData: Data -> Report = { data ->
  data \validate \transform
}

-- Private helpers
def validate: Data -> Data = { data ->
  ...
}

def transform: Data -> Data = { data ->
  ...
}
```

An exported definition's type, and an exported type's definition, can't name a protected or private type, or a
protected or private context, that the module declares without exporting: a module that imports it would be given
values of a type it couldn't write in a signature of its own. That is error [NYX0122](../standard-tools/errors#nyx0122),
whose fix exports the type. Exporting a private type shows its name and nothing else (see
[Private types](../language-guide/nominal-and-protected-types#private-opaque-types)). A structural type the module
keeps to itself, such as `type Point = (x: int, y: int)`, can be named, since it stands for what it is made of, and so
can a type the module imports.

A module need not be exported to be imported by the other modules of its own package; it is available to them as long as it contains at least one exported definition. To make it importable by other packages too, declare it with `export module`, as `export module http` (see [Public modules](./packages#public-modules)). Re-exports, below, then decide what it offers them.

## Re-exporting

Export items from other modules, a chosen few or all of them:

```nanyx fragment
module collections

-- Re-export from sub-modules
export collections.list (map, filter, fold)
export collections.map (empty, insert, lookup)
-- Everything collections.set exports
export collections.set
```

A module that imports `collections` gets `map`, `insert` and the rest as if `collections` had defined them, under the alias it imports `collections` with, if any. They are still the definitions in `collections.list` and `collections.map`, which is where the editor goes to find them. A re-export also imports what it names into the module that writes it, as `import collections.list as (map, filter, fold)` would. What it names follows the rules for [selective imports](#selective-imports): a type brings the definitions attached to it, and a name the module doesn't export is an error.

A module alone on its line, `export collections.set`, re-exports everything it exports, as `import collections.set` with no selection imports it all, including what it re-exports itself, so re-exports chain. Two modules that re-export each other this way make an [import cycle](#circular-dependencies). A whole-module re-export can't give a name the module that writes it defines too, or that a re-export before it gives from another module: that is an error ([NYX0120](../standard-tools/errors#nyx0120)), whose fix re-exports only the rest. A module can re-export one of its own [module blocks](#using-a-module-block-in-its-own-file) the same way, by the block's short name: `export money` gives its importers `Money`, `Money.new` and the rest of what `money` exports, unqualified, as if the module had defined them, and `export money (Money)` only what it selects.

# Declaration order

Inside a named module, textual declaration order has no semantic significance. Every declaration in the module — public or private, wherever it sits in the file — participates in the same module-wide scope, so a definition may refer to another definition declared later in the same module:

```nanyx fragment
module shapes

export def describe: Shape -> string = { shape ->
  "area = {area(shape)}" -- refers to `area`, declared below
}

def area: Shape -> float = { shape -> ... }
```

## Dependency cycles

Order-independent name resolution is not the same as unrestricted recursion. The compiler analyses the dependency graph between declarations separately from name resolution, and rejects cycles where a value would need itself to be constructed:

```nanyx
module invalid

-- error NYX0115: `a` and `b` form a cycle; neither can be built without the other
def a = b + 1
def b = a + 1
```

Being visible everywhere in the module (as `b` is to `a` above) doesn't excuse a genuine initialization cycle — this is a distinct check on top of ordinary name lookup. A recursive *function* is not a cycle of this kind: its body is not evaluated until it is called, so a top-level function may refer to itself freely. A value that refers to a function may call it while it is being built, though, so a cycle that passes through a function is still one if a value is in it: `def a = f()` with `def f = { -> a }` is rejected. Only recursive definitions local to a function body need the `rec` keyword, as described in [Recursive functions](./functions#recursive-functions).

# Nested modules

You can declare module blocks inside a file. The block name is appended to the outer module name (if one exists):

```nanyx fragment
-- myModule.nanyx
module myModule

-- Another file reaches this module through `myModule`: after `import myModule`, it calls `myModule.functions.f`
module functions =
  export def f = { x -> x * 2 }
  export def g = { x -> x ** 2 }

  module helpers =
    def helper1 = { ... }
    def helper2 = { ... }

    -- Had these been exported, another file would call them as `myModule.functions.helpers.helper1`
```

A nested module encapsulates just like a file-level one: what it does not `export` can only be named inside the block, even by code elsewhere in the same file. Above, `functions.f` can be used anywhere in the file, but `helpers.helper1` only within `helpers`.

A script, which has no file-level module declaration, names its blocks by their own names alone, and only the script itself can use them (a file in a package must declare its module, NYX0017):

```nanyx fragment
-- looseCode.nanyx

-- Named `functions.f` in this file
module functions =
  export def f = { x -> x * 2 }
  export def g = { x -> x ** 2 }

-- Nothing here is exported, so only `utils` itself can name these
module utils =
  def helper1 = { ... }
  def helper2 = { ... }
```

## Using a module block in its own file

A block's exports can always be named with the block's name in front, as above (`functions.f`). A block can also be imported by the rest of its file, as a file module would be, by its short name:

```nanyx
module money =
  -- Prices are whole pence, so no rounding ever creeps in.
  export type Money = protected (pence: int)

  export def Money.new: int -> Money = { pence ->
    Money(pence = pence)
  }

  export def Money.toString: Money -> string = { m ->
    def pounds = m.pence // 100
    def rest = m.pence % 100
    if rest < 10 then "£{pounds}.0{rest}" else "£{pounds}.{rest}"
  }

import money

def price: Money = Money.new(250)

println(price \toString)
```

This gives a single file the encapsulation of a separate module: only `money` can build a `Money` (see [Nominal types](../language-guide/nominal-and-protected-types)), so the rest of the file has to go through `Money.new`. In a [package](../getting-started/files-and-projects#packages-and-module-imports), moving the block to a file of its own later, one that starts `module money`, changes nothing that uses it: `import money` then finds the module among the package's files, by the name it declares. A module import never looks for a file by its name, so a script with no manifest can't import a named module from another file.

A block is imported exactly as a file module is:

- `import money` brings its exports in unqualified; `import money as m` brings them in as `m.Money`, `m.Money.new` and so on; `import money as (Money)` brings in only what it selects.
- Only exports can be used, however the block is reached.
- The import can come before or after the block, since declaration order doesn't matter in a module.
- The name is the block's short name (`money`), even when the file declares a module of its own and the block's full name is `myModule.money`. A block can import the blocks nested directly inside it the same way.

A block is also isolated as a file module is. It sees its own definitions and types, the blocks nested in it, the prelude, and what it imports itself, but not the rest of its file. So a block that needs `nanyx/string` imports it inside the block, and an import inside a block is that block's alone. A block is a module rather than a program, so it can't have top-level code: everything in it is a definition, a type, an import or a re-export.

A block can [re-export](#re-exporting) too, of a block nested in it or of another file's module, in either form: `export inner` or `export util (double)` in a block makes `inner`'s exports, or `double`, part of what the block exports, so an import of the block brings them in with its own.

Create hierarchies with dot notation:

```nanyx fragment
module users.validation

def validateEmail: string -> #some(Email) | ValidationError = { ... }
def validateAge: int -> #some(Age) | ValidationError = { ... }
```

# Partial modules

A module can be split across multiple files by giving each file the same module name. Semantically this is exactly one module whose declarations happen to live in several files: every fragment contributes to the same module-wide scope described above, a declaration in one fragment may refer to a declaration in another, and there is no ordering between the files themselves.

The compiler conceptually assembles all fragments of a partial module before doing name resolution or type checking, as if they had been concatenated into a single file — file order, like declaration order, carries no meaning.

Because sharing a module name across files is easy to do by accident, each fragment must opt in explicitly with the `@partial` attribute, written on the line of its `module` declaration; without it on every fragment, declaring the same module name in two files is an error naming the files. Declaring the same name in two fragments is an error too, as it would be in one file.

The fragments are found by the module name they declare: among the source files of a [package](./packages), wherever they are in it (a host's package too), and among the files of the standard library. A script cannot be split, since it has no module name.

The imports of each fragment apply to the whole module, as if they had all been written in one file. Below, `format.nyx` imports `nanyx/string` for `trim`, and `validation.nyx` could call `trim` too without importing it again.

```nanyx fragment
-- validation.nyx
@partial module utils

-- `isNonEmpty` is declared in the other fragment
export def validate: string -> bool = { s -> s \isNonEmpty }
```

```nanyx fragment
-- format.nyx
@partial module utils

import nanyx/string

def isNonEmpty: string -> bool = { s -> s.length > 0 }

export def format: string -> string = { s -> s \trim }
```

# Top-level initialization

Top-level definitions in a named module must be context-free: they cannot require a context such as `[Console]` or `[Random]`, since a top-level initializer has no place to declare — or receive — a context requirement of its own.

```nanyx
module config

def maxRetries = 3 -- Ok: context-free
def timeout = maxRetries * 10 -- Ok: context-free, and free to reference other definitions in any order

def greeting = println("Hi") -- error NYX0211: `println` requires [Console], which a top-level initializer cannot have
```

Because ordinary effectful initialization isn't permitted, named modules have no observable source-order initialization semantics: there's no effectful step whose order could ever be seen, which is what makes the order-independence described in [Declaration order](#declaration-order) sound rather than just convenient.

Context-free is not the same as total: a top-level definition can still diverge, crash, or fail at runtime, and this rule doesn't by itself account for intrinsics or any future FFI boundary.

Effects enter a program through its entry *function*, the one marked `@entry` (see [Attributes](./attributes)). The runtime provides the `[Console]` context when it calls that function, and every other effectful function is reached from there. There is no exception for the module that contains it: it is an ordinary named module and follows the rules above.

# Script execution order

The rules above are specific to named modules. A script module — one with no module name — may contain top-level executable statements, and for those, execution order is meaningful and preserved, exactly as written:

```nanyx fragment
-- No module name: this is a script, and these statements run top to bottom
println("starting")
def result = compute()
println("done: {result}")
```

Not every source file is order-independent — only the declarations inside a named module are. A script's top-level statements behave the same way they would in any imperative language.

# Circular dependencies

Avoid circular module dependencies. If module A imports B, then B cannot import A. (This is about dependencies between modules; for cycles between declarations inside a single module, see [Declaration order](#declaration-order).)

```nanyx fragment
-- a.nyx (bad: circular dependency)
module a
import b  -- a imports b
```

```nanyx fragment
-- b.nyx
module b
import a  -- b imports a (circular!)
```

Instead, extract the shared code to a third module:

```nanyx fragment
-- shared.nyx
module shared
-- Common definitions
```

```nanyx fragment
-- a.nyx
module a
import shared
```

```nanyx fragment
-- b.nyx
module b
import shared
```

# Modules in the standard library

Nanyx's standard library appears as a package called `nanyx`. Its files are organised by topic, and a program imports
it by what it is for, through its public modules: `nanyx/collections`, `nanyx/collections.mutable`, `nanyx/memory`,
`nanyx/time`, `nanyx/string`, `nanyx/math`, `nanyx/async`, `nanyx/random` and `nanyx/clock`
([Standard library](../stdlib/standard-library)):

```nanyx
import nanyx/collections

def stack = Stack.empty \push(1) \push(2)

println(stack)
```

One module is never imported by name: the **prelude**, `nanyx/prelude`, is imported into every module automatically, so what it defines is in scope in a file with no imports at all. It holds `proc`, [`crash`](./error-handling), [`ignore`](../stdlib/prelude#ignore) and the [option helpers](../stdlib/prelude-results#options). A module's own definitions and its explicit imports take precedence over the prelude's, so defining your own `proc` is fine.

# Example: User management module

```nanyx fragment
module userManagement

import nanyx/random as random

export type User = (
  id: UserId
  name: string
  email: Email
  role: #admin | #user
)

export type ValidationError =
  | #invalidEmail
  | #nameTooShort
  | #emailTaken

export def createUser
  : [Random] (string, Email) -> #some(User) | ValidationError
  = { name, email ->
    if name.length < 3 then
      #nameTooShort
    else
      def id = generateId()
      #some(id = id, name = name, email = email, role = #user)
  }

def validateEmail: Email -> #some(Email) | ValidationError = { email ->
  if email \contains("@") then
    #some(email)
  else #invalidEmail
}

def generateId: [Random] () -> UserId = {
  -- Implementation detail, not exported
  UserId(random.bits())
}
```

# Module Organization Best Practices

1. **One module per file**: Keep modules focused and manageable
2. **Clear naming**: Use descriptive names that reflect the module's purpose
3. **Hide implementation**: Mark helpers as private
4. **Cohesion**: Group related functionality together
5. **Minimal coupling**: Reduce dependencies between modules
6. **No circular deps**: Keep dependency graph acyclic
