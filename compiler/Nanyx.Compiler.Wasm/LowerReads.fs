/// What lowering a function (see `CoreIrLower`) reads of the typed module, each read through a table that can write it
/// down: a cache of the lowering (see `LowerCache`) keeps a function's lowering with what it read, and reads it all
/// again in a later build to see whether the answers are the same.
module Transpiler.Wasm.LowerReads

open System.Collections.Generic

/// A read of a table, by its name, with its answer.
type Read =
    { Table: string
      Key: obj
      Answer: obj }

/// Reads written down, in the order they were first made: a read made again, of the same table by the same key, has the
/// same answer within a build, so it is written down once.
[<Sealed; AllowNullLiteral>]
type Reads() =
    let reads = List<Read>()
    let seen = HashSet<struct (string * obj)>()

    member _.Add(read: Read) =
        if seen.Add(struct (read.Table, read.Key)) then reads.Add read

    /// A read that does something besides answering (asks for a function, or numbers a type), which is written down
    /// each time it is made.
    member _.AddEach(read: Read) = reads.Add read

    member _.ToList() = List.ofSeq reads

/// The reads lowering on this thread is writing down, if any.
type Recording private () =
    [<System.ThreadStatic; DefaultValue>]
    static val mutable private reads: Reads

    /// Writes down a read, if reads are written down on this thread.
    static member Note(table: string, key: obj, answer: obj) =
        match Recording.reads with
        | null -> ()
        | reads -> reads.Add { Table = table; Key = key; Answer = answer }

    /// Writes down a read that does something besides answering, each time it is made (see `Reads.AddEach`).
    static member NoteEach(table: string, key: obj, answer: obj) =
        match Recording.reads with
        | null -> ()
        | reads -> reads.AddEach { Table = table; Key = key; Answer = answer }

    [<System.ThreadStatic; DefaultValue>]
    static val mutable private unit: string

    /// The unit of the function being lowered on this thread (see `Table.ShownBy`), or null for one that is no
    /// unit's.
    static member Unit
        with get () = Recording.unit
        and set (value: string) = Recording.unit <- value

    /// `f ()`, with the reads it makes on this thread written down in `reads`, or with none written down if `reads` is
    /// null.
    static member During(reads: Reads, f: unit -> 'T) : 'T =
        let outer = Recording.reads
        Recording.reads <- reads
        try f () finally Recording.reads <- outer

/// The name a read of what a definition of another unit shows is written down by: its key is the definition's name,
/// and its answer what the definition shows, one value (see `CoreIrLowerInput.DefinitionShown`).
let shownTable = "Shown"

/// A table of the typed module's, by key, whose reads are written down (see `Recording`).
[<Sealed; AllowNullLiteral>]
type Table<'K, 'V when 'K: comparison>(name: string, map: Map<'K, 'V>) =
    /// The table by its keys' hashes, for a table read by name, made at its first read: a replay reads each definition a
    /// function of the build before read, ten thousand reads a build of a large program, and finding a name among
    /// thousands that begin alike, a package's and module's, by comparing them costs many times what hashing it does.
    let byName =
        if typeof<'K> = typeof<string> then lazy (Dictionary<'K, 'V>(map, HashIdentity.Structural)) else null

    let find (key: 'K) : 'V option =
        if isNull byName then map.TryFind key
        else
            match byName.Value.TryGetValue key with
            | true, value -> Some value
            | false, _ -> None

    /// The table's name, which a read of it is written down by.
    member _.Name = name

    /// For a table of what definitions show other units: the unit a key is of, what the definition of that key
    /// shows, as one value, and the answer it has there; none for a key that is no unit's. A read of another unit's
    /// key is written down as a read of what the definition shows, once for the definition whichever of these
    /// tables reads it (see `shownTable`, and N5 by definition, in The compiler's architecture).
    member val ShownBy: ('K -> (string * obj * 'V option) option) option = None with get, set

    /// For a table by node: what a unit's own check gives for a key, by the unit's key. A function of a unit reads
    /// its nodes there, and not in the program's table (see D2.3 of N5 by definition, in The compiler's
    /// architecture); a function that is no unit's reads the program's.
    member val OfUnit: (string -> 'K -> 'V option) option = None with get, set

    /// What `key` has for the function being lowered on this thread (see `OfUnit`).
    member private this.Find(key: 'K) : 'V option =
        match Recording.Unit, this.OfUnit with
        | null, _
        | _, None -> find key
        | unit, Some ofUnit -> ofUnit unit key

    member this.TryFind(key: 'K) : 'V option =
        match this.ShownBy |> Option.bind (fun shownBy -> shownBy key) with
        | Some(unit, shown, answer) when unit <> Recording.Unit ->
            Recording.Note(shownTable, box key, shown)
            answer
        | _ ->
            let answer = this.Find key
            Recording.Note(name, box key, Table<'K, 'V>.Answer answer)
            answer

    member this.Item
        with get (key: 'K) : 'V =
            match this.TryFind key with
            | Some value -> value
            | None -> raise (KeyNotFoundException $"{name} has no '{key}'")

    member this.ContainsKey(key: 'K) = (this.TryFind key).IsSome

    /// Every key, read without writing anything down: only for a message that reports a broken invariant, which no
    /// lowering kept in a cache reaches.
    member _.UnrecordedKeys = map.Keys

    /// The answer a read of `key` has now, for a replay (see `Tables`).
    member this.Reread(key: obj) : obj = Table<'K, 'V>.Answer(this.Find(unbox<'K> key))

    /// A read's answer as it is written down: the value, or null for none.
    static member private Answer(answer: 'V option) : obj =
        match answer with
        | Some value -> box value
        | None -> null

/// A set of the typed module's, whose reads are written down (see `Recording`).
[<Sealed>]
type TableSet<'K when 'K: comparison>(name: string, set: Set<'K>) =
    member _.Name = name

    /// For a set of nodes: whether a unit's own check has a key in it, by the unit's key (see `Table.OfUnit`).
    member val OfUnit: (string -> 'K -> bool) option = None with get, set

    member private this.Has(key: 'K) : bool =
        match Recording.Unit, this.OfUnit with
        | null, _
        | _, None -> set.Contains key
        | unit, Some ofUnit -> ofUnit unit key

    member this.Contains(key: 'K) =
        let answer = this.Has key
        Recording.Note(name, box key, box answer)
        answer

    member this.Reread(key: obj) : obj = box (this.Has(unbox<'K> key))

module TableSet =
    let ofSet (name: string) (set: Set<'K>) = TableSet(name, set)

module Table =
    let ofMap (name: string) (map: Map<'K, 'V>) = Table(name, map)
    let tryFind (key: 'K) (table: Table<'K, 'V>) = table.TryFind key
    let find (key: 'K) (table: Table<'K, 'V>) = table.[key]
    let containsKey (key: 'K) (table: Table<'K, 'V>) = table.ContainsKey key

/// `f`, a function of the typed module's, whose calls are written down as reads of a table named `name`, by their
/// arguments.
let recorded (name: string) (f: 'A -> 'R) : 'A -> 'R =
    fun argument ->
        let answer = f argument
        Recording.Note(name, box argument, box answer)
        answer

/// Reads written down, read again: each table's `Reread`, by the table's name.
type Tables = Map<string, obj -> obj>

/// Whether two answers are the same. The same object is, which a value of a module a build didn't check again often is,
/// and needs no walk.
let sameAnswer (answer: obj) (other: obj) =
    obj.ReferenceEquals(answer, other) || (not (isNull answer) && answer.Equals other)

/// How to reach the expressions an answer of a union type holds, as fields of its cases (a lifted lambda's, say): its
/// case's tag, each case's fields, and which of them are expressions.
type private CodeFields =
    { Tag: obj -> int
      Fields: (obj -> obj array) array
      Expressions: int array array }

/// `CodeFields` by the type, worked out once each.
let private codeFields = System.Collections.Concurrent.ConcurrentDictionary<System.Type, CodeFields option>()

let private codeFieldsOf (kind: System.Type) =
    codeFields.GetOrAdd(kind, fun kind ->
        if not (Microsoft.FSharp.Reflection.FSharpType.IsUnion kind) || kind.IsGenericType then None
        else
            let cases = Microsoft.FSharp.Reflection.FSharpType.GetUnionCases kind
            Some
                { Tag = Microsoft.FSharp.Reflection.FSharpValue.PreComputeUnionTagReader kind
                  Fields = cases |> Array.map Microsoft.FSharp.Reflection.FSharpValue.PreComputeUnionReader
                  Expressions =
                    cases
                    |> Array.map (fun case ->
                        case.GetFields() |> Array.indexed |> Array.filter (fun (_, field) -> field.PropertyType = typeof<Parser.Program.Expression>) |> Array.map fst) })

/// Whether `before` and `now`, answers read then and now that are not one object, hold the same code, the same
/// objects, if any, and are otherwise equal: a lifted lambda of a definition lifting kept as it was is (see
/// `LambdaLifting.lift`), since each build makes the value that holds the lambda anew.
let private holdsSameCode (before: obj) (now: obj) =
    match before, now with
    | null, _
    | _, null -> false
    | _ ->
        match codeFieldsOf (before.GetType()) with
        | Some code when obj.ReferenceEquals(before.GetType(), now.GetType()) && code.Tag before = code.Tag now ->
            let tag = code.Tag before
            let fieldsBefore, fieldsNow = code.Fields[tag] before, code.Fields[tag] now
            (fieldsBefore, fieldsNow)
            ||> Array.forall2 (fun held holds ->
                   obj.ReferenceEquals(held, holds) || (not (isNull held) && not (held :? Parser.Program.Expression) && held.Equals holds))
        | _ -> false

/// The tables whose answers hold code: a definition's, and a lifted lambda's.
let private codeTables = set [ "Definitions"; "Lifted" ]

/// Reads `reads` again from `tables`, in order: the reads as they read now, if each answer is the same, or none, stopping
/// at the first that isn't. Code is the same where it is the same objects: a module a build checked again has new
/// ones, so every function that read its code, as each of its own does, is lowered again.
let replayed (tables: Tables) (reads: Read list) : Read list option =
    let rec go (now: Read list) (reads: Read list) =
        match reads with
        | [] -> Some(List.rev now)
        | read :: rest ->
            match tables.TryFind read.Table with
            | None -> None
            | Some reread ->
                let answer = reread read.Key
                let same =
                    if codeTables.Contains read.Table then obj.ReferenceEquals(read.Answer, answer) || holdsSameCode read.Answer answer
                    else sameAnswer read.Answer answer
                if same then go ({ read with Answer = answer } :: now) rest else None
    go [] reads