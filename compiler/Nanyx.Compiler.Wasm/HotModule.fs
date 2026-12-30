/// A module's WebAssembly text split in two output modules, linked when they are instantiated: the hot module, some of
/// its functions, and the rest, everything else. A session that builds the same program again and again compiles for
/// the machine only the hot module, the functions of the files being edited, and keeps the rest as it was compiled
/// (see [Compiler architecture](docs/src/content/work-in-progress/compiler-architecture.md)).
///
/// The rest is the whole module but for the bodies of the hot functions. Each has a stub in its place, under its name
/// and with its exports, that calls the function through a table of the rest's, `tableName`, with a tail call, so that
/// the stub is on no stack: whatever in the rest names the function, a call, the function table's `elem` or an export,
/// names the stub, and is written as it was. The rest exports what the hot functions name of it, its functions, its
/// globals, its tables and its memory, and its start function where it had a start directive.
///
/// The hot module imports those, defines the hot functions as they were written, which call each other directly, and
/// puts them in the rest's table with an `elem` of its own, so instantiating it after the rest links the two. It has
/// the start directive the module had, on the start function it imports, so instantiating it runs the program.
module internal Transpiler.Wasm.HotModule

open System.Collections.Generic
open System.Text
open Transpiler.Wasm.WatSyntax

/// The name the hot module is instantiated to import the rest under.
let restName = "nanyx:rest"

/// The name of the hot module, in its name section, which a frame of a stack names its module by.
let moduleName = "nanyx.hot"

/// The table of the rest's that its stubs call the hot functions through.
let tableName = "$__nanyx_hot_table"

/// The names the rest exports what the hot module imports under.
module private Exported =
    let func (name: string) = "hot:func:" + name
    let global' (name: string) = "hot:global:" + name
    let table (index: int) = $"hot:table:{index}"
    let memory = "hot:memory"

/// A module in two: the fields of the rest and of the hot module, each a whole `(module ...)`.
type Split =
    { Rest: SExpr list
      Hot: SExpr list
      /// Where each hot function is among the hot module's fields, by its name.
      HotAt: IReadOnlyDictionary<string, int>
      /// The functions and the globals of the rest that the hot module imports, by name.
      Imported: HashSet<string> }

/// Whether `a` and `b` are written the same: the same object, as a field read from a text kept from the build before
/// is (see `WatSyntax.readPieces`), or equal, a string's bytes compared as a block.
let rec same (a: SExpr) (b: SExpr) : bool =
    obj.ReferenceEquals(a, b)
    || match a, b with
       | List a, List b -> sameAll a b
       | Text a, Text b -> System.MemoryExtensions.SequenceEqual(System.ReadOnlySpan a, System.ReadOnlySpan b)
       | (List _ | Text _), _
       | _, (List _ | Text _) -> false
       | a, b -> a = b

/// Whether the nodes of `a` and of `b` are written the same, each as the one in its place.
and sameAll (a: SExpr list) (b: SExpr list) : bool =
    match a, b with
    | [], [] -> true
    | first :: a, second :: b -> same first second && sameAll a b
    | _ -> false

let private isList (keyword: string) (node: SExpr) =
    match node with
    | List(Atom head :: _) -> head = keyword
    | _ -> false

let private text (value: string) = Text(Encoding.UTF8.GetBytes value)

/// The `$name` a definition opens with, if it has one, and the rest of it.
let private ownName (items: SExpr list) =
    match items with
    | Atom id :: rest when id.StartsWith "$" -> Some id, rest
    | _ -> None, items

/// What a definition's `items` open with, after its name, before its body: its exports, its import, its type use and
/// its locals. A function's body is long, and only this much of it is gone through to say what it is.
let private header (items: SExpr list) =
    items
    |> List.takeWhile (function
        | List(Atom("export" | "import" | "type" | "param" | "result" | "local") :: _) -> true
        | _ -> false)

/// Whether `field` is an import, written either way (see `WasmBinary`).
let private isImport (field: SExpr) =
    match field with
    | List(Atom "import" :: _) -> true
    | List(Atom _ :: rest) -> header (snd (ownName rest)) |> List.exists (isList "import")
    | _ -> false

/// The type use a function's `items` open with, after its name, its exports and its import: `(type $t)`, `(param ...)`
/// and `(result ...)`, the parameters without their names.
let private typeUse (items: SExpr list) =
    header items
    |> List.choose (fun item ->
        match item with
        | List [ Atom "param"; Atom id; ty ] when id.StartsWith "$" -> Some(List [ Atom "param"; ty ])
        | List(Atom("local" | "export" | "import") :: _) -> None
        | item -> Some item)

/// What a function's `items`, after its name, show the rest of a module split in two: its exports and its type, which
/// its stub is written from (see `split`).
let private shown (items: SExpr list) =
    items |> List.takeWhile (fun item -> isList "export" item || isList "type" item || isList "param" item || isList "result" item)

