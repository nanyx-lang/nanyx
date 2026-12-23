namespace NyxCompiler

open Parser.Program

/// What the value of a field of a `.nyxp` manifest is, as far as the editor's hover and completion need to know (see
/// `ManifestEditing`).
type ManifestShape =
    /// A record with these fields.
    | FieldsOf of ManifestField list
    /// A list of values of this shape: `dependencies` is a list of records.
    | ListOf of ManifestShape
    /// A record that sets rules' severities, each field a rule and its value a severity tag, `(unusedBindings =
    /// #error)`: the rules are these, where they are known.
    | Severities of Rule list
    /// The settings a program gives its host, which the host's own manifest declares, with their defaults (see
    /// `HostSettings`).
    | SettingsOfHost
    /// A tag, one of these, written without their `#`.
    | TagOf of string list
    /// Anything else: a string, a number, `true` or `false`, a list of strings.
    | Plain

/// A field of a manifest's record: its name, its type as hover writes it, what it is, in Markdown, and its shape.
and ManifestField =
    { Name: string
      Type: string option
      Description: string
      Shape: ManifestShape }

/// The fields of a `.nyxp` manifest, each with what it is, as `nanyx/manifest` declares them: the fields of the types a
/// manifest is a literal of (see `ManifestTypes`), with their doc comments. The `settings` a host or a linter takes,
/// and the attributes a host names, which the types leave out, are added to the records that take them, until a
/// manifest's settings are typed too (#2746).
module ManifestFields =
    /// The compile of `nanyx/manifest`, from the checked library, made the first time it is asked for.
    let private manifestModule = lazy (Compiler.compileStandardLibraryModuleReporting CompileListener.none "manifest")

    let private settings (description: string) (shape: ManifestShape) =
        { Name = "settings"; Type = None; Description = description; Shape = shape }

    /// The fields of a record of the type `typeName` of `nanyx/manifest` that the type leaves out: its `settings`, if it
    /// takes them, and a host's `entries`.
    let private untypedOf (typeName: string) =
        match typeName with
        | "Linter" ->
            [ settings
                    "The linter's settings: `rules` sets its rules' severities, as `(rules = (unusedBindings = #error))`."
                    (FieldsOf
                        [ { Name = "rules"
                            Type = None
                            Description = "The severities of the linter's rules, by id, each `#error`, `#warning`, `#info`, `#hint` or `#off`."
                            Shape = Severities [] } ]) ]
        | "HostEntry" -> [ settings "The settings the host takes, which its manifest declares with their defaults, as the HTTP host's `(port = 8080)`." SettingsOfHost ]
        | "HostDeclaration" ->
            [ settings "The settings a program may give the host in its own manifest's `host`, each with its default: `(port = 3000)`." Plain
              { Name = HostPackages.entriesField
                Type = None
                Description =
                  "The attributes that mark a program's entry points, each `#one`, or `#optional` if a program may leave it out: `(model = #one, view = #one)`. Without it, there is one, `@entry`."
                Shape = Plain } ]
        | _ -> []

    /// The type `ty` a field of a record is declared as, unwrapped from the `#some` that holds it if `optional`.
    let private declared (optional: bool) (ty: Ty) =
        match Unifier.unalias ty with
        | TyUnion members when optional -> members |> List.tryPick (function TyTag("some", Some payload) -> Some payload | _ -> None) |> Option.defaultValue ty
        | _ -> ty

    /// The type definition `nanyx/manifest` names `name`, however its type definitions qualify it.
    let private typeNamed (typed: TypedModule) (name: string) =
        let own = name.Substring(name.LastIndexOf '.' + 1)
        typed.TypeDefs |> Map.tryFind name |> Option.orElse (typed.TypeDefs |> Map.tryPick (fun key info -> if key.EndsWith $".{own}" || key = own then Some info else None))

    /// The fields of the record type `info`, named `name`, in the order it declares them, each with its doc comment.
    let rec private recordFields (typed: TypedModule) (name: string) (info: TypeDefInfo) : ManifestField list =
        match Unifier.unalias info.Underlying with
        | TyRecord(fields, order) ->
            let names = order.Names @ (fields.Keys |> Seq.filter (fun field -> not (List.contains field order.Names)) |> List.ofSeq)
            let docs = typed.Docs.Value.Parts
            let own =
                names
                |> List.choose (fun field ->
                    fields
                    |> Map.tryFind field
                    |> Option.map (fun ty ->
                        let ty = declared (info.OptionalFields.Contains field) ty
                        { Name = field
                          Type = Some(Unifier.tyToDisplayStringIn typed.TypeDefs Ascii ty)
                          Description = info.Symbol |> Option.bind (fun symbol -> docs |> Map.tryFind (symbol, field)) |> Option.map _.Text |> Option.defaultValue ""
                          Shape = shapeOf typed ty }))
            own @ untypedOf (name.Substring(name.LastIndexOf '.' + 1))
        | _ -> []

    /// What a value of the type `ty` is, as far as the editor goes: a record of `nanyx/manifest`, a list, or a tag.
    and private shapeOf (typed: TypedModule) (ty: Ty) : ManifestShape =
        match ty with
        | TyAlias(name, _, _) when (typeNamed typed name |> Option.exists (fun info -> match Unifier.unalias info.Underlying with TyRecord _ -> true | _ -> false)) ->
            FieldsOf(recordFields typed name (typeNamed typed name).Value)
        | _ ->
            match Unifier.unalias ty with
            | Lists.ListType element -> ListOf(shapeOf typed element)
            | TyUnion members -> TagOf(members |> List.choose (function TyTag(tag, _) -> Some tag | _ -> None))
            | TyTag(tag, _) -> TagOf [ tag ]
            | _ -> Plain

    /// The fields of a manifest, from `nanyx/manifest`'s `Manifest`, made the first time they are asked for.
    let manifest : Lazy<ManifestField list> =
        lazy
            (match manifestModule.Value.Typed with
             | Some typed -> typeNamed typed "Manifest" |> Option.map (recordFields typed "Manifest") |> Option.defaultValue []
             | None -> [])
