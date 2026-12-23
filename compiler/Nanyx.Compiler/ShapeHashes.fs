namespace NyxCompiler

open Parser.Program

/// The shape hashes of a development build: a hash of the structure of each type the program's host carries across a
/// reload, which `nanyx run` writes into the module for the host's runner to compare with the last build's (see the
/// Hot reloading page of the docs). The types are what the variables of the host's `run` stand for at the program's
/// `@entry`, in the order they first appear in `run`'s parameter: the browser host's model, `m`, then its message, `a`.
module ShapeHashes =
    /// The structure of `ty` as text, the same for two types that read the same values: a record's fields by name, a
    /// union's tags by name, each with its type, and aliases and nominal types looked through. A type met again inside
    /// itself is written by its name.
    let rec private shapeOf (within: Set<string>) (ty: Ty) : string =
        let again (key: string) (name: string) (inner: unit -> string) =
            if within.Contains key then $"@{name}" else inner ()
        let parts (items: Ty list) = items |> List.map (shapeOf within) |> String.concat ", "
        match ty with
        | TyAlias(name, args, _) ->
            let key = $"{name}({parts args})"
            again key name (fun () -> shapeOf (within.Add key) (Unifier.unalias ty))
        | TyNominal(id, args, _, _) ->
            let key = $"{id.Name}({parts args})"
            again key id.Name (fun () -> shapeOf (within.Add key) (RecursiveNominals.underlying ty))
        | TyRecord(fields, _) ->
            let written = fields |> Map.toList |> List.map (fun (name, fieldTy) -> $"{name}: {shapeOf within fieldTy}")
            "(" + String.concat ", " written + ")"
        | TyTag(name, None) -> $"#{name}"
        | TyTag(name, Some payload) -> $"#{name}({shapeOf within payload})"
        | TyUnion items -> items |> List.map (shapeOf within) |> List.sort |> String.concat " | "
        | TyApply(name, args) -> $"{name}({parts args})"
        | TyPrimitive name -> name
        | TyFunc(input, result, _) -> $"{shapeOf within input} -> {shapeOf within result}"
        | other -> Unifier.tyToString other

    /// The hash of `ty`'s structure, as 16 hexadecimal digits.
    let hashOf (ty: Ty) : string =
        let bytes = System.Text.Encoding.UTF8.GetBytes(shapeOf Set.empty ty)
        System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData bytes).Substring(0, 16).ToLowerInvariant()

    /// What each variable of `generic` stands for in `instance`, the same type with them filled in, in the order they
    /// first appear.
    let private bindings (generic: Ty) (instance: Ty) : Ty list =
        let rec walk (found: (int * Ty) list) (generic: Ty) (instance: Ty) =
            match generic, instance with
            | TyVar var, _ -> if found |> List.exists (fst >> (=) var.Id) then found else found @ [ var.Id, instance ]
            | TyAlias _, _
            | _, TyAlias _ -> walk found (Unifier.unalias generic) (Unifier.unalias instance)
            | TyFunc(input, result, _), TyFunc(instanceInput, instanceResult, _) -> walk (walk found input instanceInput) result instanceResult
            | TyRecord(fields, _), TyRecord(instanceFields, _) ->
                fields
                |> Map.fold (fun found name fieldTy ->
                    match instanceFields |> Map.tryFind name with
                    | Some instanceField -> walk found fieldTy instanceField
                    | None -> found) found
            | TyApply(name, args), TyApply(instanceName, instanceArgs) when name = instanceName && args.Length = instanceArgs.Length ->
                List.fold2 walk found args instanceArgs
            | _ -> found
        walk [] generic instance |> List.map snd

    /// The shape hashes of the program `typed` is the root of: one for each variable of its host's `run`'s parameter,
    /// as the types they stand for at its `@entry`, in order; none if it has no `@entry`.
    let ofEntry (typed: TypedModule) : string list =
        let call =
            typed.Module
            |> List.tryPick (fun item ->
                match item.Kind with
                | Expr({ Kind = FunctionCall(callee, _, [ _ ]) } as call) when Hosts.isRun callee -> Some (call, callee)
                | _ -> None)
        match call |> Option.bind (fun (call, run) -> typed.Types |> Map.tryFind run |> Option.map (fun generic -> call, generic)) with
        | Some (call, generic) ->
            match typed.CalleeTypes |> Map.tryFind call.Id, Unifier.unalias generic with
            | Some instance, TyFunc(parameter, _, _) ->
                match Unifier.unalias instance with
                | TyFunc(instanceParameter, _, _) -> bindings parameter instanceParameter |> List.map hashOf
                | _ -> []
            | _ -> []
        | None -> []
