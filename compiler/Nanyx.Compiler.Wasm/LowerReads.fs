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

    /// `f ()`, with the reads it makes on this thread written down in `reads`, or with none written down if `reads` is
    /// null.
    static member During(reads: Reads, f: unit -> 'T) : 'T =
        let outer = Recording.reads
        Recording.reads <- reads
        try f () finally Recording.reads <- outer

/// A table of the typed module's, by key, whose reads are written down (see `Recording`).
[<Sealed; AllowNullLiteral>]
type Table<'K, 'V when 'K: comparison>(name: string, map: Map<'K, 'V>) =
    /// The table's name, which a read of it is written down by.
    member _.Name = name

    member _.TryFind(key: 'K) : 'V option =
        let answer = map.TryFind key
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
    member _.Reread(key: obj) : obj = Table<'K, 'V>.Answer(map.TryFind(unbox<'K> key))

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

/// Reads `reads` again from `tables`, in order, and says whether each answer is the same; it stops at the first that
/// isn't.
let sameAnswers (tables: Tables) (reads: Read list) =
    reads
    |> List.forall (fun read ->
        match tables.TryFind read.Table with
        | Some reread -> sameAnswer read.Answer (reread read.Key)
        | None -> false)
