/// Two types of one name, which an error would write alike: `expected: int -> Html(Msg)`, `found: int -> Html(Msg)`,
/// where each `Msg` is another module's.
module internal NyxCompiler.Namesakes

/// Each type in `ty`, at any depth, that is written by a name, as it is written, `Html(Msg)`, with what tells it from
/// another written so: an alias's definition, or a nominal type's identity. What a nominal type or an alias is made of is not looked into, since it isn't
/// written.
let rec private named (ty: Ty) : (string * string) list =
    let write = Unifier.tyToDisplayString Source
    match ty with
    | TyAlias(_, args, _) -> (write ty, $"`{write (Unifier.unalias ty)}`") :: List.collect named args
    | TyNominal(id, args, _, _) -> (write ty, $"defined in {Unifier.moduleText id.Home}") :: List.collect named args
    | _ -> Ty.children ty |> List.collect named

/// The lines that tell apart each two types that `expected` and `found` write alike, for the end of an error that
/// writes both: none if whatever is written alike is one type.
let lines (expected: Ty) (found: Ty) : string =
    let expected, found = List.distinct (named expected), List.distinct (named found)
    expected
    |> List.choose (fun (name, definition) ->
        found
        |> List.tryFind (fun (other, otherDefinition) -> other = name && otherDefinition <> definition)
        |> Option.filter (fun _ -> not (List.contains (name, definition) found))
        |> Option.map (fun (_, otherDefinition) -> $"\n  the two '{name}' are different types: the one expected is {definition}, and the one found is {otherDefinition}"))
    |> String.concat ""
