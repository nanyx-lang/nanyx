---
title: syntax
description: The syntax tree a linter is given
order: 17
---

`syntax` is in `nanyx.analysis`, the package a linter is written against: the module it checks, as its source writes it.
A linter matches on the tree's nodes and asks [`Analysis`](./analysis) what type checking found out about them, by
their ids. How linters run is on [Linters: compiler design](../work-in-progress/linters).

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The syntax tree of a module as its source writes it, which a linter is given to check.

The tree is the module before the compiler desugars it, with its attributes, so that a rule
reports what the user wrote and a fix edits it. Each node is a record of its `id`, its `span` and
its `kind`: the `id` is what [`Analysis`](analysis) answers questions about, such as the type of
an expression or the symbol a name refers to, and the `kind` is a union a rule matches on.
Constructs the compiler desugars before checking, such as a `for` loop, appear as the calls they
are desugared to.

## `NodeId`

```nanyx fragment
type NodeId = int
```

Identifies a node of the tree, for the questions [`Analysis`](analysis) answers about it.

## `Span`

```nanyx fragment
type Span = (start: int, end: int, line: int, column: int)
```

Where a node is written: offsets into the module's text, its line endings made `\n` (`end` is
one past the last character), and the zero-based line and column of `start`.

## `Literal`

```nanyx fragment
type Literal = #string(string) | #int(int) | #float(float) | #bool(bool) | #measure(number: string, unit: string)
```

A literal value as written. A number with a unit straight after it, `500ms`, is a `#measure` of
the number as written and the unit's name.

## `ImportSource`

```nanyx fragment
type ImportSource = #module(string) | #path(string)
```

Where an import comes from: a module by its name, `nanyx/string`, or a file by its path.

## `Import`

```nanyx fragment
type Import = (source: ImportSource, alias: #some(string) | #none, selection: #some(list((string, Span))) | #none, span: Span)
```

One module an import brings in: where from, the alias it is given, the names `as (a, b)`
selects, each where it is written, and where the import is written.

## `TypeModifier`

```nanyx fragment
type TypeModifier = #export | #context | #private | #protected | #scoped(Span) | #inScopeOf(list((string, Span))) | #kindAt(Span) | #associatedTypes(list(string)) | #associatedContexts(list(string)) | #bound(list((string, list(string), Span)))
```

What a type definition's declaration says beside its body: that it is exported, a context,
private, protected or scoped, the scope of the scoped context its values belong to, where its
`private` or `protected` is written, a context's associated types, and the type's bound: each
context its parameters must have, with the parameters it is applied to.

## `TopLevelItem`

```nanyx fragment
type TopLevelItem = (id: NodeId, span: Span, kind: member0)
```

A node of the module: an item at its top level, a statement of a block, an expression, a
pattern or a type written in it.

## `TopLevelItemKind`

```nanyx fragment
type TopLevelItemKind = #moduleDeclaration(isExport: bool, name: string) | #moduleBlock(name: string, items: list(member1)) | #def(isExport: bool, name: string, annotation: #some(TypeExpr) | #none, value: Expr) | #typeDef(TypeDefinition) | #import(list(Import)) | #reExport(Import) | #expr(Expr) | #attribute(name: string, argument: #some(Expr) | #none) | #dimension(isExport: bool, name: string, storage: #some(TypeExpr) | #none, derived: #some(TypeExpr) | #none) | #unitDeclaration(isExport: bool, name: string, dimension: TypeExpr, multiple: #some(Expr) | #none)
```

What a top-level item is.

## `TypeDefinition`

```nanyx fragment
type TypeDefinition = (name: string, modifiers: list(TypeModifier), parameters: list((string, #some(member13) | #none)), body: member13)
```

A type definition: its name, its modifiers, its parameters, each with its constraint if it
writes one, and its body.

## `Statement`

```nanyx fragment
type Statement = (id: NodeId, span: Span, kind: member1)
```

A statement of a block.

## `StatementKind`

```nanyx fragment
type StatementKind = #def(isExport: bool, name: string, annotation: #some(member13) | #none, value: member10) | #typeDef(member0) | #import(list(Import)) | #use(member10) | #expr(member10) | #attribute(name: string, argument: #some(member10) | #none)
```

What a statement is.

## `Expr`

```nanyx fragment
type Expr = (id: NodeId, span: Span, kind: member9)
```

An expression. The span of a `#call`, `#pipe` or `#member` is the whole expression's, and its
`nameSpan` the name's.

## `ExprKind`

