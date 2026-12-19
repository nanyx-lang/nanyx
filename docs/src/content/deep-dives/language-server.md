---
title: "Language server"
description: "How the language server, the info view and the library browser are built"
order: 18
---

What the language server does is described for users on [VS Code extension](../standard-tools/vs-code-extension), and
its options on [The nanyx command](../standard-tools/command-line#editors). This page says how it is built. What is
still open is tracked as issues under the [`lsp`](https://github.com/nanyx-lang/nanyx/labels/lsp) label.

# The server

The language server is built into the `nanyx` binary (`nanyx lsp`), in `compiler/Nanyx.LanguageServer`, and calls the
compiler as a library: each document is compiled after a pause in typing, and hover, completion, the type hints and
the rest read that compile. The VS Code extension in `editors/vscode/` finds or downloads `nanyx` and starts it. Each
feature is a handler class in `Nanyx.LanguageServer/Handlers/`, and the tests in `Nanyx.LanguageServer.Tests` talk to
the server over the real wire protocol. How refactorings are built is in [Refactorings](./refactorings).

The extension starts `nanyx lsp`, and the editor sends it the whole text of a document when it is opened and on every
change. An opened document is compiled at once; a change is compiled once the document has gone 150 ms without another,
only its latest text, one compile at a time. The compile is kept for the open document, and its diagnostics sent back:

```mermaid
flowchart TD
  start(["Editor starts nanyx lsp<br/>(restartClient)"]) --> sync["Opened or changed: whole text<br/>(TextDocumentSyncHandler)"]
  sync --> wait["A change waits for a pause<br/>(CompileScheduler)"]
  wait --> compile["Compile the latest text<br/>(DocumentStore.Compile)"]
  compile --> record["Kept as the open document<br/>(DocumentStore.Record)"]
  record --> publish(["Diagnostics to the editor<br/>(DiagnosticsPublisher.Publish)"])
```

A request such as hover doesn't compile: it reads the compile kept for the document. While the user types, the latest
text often doesn't parse, so a request reads the last text of the document that was typed (`OpenDocument.LastGood`),
which `DocumentStore.Record` keeps as `PreviousGood` while newer texts aren't. Hover reads it like this, and shows
nothing in a top-level item edited since, which that compile may have wrong:

```mermaid
flowchart TD
  request["Hover request<br/>(HoverHandler)"] --> open["The open document<br/>(DocumentStore.TryGet)"]
  open --> lastGood["Its last typed text<br/>(OpenDocument.LastGood)"]
  lastGood --> toLast["Cursor moved into that text<br/>(OpenDocument.ToLastGood)"]
  toLast --> type["Type read from its compile<br/>(Hover.typeAt)"]
  type --> fromLast["Span moved back<br/>(OpenDocument.FromLastGood)"]
  fromLast --> shown(["Hover shown"])
```

# Completion

Completion (`NyxCompiler.Completion` and `CompletionHandler`) is asked for while the user types, when the text often
doesn't parse, so it reads the document's last compile that was typed, at the place there nearest the cursor
(`OpenDocument.NearestInLastGood`). A text with type or name errors is typed, so a name being written that doesn't
exist yet still has the scope and the types around it.

The names it offers are those in scope at the cursor (`Completion.namesInScope`, from the typed module's `Scopes`),
and the members of the contexts the code there is given. A member has no scope of its own: it is a name wherever its
context is given, which is where a def's annotation writes it (the def's `ContextTypes`), where a lambda's type
requires it (a lambda passed where a `[Log] () -> a` goes), and after a `use` that loads it. A def that doesn't write
its type can't call a member of a context it isn't given, so none is offered there. The runtime's contexts, such as
`Console`, have their members as definitions in scope already.

What fits the type expected at the cursor sorts first: a value of that type, then a function whose result is of it,
then the rest. The expected type comes from `TypedHoles.expectedAt`, which reads it as NYX0111 reads it for a `???`,
from what the name being written is in: the parameter of the call it is an argument of (or, in a call's brackets with
no argument written yet, the next one), the type a def writes, the other branch of an `if`, and so on. Whether a type
fits is `TypedHoles.fits`, the test **Fill in** uses, in which a variable of a top-level def's type stands for any
type and any other variable only for itself. After a dot, the fields that fit the type expected of the whole path
sort first in the same way.

After a `#` (`CompletionContext.TagAt`), the tags come from `TagCompletion.at`. In a match arm's pattern, one whose `|` is the
last thing before the `#` on its line, they are the tags of the value matched, as its type writes them, less those an
earlier arm matches whatever their payload; none after an arm that matches anything. The match is the innermost around
the place in the last good compile, or, for an arm added after the last, the match that ends last before it. Where a
value goes they are the tags of the type `TypedHoles.expectedAt` expects of a tag written there. Anywhere else they
are every tag the module writes or its types declare. A tag's payload is written as a snippet, a field's name for each
field of a record; its doc comment is its union's definition's (`Documentation.Reader.ForPart`).

A `.nyxp` manifest is data, not a module, so it has no compile to read. Its hover and completion
(`NyxCompiler.ManifestEditing`) read its tokens instead: the brackets open before the cursor, and the field names before
them, say which record or list the cursor is in, so they work in a manifest that doesn't read yet. What a manifest's
fields are, what type each one is and its doc comment come from the types of [`nanyx/manifest`](../stdlib/manifest),
the ones reading a manifest checks it against (`ManifestTypes`): `ManifestFields` reads them from the module's compile in
the checked library, its type definitions and its doc comments (`TypedModule.Docs`), so a field is written down once, in
`stdlib/nanyx/manifest.nyx`, with its doc comment. The types leave out a host's and a linter's `settings`, which `ManifestFields` adds to the records that take them until a manifest's settings are typed
([#2746](https://github.com/nanyx-lang/nanyx/issues/2746)). A host's settings are read from the host the `host` record
names, found as a build finds it (`Package.hostNamed`).

# Signature help

Signature help (`NyxCompiler.SignatureHelp` and `SignatureHelpHandler`) is asked for as a call's arguments are written,
on `(` and `,`, when the text often doesn't parse either. `CompletionContext.CallAt` reads the call from the text: the
name before the `(` the cursor is inside, whether a `\` pipes a value into it, how many positional arguments come before
the one the cursor is in, and the named ones it writes, `name = ` or `name? = `, on either side of the cursor. What the
name calls is found in the last compile that was typed, at the place nearest the `(`: a name in scope there, a def
attached to a type by its whole name, or a type, whose constructor takes its fields. The signature is written as hover
writes it, with defaults and `?` (`FieldDefaults.shownWithDefaults`), and its parameters are where its text writes them,
between the commas outside any brackets. The note under it lists the named parameters still to give: those with no default,
then those with one, then those marked optional.

Completion uses the same reading where a named argument or field goes, first in a call's brackets or a record literal's, or
after a comma there (`CompletionContext.NamedArgumentAt`): `SignatureHelp.namedArgumentsAt` offers those not given yet, before
any name. A literal's fields are those of the named type it is expected to be, which inference notes for each literal
(`TypedModule.NamedLiterals`), so a literal is offered them once the file has type-checked with it in it.

Inference notes, too, what each literal or call of a named type, or direct call of a def, leaves out
(`TypedModule.MissingFields`): the named fields or parameters it must give, and the others' defaults. Where it must give
some, the mismatch it is reported as carries the fixes that write them, **Fill in the fields** and **Fill in the fields,
with their defaults** (`FieldDefaults.withFillFixes`); where it leaves out only defaults, the file type-checks, and the
refactoring **Write out the defaults** writes them (`Refactorings.WriteDefaults`).

# Implementations and type definitions

Go to Implementations (`NyxCompiler.Implementations` and `ImplementationHandler`) starts from the symbol under the cursor,
as go to definition finds it. A context is given by a type that attaches a definition for each of its members, as the
type checker builds an instance from them (`ContextInstances.synthesizeInstance`), and by a `use`. So for a context, it
groups the attached definitions each compile can name (`TypedModule.ModuleNames`, `Point.compare` under `Point`), keeps
the types that have every member, and adds each `use` whose value's type is the context. For a member, it finds the
context declared before it in its file and keeps those types' definitions of that member. In a package it reads every
file's compile, as find references does (`DocumentStore.CompilePackage`). A definition in the standard library counts only
for a context of the standard library's, so a package's own context isn't given by `int.compare`.

Go to Type Definition (`Definition.typeDefinitionsAt` and `TypeDefinitionHandler`) reads the type of the value's symbol
(`TypedModule.SymbolTypes`, or `ImportedTypes` for an imported def) or, off a name, of the innermost expression there, and
goes to the definition of each nominal type, alias or context the type names, outside what those stand for: `list(Point)`
gives `Point`, as `list` has no definition.

# Document links

Document links (`NyxCompiler.DocumentLinks` and `DocumentLinkHandler`) link a source file's imports from the last compile
that type-checked: each import is a symbol whose declaration is the import as written, starting at its source, and
`TypedModule.ImportedFiles` says which file it brought in, so `DocumentLinks.importsIn` links the source's text, a
module's path to the next space or bracket or a quoted path to its closing quote, to that file. A standard-library file is
named by its import path, and the handler links the copy of its source on disk (`StandardLibrarySource`), as go to
definition does. A manifest's links are read from the manifest as `nanyx build` reads it (`Manifest.check`): a
dependency in a directory links from its `#path` to the one manifest there, and one from the package index from its name
to its page there (`DocumentLinks.packagePage`). A manifest with errors has none.

# Folding

Folding (`NyxCompiler.Folding` and `FoldingRangeHandler`) reads the parse alone, as the formatter does
(`parseModuleWithTrivia`), which keeps `module name =` blocks as they are written and the comments the parser skipped,
so it needs no types. Imports fold as runs of consecutive `Import` and `ReExport` items, in each block too; comments as
the trivia's doc comments, block comments and runs of `--` comments on consecutive lines of their own; and code as the
spans of top-level items and of the expressions that fold (`Folding.foldedIn`: a match and each of its arms, a lambda, a
record or list literal, which a table literal is, and a string). A fold that ends at a closing bracket starting its line
ends on the line before, so the bracket stays in sight. An editor folds one range per line, so of those that start on the
same line the one that reaches furthest is kept. A text that doesn't parse folds as the last text that was typed did,
each fold moved into the current text as the outline's items are (`OpenDocument.FromLastGood`).

# References and highlights

Find References (`ReferencesHandler`) finds the symbol at the cursor with `Definition.symbolAt` and the names that refer
to it with `Definition.referencesTo`, in every file of the package for a file in one (`Definition.referencesAcross`,
which matches a symbol of one compile to the same one in another by `Definition.sameSymbol`), and in every file of
each package under the workspace folders that depends on it, directly or through others. Those packages are found by
`Package.dependentsAmong`, which reads the manifest over each of the workspace's files (`WorkspaceIndex.Paths`) once a
package; `DocumentStore.CompileWithDependents` compiles each of them as its own build checks it. Rename searches and
recompiles the same files, so renaming an export edits its uses in a dependent package in the same `WorkspaceEdit`. Highlighting the
occurrences of the name under the cursor (`NyxCompiler.Highlights` and `DocumentHighlightHandler`) reads the same, in
the document alone, and adds what has no symbol, from the sites Rename finds (`Refactorings.FieldSites`): a record's
field, wherever a record of the same type writes it, and a context's member where an instance of its context names it.
A tag is matched by its name, which is all a tag is. Each is a write or a read: a declaration, a field in a record type
or a record, a member in an instance and a tag in a type write, and so does a cell's name before `:=`
(`AssignSyntax`); the rest read. Highlights read the last compile that was typed, as hover does, and drop any in a
top-level item edited since (`OpenDocument.FromLastGood`).

The call hierarchy (`NyxCompiler.CallHierarchy` and `CallHierarchyHandler`) is built on the same resolution. An item
is a top-level def, a local def whose value is a function, or a context's member, with the spans of its def from
`Outline.defs`. Its incoming calls are the names that refer to it, found as Find References finds them across the
package and the packages that depend on it (`DocumentStore.CompileWithDependents`), each made by the innermost item
around it; its outgoing calls are the names in its def that refer to a
function or a member, less those inside a local function, which are that function's. Since a call is any name that
refers to the def, a pipe's function and a function passed as a value are calls. An item carries the file and offset of
its declaration, which `CallHierarchy.symbolDeclaredAt` finds it by again when the editor asks for its calls; one
declared outside the files searched, as a standard library def is, has none looked for.

# The info view and the library browser

The info view (`NyxCompiler.InfoView`, `NyxCompiler.ContextFlow`, the server's `nanyx/infoView` request and
`editors/vscode/src/infoView.ts`) is modelled on the infoview in Lean 4's VS Code extension. Its Messages scope reads the
diagnostics published on the document, each beside the compiler's diagnostic it was made from
(`ConvertedDiagnostics.Origins`), which gives the suggestions and the fixes. The expression at the top is found by
`InfoView.expressionAt`: for a selection, by `SelectedExpression.at`, the finder Introduce local uses too; for none, by
hover's own search. A type there takes the expression's place: `InfoView.typeAt` reads what `TypeScopes.typeAt` finds,
a type's name as hover finds it (`Hover.builtInTypeAt`, `Definition.symbolAndNameAt`), the type expression written
exactly at a selection, trimmed as `SelectedExpression.trimmed` trims an expression's, or a type variable with the
contexts the type it is in requires of it. The `type`, `context`, `dimension` and `unit` declarations around the
cursor are `TypeScopes.declarationsAround`, which `InfoView.at` makes scopes of, each with its definition as hover
writes it (`Definition.typeDefinitionWritten`, `DimensionHover`), its parameters and the definitions attached to it.
Every scope's heading, the expression's included, comes from `InfoView` as an `InfoView.Heading`: its code, and a label
where the code doesn't say what it is (`expression`, `type`, `lambda`), so neither the handler nor the extension
writes one; a `for` loop's lambda is found through `ForSyntax` and headed as the loop is written, and a `memory`
block's (the lambda `MemoryCells.memoryFunction` is called with) is headed `memory`, by the `context` names it gives.
`InfoViewHandler.WithoutRepeats` is the one place that drops an item a scope further out repeats. The module's scope
lists the types and contexts the file declares (`InfoView.moduleTypes`), each with its kind; a nominal one's is
`Definition.nominalKindOf`, which hover's note and the browser's `LibraryExport.Nominal` read too.
The library browser and search
by type (`NyxCompiler.LibraryCatalog`, `NyxCompiler.LibrarySearch`, and the `nanyx/libraryModules`,
`nanyx/libraryModule`, `nanyx/librarySearch` and `nanyx/addImport` requests) read the exports of the checked standard
library. The browser lists the prelude and the public modules (`LibraryCatalog.listedModuleNames`); a public module's
exports are its own, then those of each module it re-exports, read from its `export nanyx/stack` lines
(`StandardLibrary.reExportsOf`), each with the import of the public module (`StandardLibrary.publicModuleOf`) and
declared in the file of the module that declares it. The packages after it come from `NyxCompiler.PackageCatalog` and
the `nanyx/libraryPackages` request: the document's build (`PackageCatalog.buildOf`, a script's from its directives or
a package's from `Package.modulesFor`), whose direct dependencies are listed, then the libraries the compiler ships
(`StandardLibraryDocs.shippedLibraries`, the shipped packages that are neither hosts nor host libraries). A package's
module is browsed with `nanyx/libraryModule` given the document too, which finds the package again from its build; its
exports are read from a compile of the module's file in its package, kept until the file changes
(`PackageCatalog.moduleExportsOf`). A search reads every module of the standard library, the ones the public modules
re-export included, and gives each match the same import, and each public module of the packages the document's build
depends on (`nanyx search` has no document, and reads only the library), each indexed once per compile of it. The
shipped libraries the browser lists but the build doesn't depend on aren't read: compiling them all would make the
first search take seconds. A match's context is satisfied where the matched type has an instance of it: the
compiler's own, one of definitions attached to the type, or one derived from its parts, which
`StructuralInstances.derivedFor` says from the same shapes the checker derives them by. An index keeps its exports by the shape of their type,
how many inputs a function takes and what its result is written by (`LibrarySearch.shapeKey`), and a query is unified
only with those whose shape fits its own, a variable fitting anything (`LibrarySearch.typeMatchesTried` counts them).

Doc comments are kept in the compile, as types are: each module records those of its files when it is checked
(`TypedModule.Docs`, a `DocTable` built by `DocTables.ofModule`, for a module split across files from each of its
files), and a compile's root module has those of every module the compile checked too (`compileChecked`), so the
checked library carries the standard library's. A symbol's is kept by the symbol; a record's field's and a union's
tag's, which have no symbols, by the symbol of the type whose definition declares them and their names; a module's, and
the top-level names its file declares, which a link in one of its doc comments is looked for among, by its file.
`Documentation.Reader` reads them there for hover, completion, the info view and the library browser, and writes their
links; it reads no file. A field's or a tag's is found from the type it is read or made at (`Hover.fieldAt`,
`Hover.tagAt`, `Completion.Member.Record`): the definition of the innermost type the type is written as that documents
it (`DocTables.namedTypes`), or else the only doc comment any type gives a field or tag of that name. A module's import
path being completed has not been checked, so its doc comment is still read from its file (`Documentation.ofModule`).

The names a def's lambda gives its parameters are kept the same way (`TypedModule.ParameterNames`, built by
`ParameterNames.ofModule`, with a root module's merged from every module the compile checked), since a function's type
numbers its positional parameters rather than naming them. The parameter-name inlay hints read them
(`ParameterHints.at`, shown with `--parameter-name-hints`): before each argument of a direct call or a pipe that is a
literal, a tag without a payload or `()`, the name of its parameter, unless it is a single letter or made up by the
parser, the def takes one parameter, or the argument is the value piped.
