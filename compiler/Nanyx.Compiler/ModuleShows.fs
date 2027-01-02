namespace NyxCompiler

open System.IO
open Parser.Program
open Nanyx.Engine

/// What a module shows the modules that import it: all that the check of an importer takes from it (see Step 2.5, in
/// The compiler's architecture). It holds the module's exports, their types and what comes with them, and nothing of
/// a body, so an edit to a body leaves it as it was, and an importer that stood on it still stands.
///
/// It says where things are declared, since an importer's symbols do, but it is written as bytes without that, and
/// without the numbers a check hands out (see `ModuleShows.bytes`): two checks of a module that show the same thing
/// are written alike.
type internal Shown =
    { /// The declared module name, if any.
      Name: string option
      /// Whether its file has top-level statements, so that it is run and can't be imported (see `FileImports`).
      IsEntrypoint: bool
      /// The names of the values it exports (see `ModuleLinking.exportedValues`), and of the types and contexts (see
      /// `ModuleLinking.exportedTypes`).
      ExportedValues: Set<string>
      ExportedTypes: Set<string>
      /// The types and contexts its own definitions export, without those it gives from its blocks.
      OwnExportedTypes: Set<string>
      /// Every name an import of it may select: its exports, its exported units and what it re-exports.
      Selectable: Set<string>
      /// The type of each value it exports, by the name it exports it by.
      ValueTypes: Map<string, Ty>
      /// The types it sees, its own and those its imports bring it, by the names it knows them by: an importer is
      /// given those it exports, and carries in those its exports' types and contexts name.
      TypeDefs: Map<string, TypeDefInfo>
      /// The symbols of the types it exports, of their contexts' members and of the units it exports.
      Symbols: Map<SymbolId, Symbol>
      /// The symbols of its own exported definitions, by name.
      Exports: Map<string, Symbol>
      /// See `CheckedModule.BlockReExports`.
      BlockReExports: (string * string) list
      /// The units it sees, by name, and those of them it exports: those it declares with `export unit` (see `Units`),
      /// in any of its files. A unit it imports is not one of them: it is not exported where it is imported.
      Units: Map<string, UnitInfo>
      ExportedUnits: Map<string, UnitInfo>
      /// The names of its own definitions that an importer calls, and the name a program holds each under (see
      /// `ModuleLinking.programRenames`): its exports, and the functions that give a field's or a parameter's default.
      OwnValues: Set<string>
      Renames: Map<string, string>
      /// The definitions and types it keeps private, each with where it is declared, for the error that names one.
      Private: (string * SourceSpan) list
      /// See `CheckedModule.ContextRequirements` and `CheckedModule.ContextSignatures`.
      ContextRequirements: Map<string, TypeExpr list>
      ContextSignatures: Map<string, TypeExpr>
      /// Of `CheckedModule.KeepsDimension`, `CheckedRests`, `ParameterTypes` and `ParameterDefaults`, what is of the
      /// definitions and types it exports.
      KeepsDimension: Set<SymbolId>
      CheckedRests: Map<SymbolId, Map<Identifier, int list>>
      ParameterTypes: Map<SymbolId, SourceSpan option list>
      ParameterDefaults: Map<SymbolId, NamedDefaults>
      /// The type and the contexts of each value it exports, by its symbol (see `RequiredContexts.ofImport`).
      ContextTypes: Map<SymbolId, Ty * Ty list>
      /// The members of its ambient contexts, each under the name a program holds its definition under.
      AmbientMembers: AmbientMember list
      /// See `CheckedModule.AmbientContexts`.
      AmbientContexts: Map<string, TypeDefInfo>
      /// What it re-exports, for its importers to import too.
      ReExports: ShownAgain list
      /// See `CheckedModule.KeywordKinds`.
      KeywordKinds: Map<Identifier, KeywordKind> }

