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

/// The name a read of what a unit shows lowering is written down by: its key is the unit, and its answer what the
/// unit shows, one value (see `CoreIrLowerInput.UnitShown`).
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

    /// For a table of what definitions show other units: the unit a key is of, what that unit shows, as one value,
    /// and the answer it has there; none for a key that is no unit's. A read of another unit's key is written down
    /// as a read of what the unit shows, once for the unit however many of its keys are read, and not by the key
    /// (see `shownTable`, and step N5.2.1, in The compiler's architecture).
    member val ShownBy: ('K -> (string * obj * 'V option) option) option = None with get, set

    member this.TryFind(key: 'K) : 'V option =
        match this.ShownBy |> Option.bind (fun shownBy -> shownBy key) with
        | Some(unit, shown, answer) when unit <> Recording.Unit ->
            Recording.Note(shownTable, box unit, shown)
            answer
        | _ ->
            let answer = find key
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
    member _.Reread(key: obj) : obj = Table<'K, 'V>.Answer(find (unbox<'K> key))

    /// A read's answer as it is written down: the value, or null for none.
    static member private Answer(answer: 'V option) : obj =
        match answer with
        | Some value -> box value
        | None -> null

/// A set of the typed module's, whose reads are written down (see `Recording`).
[<Sealed>]
type TableSet<'K when 'K: comparison>(name: string, set: Set<'K>) =
    member _.Name = name

    member _.Contains(key: 'K) =
        let answer = set.Contains key
        Recording.Note(name, box key, box answer)
        answer

    member _.Reread(key: obj) : obj = box (set.Contains(unbox<'K> key))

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

/// The ids a module's nodes had when reads were written down, each with the id the same node has now, when a build has
/// checked the module again: its definitions are new objects, the same code at the same places, whose nodes have new
/// ids. They are paired as a definition read then and now is walked side by side (see `pair`).
type internal Renumbering = Dictionary<Parser.Program.NodeId, Parser.Program.NodeId>

/// Two objects told apart by what they are, not by what they hold.
type private ReferencePairs() =
    interface IEqualityComparer<struct (obj * obj)> with
        member _.Equals(struct (a, b), struct (c, d)) = obj.ReferenceEquals(a, c) && obj.ReferenceEquals(b, d)
        member _.GetHashCode(struct (a, b)) =
            System.HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode a, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode b)

/// The pairing of a build's replays (see `replayed`), shared by every function the build replays: the ids of the code
/// it read anew paired with those that code had (see `Renumbering`), for code that was the same code at the same places
/// only, and, for each piece of code read then and now, by the objects, whether it was. Each definition of a module checked again is then
/// compared and walked side by side once a build, however many functions read it.
[<Sealed>]
type Pairings() =
    member val internal Ids = Renumbering()
    member val internal Outcomes = Dictionary<struct (obj * obj), bool>(ReferencePairs())

/// Pairs the ids of `before`'s nodes with those of `now`'s, the same code, in `ids`: whether every node is at the same
/// place too. A node at another place, as one after an edit above it is, is code lowered with other places, so a
/// function that read it is lowered again. The nodes of the patterns and types the expressions hold are not paired: a
/// read of one leaves the function to be lowered again (see `renumbered`).
let rec private pair (ids: Renumbering) (before: Parser.Program.Expression) (now: Parser.Program.Expression) =
    before.Span = now.Span
    && (ids[before.Id] <- now.Id
        let expressions, statements = NyxCompiler.SyntaxTree.childrenOf before
        let expressionsNow, statementsNow = NyxCompiler.SyntaxTree.childrenOf now
        expressions.Length = expressionsNow.Length
        && statements.Length = statementsNow.Length
        && List.forall2 (pair ids) expressions expressionsNow
        && List.forall2 (pairStatement ids) statements statementsNow)

and private pairStatement (ids: Renumbering) (before: Parser.Program.Statement) (now: Parser.Program.Statement) =
    before.Span = now.Span
    && (ids[before.Id] <- now.Id
        let expressions, expressionsNow = NyxCompiler.SyntaxTree.ofStatement before, NyxCompiler.SyntaxTree.ofStatement now
        expressions.Length = expressionsNow.Length && List.forall2 (pair ids) expressions expressionsNow)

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

/// Pairs the expressions `before` and `now` hold, an answer read then and now that is an expression or holds some as
/// fields of a union's case (a lifted lambda's, say), in `ids`, as `pair` does: whether each is at the same place.
let private pairWithin (ids: Renumbering) (before: obj) (now: obj) =
    match before, now with
    | _ when obj.ReferenceEquals(before, now) -> true
    | (:? Parser.Program.Expression as before), (:? Parser.Program.Expression as now) -> pair ids before now
    | null, _
    | _, null -> true
    | _ ->
        match codeFieldsOf (before.GetType()) with
        | Some code when obj.ReferenceEquals(before.GetType(), now.GetType()) && code.Tag before = code.Tag now ->
            let tag = code.Tag before
            let fieldsBefore, fieldsNow = code.Fields[tag] before, code.Fields[tag] now
            code.Expressions[tag]
            |> Array.forall (fun index ->
                pair ids (fieldsBefore[index] :?> Parser.Program.Expression) (fieldsNow[index] :?> Parser.Program.Expression))
        | _ -> true

/// Whether `before` and `now`, answers read then and now that are not one object, hold the same code, the same
/// objects, if any, and are otherwise equal: a lifted lambda of a definition lifting kept as it was is (see
/// `LambdaLifting.lift`), since each build makes the value that holds the lambda anew. Its nodes have the ids they had,
/// so nothing is paired, the code isn't walked, and the replay hasn't read code anew.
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

/// How many answers that hold code replays have compared and walked side by side, for the tests.
let mutable internal Walked = 0

/// The tables whose answers hold code: a definition's, and a lifted lambda's.
let private codeTables = set [ "Definitions"; "Lifted" ]

/// How to reach the node ids a key of a tuple type holds, as its items: none for a type that holds none. A table's key
/// holds a node id as itself, or as an item of a tuple (a call's, with what else the read is by).
type private KeyIds =
    { Items: obj -> obj array
      Make: obj array -> obj
      Ids: int array }

/// `KeyIds` by the type, worked out once each.
let private keyIds = System.Collections.Concurrent.ConcurrentDictionary<System.Type, KeyIds option>()

let private keyIdsOf (kind: System.Type) =
    keyIds.GetOrAdd(kind, fun kind ->
        if not (Microsoft.FSharp.Reflection.FSharpType.IsTuple kind) then None
        else
            match
                Microsoft.FSharp.Reflection.FSharpType.GetTupleElements kind
                |> Array.indexed
                |> Array.filter (fun (_, item) -> item = typeof<Parser.Program.NodeId>)
                |> Array.map fst
            with
            | [||] -> None
            | ids ->
                Some
                    { Items = Microsoft.FSharp.Reflection.FSharpValue.PreComputeTupleReader kind
                      Make = Microsoft.FSharp.Reflection.FSharpValue.PreComputeTupleConstructor kind
                      Ids = ids })

/// The node ids `key`, a read's, holds (see `KeyIds`).
let private nodeIdsOf (key: obj) : Parser.Program.NodeId seq =
    match key with
    | :? Parser.Program.NodeId as id -> Seq.singleton id
    | null -> Seq.empty
    | _ ->
        match keyIdsOf (key.GetType()) with
        | Some plan -> let items = plan.Items key in plan.Ids |> Seq.map (fun index -> unbox<Parser.Program.NodeId> items[index])
        | None -> Seq.empty

/// `key`, a read's, with each node id `ids` has paired given as it is now (see `KeyIds`).
let private renumbered (ids: Renumbering) (key: obj) : obj =
    let now (id: Parser.Program.NodeId) =
        match ids.TryGetValue id with
        | true, now -> now
        | false, _ -> id
    match key with
    | :? Parser.Program.NodeId as id -> box (now id)
    | null -> key
    | _ ->
        match keyIdsOf (key.GetType()) with
        | Some plan ->
            let items = plan.Items key
            for index in plan.Ids do
                items[index] <- box (now (unbox<Parser.Program.NodeId> items[index]))
            plan.Make items
        | None -> key

/// Reads `reads` again from `tables`, in order: the reads as they read now, if each answer is the same, or none, stopping
/// at the first that isn't. A read of code of a module a build checked again, a definition's, pairs its nodes' ids then
/// and now, in `pairings`, and a later read by one of those ids reads by the id it has now (see `Renumbering`). Once
/// code has been read anew, a read by a node id nothing paired must be by the id of a node the build has, one with a
/// type, or the function is lowered again: the id may be one of a node that is gone, which no table has, as no table had
/// the node it stood for.
let replayed (pairings: Pairings) (tables: Tables) (reads: Read list) : Read list option =
    let ids = pairings.Ids
    // Whether this replay has read code anew, which its later reads by node id are then read through `ids` for.
    let mutable anew = false
    let typed = tables.TryFind "ExprTypes"
    let live (id: Parser.Program.NodeId) = ids.ContainsKey id || typed |> Option.exists (fun reread -> not (isNull (reread (box id))))
    let sameCode (before: obj) (now: obj) =
        if obj.ReferenceEquals(before, now) || holdsSameCode before now then true
        else
            anew <- true
            let pairing = struct (before, now)
            match pairings.Outcomes.TryGetValue pairing with
            | true, same -> same
            | false, _ ->
                // Paired apart first, and kept only when it is the same code at the same places: a walk that stops at a
                // node at another place leaves nothing behind, for another function's read to be renumbered through.
                let paired = Renumbering()
                System.Threading.Interlocked.Increment &Walked |> ignore
                let same = sameAnswer before now && pairWithin paired before now
                if same then
                    for pair in paired do
                        ids[pair.Key] <- pair.Value
                pairings.Outcomes[pairing] <- same
                same
    let rec go (now: Read list) (reads: Read list) =
        match reads with
        | [] -> Some(List.rev now)
        | read :: rest ->
            match tables.TryFind read.Table with
            | None -> None
            | Some reread ->
                let key = if anew then renumbered ids read.Key else read.Key
                let answer = reread key
                let same = if codeTables.Contains read.Table then sameCode read.Answer answer else sameAnswer read.Answer answer
                if same && (not anew || Seq.forall live (nodeIdsOf read.Key)) then
                    go ({ read with Key = key; Answer = answer } :: now) rest
                else
                    None
    go [] reads
