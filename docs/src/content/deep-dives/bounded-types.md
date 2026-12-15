---
title: "Bounded types"
description: "How the compiler reads, implies and checks a type's bound"
order: 24.2
---

A type can say which contexts its parameters must have, its bound: `type [Num(a)] Length(a) = (base: a)` ([Bounded
types](../language-guide/contexts#bounded-types)). This page says how the compiler reads the bound, implies it where the type
is named, and checks the type's arguments against it. What is still to come is on the [Work in
progress](../work-in-progress/bounded-type-parameters) page.

# Reading it

The parser reads the bound between `type` and the name (`DescentTopLevel.typeBound`) into a `TypeDefModifier.Bound`:
each context as a `BoundContext`, its name, the names it is applied to and where it is written. The formatter writes it
back in the same place, and the linter API has it as `#bound` of `TypeModifier`. Registering the type copies it to
`TypeDefInfo.Bound`, so a type imported from another module or package keeps its bound.

`TypeBounds.definitionErrors`, run with the type definition's other checks (`DefAnnotations.typeDefErrors`), reports a
bound that isn't contexts of the type's own parameters as NYX0326: a name that isn't a context, a context applied to
none of the parameters or to a name that isn't one, a context given the wrong number of types, and a bound on a
context's own declaration.

# Implying it

Before the module is checked, `BoundSignatures.ofModule` reads it as the compiler will check it, next to the pass that
does the same for dimensions (`DimensionSignatures`), and before a context's associated types are written out
(`AssociatedTypes`):

- **Types that hold one.** A type whose body names a bounded type at its own parameters, `Length(a)` in
  `type Span(a) = (start: Length(a), end: Length(a))`, is given that bound as a `Bound` modifier of its own, at the
  place the bounded type is written. A type inherits from types the module defines and from those its imports bring in,
  and from types that inherit in turn, until nothing more is inherited.
- **Signatures.** A def's signature that is a function's, top-level, local or attached to a type, is given each
  context the bounded types it names imply where their arguments hold a type variable, unless it writes the context
  already: `def total: list(Length(a)) -> Length(a)` is read as `[Num(a)] list(Length(a)) -> Length(a)`. From there it
  is an ordinary written context: the body can use its members, a call passes the instance, and hover and `nanyx check`
  write it out.

# Checking the arguments

Once the module is inferred, every instance is known, and `TypeBounds` checks two things against the bounds, reporting
NYX0327:

- **Written types** (`writtenErrors`): every `Length(T)` written in the module whose arguments hold no type variable,
  found with `SyntaxTree.writtenTypes`, resolved with `typeExprToTy` and its arguments read off the `TyAlias` or
  `TyNominal` it gives.
- **Constructor calls** (`constructorErrors`): a call of a bounded type's constructor records the type it made in
  `InferState.PendingBounds` (`InferCalls`), whose arguments are read once the module's constraints have settled them.

An argument meets a context of the bound only with an instance the type gives itself
(`ContextInstances.hasInstanceFromType`): one made of the definitions attached to it for each of the context's members,
or the compiler's own for a well-known context, such as `ToString(int)`. An instance a `use` loads doesn't count, since
it can have effects that an implied bound would hide.
