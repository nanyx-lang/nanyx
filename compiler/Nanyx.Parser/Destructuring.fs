/// Destructuring defs, `def (x, y) = value` and `def Money(pence) = m`, desugared into plain defs as they are parsed.
[<AutoOpen>]
module Parser.Program.Destructuring

open Parser.Program

// `def (x, y) = value`, or `def x, y = value` without the brackets, binds each element of a tuple. It is desugared
// in the parser into a binding of the whole value plus one `def` per element (`def x = __tuple.0`), so the rest of
// the compiler only ever sees plain defs. This form takes only names, `_` and nested tuples, which cannot fail to
// match; any other pattern, `(x, ...)` among them, is bound through a match instead (see `matchingBindings`). The whole value is bound to
// `temp`, a made-up name (see `DestructuringSyntax.temp`). Each def reads `temp` through nodes of its own, since the
// type checker records a type for each node, and each def is at a type of its own where `temp`'s is generic (#4003).
let internal destructuringBindings (temp: Identifier) (pattern: Pattern) (value: Expression) : (Identifier * Expression) list option =
    let rec bind (pattern: Pattern) (source: unit -> Expression) =
        match pattern.Kind with
        | IdentifierPattern name -> Some [ name, source () ]
        | WildcardPattern -> Some []
        | TuplePattern(elements, false) ->
            elements
            |> List.mapi (fun index element -> bind element (fun () -> Expression.from value (MemberAccess(source (), string index, None))))
            |> List.fold (fun acc next ->
                match acc, next with
                | Some bound, Some more -> Some (bound @ more)
                | _ -> None) (Some [])
        | _ -> None
    bind pattern (fun () -> Expression.from value (IdentifierExpr temp))
    |> Option.map (fun bindings -> (temp, value) :: bindings)

// `def pattern = value` with any other pattern (`def Money(pence) = m`, `def [first, ...rest] = xs`,
// `def #some(x) = get(key)`) is a match with one arm: the whole value is bound to a temporary under the name
// the tuple form uses, as the match's result, which is the tuple of the names the pattern binds, and then one
// `def` per name takes its element. Whether the pattern is total is for the type checker to say, as it does
// for any other match.
let internal matchingBindings (temp: Identifier) (pattern: Pattern) (names: Identifier list) (value: Expression) : Expression * (Identifier * Expression) list =
    let made kind = Expression.from value kind
    let body =
        match names with
        | [] -> made UnitExpr
        | [ single ] -> made (IdentifierExpr single)
        | several -> made (TupleExpr (several |> List.map (fun name -> made (IdentifierExpr name))))
    let matched = made (Match([ value ], [ [ pattern ], body ]))
    let bindings =
        match names with
        | [ single ] -> [ single, made (IdentifierExpr temp) ]
        | several -> several |> List.mapi (fun index name -> name, made (MemberAccess(made (IdentifierExpr temp), string index, None)))
    body, (temp, matched) :: bindings