```nanyx fragment
type ExprKind = #literal(Literal) | #unit | #name(string) | #call(name: string, nameSpan: #some(Span) | #none, arguments: list(member10)) | #lambda(parameters: list((string, #some(member13) | #none)), body: member10, takesUnit: bool) | #contextNames(names: list((string, #some(member13) | #none, Span)), body: member10) | #binary(operator: string, operatorSpan: #some(Span) | #none, left: member10, right: member10) | #pipe(value: member10, name: string, nameSpan: #some(Span) | #none, arguments: list(member10)) | #block(list(member2)) | #match(values: list(member10), arms: list(member6)) | #except(value: member10, arms: list(member6)) | #tuple(list(member10)) | #record(list(member7)) | #list(list(member10)) | #tag(name: string, payload: #some(member10) | #none) | #if(condition: member10, whenTrue: member10, whenFalse: member10) | #member(target: member10, field: string, fieldSpan: #some(Span) | #none) | #contextMember(context: member13, member: string) | #contextCall(context: member13, member: string, arguments: list(member10)) | #typeValue(member13) | #useIn(value: member10, body: member10) | #bind(keyword: string, value: member10) | #return(member10) | #interpolated(list(member8))
```

What an expression is.

## `MatchArm`

```nanyx fragment
type MatchArm = (patterns: list(member5), body: member10)
```

An arm of a `match`: its patterns, one for each value matched, and its body.

## `RecordField`

```nanyx fragment
type RecordField = #named(string, member10) | #positional(member10)
```

A field of a record literal: `name = value`, or a value by its position.

## `StringPart`

```nanyx fragment
type StringPart = #text(string) | #expr(member10)
```

A part of an interpolated string: text as written, or an expression in braces.

## `Pattern`

```nanyx fragment
type Pattern = (id: NodeId, span: Span, kind: member4)
```

A pattern.

## `PatternKind`

```nanyx fragment
type PatternKind = #literal(Literal) | #name(string) | #wildcard | #unit | #else | #tuple(items: list(member5), hasRest: bool) | #constructor(name: string, patterns: list(member5)) | #members(members: list((string, member5)), hasRest: bool) | #list(items: list(member5), rest: #some(member5) | #none) | #listMiddle(before: list(member5), after: list(member5)) | #range(from: member10, to: member10, includesEnd: bool) | #guard(member10) | #tag(name: string, payload: #some(member5) | #none) | #argumentTag(name: string, arguments: member10, payload: #some(member5) | #none) | #and(list(member5)) | #template(list(member3))
```

What a pattern is. A list pattern's `rest` is the pattern after `...` at its end, and a
`#listMiddle` has its `...` between the patterns before it and those after. A `#range` is
`from..to`, or `from..<to` when it doesn't include its end.

## `TemplatePart`

```nanyx fragment
type TemplatePart = #text(string) | #hole(binder: member5, spec: #some(string) | #none)
```

A part of a string pattern, `"{name}: {age:d}"`: text, which matches itself, or a hole, with
the pattern that binds what it reads and its spec, if it has one.

## `TypeExpr`

```nanyx fragment
type TypeExpr = (id: NodeId, span: Span, kind: member12)
```

A type as written.

## `TypeExprKind`

```nanyx fragment
type TypeExprKind = #name(string) | #variable(string) | #hole | #unit | #tuple(list(member13)) | #record(list(member11)) | #openRecord(fields: list(member11), rest: #some(string) | #none) | #apply(name: string, arguments: list(member13)) | #function(input: member13, output: member13) | #tag(name: string, payload: #some(member13) | #none) | #union(list(member13)) | #intersection(list(member13)) | #contexts(list(member13)) | #withContexts(contexts: list(member13), inner: member13) | #constraint(name: string, inner: member13, predicate: member10) | #where(inner: member13, predicate: member10) | #typeOf(member10) | #typeKeyword | #contextKeyword | #namedArgument(name: string, value: member13) | #associated(context: member13, name: string) | #typeArgument(member13) | #product(member13, member13) | #quotient(member13, member13)
```

What a written type is.

## `TypeField`

```nanyx fragment
type TypeField = #field(name: string, isMutable: bool, annotation: #some(member13) | #none, default: #some(member10) | #none) | #attribute(name: string, argument: #some(member10) | #none, span: Span)
```

A field of a record type: a named field, with whether it is `mut`, its type and its default
value, or an attribute written before the field after it.

## `Module`

```nanyx fragment
type Module = list(TopLevelItem)
```

A module: its top-level items in the order written.

<!-- End of the generated reference. -->
