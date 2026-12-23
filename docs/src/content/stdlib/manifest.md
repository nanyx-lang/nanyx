---
title: manifest
description: The types a package's .nyxp manifest is a literal of, which the compiler checks it against
order: 12.9
---

Every field a [package manifest](../tour/packages#package-manifests) may have, and what it holds. Nothing imports this module to write a manifest: the compiler reads one against it.

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The types a package's `.nyxp` manifest is a literal of: a [`Manifest`](#manifest), whose fields each type
below describes. The compiler checks a manifest against them, as it checks any literal of a type,
so a field misspelt, missing or of the wrong type is an ordinary type error. Their defaults are
constant data, so reading a manifest runs nothing. An editor's hover and completion in a manifest
read them too, and their fields' doc comments.

What a type can't say is checked after: a package name's form, a semantic version, a version
requirement, an `owner/repo`, a commit SHA, and a dependency listed twice. A host's and a
linter's `settings`, which a manifest may give an entry of `linters`, its `host`, or its own host
declaration, are left out of these types: each is checked against what that host or linter takes
once it is read.

## `Manifest`

```nanyx fragment
type Manifest = (package: Package, dependencies: list(Dependency) = [], modules: list(GitHubModule) = [], linters: list(Linter) = [], lint?: LintChecks, host?: HostEntry, formatter?: Formatter)
```

A package's manifest: the package, what it depends on, the linters that check it, the host
that runs its `@entry`, and how its code is laid out.

## `Package`

```nanyx fragment
type Package = (name: string, version: string, sources?: list(string), tests: list(string) = [], description?: string, license?: string, repository?: string, nanyx?: string, host?: HostDeclaration, hostLibrary: bool = false, linter?: LinterDeclaration)
```

The package itself: its `name` and `version`, which files are its `sources` and `tests`, and,
for a package to publish, its `description`, `license`, `repository` and the `nanyx` it builds
with.

## `Source`

```nanyx fragment
type Source = #path(string) | #version(string) | #github(GitHubReference)
```

Where a package an entry names is found: in a directory, relative to the manifest,
`#path("../core")`; from the package index, at the versions to accept, `#version("1.2")`; or in
a GitHub repository, pinned to a commit, `#github(repo = "acme/web", commit = "<SHA>")`.

## `GitHubReference`

```nanyx fragment
type GitHubReference = (repo: string, commit?: string)
```

A GitHub repository, `owner/name`, or a file in one, `owner/name/path.nyx`, and the commit it
is pinned to, by its full SHA. One with no `commit` is an error, whose fix pins it to the commit
the repository's default branch is at now.

## `Dependency`

```nanyx fragment
type Dependency = (package: string, from?: Source)
```

A package this one depends on, and where it is found. A package the compiler ships needs no
`from`.

## `GitHubModule`

```nanyx fragment
type GitHubModule = (name: string, from: #github(GitHubReference))
```

A file in a GitHub repository this package depends on, pinned to a commit, which is the module
`name` of this package.

## `Severity`

```nanyx fragment
type Severity = #error | #warning | #info | #hint | #off
```

How serious a rule's diagnostics are, or `#off` to turn it off.

## `Linter`

```nanyx fragment
type Linter = (package: string, from?: #path(string) | #version(string))
```

A linter package that checks this package's code, as `(package = "nanyx.lint")`. Its
`settings`, as `(rules = (unusedBindings = #error))`, are checked against the linter's rules.

## `LintChecks`

```nanyx fragment
type LintChecks = (unusedAllows?: Severity)
```

The severities of the linter host's own checks.

## `HostEntry`

```nanyx fragment
type HostEntry = (package: string, from?: #path(string) | #version(string))
```

The host the package's `@entry` runs under. A host the compiler ships needs no `from`. Its
`settings`, as the HTTP host's `(port = 8080)`, are checked against those the host takes.

## `Formatter`

```nanyx fragment
type Formatter = (lineWidth?: int, indentSize?: int)
```

How `nanyx format` and the editor lay out the package's code: the width lines are fitted to,
and how many spaces one level of indentation is.

## `HostDeclaration`

```nanyx fragment
type HostDeclaration = (root: string, prelude?: string, component?: Component, filesInMemory?: string, start: #onInstantiate | #exported = #onInstantiate, runner?: string)
```

Declares the package a host: its `root` module, which exports `run`; the module whose exports
every module of a program it runs sees, its `prelude`; the `component` root a WASI 0.3
component is built from; the root that runs a program with its files in memory; when a core
module runs its program; and the directory of files that run a program built for it. The
`settings` it takes, each with its default, are checked as values, and so are its `entries`,
the attributes that mark a program's entry points: each `#one`, or `#optional` if a program may
leave it out, as in `entries = (model = #one, update = #one, view = #one)`. A host without them
has `@entry`.

## `Component`

```nanyx fragment
type Component = (root: string, world: string, library?: string)
```

The root a host's WASI 0.3 component is built from, the world it is written against, as WIT
names it, and the world a library component is built in.

## `LinterDeclaration`

```nanyx fragment
type LinterDeclaration = (root: string, name: string, rules: list(Rule))
```

Declares the package a linter: the module that exports its `lint`, the first part of its
rules' codes, and its rules.

## `Rule`

```nanyx fragment
type Rule = (id: string, title: string, severity: #error | #warning | #info | #hint, unnecessary: bool = false, description?: string)
```

A linter's rule: its `id`, in camelCase, the second part of its code; its `title`; its default
`severity`; whether what it reports is code that does nothing, `unnecessary`, which an editor
draws faded; and what it checks, and why.

<!-- End of the generated reference. -->
