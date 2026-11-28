/// Types compared and hashed as keys of the backend's memos (see `CoreIrLowerTypes.toIrTypeIn`): as F#'s structural
/// equality compares them, but stopping at a part two types share, the same instance, which a substitution leaves
/// where it replaced nothing (see `CoreIrLowerTypes.substitute`), and hashing only their outer levels. A program's
/// types hold whole syntax trees, through aliases and nominal types, and comparing and hashing every node of them at
/// each lookup took a third of `nanyx.lint`'s lint build's compile (#3276).
module internal Transpiler.Wasm.TypeIdentity

open NyxCompiler

/// How many pairs of types this thread has compared part by part, rather than found to be one instance: for a test,
/// which counts them.
let private compared = new System.Threading.ThreadLocal<int64>(fun () -> 0L)

/// How many pairs of types this thread has compared part by part (see `compared`).
let comparedCount () = compared.Value

/// Whether `a` and `b` are equal as F#'s structural equality has it, each pair of parts that is one instance equal
/// without looking into it.
let rec equal (a: Ty) (b: Ty) : bool =
    obj.ReferenceEquals(a, b)
    || (compared.Value <- compared.Value + 1L
        match a, b with
        | TyVar x, TyVar y -> x = y
        | TyPrimitive x, TyPrimitive y -> x = y
        | TyNominal(id, args, underlying, facts), TyNominal(id', args', underlying', facts') ->
            id = id' && facts = facts' && all args args' && equal underlying underlying'
        | TyFunc(input, output, contexts), TyFunc(input', output', contexts') ->
            equal input input' && equal output output' && all contexts contexts'
        | TyRecord(fields, order), TyRecord(fields', order') -> order = order' && sameFields fields fields'
        | TyOpenRecord(fields, row), TyOpenRecord(fields', row') -> row = row' && sameFields fields fields'
        | TyTag(name, payload), TyTag(name', payload') ->
            name = name'
            && (match payload, payload' with
                | Some p, Some p' -> equal p p'
                | None, None -> true
                | _ -> false)
        | TyApply(name, args), TyApply(name', args') -> name = name' && all args args'
        | TyUnion items, TyUnion items' -> all items items'
        | TyAlias(name, args, underlying), TyAlias(name', args', underlying') ->
            name = name' && all args args' && equal underlying underlying'
        | TyRecursive(body, args), TyRecursive(body', args') -> equal body body' && all args args'
        | TySelf args, TySelf args' -> all args args'
        | TyParam index, TyParam index' -> index = index'
        | TyMember(index, args), TyMember(index', args') -> index = index' && all args args'
        | TyGroup(selected, members), TyGroup(selected', members') ->
            selected = selected'
            && members.Length = members'.Length
            && List.forall2 (fun (m: GroupMember) (m': GroupMember) -> m.Name = m'.Name && m.Nominal = m'.Nominal && equal m.Body m'.Body) members members'
        | TyScope scope, TyScope scope' -> equal scope scope'
        | TyContexts contexts, TyContexts contexts' -> all contexts contexts'
        | TyMeasure(dimension, storage), TyMeasure(dimension', storage') -> dimension = dimension' && equal storage storage'
        | _ -> false)

and private all (tys: Ty list) (tys': Ty list) = tys.Length = tys'.Length && List.forall2 equal tys tys'

and private sameFields (fields: Map<string, Ty>) (fields': Map<string, Ty>) =
    fields.Count = fields'.Count
    && Seq.forall2 (fun (KeyValue(name, ty)) (KeyValue(name', ty')) -> name = name' && equal ty ty') fields fields'

/// How many levels of a type `hash` reads: enough to tell a program's types apart, few enough that a syntax tree's
/// costs no more than a small type.
let private depth = 6

/// A hash of `ty` from its outer `depth` levels: what kind of type each node is and the names it holds. It reads
/// nothing `equal` doesn't, so types `equal` finds equal hash the same.
let hash (ty: Ty) : int =
    let combine (h: int) (part: int) = h * 31 + part
    let rec hashAt (level: int) (ty: Ty) =
        if level = 0 then 0
        else
            let inner = hashAt (level - 1)
            let many (tys: Ty list) = tys |> List.fold (fun h ty -> combine h (inner ty)) 17
            match ty with
            | TyVar v -> combine 1 (Operators.hash v)
            | TyPrimitive name -> combine 2 (Operators.hash name)
            | TyNominal(id, args, _, _) -> combine (combine 3 (Operators.hash id)) (many args)
            | TyFunc(input, output, contexts) -> combine (combine (combine 4 (inner input)) (inner output)) contexts.Length
            | TyRecord(fields, _) -> fields |> Seq.fold (fun h (KeyValue(name, fieldTy)) -> combine (combine h (Operators.hash name)) (inner fieldTy)) 5
            | TyOpenRecord(fields, _) -> fields |> Seq.fold (fun h (KeyValue(name, _)) -> combine h (Operators.hash name)) 6
            | TyTag(name, payload) -> combine (combine 7 (Operators.hash name)) (payload |> Option.map inner |> Option.defaultValue 0)
            | TyApply(name, args) -> combine (combine 8 (Operators.hash name)) (many args)
            | TyUnion items -> combine 9 (many items)
            | TyAlias(name, args, _) -> combine (combine 10 (Operators.hash name)) (many args)
            | TyRecursive(body, args) -> combine (combine 11 (inner body)) (many args)
            | TySelf args -> combine 12 (many args)
            | TyParam index -> combine 13 index
            | TyMember(index, args) -> combine (combine 14 index) (many args)
            | TyGroup(selected, members) -> combine (combine 15 selected) members.Length
            | TyScope scope -> combine 16 (inner scope)
            | TyContexts contexts -> combine 17 contexts.Length
            | TyMeasure(dimension, storage) -> combine (combine 18 (Operators.hash dimension)) (inner storage)
    hashAt depth ty

/// `equal` and `hash`, for a dictionary keyed by types.
let comparer =
    { new System.Collections.Generic.IEqualityComparer<Ty> with
        member _.Equals(a, b) = equal a b
        member _.GetHashCode ty = hash ty }