/// A re-export as an importer of the module that writes it sees it: the import that selects what is exported again,
/// what the module it names shows, and the names it gives, each with the module that defines it.
and internal ShownAgain =
    { Origin: ModuleOrigin
      Item: ImportItem
      Shows: Shown
      Sources: Map<string, ModuleOrigin> }

/// A value written as the bytes an answer's fingerprint is of (see The engine, in The compiler's architecture): the
/// same for two values that differ only in what a check hands out, so that what two checks of one text make is
/// written alike.
module Canonical =
    /// A value as it is written to be told from another: with no place in a file, a syntax node without its number,
    /// and each type variable numbered by where the writing first meets it. A check gives a node and a variable the
    /// next number it has, so two checks of one text number them apart.
    let private placeless () : obj -> obj =
        let variables = System.Collections.Generic.Dictionary<int, int>()
        fun value ->
            match value with
            | :? SourceSpan as span -> if SourceSpan.isNone span then value else box SourceSpan.none
            | :? TyVar as variable ->
                let number =
                    match variables.TryGetValue variable.Id with
                    | true, number -> number
                    | false, _ ->
                        let number = variables.Count
                        variables[variable.Id] <- number
                        number
                box { variable with Id = number }
            | :? TypeExpr as written -> box { written with Id = 0L }
            | :? Expression as written -> box { written with Id = 0L }
            | :? Pattern as written -> box { written with Id = 0L }
            | :? Statement as written -> box { written with Id = 0L }
            | :? TopLevelItem as written -> box { written with Id = 0L }
            | _ -> value

    /// A value as `placeless` writes it, but with each type variable under the number its check gave it.
    let private placelessNumbered (value: obj) : obj =
        match value with
        | :? SourceSpan as span -> if SourceSpan.isNone span then value else box SourceSpan.none
        | :? TypeExpr as written -> box { written with Id = 0L }
        | :? Expression as written -> box { written with Id = 0L }
        | :? Pattern as written -> box { written with Id = 0L }
        | :? Statement as written -> box { written with Id = 0L }
        | :? TopLevelItem as written -> box { written with Id = 0L }
        | _ -> value

    let private written (replace: obj -> obj) (ty: System.Type) (value: obj) : byte array =
        use stream = new MemoryStream()
        (
            use writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)
            BinaryData.writeCanonical writer replace ty value
        )
        stream.ToArray()

    /// `value`, of type `ty`, as those bytes.
    let bytes (ty: System.Type) (value: obj) : byte array = written (placeless ()) ty value

    /// `value`, of type `ty`, as `bytes` writes it but for its type variables, each written under the number its
    /// check gave it: for a value whose readers name its type variables by those numbers, as the functions that
    /// call a generic definition name the definition's. Two checks that number a definition's variables apart then
    /// write it apart, and what stood on the one does not stand on the other.
    let bytesWithVariables (ty: System.Type) (value: obj) : byte array = written placelessNumbered ty value

