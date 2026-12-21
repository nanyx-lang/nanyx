namespace Nanyx.Engine

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Text
open System.Threading

/// A question was asked, through the questions it asked in turn, for its own answer. `Chain` is each question on the
/// way, from the one first asked to the one that asked for it again.
exception QuestionCycle of Chain: AnswerId list

/// How a key is written out, and read back. Two keys written alike are one key. A key is read back in a process that
/// finds it among what a stored answer read, and has not had the key itself.
type Key<'key> =
    { Text: 'key -> string
      OfText: string -> 'key }

module Key =
    /// A key that is text.
    let text: Key<string> = { Text = id; OfText = id }

/// How an answer is written as bytes, and read back. An answer's fingerprint is of these bytes, and they are what the
/// store keeps, so two answers that are the same answer must be written alike.
type Form<'answer> =
    { Bytes: 'answer -> byte array
      OfBytes: byte array -> 'answer }

module Form =
    /// An answer that is text.
    let text: Form<string> = { Bytes = Encoding.UTF8.GetBytes; OfBytes = Encoding.UTF8.GetString }

/// Something the compiler is told and doesn't work out: a file's text, a setting. `name` is its kind, `key` writes a
/// key out, `fingerprint` stands for a value, and `load` gives a key's value the first time it is read, and again
/// when the engine is told it may have changed. `load` is asked for a key that a stored answer read, which may be of
/// a thing that is no longer there: its value then says so, and loading it doesn't fail.
[<Sealed>]
type Input<'key, 'value>(name: string, key: Key<'key>, fingerprint: 'value -> Fingerprint, load: 'key -> 'value) =
    member _.Name = name
    member _.Key = key
    member _.Id(of': 'key) : AnswerId = struct (name, key.Text of')
    member _.Fingerprint(value: 'value) = fingerprint value
    member _.Load(of': 'key) = load of'

/// Raised to the working out of the answer that `Frame` is of, through whatever it asked: the answers `Ids`, of one
/// kind, depend on each other and are to be worked out together before it goes on.
exception internal Regroup of Frame: obj * Ids: AnswerId[]

/// Raised to a task's first asking: another task holds `Gate` and waits, through others, for an answer this task is
/// working out. This task lets go of everything, waits for the other, and asks again.
exception internal Contended of Gate: obj

/// What the engine keeps of one question's answer, or of one input's value.
[<AllowNullLiteral>]
type internal Kept(isInput: bool, refresh: Asker -> Fingerprint) =
    /// Whether it is an input's value, which is told and not worked out.
    member _.IsInput = isInput
    /// One asker works the answer out at a time.
    member val Gate = obj ()
    /// Whether its fingerprint and what it read are known: worked out here, or taken from the store.
    member val Has = false with get, set
    /// Whether the store has been asked for it.
    member val Sought = false with get, set
    /// Whether `Answer` is the answer. One taken from the store is known by its fingerprint until it is asked for.
    member val Loaded = false with get, set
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
/// the `Asker` it is given, and nothing else. `name` is its kind, `key` writes a key out, `form` writes an answer as
/// the bytes its fingerprint is of, and `answer` works one out.
///
/// `together` works out the answers of keys that depend on each other, as a group: each key's answer, in the keys'
/// order, without asking this question for any of them. With it, a cycle among this question's answers, through
/// whatever other questions, is not an error: the engine works them out together (see Groups, in The compiler's
/// architecture). The keys are in the order they are written out in.
and [<Sealed>] Question<'key, 'answer>
    (name: string, key: Key<'key>, form: Form<'answer>, answer: Asker -> 'key -> 'answer, ?together: Asker -> 'key array -> 'answer array) =
    member _.Name = name
    member _.Together = together
    member _.Key = key
    member _.Form = form
    member _.Id(of': 'key) : AnswerId = struct (name, key.Text of')
    member _.Answer(asker: Asker, of': 'key) = answer asker of'

/// What the working out of one answer asks through. It writes down each thing asked for, with the fingerprint it had,
/// which is what the answer is then known to depend on. It is handed to the work and not found on the thread, so
/// work that moves to another thread, as the checker does for its stack, still asks through it.
and [<Sealed; AllowNullLiteral>] Asker internal (engine: Engine, ids: AnswerId[], parent: Asker, task: int64, frame: obj, isGroup: bool) =
    let read = ResizeArray<struct (AnswerId * Fingerprint)>()

    member internal _.Parent = parent
    /// The answers it works out: one, a group's, or none for a command's own asker.
    member internal _.Of = ids
    member internal _.Task = task
    /// What stands for the working out it is part of, which a `Regroup` is raised to.
    member internal _.Frame = frame
    /// Whether it works out a group's answers together.
    member internal _.IsGroup = isGroup

    member internal _.Note(asked: AnswerId, fingerprint: Fingerprint) = lock read (fun () -> read.Add(struct (asked, fingerprint)))
    member internal _.Noted() = lock read (fun () -> read.ToArray())

    /// The answer to `question` for `key`, kept if it stands and worked out if not.
    member this.Ask(question: Question<'key, 'answer>, key: 'key) : 'answer = engine.AskFrom(this, question, key)

    /// The value of `input` for `key`.
    member this.Read(input: Input<'key, 'value>, key: 'key) : 'value = engine.ReadFrom(this, input, key)

    /// Stops the working out of the answer this asks for, and has the answers to `question` for `keys` worked out
    /// together first: for a group that is known before any of it is worked out, as most are from syntax. It doesn't
    /// come back. The answer that was being worked out is one of the group's.
    member _.AnswerTogether(question: Question<'key, 'answer>, keys: 'key seq) : 'never =
        if question.Together.IsNone then invalidArg (nameof question) $"'{question.Name}' has no way to answer a group"
        if isNull frame then invalidOp "A command's own asker works no answer out"
        engine.Knows question
        raise (Regroup(frame, keys |> Seq.map question.Id |> Seq.distinct |> Seq.sort |> Array.ofSeq))

/// Answers questions, and is the one thing that keeps work (see The compiler's architecture). With each answer it
/// keeps the answer's fingerprint and what working it out read. An answer stands while each thing it read has the
/// fingerprint it had; otherwise it is worked out again, and if its fingerprint comes out as it was, what read it
/// stands in turn.
///
/// With a `store`, each answer worked out is kept in it, and an answer the engine doesn't have is taken from it:
/// first its fingerprint and what it read, which is enough to find whether it stands, and its bytes only if the
/// answer itself is asked for. An answer in the store that read a kind of question or input the engine has not been
/// told of (`Knows`) and has not been asked is worked out again.
///
/// A question asked for its own answer, through the questions it asked, is a cycle. Where the answers on the way
/// round are of a question that can answer a group (`Question`'s `together`), the engine gives up what was begun,
/// works those out together, and goes on from there; a group that then meets another answer of its kind the same
/// way is begun again with that one in it. Any other cycle is `QuestionCycle`. Two tasks that each ask for what the
/// other is working out are not one: the task that finds it lets go of all it holds, waits for the other, and asks
/// again, so a group they both began is worked out by one of them and a cycle is reported to both.
///
/// Inputs are changed between askings, by one thread: `Set` and `Reload` while a question is being answered leave the
/// answer under way unsure of what it read.
and [<Sealed>] Engine(store: Store) =
    let entries = ConcurrentDictionary<AnswerId, Kept>()
    /// What is kept for a key of each kind the engine knows, by the kind's name and the key written out.
    let kinds = ConcurrentDictionary<string, string -> Kept>()
    /// How the answers of each kind that can be are worked out together: for an asker, the frame of the working out
    /// that does it and the answer it holds the gate of, the answers to work out.
    let groupers = ConcurrentDictionary<string, Asker -> obj -> Kept -> AnswerId[] -> unit>()
    /// Moves on each time an input's value changes: an answer found to stand at this revision is not looked at again
    /// until it moves.
    let mutable revision = 0L
    let mutable tasks = 0L
    let answered = ConcurrentDictionary<string, int ref>()
    let count (what: string) = answered.GetOrAdd(what, fun _ -> ref 0) |> fun count -> Interlocked.Increment &count.contents |> ignore
    /// What each task that waits for another to finish an answer waits for, to tell two that wait for each other.
    let waiting = Dictionary<int64, Kept>()

    let chainOf (asker: Asker) =
        let rec up (asker: Asker) acc =
            if isNull asker then acc
            else up asker.Parent (List.ofArray asker.Of @ acc)
        up asker []

    let kindOf (struct (kind, _): AnswerId) = kind

    /// If `id` is being answered for `asker`, or for an asker it is answering for, it has been asked for its own
    /// answer. Where the answers on the way round are of one kind that can be worked out together, raises `Regroup`
    /// to the working out of `id`, for it to do that. Otherwise, and where they are the group already being worked
    /// out, raises `QuestionCycle`.
    let refuseCycle (asker: Asker) (id: AnswerId) =
        let rec holder (asker: Asker) = if isNull asker || Array.contains id asker.Of then asker else holder asker.Parent
        let top = holder asker
        if not (isNull top) then
            let rec round (asker: Asker) (acc: AnswerId[]) =
                let acc = Array.append asker.Of acc
                if obj.ReferenceEquals(asker, top) then acc else round asker.Parent acc
            let together (ids: AnswerId[]) = ids |> Array.filter (kindOf >> groupers.ContainsKey) |> Array.distinct |> Array.sort
            let group = together (round asker [||])
            let oneKind = (group |> Array.map kindOf |> Array.distinct).Length = 1
            if not oneKind || (top.IsGroup && group = together top.Of) then raise (QuestionCycle(chainOf asker @ [ id ]))
            raise (Regroup(top.Frame, group))

    /// Takes `kept`'s gate for `asker`'s task, or raises `Contended` if the task that has it waits, through others,
    /// for this one: two tasks that each ask what the other is answering.
    let enter (asker: Asker) (id: AnswerId) (kept: Kept) =
        lock waiting (fun () ->
            let mutable holder = kept.Owner
            let mutable turns = 0
            while holder <> 0L && holder <> asker.Task && turns < 1024 do
                turns <- turns + 1
                holder <- match waiting.TryGetValue holder with | true, wanted -> wanted.Owner | false, _ -> 0L
            if holder = asker.Task && kept.Owner <> asker.Task then raise (Contended kept.Gate)
            waiting[asker.Task] <- kept)
        Monitor.Enter kept.Gate
        lock waiting (fun () ->
            waiting.Remove asker.Task |> ignore
            kept.Owner <- asker.Task)

    let leave (kept: Kept) =
        lock waiting (fun () -> kept.Owner <- 0L)
        Monitor.Exit kept.Gate

    /// An engine that keeps its answers for the process alone.
    new() = Engine(null)

    /// How many times answers to the questions of the kind `name` have been worked out: the engine's work, for the
    /// tests, which count it.
    member _.TimesAnswered(name: string) : int =
        match answered.TryGetValue name with
        | true, count -> count.Value
        | false, _ -> 0

    /// How many answers of each kind have been worked out, by the kind's name: what a budget is checked against (see
    /// `Budget`). Answers read from the store are counted too, as the kind's name and `from the store`.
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
    member this.Root() : Asker = Asker(this, [||], null, Interlocked.Increment &tasks, null, false)

    /// The answer to `question` for `key`, asked by a command.
    member this.Ask(question: Question<'key, 'answer>, key: 'key) : 'answer = this.Root().Ask(question, key)

    /// Makes `value` the value of `input` for `key`. What read another value of it no longer stands.
    member this.Set(input: Input<'key, 'value>, key: 'key, value: 'value) =
        let fingerprint = input.Fingerprint value
        let kept = this.Told(input, key)
        lock kept.Gate (fun () ->
            if not kept.Has || kept.Fingerprint <> fingerprint then
                kept.Has <- true
                kept.Answer <- box value
                kept.Fingerprint <- fingerprint
                Interlocked.Increment &revision |> ignore)

    /// Loads the value of `input` for `key` again, as it may have changed.
    member this.Reload(input: Input<'key, 'value>, key: 'key) = this.Set(input, key, input.Load key)

    /// Tells the engine of `input`, so that an answer in the store that read it can be found to stand.
    member this.Knows(input: Input<'key, 'value>) =
        kinds.TryAdd(input.Name, fun key -> this.Told(input, input.Key.OfText key)) |> ignore

    /// Tells the engine of `question`, so that an answer in the store that read it can be found to stand.
    member this.Knows(question: Question<'key, 'answer>) =
        if not (kinds.ContainsKey question.Name) then
            match question.Together with
            | Some work -> groupers.TryAdd(question.Name, fun asker frame held ids -> this.Together(asker, frame, held, question, work, ids)) |> ignore
            | None -> ()
            kinds.TryAdd(question.Name, fun key -> this.Asked(question, question.Key.OfText key)) |> ignore

    /// What is kept of `input` for `key`.
    member private this.Told(input: Input<'key, 'value>, key: 'key) : Kept =
        this.Knows input
        let id = input.Id key
        entries.GetOrAdd(id, fun _ ->
            Kept(true, fun _ ->
                let kept = entries[id]
                lock kept.Gate (fun () ->
                    if not kept.Has then
                        let value = input.Load key
                        kept.Answer <- box value
                        kept.Fingerprint <- input.Fingerprint value
                        kept.Has <- true)
                kept.Fingerprint))

    /// What is kept of `question` for `key`.
    member private this.Asked(question: Question<'key, 'answer>, key: 'key) : Kept =
        this.Knows question
        entries.GetOrAdd(question.Id key, fun _ -> Kept(false, fun asker -> (this.Ensure(asker, question, key, false)).Fingerprint))

    member internal this.ReadFrom(asker: Asker, input: Input<'key, 'value>, key: 'key) : 'value =
        let kept = this.Told(input, key)
        let fingerprint = kept.Refresh asker
        asker.Note(input.Id key, fingerprint)
        unbox<'value> kept.Answer

    /// The fingerprint a thing an answer read has now: an input's as it is, a question's once its answer stands.
    /// None for a thing of a kind the engine doesn't know.
    member private _.Now(asker: Asker, id: AnswerId) : Fingerprint voption =
        let struct (kind, key) = id
        match entries.TryGetValue id with
        | true, kept -> ValueSome(kept.Refresh asker)
        | false, _ ->
            match kinds.TryGetValue kind with
            | true, keptOf -> ValueSome((keptOf key).Refresh asker)
            | false, _ -> ValueNone

    /// Brings what is kept of `question` for `key` up to date for `asker`, and gives it. Where the answer itself is
    /// `wanted`, and not only whether it stands, it is there to be read.
    member private this.Ensure(asker: Asker, question: Question<'key, 'answer>, key: 'key, wanted: bool) : Kept =
        let id = question.Id key
        refuseCycle asker id
        let kept = this.Asked(question, key)
        if kept.Verified = Volatile.Read &revision && (kept.Loaded || not wanted) then kept
        else
            enter asker id kept
            try
                // What this working out is known by to what it asks, for a group found on the way to come back to.
                let frame = obj ()
                let mutable group: AnswerId[] = null
                let mutable settled = false
                while not settled do
                    try
                        // A group found while this was worked out is worked out first. Either this is one of it, and
                        // then stands, or it asked for one of it, and is now worked out with that there to read.
                        if not (isNull group) then groupers[kindOf group[0]] asker frame kept group
                        let now = Volatile.Read &revision
                        if not kept.Sought then
                            kept.Sought <- true
                            if not (isNull store) then
                                match store.Answer id with
                                | ValueSome stored ->
                                    kept.Fingerprint <- stored.Fingerprint
                                    kept.Read <- stored.Read
                                    kept.Has <- true
                                | ValueNone -> ()
                        // What it read is looked at through an asker of its own, whose notes are thrown away.
                        let standing () =
                            let checker = Asker(this, [| id |], asker, asker.Task, frame, false)
                            kept.Read |> Array.forall (fun (struct (read, fingerprint)) -> this.Now(checker, read) = ValueSome fingerprint)
                        let mutable stands = kept.Has && (kept.Verified = now || standing ())
                        if stands && wanted && not kept.Loaded then
                            // It stands and was never read from the store. If its bytes are gone, it is worked out again.
                            match store.Blob kept.Fingerprint with
                            | ValueSome bytes ->
                                kept.Answer <- box (question.Form.OfBytes bytes)
                                kept.Loaded <- true
                                count (question.Name + " from the store")
                            | ValueNone -> stands <- false
                        if not stands then
                            let worker = Asker(this, [| id |], asker, asker.Task, frame, false)
                            let answer = question.Answer(worker, key)
                            this.Keep(question, id, kept, answer, worker.Noted())
                        kept.Verified <- now
                        settled <- true
                    with Regroup(target, ids) when obj.ReferenceEquals(target, frame) ->
                        if not (isNull group) && ids = group then
                            invalidOp $"The answers of '{kindOf ids[0]}' that were worked out together are asked to be again"
                        group <- ids
                kept
            finally
                leave kept

    /// Makes `answer`, which read `read`, what is kept of `question` as `id`, here and in the store.
    member private _.Keep(question: Question<'key, 'answer>, id: AnswerId, kept: Kept, answer: 'answer, read: struct (AnswerId * Fingerprint)[]) =
        count question.Name
        let bytes = question.Form.Bytes answer
        kept.Answer <- box answer
        kept.Fingerprint <- Fingerprint.ofBytes (ReadOnlySpan bytes)
        kept.Read <- read
        kept.Has <- true
        kept.Loaded <- true
        if not (isNull store) then store.Keep(id, { Fingerprint = kept.Fingerprint; Read = read }, bytes)

    /// Works out the answers `ids` of `question` together, with `work`, for the working out `frame` stands for, which
    /// holds the gate of `held`. Each is kept with what the work read, which is the same for all of them.
    member private this.Together
        (asker: Asker, frame: obj, held: Kept, question: Question<'key, 'answer>, work: Asker -> 'key array -> 'answer array, ids: AnswerId[])
        =
        let keys = ids |> Array.map (fun (struct (_, key)) -> question.Key.OfText key)
        let members = keys |> Array.map (fun key -> this.Asked(question, key))
        let entered = ResizeArray<Kept>()
        try
            for index in 0 .. ids.Length - 1 do
                if not (obj.ReferenceEquals(members[index], held)) then
                    enter asker ids[index] members[index]
                    entered.Add members[index]
            // An answer of the group asked for from inside it is the group asked for its own answer.
            let worker = Asker(this, ids, asker, asker.Task, frame, true)
            let answers = work worker keys
            if answers.Length <> keys.Length then invalidOp $"'{question.Name}' gave {answers.Length} answers for a group of {keys.Length}"
            let read = worker.Noted()
            let now = Volatile.Read &revision
            for index in 0 .. ids.Length - 1 do
                this.Keep(question, ids[index], members[index], answers[index], read)
                members[index].Sought <- true
                members[index].Verified <- now
        finally
            for entered in entered do leave entered

    member internal this.AskFrom(asker: Asker, question: Question<'key, 'answer>, key: 'key) : 'answer =
        // A command's own asker holds nothing: where another task waits for what this one was working out, it waits
        // for that task and asks again.
        let rec ensure () =
            try this.Ensure(asker, question, key, true)
            with Contended gate when isNull asker.Parent ->
                lock gate ignore
                ensure ()
        let kept = ensure ()
        asker.Note(question.Id key, kept.Fingerprint)
        unbox<'answer> kept.Answer