/// How many parameters the type use `items` has, where `types` gives each named type's.
let private parameterCount (types: Dictionary<string, int>) (items: SExpr list) =
    let written = items |> List.sumBy (function List(Atom "param" :: parameters) -> parameters.Length | _ -> 0)
    match items |> List.tryPick (function List [ Atom "type"; Atom reference ] -> Some reference | _ -> None) with
    | Some reference when written = 0 ->
        match types.TryGetValue reference with
        | true, count -> Some count
        | false, _ -> None
    | _ -> Some written

/// The functions and the globals the code `items` names, added to `functions` and `globals`.
let rec private namedIn (functions: HashSet<string>) (globals: HashSet<string>) (items: SExpr list) =
    match items with
    | Atom("call" | "return_call") :: (Atom name :: _ as rest) ->
        functions.Add name |> ignore
        namedIn functions globals rest
    | Atom("global.get" | "global.set") :: (Atom name :: _ as rest) ->
        globals.Add name |> ignore
        namedIn functions globals rest
    | List inner :: rest ->
        namedIn functions globals inner
        namedIn functions globals rest
    | _ :: rest -> namedIn functions globals rest
    | [] -> ()

/// `fields`, a whole module as it is read, split into the rest and the hot module of the functions `isHot` chooses
/// among those it defines with a name, each given as its field; the start function is never one. None when no function
/// is hot, or when the module has something a split doesn't carry: a table or a memory it imports, or a hot function
/// that names something the module defines in no way read here.
let split (isHot: SExpr -> bool) (fields: SExpr list) : Split option =
    match fields with
    | [ List(Atom "module" :: items) ] ->
        let startName = items |> List.tryPick (function List [ Atom "start"; Atom reference ] -> Some reference | _ -> None)
        let nameOf (field: SExpr) =
            match field with
            | List(Atom "func" :: Atom id :: _) when id.StartsWith "$" -> Some id
            | _ -> None
        let hot =
            items
            |> List.filter (fun field ->
                match nameOf field with
                | Some id -> not (isImport field) && Some id <> startName && isHot field
                | None -> false)
        let hotNames = hot |> List.choose nameOf |> HashSet
        let importsTableOrMemory =
            items |> List.exists (fun field -> isImport field && (match field with
                                                                 | List [ Atom "import"; _; _; List(Atom("table" | "memory") :: _) ] -> true
                                                                 | List(Atom("table" | "memory") :: _) -> true
                                                                 | _ -> false))
        if hot.IsEmpty || importsTableOrMemory then None
        else
            // What the module defines, by name: each named type's parameters, each function's type use, imported or
            // not, and each global's type.
            let types = Dictionary<string, int>()
            let functionTypes = Dictionary<string, SExpr list>(items.Length)
            let globalTypes = Dictionary<string, SExpr>()
            let tables = ResizeArray<SExpr list>()
            let mutable memory = None
            for field in items do
                match field with
                | List [ Atom "type"; Atom id; List(Atom "func" :: signature) ] ->
                    types.[id] <- signature |> List.sumBy (function List(Atom "param" :: parameters) -> parameters.Length | _ -> 0)
                | List [ Atom "import"; _; _; List(Atom "func" :: Atom id :: rest) ]
                | List(Atom "func" :: Atom id :: rest) when id.StartsWith "$" -> functionTypes.[id] <- typeUse rest
                | List [ Atom "import"; _; _; List(Atom "global" :: Atom id :: ty :: _) ] when id.StartsWith "$" -> globalTypes.[id] <- ty
                | List(Atom "global" :: Atom id :: rest) when id.StartsWith "$" ->
                    match rest |> List.filter (fun item -> not (isList "export" item) && not (isList "import" item)) with
                    | ty :: _ -> globalTypes.[id] <- ty
                    | [] -> ()
                | List(Atom "table" :: rest) ->
                    // Its limits and its type of reference.
                    tables.Add(snd (ownName rest) |> List.filter (function Atom _ -> true | _ -> false))
                | List(Atom "memory" :: rest) when memory.IsNone ->
                    memory <- Some(snd (ownName rest) |> List.filter (function Atom _ -> true | _ -> false) |> List.truncate 1)
                | _ -> ()
            // What the hot functions name of the rest.
            let functions = HashSet<string>()
            let globals = HashSet<string>()
            for field in hot do
                match field with
                | List fieldItems -> namedIn functions globals fieldItems
                | _ -> ()
            functions.ExceptWith hotNames
            startName |> Option.iter (fun start -> functions.Add start |> ignore)
            let functions = functions |> Seq.sort |> List.ofSeq
            let globals = globals |> Seq.sort |> List.ofSeq
            let known =
                functions |> List.forall functionTypes.ContainsKey
                && globals |> List.forall globalTypes.ContainsKey
                && hot |> List.forall (fun field -> nameOf field |> Option.exists (fun id -> (parameterCount types functionTypes.[id]).IsSome))
            if not known then None
            else
                let slots = hot |> List.choose nameOf |> List.indexed |> List.map (fun (slot, id) -> id, slot) |> dict
                // The stub of a hot function: its name, its exports and its type, and the call of the function, with
                // the arguments it was given, through its slot of the table. It has no marker of where the function is
                // defined, which the hot module's table of places has: an edit that moves the function down a line
                // would otherwise change the rest.
                let stub (field: SExpr) =
                    match field with
                    | List(Atom "func" :: Atom id :: rest) ->
                        let parameters = parameterCount types functionTypes.[id] |> Option.defaultValue 0
                        List(
                            [ Atom "func"; Atom id ]
                            @ shown rest
                            @ [ for index in 0 .. parameters - 1 do
                                    Atom "local.get"
                                    Atom(string index)
                                Atom "i32.const"
                                Atom(string slots.[id])
                                Atom "return_call_indirect"
                                Atom tableName ]
                            @ functionTypes.[id]
                        )
                    | other -> other
                let hotFields = HashSet<SExpr>(hot, HashIdentity.Reference)
                let export (name: string) (kind: string) (reference: string) =
                    List [ Atom "export"; text name; List [ Atom kind; Atom reference ] ]
                let rest =
                    [ for field in items do
                          match field with
                          | field when hotFields.Contains field -> stub field
                          | List [ Atom "start"; Atom reference ] -> ()
                          | field -> field
                      List [ Atom "table"; Atom tableName; Atom(string hot.Length); Atom "funcref" ]
                      for index in 0 .. tables.Count do
                          export (Exported.table index) "table" (string index)
                      if memory.IsSome then export Exported.memory "memory" "0"
                      for id in functions do
                          export (Exported.func id) "func" id
                      for id in globals do
                          export (Exported.global' id) "global" id ]
                let import (name: string) (description: SExpr list) =
                    List [ Atom "import"; text restName; text name; List description ]
                let hotModule =
                    [ yield! items |> List.filter (isList "type")
                      // The rest's tables in their order, so that a call through the first, unnamed, is through it.
                      for index in 0 .. tables.Count - 1 do
                          import (Exported.table index) (Atom "table" :: tables.[index])
                      import (Exported.table tables.Count) [ Atom "table"; Atom tableName; Atom(string hot.Length); Atom "funcref" ]
                      match memory with
                      | Some limits ->
                          import Exported.memory (Atom "memory" :: limits)
                          // What the runtime calls from the hot module reads the memory of the module that called it.
                          export "memory" "memory" "0"
                      | None -> ()
                      for id in globals do
                          import (Exported.global' id) [ Atom "global"; Atom id; globalTypes.[id] ]
                      for id in functions do
                          import (Exported.func id) (Atom "func" :: Atom id :: functionTypes.[id])
                      for field in hot do
                          match field with
                          | List fieldItems -> List(fieldItems |> List.filter (isList "export" >> not))
                          | other -> other
                      List(
                          [ Atom "elem"; List [ Atom "table"; Atom tableName ]; List [ Atom "i32.const"; Atom "0" ] ]
                          @ (hot |> List.choose nameOf |> List.map Atom)
                      )
                      match startName with
                      | Some start -> List [ Atom "start"; Atom start ]
                      | None -> ()
                      yield! items |> List.filter (function Library _ | Named _ -> true | _ -> false) ]
                let hotAt = Dictionary<string, int>()
                hotModule
                |> List.iteri (fun index field ->
                    match field with
                    | List(Atom "func" :: Atom id :: _) -> hotAt.[id] <- index
                    | _ -> ())
                Some
                    { Rest = [ List(Atom "module" :: rest) ]
                      Hot = [ List(Atom "module" :: hotModule) ]
                      HotAt = hotAt
                      Imported = HashSet<string>(functions @ globals) }
    | _ -> None

/// `split` with each hot function of `changed` written as the second field of its pair, where it was written as the
/// first: the hot module with those functions in their places, and the rest as it was. None when the rest would not be
/// as it was: a function that is not hot, one whose exports or type are not what they were, which its stub in the rest
/// is written from, or one that names a function or a global of the rest that the hot module does not import, which
/// the rest would have to export.
let withChanged (split: Split) (changed: (SExpr * SExpr) list) : Split option =
    match split.Hot with
    | [ List(Atom "module" :: items) ] ->
        let fields = Array.ofList items
        let placed =
            changed
            |> List.forall (fun (before, after) ->
                match before, after with
                | List(Atom "func" :: Atom was :: wasItems), List(Atom "func" :: Atom id :: afterItems) when was = id ->
                    match split.HotAt.TryGetValue id with
                    | true, at when sameAll (shown wasItems) (shown afterItems) ->
                        let functions = HashSet<string>()
                        let globals = HashSet<string>()
                        namedIn functions globals afterItems
                        let imported (name: string) = split.Imported.Contains name || split.HotAt.ContainsKey name
                        if Seq.forall imported functions && Seq.forall split.Imported.Contains globals then
                            fields.[at] <- List(Atom "func" :: Atom id :: (afterItems |> List.filter (isList "export" >> not)))
                            true
                        else false
                    | _ -> false
                | _ -> false)
        if placed then Some { split with Hot = [ List(Atom "module" :: List.ofArray fields) ] } else None
    | _ -> None