module internal ModuleShows =
    /// `byName`, something of a module's by the names of its definitions or types, with the same under each name the
    /// module gives from its blocks (see `CheckedModule.BlockReExports`).
    let withBlockReExports (blockReExports: (string * string) list) (byName: Map<string, 'a>) : Map<string, 'a> =
        blockReExports
        |> List.fold (fun acc (name, target) ->
            match byName |> Map.tryFind target with
            | Some found -> acc |> Map.add name found
            | None -> acc) byName

    /// The definitions `shown` exports attached to the type `typeName`, as `Email.parse` to `Email`, whether the module
    /// defines the type or only attaches to it, as the prelude does to `list`.
    let private attachedTo (shown: Shown) (typeName: string) : Set<string> =
        shown.ExportedValues |> Set.filter (fun name -> name.StartsWith(typeName + "."))

    /// The exports of `shown` that `selection` brings in unqualified: each name it selects, and the definitions
    /// attached to each type it selects, as `Email.parse` with `Email`, or `list.map` with `list`.
    let selectedExports (shown: Shown) (selection: (Identifier * SourceSpan) list) : Set<string> =
        let names = selection |> List.map fst |> Set.ofList
        names |> Seq.map (attachedTo shown) |> Set.unionMany |> Set.union names

    /// The error for each name `item` selects that `shown` does not export, with the exports closest to it.
    let unexportedSelections (item: ImportItem) (shown: Shown) : Diagnostic list =
        let written =
            match item.Source with
            | ModuleImport name -> name
            | PathImport path -> path
        // A type the module only attaches definitions to, as the prelude does to `list`, is selected for them.
        item.Selection
        |> Option.defaultValue []
        |> List.filter (fun (name, _) -> not (shown.Selectable.Contains name) && (attachedTo shown name).IsEmpty)
        |> List.map (fun (name, span) ->
            NameSuggestions.unknown DiagnosticCodes.NotExported span $"'{written}' does not export '{name}'" shown.Selectable name)

    /// What each checked module shows, worked out once for it.
    let private kept = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Shown>()

    let rec private afresh (checkedModule: CheckedModule) : Shown =
        let exportedValues = ModuleLinking.exportedValues checkedModule
        let exportedTypes = ModuleLinking.exportedTypes checkedModule
        let exportedUnits = checkedModule.Typed.Units |> Map.filter (fun _ info -> info.IsExport)
        let blocks = checkedModule.BlockReExports
        let reExports =
            checkedModule.ReExports
            |> List.map (fun reExported ->
                { Origin = reExported.Origin; Item = reExported.Item; Shows = ofChecked reExported.Module; Sources = ModuleLinking.reExportSources reExported })
        let exportedTypeDefs = withBlockReExports blocks checkedModule.Typed.TypeDefs |> Map.filter (fun name _ -> exportedTypes.Contains name)
        let typeSymbols =
            let ofTypes = exportedTypeDefs.Values |> Seq.collect (fun info -> Seq.append (Option.toList info.Symbol) info.Members.Values)
            let ofUnits = exportedUnits.Values |> Seq.choose _.Symbol
            Seq.append ofTypes ofUnits
            |> Seq.choose (fun id -> checkedModule.Typed.Symbols |> Map.tryFind id |> Option.map (fun symbol -> id, symbol))
            |> Map.ofSeq
        let valueSymbols =
            withBlockReExports blocks checkedModule.Exports
            |> Map.toSeq
            |> Seq.choose (fun (name, symbol) -> if exportedValues.Contains name then Some symbol.Id else None)
            |> Set.ofSeq
        let declarations =
            checkedModule.Typed.Symbols.Values
            |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue || symbol.Kind = TypeDefinition)
            |> Seq.map (fun symbol -> symbol.Name, symbol.Declaration)
            |> Map.ofSeq
        let privates =
            checkedModule.Own
            |> List.choose (fun own ->
                match own.Kind with
                // A definition attached to a type, `Point.show`, is reached through the type, not by its name.
                // One the compiler made up, as a destructuring def's `__tuple_6_1`, is nothing a module could export.
                | Def (ValueDef(_, name, _, _)) when not (exportedValues.Contains name) && not (name.Contains '.') && not (name.StartsWith "__") -> Some name
                | Def (TypeDef(name, _, _, _)) when not (exportedTypes.Contains name) -> Some name
                | _ -> None)
            |> List.map (fun name -> name, declarations |> Map.tryFind name |> Option.defaultValue SourceSpan.none)
        let parameterDefaults = checkedModule.ParameterDefaults |> Map.filter (fun symbol _ -> valueSymbols.Contains symbol || typeSymbols.ContainsKey symbol)
        // The definitions an importer calls by name: what is exported, what a block's name stands for, and the private
        // functions that give a field's or a parameter's default. No other is shown, so one added, or made up at
        // another line, as a destructuring def's `__tuple_6_1` is, shows nothing.
        let called =
            Set.unionMany
                [ exportedValues
                  blocks |> List.map snd |> Set.ofList
                  checkedModule.Typed.TypeDefs.Values |> Seq.collect _.FieldDefaults.Values |> Set.ofSeq
                  parameterDefaults.Values |> Seq.collect _.Defaults.Values |> Set.ofSeq
                  checkedModule.Typed.AmbientMembers |> List.map _.Definition |> Set.ofList ]
        let renames = ModuleLinking.programRenames checkedModule |> Map.filter (fun name _ -> called.Contains name)
        { Name = checkedModule.Name
          IsEntrypoint = FileImports.isEntrypoint checkedModule.Syntax
          ExportedValues = exportedValues
          ExportedTypes = exportedTypes
          OwnExportedTypes = ModuleLinking.exportedTypeNames checkedModule.Own
          Selectable =
            reExports
            |> List.fold (fun names reExport -> Set.union names (Set.ofSeq reExport.Sources.Keys)) (Set.unionMany [ exportedValues; exportedTypes; Set.ofSeq exportedUnits.Keys ])
          ValueTypes = withBlockReExports blocks (ModuleLinking.ownTypes checkedModule) |> Map.filter (fun name _ -> exportedValues.Contains name)
          TypeDefs = checkedModule.Typed.TypeDefs
          Symbols = typeSymbols
          Exports = checkedModule.Exports
          BlockReExports = blocks
          Units = checkedModule.Typed.Units
          ExportedUnits = exportedUnits
          OwnValues = checkedModule.Own |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when called.Contains name -> Some name | _ -> None) |> Set.ofList
          Renames = renames
          Private = privates
          ContextRequirements = checkedModule.ContextRequirements
          ContextSignatures = checkedModule.ContextSignatures
          KeepsDimension = Set.intersect checkedModule.KeepsDimension valueSymbols
          CheckedRests = checkedModule.CheckedRests |> Map.filter (fun symbol _ -> valueSymbols.Contains symbol)
          ParameterTypes = checkedModule.ParameterTypes |> Map.filter (fun symbol _ -> valueSymbols.Contains symbol)
          ParameterDefaults = parameterDefaults
          ContextTypes = RequiredContexts.ofImport checkedModule.Subst checkedModule.Typed.ContextTypes checkedModule.RawSymbolTypes valueSymbols
          AmbientMembers =
            checkedModule.Typed.AmbientMembers
            |> List.map (fun ambient -> { ambient with Definition = renames |> Map.tryFind ambient.Definition |> Option.defaultValue ambient.Definition })
          AmbientContexts = checkedModule.AmbientContexts
          ReExports = reExports
          KeywordKinds = checkedModule.KeywordKinds }

    /// What `checkedModule` shows its importers.
    and ofChecked (checkedModule: CheckedModule) : Shown = kept.GetValue(checkedModule, fun checkedModule -> afresh checkedModule)

    /// shown as bytes, the same for two checks that show the same thing: what its fingerprint is of.
    let bytes (shown: Shown) : byte array = Canonical.bytes typeof<Shown> shown

    /// The fingerprint of what each checked module shows, worked out once for it.
    let private fingerprints = System.Runtime.CompilerServices.ConditionalWeakTable<Shown, obj>()

    /// The fingerprint of `shown`: another when an importer could tell the difference, and the same when it could
    /// not but for where a thing is declared.
    let fingerprint (shown: Shown) : Fingerprint =
        fingerprints.GetValue(shown, fun shown -> box (Fingerprint.ofBytes (System.ReadOnlySpan(bytes shown)))) :?> Fingerprint

    /// Takes `fingerprint` as that of `shown`, what a module read from a file shows, which its file has (see
    /// `CheckedModuleFiles`): the one the check the file was written from had, which the modules that stood on it hold.
    let known (shown: Shown) (fingerprint: Fingerprint) = fingerprints.AddOrUpdate(shown, box fingerprint)
