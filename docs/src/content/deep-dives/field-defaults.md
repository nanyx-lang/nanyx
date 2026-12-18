---
title: "Field defaults"
description: "How defaults on a type's fields and a def's parameters, and those marked optional, are declared, filled in by the type checker, and given to the backend"
order: 12.6
---

[Fields with defaults](../tour/records#fields-with-defaults) and [Fields that may be
absent](../tour/records#fields-that-may-be-absent) describe the language, and
[Defaults](../work-in-progress/record-defaults) in Work in progress the stages still to come. This page says how the
compiler builds them: a pass before type checking declares a function for each default, the type checker gives each
field a literal or a constructor call leaves out the type it is declared at, and the backend is given a call of the
function in its place.

# Reading a default

The parser reads `= expr` after a field's type in any record type, named or positional, and keeps it in the field's
`TypeField`. It reads one on a positional field too, `(int = 0, label: string)`, so that the compiler can report it
with a code of its own rather than as a syntax error. A record type with a default on its last positional field, `(string, int = 0)`,
is read as a record type, not a tuple type: `mayHoldField`, which decides whether brackets may hold a record, counts an
`=` outside any inner brackets as a field's.

A constructor's arguments that start with a spread, `Options(...o, timeout = 5)`, are read as one record with
spreads, a call of `__spread` (see `SpreadSyntax`), as `(...o, timeout = 5)` alone is. The backend makes the record of
the constructor's type from its parts, as it does any record with spreads.

# A function for each default

`FieldDefaults.declare` runs on each module before type checking, beside the pass that declares string patterns. For
each field of a top-level `type` that has a default, in module blocks too, it declares a private function attached to
the type, of no arguments, whose value is the default, after the type:

```
type Options = (url: string, timeout: int = 30)

-- declared for it:
def Options.__default_timeout: () -> int = { -> 30 }
```

Its name is `FieldDefaultSyntax.defName`. Being a def of the type's module, its names resolve where the default is
written, so a default can call a private def of its module. Its signature gives it the field's declared type, so a
default of another type is the mismatch any def's value would be, at the default. A default that calls something that
needs a context breaks the signature's lack of contexts; `FieldDefaults.contextErrors` turns that error, `NYX0211`, into
`NYX0329` when it is within a default. Being a function, the default is evaluated each time it is called, so two records
never share one value. The function has no symbol, so the editor and the linters never show it.

The same pass reports the defaults it doesn't declare: one on a positional field (`NYX0330`), and one on a field of a
record type no `type` at the top of a module names, such as a field's type, a record an annotation writes, or a type
declared in a block (`NYX0331`). A context's declaration is left alone, since its members' defaults are its associated
types', and so are a def's parameters, the input of the function type its annotation writes, whose defaults are a
stage still to come.

`TypeResolution` records the function of each defaulted field in the type's `TypeDefInfo.FieldDefaults`, by the field's
name. An import that brings the type in renames each one to the name the importer inlines the function under,
`<module>.Options.__default_timeout`, as it does any private def of the module (see `ImportMerging`), so a module in
another package calls it by the name the backend knows it by.

# Filling a default in

Two places fill defaults in, both in `FieldDefaults`:

- `fillLiteral` is given a record literal, a tuple literal or a record with spreads once it is typed. When the type
  expected of it, `ExpectedLiterals.expectedOrBlockResultOf`, is an alias whose `TypeDefInfo` has defaults, each field
  the literal doesn't have is added to its type, at the type the alias declares it. Expected types reach a literal in a
  def's value, an argument, a field's value, a list's items and a tag's payload, so all of those are filled in.
- `fillCall` is given a call of a type's constructor, in `InferCalls`, once its arguments are typed. The fields the
  arguments give are those of their record type, or none for `Options()`; a lone argument that is a record value,
  `Options(o)`, is a record that exists already, which is never filled in. The input type the call is checked against
  then has the missing fields too.

Only the alias's own name counts: a literal expected to be another alias of the same shape, or a record that exists
already, has no defaults filled in, and the missing field is the mismatch it always was.

For each field it fills in, the type checker makes the call of the field's function, `Options.__default_timeout()`, as
a node of its own, records the call's type and its callee's, as a call's are, and notes it in `FilledDefaults`, by the
node of the literal or call. When the module is turned back into syntax for the backend
(`TypedItems.moduleFromTypedItems`), `FieldDefaults.writeFilled` adds each noted call as a named field: after the
literal's fields, or the constructor call's, which become a record if they were none, a tuple or a spread. The backend
then compiles the call as it does any other, at the type recorded for it, so a generic type's default is compiled at
the type the record is made at.

A field declared at a dimension alone, `timeout: Time = 30s`, leaves its storage a variable, and the default's
function, `() -> Time`, is generic in it, as the literal it gives is, so the call settles nothing. Where it fills in
such a field, `FieldDefaults.storageAsWritten` takes the storage as the storage of the default's literal, read from
its text, as if it were written there: an `int` for `30s`, a `float` for `0.5ns`, and an `int` for a default that is
no literal.

# Optional fields

The parser reads `x?: T` as what it is shorthand for, `x: #some(T) | #none = #none`: the union and the default are made
up where `T` is written, which is how `OptionalFieldSyntax.Declared` tells one apart from that union written out, so
that the formatter writes it back as `x?: T`. Its default is declared and filled in as any other's.
`TypeDefInfo.OptionalFields` names the fields written so. A `?` after a field's name in a literal or a call's arguments,
`x? = o`, is read as `o` passed to the built-in `__optional` (`OptionalFieldSyntax.given`).

`FieldDefaults.optionalArguments` is given the fields of a literal whose expected type is a type with optional fields,
or of a call of its constructor, before they are inferred. It replaces each value given an optional field by the
option it is: `x = v` by `#some(v)`, a node made up for it, and `x? = o` by `o`. The fields are inferred as replaced,
and `OptionalArguments` notes, by the node of each value as written, the node of the `#some` it is wrapped in, or none,
for `writeFilled` to write the same in the syntax the backend reads. An `__optional` that no optional field took is left
to inference, which reports it (`NYX0332`). Which form is meant is decided by how the field is written, never by the
value's type.

`with` is structural, so it gives no field a default and wraps no value. Where the record it updates is of a type whose
field is optional, and the value set is of a type that can't be an option, it reports `NYX0333`
(`FieldDefaults.valueForOptional`), which says to write `#some(...)` or to use the constructor with a spread.
# Parameters

A def's signature writes its named parameters' defaults and `?` as a record type writes its fields', in the record its
function type takes, so the parser reads them already. `FieldDefaults.declare` declares a function for each, named by
`ParameterDefaultSyntax.defName`: after a top-level def or a context, whose members' function types are read the same
way, and before a local def, in its block, where the same names are in scope. A def in a `module` block has none yet
(`NYX0331`).

`FieldDefaults.parameterDefaultsOf` reads the same defaults from the module, by the node of each def's value, and of
each context's body and member's name, into `InferState.DeclaredParameterDefaults`. When `declareSymbol` declares the
def's or the member's symbol, the symbol takes them, in `ParameterDefaults`. A `CheckedModule` carries those of its
exported defs, and an import takes them with each function renamed to the name it is inlined under, as it does a type's.
A call through an import's alias reaches the same symbol, so it fills them in too.

A direct call, in `InferCalls`, looks its callee's symbol up first. `FieldDefaults.fillParameters` reads the call's
arguments as fields, gives an optional parameter what it is given as an option (`optionalArguments`), and adds a call
of the function for each defaulted parameter left out, as one record. Such a call is typed as what is expected of it,
its parameter's type (`defaultCallType`), with no name to look up, so it is typed the same in a module that imports
the def, where the function is private. The call is then checked with those arguments, and `FilledArguments` keeps
them, as written, for `writeFilled` to give the backend. A pipe is checked as the call it is read as, which keeps the
pipe's node, so it is filled in the same way, and is written as that call. A callee with defaults takes a piped value
as its first parameter, as one given more arguments does (see `PipeLookups.misfit`).

A def used as a value isn't called directly, so nothing fills its defaults in: it has its full type. A call whose
arguments are a record with spreads, or one record value that is the callee's whole input, is left as it is.
## Defaults in a lambda

A def without a signature writes its defaults and `?` in the parameters of the lambda that is its value. The parser
keeps each in the parameter's annotation (`LambdaDefaultSyntax`), as a record of one made-up field, `__default`, of the
type written for the parameter, or `_`, with the default; for `?`, the type and default `x?: T` is read as. Lambda
parameters have no other place for it, and `mut cell` is kept the same way (`CellPassingSyntax`).

`FieldDefaults.declare` declares a function for each default as it does for a signature's, at the type written, or
`_`, which the default's type fills in. It reports one in the lambda of a def that has a signature (`NYX0334`), with a fix
that writes it in the signature and takes it out of the lambda, and one in a lambda that isn't a def's value
(`NYX0335`).

Before the module is checked, `FieldDefaults.withoutLambdaDefaults` takes the defaults out of every lambda's parameters,
and notes how the lambda of each def without a signature takes them, in `InferState.LambdaDefaults`. That lambda is
checked against a made-up input (`FieldDefaults.lambdaInput`): its plain parameters by position, and each with a default
or `?` by name, of the type its default is, inferred again as a copy, or an option. It isn't a signature, so the def's
contexts are still inferred. A lambda of one parameter takes its whole input, so one whose only parameter has a default
is given its input under a made-up name, `__defaults`, and the parameter is defined as its field.