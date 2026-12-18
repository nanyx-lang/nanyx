/// A tag whose payload is unit is held as its code, as a tag without a payload is: `#some()` is `(id << 1) | 1`, the same
/// value `#some` would be, and never a cell. `IrType.heldPayload` gives such a tag no payload in its type, and this pass,
/// run on each function as it is lowered, takes the unit off the tags it makes and the patterns that take them apart, so
/// that no later pass sees a payload its type does not give.
module internal Transpiler.Wasm.CoreIrUnitPayloads

open Transpiler.Wasm.CoreIr

/// The payload of the tag `name` that a value of `ty` gives, as it is held.
let private payloadOf (ty: IrType) (name: string) : IrType option =
    match IrType.unfold ty with
    | IrTags tags -> tags |> List.tryPick (fun (tag, payload) -> if tag = name then payload else None)
    | _ -> None

/// `e` with each tag it makes with a unit payload made as its code, and each pattern on such a tag's payload taken off.
let rec erase (e: Expr) : Expr =
    // A pattern on a value of `ty`, and the variables it bound to a unit payload, which the arm's body binds to unit.
    let rec pattern (ty: IrType) (p: Pattern) : Pattern * Var list =
        match p with
        | PTag(name, Some inner) ->
            match payloadOf ty name with
            | Some payloadTy ->
                let inner, units = pattern payloadTy inner
                PTag(name, Some inner), units
            | None -> unitPayload name inner
        | PFields fields ->
            let types =
                match IrType.unfold ty with
                | IrRecord recordFields -> recordFields |> List.map snd
                | other -> internalError $"a pattern on the fields of '{IrType.show other}', which is not a record"
            let fields = fields |> List.map (fun (slot, inner) -> slot, pattern types.[slot] inner)
            PFields(fields |> List.map (fun (slot, (inner, _)) -> slot, inner)), fields |> List.collect (snd >> snd)
        | PList(elements, rest) ->
            let element =
                match IrType.unfold ty with
                | IrList element -> element
                | other -> internalError $"a list pattern on '{IrType.show other}'"
            let elements = elements |> List.map (pattern element)
            let rest = rest |> Option.map (pattern ty)
            PList(List.map fst elements, Option.map fst rest),
            List.collect snd elements @ (rest |> Option.map snd |> Option.defaultValue [])
        | PAll parts ->
            let parts = parts |> List.map (pattern ty)
            PAll(List.map fst parts), List.collect snd parts
        | PGuard(var, guard) -> PGuard(var, erase guard), []
        | PTag(_, None)
        | PWildcard
        | PInt _
        | PIntRange _
        | PFloat _
        | PBool _
        | PString _
        | PBind _ -> p, []
    // `#name(inner)` where the payload is unit, which the code says all of: the names `inner` binds are bound to unit,
    // and a guard in it is tested on the tag's code, which unit's value never reads.
    and unitPayload (name: string) (inner: Pattern) : Pattern * Var list =
        let rec parts (p: Pattern) : Pattern list * Var list =
            match p with
            | PBind var -> [], [ var ]
            | PAll inner -> inner |> List.map parts |> fun all -> List.collect fst all, List.collect snd all
            | PGuard(var, guard) -> [ PGuard(var, erase guard) ], []
            | PWildcard -> [], []
            | other -> internalError $"the pattern {other} on the unit payload of `#{name}`"
        match parts inner with
        | [], units -> PTag(name, None), units
        | guards, units -> PAll(PTag(name, None) :: guards), units
    let bindUnits (units: Var list) (body: Expr) =
        List.foldBack (fun (var: Var) rest -> Expr.make (Let(var, Expr.make (Atom AUnit) IrUnit, rest)) rest.Type) units body
    let kind =
        match e.Kind with
        | MakeTag(name, payload) when atomType payload = IrUnit -> Atom(ATag name)
        | Let _
        | Do _ ->
            // A chain is walked in a loop, so that a long one cannot overflow the stack.
            let links, last = Chain.split e
            let mapped =
                links
                |> List.map (fun link ->
                    match link.Kind with
                    | Let(v, value, _) -> { link with Kind = Let(v, erase value, link) }
                    | Do(value, _) -> { link with Kind = Do(erase value, link) }
                    | _ -> internalError "a chain's link that is neither a let nor a do")
            (Chain.rebuild Chain.relink mapped (erase last)).Kind
        | If(condition, ifTrue, ifFalse) -> If(condition, erase ifTrue, erase ifFalse)
        | Match(scrutinees, arms) ->
            Match(
                scrutinees,
                arms
                |> List.map (fun arm ->
                    let patterns = List.map2 (fun (scrutinee: Var) p -> pattern scrutinee.Type p) scrutinees arm.Patterns
                    { Patterns = List.map fst patterns; Body = bindUnits (List.collect snd patterns) (erase arm.Body) })
            )
        | ForEach loop -> ForEach { loop with Body = erase loop.Body }
        | While loop -> While { loop with Condition = erase loop.Condition; Body = erase loop.Body }
        | kind -> kind
    { e with Kind = kind }

/// `func` with its tags' unit payloads taken off.
let eraseIn (func: Function) : Function = { func with Body = erase func.Body }
