namespace NyxCompiler

open Parser.Program

/// A local def whose value holds a function but is not itself a lambda, such as `def r = (f = { x -> [x, x] })`,
/// `def (f, g) = ({ x -> x }, 1)` or `def g = h`. The backend lowers a local def generic in variables of its own apart
/// for each type it is used at only where its value is a lambda (see `CoreIrLowerLocals`); any other value is
/// lowered once, so a function it holds is compiled once too. A local def is therefore not generalised over the type
/// variables of a function its value holds unless the value is a lambda: each use of it is at the one type its other
/// uses settle, and a use at another is a type error (#4003).
module FunctionsInValues =
    /// The type variables in `ty`, but for those among a function's contexts, which say what it may do and where, not
    /// what it is compiled for: a scope a context variable stands for is shared with the def's, as `def go = start`'s
    /// with a `memory` block it starts a task in.
    let rec private typeVariables (ty: Ty) : Set<int> =
        match ty with
        | TyVar var -> Set.singleton var.Id
        | TyAlias(_, _, underlying) -> typeVariables underlying
        | TyFunc(input, output, _) -> Set.union (typeVariables input) (typeVariables output)
        | _ -> Ty.children ty |> List.map typeVariables |> Set.unionMany

    /// The type variables of the inputs and results of the functions a value of `ty` holds, through the types its
    /// nominal types stand for.
    let rec functionVariables (ty: Ty) : Set<int> =
        match ty with
        | TyFunc _ -> typeVariables ty
        | _ -> Ty.children ty |> List.map functionVariables |> Set.unionMany

    /// `scheme`, the type of a local def whose value is `value`, without the variables it is not generalised over.
    let restrict (value: Expression) (scheme: TypeScheme) : TypeScheme =
        match value.Kind with
        | Lambda _ -> scheme
        | _ -> { scheme with Quantified = Set.difference scheme.Quantified (functionVariables scheme.Type) }
