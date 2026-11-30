namespace NyxCompiler

open Parser.Program

/// The error for a tag pattern that reads a payload with named fields by position, `#node(l, v)` for a
/// `#node(left: int, value: int)`. A name the payload has no field of is read by position, and the payload has no
/// positional fields, so the arm can't match. It is reported at the pattern, from the scrutinee's type as it is before
/// the arms add their constraints, rather than wherever the mismatch the arms make would come out (#3360).
module internal PayloadFieldArms =
    /// The names of the fields of `fields`, in the order the record writes them.
    let private fieldNames (fields: Map<string, Ty>) (FieldOrder order) =
        let ordered = order |> List.filter fields.ContainsKey
        ordered @ (fields.Keys |> Seq.filter (fun name -> not (List.contains name ordered)) |> List.ofSeq)

    /// Whether a field's name is a position's, as a tuple's are.
    let private isPositional (name: string) = name |> Seq.forall System.Char.IsDigit

    /// The error at `span` for the pattern of `#tagName` whose `elements` read the fields `names` by position.
    let private readByPosition (span: SourceSpan) (tagName: string) (names: string list) (elements: Pattern list) : Diagnostic =
        let quoted = names |> List.map (sprintf "'%s'")
        let listed =
            match quoted with
            | [ only ] -> only
            | many -> String.concat ", " (List.truncate (many.Length - 1) many) + " and " + List.last many
        let bound = elements |> List.choose (function Kind (IdentifierPattern name) -> Some name | _ -> None)
        let renamed =
            if bound.Length = elements.Length && bound.Length = names.Length then
                let fields = List.map2 (sprintf "%s = %s") names bound |> String.concat ", "
                $" or `#{tagName}({fields})`"
            else ""
        let message =
            $"""The payload of #{tagName} has named fields, {listed}, and no fields by position, so its pattern names them: write `#{tagName}({String.concat ", " names})`{renamed}"""
        Diagnostics.at DiagnosticCodes.TypeMismatch span message

    /// The errors for tag patterns in `pattern`, matched against a value of type `ty`, whose payload pattern reads a
    /// field the payload doesn't have by position, looking into the payloads of the tags it names.
    let rec private check (ty: Ty) (pattern: Pattern) : Diagnostic list =
        match pattern.Kind with
        | TagPattern(tagName, Some payload) ->
            match UnknownTagArms.closedTags ty |> Option.bind (List.tryFind (fst >> (=) tagName)) with
            | Some (_, Some payloadTy) -> checkPayload tagName pattern.Span payloadTy payload
            | _ -> []
        | AndPattern parts -> parts |> List.collect (check ty)
        | _ -> []

    and private checkPayload (tagName: string) (span: SourceSpan) (payloadTy: Ty) (payload: Pattern) : Diagnostic list =
        match payload.Kind, UnknownTagArms.unwrap payloadTy with
        | TuplePattern(elements, _), TyRecord(fields, order) when not fields.IsEmpty && not (fields.Keys |> Seq.forall isPositional) ->
            let names = fields.Keys |> Set.ofSeq
            let read = elements |> List.mapi (fun index element -> Pattern.tupleElementField names index element, element)
            if read |> List.forall (fst >> names.Contains) then
                read |> List.collect (fun (name, element) -> check fields.[name] element)
            else
                [ readByPosition span tagName (fieldNames fields order) elements ]
        | _ -> check payloadTy payload

    /// The errors for the tag patterns of `arms` that read a named payload by position, where the scrutinee at their
    /// position is of the type in `scrutineeTypes` resolved before the arms add their constraints.
    let ofArms (scrutineeTypes: Ty list) (arms: MatchArm list) : Diagnostic list =
        arms
        |> List.collect (fun (patterns, _) ->
            List.zip (List.truncate scrutineeTypes.Length patterns) (List.truncate patterns.Length scrutineeTypes)
            |> List.collect (fun (pattern, ty) -> check ty pattern))
