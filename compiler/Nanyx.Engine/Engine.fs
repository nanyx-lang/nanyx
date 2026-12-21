namespace Nanyx.Engine

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading

/// What a question or an input is known by in an engine: its kind's name and its key, written out.
type AnswerId = (struct (string * string))

/// A question was asked, through the questions it asked in turn, for its own answer. `Chain` is each question on the
/// way, from the one first asked to the one that asked for it again.
exception QuestionCycle of Chain: AnswerId list

/// Something the compiler is told and doesn't work out: a file's text, a setting. `name` is its kind, `keyText`
/// writes a key out, so that two keys written alike are one key, `fingerprint` stands for a value, and `load` gives a
/// key's value the first time it is read, and again when the engine is told it may have changed.
[<Sealed>]
type Input<'key, 'value>(name: string, keyText: 'key -> string, fingerprint: 'value -> Fingerprint, load: 'key -> 'value) =
    member _.Name = name
    member _.Id(key: 'key) : AnswerId = struct (name, keyText key)
    member _.Fingerprint(value: 'value) = fingerprint value
    member _.Load(key: 'key) = load key

/// What the engine keeps of one question's answer, or of one input's value.
[<AllowNullLiteral>]
type internal Kept(isInput: bool, refresh: Asker -> Fingerprint) =
    /// Whether it is an input's value, which is told and not worked out.
    member _.IsInput = isInput
    /// One asker works the answer out at a time.
    member val Gate = obj ()
    member val Has = false with get, set
    member val Answer: obj = null with get, set
    member val Fingerprint = Unchecked.defaultof<Fingerprint> with get, set
    /// What working the answer out read, in the order it read it, each with the fingerprint it had.
    member val Read: struct (AnswerId * Fingerprint)[] = [||] with get, set
    /// The engine's revision the answer was last found to stand at.
    member val Verified = -1L with get, set
    /// The task that is working the answer out, or 0.
    member val Owner = 0L with get, set
    /// Finds the answer as it is now, working it out if it must, and gives its fingerprint.
    member _.Refresh(asker: Asker) = refresh asker

/// A stage of the compiler: a function from a key to an answer that reads inputs and other questions' answers, through
/// the `Asker` it is given, and nothing else. `name` is its kind, `keyText` writes a key out, `fingerprint` stands for
/// an answer, and `answer` works one out.
and [<Sealed>] Question<'key, 'answer>(name: string, keyText: 'key -> string, fingerprint: 'answer -> Fingerprint, answer: Asker -> 'key -> 'answer) =
    member _.Name = name
    member _.Id(key: 'key) : AnswerId = struct (name, keyText key)
    member _.Fingerprint(value: 'answer) = fingerprint value
    member _.Answer(asker: Asker, key: 'key) = answer asker key

/// What the working out of one answer asks through. It writes down each thing asked for, with the fingerprint it had,
/// which is what the answer is then known to depend on. It is handed to the work and not found on the thread, so
/// work that moves to another thread, as the checker does for its stack, still asks through it.
and [<Sealed; AllowNullLiteral>] Asker internal (engine: Engine, id: AnswerId voption, parent: Asker, task: int64) =
    let read = ResizeArray<struct (AnswerId * Fingerprint)>()

    member internal _.Parent = parent
    member internal _.Of = id
    member internal _.Task = task

    member internal _.Note(asked: AnswerId, fingerprint: Fingerprint) = lock read (fun () -> read.Add(struct (asked, fingerprint)))
    member internal _.Noted() = lock read (fun () -> read.ToArray())

    /// The answer to `question` for `key`, kept if it stands and worked out if not.
    member this.Ask(question: Question<'key, 'answer>, key: 'key) : 'answer = engine.AskFrom(this, question, key)

    /// The value of `input` for `key`.
    member this.Read(input: Input<'key, 'value>, key: 'key) : 'value = engine.ReadFrom(this, input, key)

/// Answers questions, and is the one thing that keeps work (see The compiler's architecture). With each answer it
/// keeps the answer's fingerprint and what working it out read. An answer stands while each thing it read has the
/// fingerprint it had; otherwise it is worked out again, and if its fingerprint comes out as it was, what read it
/// stands in turn.
///
/// Inputs are changed between askings, by one thread: `Set` and `Reload` while a question is being answered leave the
/// answer under way unsure of what it read.
and [<Sealed>] Engine() =
    let entries = ConcurrentDictionary<AnswerId, Kept>()
    /// Moves on each time an input's value changes: an answer found to stand at this revision is not looked at again
    /// until it moves.
    let mutable revision = 0L
    let mutable tasks = 0L
    let answered = ConcurrentDictionary<string, int ref>()
    /// What each task that waits for another to finish an answer waits for, to tell two that wait for each other.
    let waiting = Dictionary<int64, Kept>()

    let chainOf (asker: Asker) =
        let rec up (asker: Asker) acc =
            if isNull asker then acc
            else up asker.Parent (match asker.Of with ValueSome id -> id :: acc | ValueNone -> acc)
        up asker []

    /// Raises `QuestionCycle` if `id` is being answered for `asker`, or for an asker it is answering for.
    let refuseCycle (asker: Asker) (id: AnswerId) =
        let rec asking (asker: Asker) = not (isNull asker) && (asker.Of = ValueSome id || asking asker.Parent)
        if asking asker then raise (QuestionCycle(chainOf asker @ [ id ]))

    /// Takes `kept`'s gate for `asker`'s task, or raises `QuestionCycle` if the task that has it waits, through
    /// others, for this one: two tasks that each ask what the other is answering.
    let enter (asker: Asker) (id: AnswerId) (kept: Kept) =
        lock waiting (fun () ->
            let mutable holder = kept.Owner
            let mutable turns = 0
            while holder <> 0L && holder <> asker.Task && turns < 1024 do
                turns <- turns + 1
                holder <- match waiting.TryGetValue holder with | true, wanted -> wanted.Owner | false, _ -> 0L
            if holder = asker.Task && kept.Owner <> asker.Task then raise (QuestionCycle(chainOf asker @ [ id ]))
            waiting[asker.Task] <- kept)
        Monitor.Enter kept.Gate
        lock waiting (fun () ->
            waiting.Remove asker.Task |> ignore
            kept.Owner <- asker.Task)

    let leave (kept: Kept) =
        lock waiting (fun () -> kept.Owner <- 0L)
        Monitor.Exit kept.Gate

    /// How many times answers to the questions of the kind `name` have been worked out: the engine's work, for the
    /// tests, which count it.
    member _.TimesAnswered(name: string) : int =
        match answered.TryGetValue name with
        | true, count -> count.Value
        | false, _ -> 0

    /// How many answers of each kind have been worked out, by the kind's name: what a budget is checked against (see
    /// `Budget`).
    member _.Work() : Map<string, int> =
        answered |> Seq.map (fun (KeyValue(name, count)) -> name, count.Value) |> Map.ofSeq

    /// Runs `work`, and gives what it gave with how many answers of each kind were worked out meanwhile.
    member this.Measure(work: unit -> 'T) : 'T * Map<string, int> =
        let before = this.Work()
        let result = work ()
        let during =
            this.Work()
            |> Map.map (fun name count -> count - (before |> Map.tryFind name |> Option.defaultValue 0))
            |> Map.filter (fun _ count -> count > 0)
        result, during

    /// The fingerprint of every answer the engine has, and of every input's value, by what it is known by: two engines
    /// asked the same of the same inputs have the same.
    member _.Fingerprints() : Map<string * string, Fingerprint> =
        entries
        |> Seq.choose (fun (KeyValue(struct (kind, key), kept)) -> if kept.Has then Some((kind, key), kept.Fingerprint) else None)
        |> Map.ofSeq

    /// An asker for a command's own questions, which are no answer's.
    member this.Root() : Asker = Asker(this, ValueNone, null, Interlocked.Increment &tasks)

    /// The answer to `question` for `key`, asked by a command.
    member this.Ask(question: Question<'key, 'answer>, key: 'key) : 'answer = this.Root().Ask(question, key)

    /// Makes `value` the value of `input` for `key`. What read another value of it no longer stands.
    member _.Set(input: Input<'key, 'value>, key: 'key, value: 'value) =
        let fingerprint = input.Fingerprint value
        let kept = entries.GetOrAdd(input.Id key, fun _ -> Kept(true, fun _ -> failwith "an input is not answered"))
        lock kept.Gate (fun () ->
            if not kept.Has || kept.Fingerprint <> fingerprint then
                kept.Has <- true
                kept.Answer <- box value
                kept.Fingerprint <- fingerprint
                Interlocked.Increment &revision |> ignore)

    /// Loads the value of `input` for `key` again, as it may have changed.
    member this.Reload(input: Input<'key, 'value>, key: 'key) = this.Set(input, key, input.Load key)

    member internal this.ReadFrom(asker: Asker, input: Input<'key, 'value>, key: 'key) : 'value =
        let id = input.Id key
        let kept = entries.GetOrAdd(id, fun _ -> Kept(true, fun _ -> failwith "an input is not answered"))
        lock kept.Gate (fun () ->
            if not kept.Has then
                let value = input.Load key
                kept.Has <- true
                kept.Answer <- box value
                kept.Fingerprint <- input.Fingerprint value)
        asker.Note(id, kept.Fingerprint)
        unbox<'value> kept.Answer

    /// The fingerprint a thing an answer read has now: an input's as it is, a question's once its answer stands.
    member private _.Now(asker: Asker, id: AnswerId) : Fingerprint voption =
        match entries.TryGetValue id with
        | true, kept when kept.IsInput -> ValueSome kept.Fingerprint
        | true, kept -> ValueSome(kept.Refresh asker)
        | false, _ -> ValueNone

    /// Brings what is kept of `question` for `key` up to date for `asker`, and gives it.
    member private this.Ensure(asker: Asker, question: Question<'key, 'answer>, key: 'key) : Kept =
        let id = question.Id key
        refuseCycle asker id
        let kept = entries.GetOrAdd(id, fun _ -> Kept(false, fun asker -> (this.Ensure(asker, question, key)).Fingerprint))
        if kept.Verified = Volatile.Read &revision then kept
        else
            enter asker id kept
            try
                let now = Volatile.Read &revision
                if kept.Verified <> now then
                    // What it read is looked at through an asker of its own, whose notes are thrown away.
                    let standing () =
                        let checker = Asker(this, ValueSome id, asker, asker.Task)
                        kept.Read |> Array.forall (fun (struct (read, fingerprint)) -> this.Now(checker, read) = ValueSome fingerprint)
                    if not (kept.Has && standing ()) then
                        let worker = Asker(this, ValueSome id, asker, asker.Task)
                        let answer = question.Answer(worker, key)
                        answered.GetOrAdd(question.Name, fun _ -> ref 0) |> fun count -> Interlocked.Increment &count.contents |> ignore
                        kept.Answer <- box answer
                        kept.Fingerprint <- question.Fingerprint answer
                        kept.Read <- worker.Noted()
                        kept.Has <- true
                    kept.Verified <- now
                kept
            finally
                leave kept

    member internal this.AskFrom(asker: Asker, question: Question<'key, 'answer>, key: 'key) : 'answer =
        let kept = this.Ensure(asker, question, key)
        asker.Note(question.Id key, kept.Fingerprint)
        unbox<'answer> kept.Answer
