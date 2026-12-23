/// What a module exports whose type names a nominal type or context the module keeps to itself (NYX0122): code outside
/// the module could be given a value of the type, or be asked for an instance of the context, without being able to
/// name it in a signature of its own.
module internal NyxCompiler.ExposedTypes

open Parser.Program
open NyxCompiler

/// The last part of a dotted name: `StringBuilder` of `strings.StringBuilder`.
let private lastPart (name: string) =
    match name.LastIndexOf '.' with
    | -1 -> name
    | dot -> name.Substring(dot + 1)

/// The nominal types and contexts `module'` declares without `export`, by name, each with its declaration. A structural
/// type is left out: a reader outside the module can write what it stands for.
let private unexportedNominals (module': Module) : Map<string, TopLevelItem> =
    module'
    |> List.choose (fun item ->
        match item.Kind with
        | Def (TypeDef(name, modifiers, _, _)) when TypeDefModifier.isNominal modifiers && not (List.contains Export modifiers) && not (SourceSpan.isNone item.Span) ->
            Some (name, item)
        | _ -> None)
    |> Map.ofList

/// Each place in `typeExpr` that names one of `hidden`, with the name, the first place for each name.
let private namedIn (hidden: Map<string, TopLevelItem>) (typeExpr: TypeExpr) : (string * SourceSpan) list =
    let rec walk (typeExpr: TypeExpr) =
        let here =
            match typeExpr.Kind with
            | TypeName name
            | TypeApply(name, _) when hidden.ContainsKey name -> [ name, typeExpr.Span ]
            | _ -> []
        here @ (TypeExpr.children typeExpr |> List.collect walk)
    walk typeExpr |> List.distinctBy fst

/// The names among `hidden` that `ty` names: a nominal type of the module `origin` by its identity, or a context by its
/// name. What a nominal type is made from is not looked into: if that type is exported, its own declaration is checked.
let private namedInType (origin: ModuleOrigin) (hidden: Map<string, TopLevelItem>) (ty: Ty) : string list =
    let rec walk (ty: Ty) =
        match ty with
        | TyNominal(id, args, _, _) ->
            (if id.Home = origin && hidden.ContainsKey id.Name then [ id.Name ] else []) @ List.collect walk args
        | TyApply(name, args) -> (if hidden.ContainsKey name then [ name ] else []) @ List.collect walk args
        | _ -> Ty.children ty |> List.collect walk
    walk ty |> List.distinct

/// The error for `exposed`, an exported definition or type, whose type or definition, `part`, names the nominal type or
/// context `hidden` declares, at `span`, with the fix that exports it.
let private diagnostic (part: string) (exposed: string) (hidden: TopLevelItem) (name: string) (span: SourceSpan) =
    let shown = lastPart name
    let kind =
        match hidden.Kind with
        | Def (TypeDef(_, modifiers, _, _)) when List.contains Context modifiers -> "context"
        | _ -> "type"
    { Diagnostics.at
          DiagnosticCodes.ExposedUnexportedType
          span
          $"'{exposed}' is exported, but {part} names '{shown}', a {kind} the module doesn't export: mark '{shown}' `export`, or don't export '{exposed}'" with
        Fixes = [ { Title = $"Export '{shown}'"; Edits = [ { Span = { hidden.Span with End = hidden.Span.Start }; NewText = "export " } ] } ] }
    |> Diagnostics.about shown
    |> Diagnostics.withRelated hidden.Span $"'{shown}' is declared here"

/// The errors for what `module'`, from `origin`, exports whose type names a nominal type or context it doesn't export:
/// a definition's signature where it writes one, or else the type `inferred` gives it, and an exported type's
/// definition, unless the type is private and so shows nothing of it outside the module. A definition in a
/// `module name =` block is named as the block names it.
let errors (origin: ModuleOrigin) (inferred: string -> Ty option) (module': Module) : Diagnostic list =
    let hidden = unexportedNominals module'
    if hidden.IsEmpty then []
    else
        let shortName (moduleName: string) (name: string) =
            if moduleName <> "" && name.StartsWith(moduleName + ".") then name.Substring(moduleName.Length + 1) else name
        let typeExprErrors (part: string) (exposed: string) (typeExprs: TypeExpr list) =
            typeExprs
            |> List.collect (namedIn hidden)
            |> List.distinctBy fst
            |> List.map (fun (name, span) -> diagnostic part exposed hidden.[name] name span)
        (("", []), module')
        ||> List.fold (fun (moduleName, found) item ->
            match item.Kind with
            | ModuleDecl(_, name) -> name, found
            | _ when SourceSpan.isNone item.Span -> moduleName, found
            // Only the compiler's own root imports the stand-in of a part of the program.
            | Def (ValueDef(_, name, _, _)) when Attributes.isStandIn name -> moduleName, found
            | Def (ValueDef(true, name, Some signature, _)) ->
                moduleName, found @ typeExprErrors "its type" (shortName moduleName name) [ signature ]
            | Def (ValueDef(true, name, None, _)) ->
                let exposed = shortName moduleName name
                let errors =
                    inferred name
                    |> Option.map (namedInType origin hidden)
                    |> Option.defaultValue []
                    |> List.map (fun hiddenName -> diagnostic "its type" exposed hidden.[hiddenName] hiddenName item.Span)
                moduleName, found @ errors
            | Def (TypeDef(name, modifiers, parameters, body)) when List.contains Export modifiers && not (List.contains Private modifiers) ->
                let part = if List.contains Context modifiers then "a member" else "its definition"
                let written = body :: (parameters |> List.choose snd)
                moduleName, found @ typeExprErrors part (shortName moduleName name) written
            | _ -> moduleName, found)
        |> snd
