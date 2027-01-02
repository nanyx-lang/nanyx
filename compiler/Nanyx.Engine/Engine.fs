namespace Nanyx.Engine

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Text
open System.Threading

/// A question was asked, through the questions it asked in turn, for its own answer. `Chain` is each question on the
/// way, from the one first asked to the one that asked for it again.
exception QuestionCycle of Chain: AnswerId list

/// An input's value changed while a command's question was being answered, and the engine gave the asking up: it
/// stopped the work at the next thing it asked, and gives the command nothing. What it had finished by then is kept,
/// each answer with the fingerprint of each thing as it read it, so the next asking works out again whatever read
/// what has changed, and nothing else.
exception AskingGivenUp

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
    let mutable handles: obj = null
    /// The engine that last read it, with what that engine keeps for each of its keys (see `Engine.HandlesOf`).
    member internal _.Handles
        with get () = Volatile.Read &handles
        and set (value: obj) = Volatile.Write(&handles, value)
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

/// How many answers of one kind an engine has worked out, read from its store, and looked at to find whether they
/// stand: what a budget is checked against (see `Budget`).
[<Sealed>]
type internal Counts(name: string) =
    let mutable answered = 0
    let mutable fromStore = 0
    let mutable looked = 0
    member _.Name = name
    member _.Answered = Volatile.Read &answered
    member _.FromStore = Volatile.Read &fromStore
    member _.Looked = Volatile.Read &looked
    member _.Answer() = Interlocked.Increment &answered |> ignore
    member _.Take() = Interlocked.Increment &fromStore |> ignore
    member _.Look() = Interlocked.Increment &looked |> ignore

/// The fingerprint of an answer, or of an input's value, worked out the first time it is needed. Writing an answer
/// out to fingerprint it may cost as much as working it out, and it is needed only to tell whether an answer worked
/// out again is the one it was, or to keep it in a store: an answer nothing works out again never has one. Once it is
/// worked out it lets go of the answer it is of.
type internal Print = Lazy<Fingerprint>

/// What is known of an answer, or of an input's value, at one time: its fingerprint, what working it out read, in the
/// order it read it, each with the fingerprint it had, and the answer, if it is `Loaded`: one taken from the store is
/// known by its fingerprint until it is asked for. It is never changed. A newer one takes its place, so a reader that
/// holds one reads a fingerprint and an answer that belong together, whatever a writer does meanwhile.
///
/// What it read is held as the engine's own handles, `Read`, which are followed without a key being written out or
/// looked up. One taken from the store has what it read by name, `Stored`, and no `Read`, until it is first looked
/// at: the names are found then, once.
[<Sealed; AllowNullLiteral>]
type internal Held(print: Print, read: struct (Kept * Print)[], stored: struct (AnswerId * Fingerprint)[], answer: obj, loaded: bool) =
    member _.Fingerprint = print.Value
    /// Its fingerprint, which a reader writes down without having it worked out.
    member _.Print = print
    member _.Read = read
    member _.Stored = stored
    member _.Answer = answer
    member _.Loaded = loaded

/// What the engine keeps of one question's answer, or of one input's value, and the handle it knows it by: a key is
/// written out as text once, for `Id`, when the engine first meets it, and after that the engine goes by this. It
/// never leaves the process: an answer, a fingerprint and the store hold names.
and [<AllowNullLiteral>] internal Kept(id: AnswerId, isInput: bool, counts: Counts, refresh: Asker -> Print) =
    let mutable held: Held = null
    let mutable stands = false
    let mutable owner = 0L
    /// What it is known by outside the process: its kind's name and its key, written out.
    member _.Id = id
    /// Whether it is an input's value, which is told and not worked out.
    member _.IsInput = isInput
    member _.Counts = counts
    /// One asker works the answer out at a time.
    member val Gate = obj ()
    /// What is known of it, or null: worked out here, or taken from the store. Written by whoever has the gate, and
    /// read by anyone.
    member _.Held
        with get () = Volatile.Read &held
        and set (value: Held) = Volatile.Write(&held, value)
    /// Whether the store has been asked for it. Read and written by whoever has the gate.
    member val Sought = false with get, set
    /// Whether the answer is known to stand: it was worked out, or found to stand, and nothing it reads, through
    /// whatever answers, has changed since. Written after `Held`, so one who reads this and then `Held` reads what
    /// was found to stand, or something newer. An input's value is never asked this.
    member _.Stands
        with get () = Volatile.Read &stands
        and set (value: bool) = Volatile.Write(&stands, value)
    /// The answers that read this one, or this input's value, the last time each was worked out or found to stand:
    /// what a change to it reaches (see `Engine.Set`).
    member val Readers = ConcurrentDictionary<Kept, byte>(HashIdentity.Reference)
    /// The task that is working the answer out, or 0.
    member _.Owner
        with get () = Volatile.Read &owner
        and set (value: int64) = Volatile.Write(&owner, value)
    /// Finds the answer as it is now, working it out if it must, and gives its fingerprint, not yet worked out.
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
    let mutable handles: obj = null
    /// The engine that last asked it, with what that engine keeps for each of its keys (see `Engine.HandlesOf`).
    member internal _.Handles
        with get () = Volatile.Read &handles
        and set (value: obj) = Volatile.Write(&handles, value)
    member _.Name = name
    member _.Together = together
    member _.Key = key
    member _.Form = form
    member _.Id(of': 'key) : AnswerId = struct (name, key.Text of')
    member _.Answer(asker: Asker, of': 'key) = answer asker of'

/// What the working out of one answer asks through. It writes down each thing asked for, with the fingerprint it had,
/// which is what the answer is then known to depend on. It is handed to the work and not found on the thread, so
/// work that moves to another thread, as the checker does for its stack, still asks through it.
and [<Sealed; AllowNullLiteral>] Asker internal (engine: Engine, ids: AnswerId[], parent: Asker, task: int64, started: int64, frame: obj, isGroup: bool) =
    let read = ResizeArray<struct (Kept * Print)>()

    member internal _.Parent = parent
    /// How many times an input's value had changed when the command's asking this is part of began (see
    /// `Engine.Set`): once it has changed again, the asking is given up.
    member internal _.Started = started
    /// The answers it works out: one, a group's, or none for a command's own asker.
    member internal _.Of = ids
    member internal _.Task = task
    /// What stands for the working out it is part of, which a `Regroup` is raised to.
    member internal _.Frame = frame
    /// Whether it works out a group's answers together.
    member internal _.IsGroup = isGroup

    member internal _.Note(asked: Kept, print: Print) = lock read (fun () -> read.Add(struct (asked, print)))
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
/// It asks forward from a change: with each answer it keeps the answers that read it, and when an input's value
/// changes, each answer that reaches, through whatever answers, is no longer known to stand, and is looked at when it
/// is next asked for. What the change doesn't reach stands unlooked at. An answer the engine has never found to
/// stand, as one taken from the store is until it is asked for, is looked at from the question down.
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
/// An input may change while a question is being answered, as it does at each keystroke in an editor. The asking
/// under way is then given up (`AskingGivenUp`): it is stopped at the next thing it asks. An answer it finished
/// after the change may have read some inputs as they were and some as they are. It is kept, with the fingerprint of
/// each thing as it read it, and is not known to stand, so the next asking looks at it and works it out again if
/// what it read is no longer so.
and [<Sealed>] Engine(store: Store) =
    /// What is kept of each answer and each input's value, by what it is known by outside the process: how a thing
    /// a stored answer names is found.
    let entries = ConcurrentDictionary<AnswerId, Kept>()
    /// The same, for each kind, by the key itself and not its text (see `HandlesOf`): a
    /// `ConcurrentDictionary<ValueTuple<'key>, Kept>` for the kind's type of key.
    let keyed = ConcurrentDictionary<string, obj>()
    /// What is kept for a key of each kind the engine knows, by the kind's name and the key written out.
    let kinds = ConcurrentDictionary<string, string -> Kept>()
    /// How the answers of each kind that can be are worked out together: for an asker, the frame of the working out
    /// that does it and the answer it holds the gate of, the answers to work out.
    let groupers = ConcurrentDictionary<string, Asker -> obj -> Kept -> AnswerId[] -> unit>()
    let mutable tasks = 0L
    /// How many times an input's value has changed. An asking that began before the last of them is given up.
    let mutable changes = 0L
    let counts = ConcurrentDictionary<string, Counts>()
    let countsOf (kind: string) = counts.GetOrAdd(kind, fun kind -> Counts kind)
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
    /// for this one: two tasks that each ask what the other is answering. A gate that is free is taken without the
    /// engine's own lock: who holds what is looked at only by a task that has to wait.
    let enter (asker: Asker) (kept: Kept) =
        if Monitor.TryEnter kept.Gate then kept.Owner <- asker.Task
        else
            lock waiting (fun () ->
                let mutable holder = kept.Owner
                let mutable turns = 0
                while holder <> 0L && holder <> asker.Task && turns < 1024 do
                    turns <- turns + 1
                    holder <- match waiting.TryGetValue holder with | true, wanted -> wanted.Owner | false, _ -> 0L
                if holder = asker.Task && kept.Owner <> asker.Task then raise (Contended kept.Gate)
                waiting[asker.Task] <- kept)
            try Monitor.Enter kept.Gate
            finally lock waiting (fun () -> waiting.Remove asker.Task |> ignore)
            kept.Owner <- asker.Task

    let leave (kept: Kept) =
        kept.Owner <- 0L
        Monitor.Exit kept.Gate

    /// What `work` gives, on a thread of its own with a large stack where this one's is nearly used up: answering and
    /// looking nest once for each answer on the way down, and a chain of them may be longer than a stack.
    let deep (work: unit -> 'T) : 'T =
        if Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack() then work ()
        else
            let result = ref Unchecked.defaultof<'T>
            let failure = ref (null: Runtime.ExceptionServices.ExceptionDispatchInfo)
            let thread =
                Thread(
                    (fun () -> try result.Value <- work () with error -> failure.Value <- Runtime.ExceptionServices.ExceptionDispatchInfo.Capture error),
                    64 * 1024 * 1024
                )
            thread.Start()
            thread.Join()
            if not (isNull failure.Value) then failure.Value.Throw()
            result.Value
    /// An engine that keeps its answers for the process alone.
    new() = Engine(null)

    /// How many times answers to the questions of the kind `name` have been worked out: the engine's work, for the
    /// tests, which count it.
    member _.TimesAnswered(name: string) : int =
        match counts.TryGetValue name with
        | true, count -> count.Answered
        | false, _ -> 0

    /// What the engine has done, by kind: what a budget is checked against (see `Budget`). Under a kind's name, how
    /// many of its answers have been worked out; under its name and `from the store`, how many were read from the
    /// store; under its name and `looked at`, how many times one it had was looked at to find whether it stands, which
    /// is done once for each answer reached after an input changes.
    member _.Work() : Map<string, int> =
        counts.Values
        |> Seq.collect (fun count ->
            [ count.Name, count.Answered; count.Name + " from the store", count.FromStore; count.Name + " looked at", count.Looked ])
        |> Seq.filter (fun (_, times) -> times > 0)
        |> Map.ofSeq

    /// Runs `work`, and gives what it gave with what the engine did meanwhile (see `Work`).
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
        |> Seq.choose (fun (KeyValue(struct (kind, key), kept)) ->
            match kept.Held with
            | null -> None
            | held -> Some((kind, key), held.Fingerprint))
        |> Map.ofSeq
    /// An asker for a command's own questions, which are no answer's.
    member this.Root() : Asker = Asker(this, [||], null, Interlocked.Increment &tasks, Volatile.Read &changes, null, false)

    /// The answer to `question` for `key`, asked by a command. `AskingGivenUp` if an input's value changes before
    /// it is given.
    member this.Ask(question: Question<'key, 'answer>, key: 'key) : 'answer = this.Root().Ask(question, key)

    /// The answers to `question` for each of `keys`, in their order, asked by a command together: each as a task of
    /// its own, on as many threads as the machine gives. A question is answered on the thread that asked it, so this
    /// is how a command that needs many answers has them worked out at once, and how the engine tells two of them
    /// that wait for each other from a cycle. One that fails fails the asking, with what it failed with, as one
    /// that is given up does.
    member this.AskAll(question: Question<'key, 'answer>, keys: 'key seq) : 'answer[] =
        let keys = Array.ofSeq keys
        let answers = Array.zeroCreate keys.Length
        match keys.Length with
        | 0 -> ()
        | 1 -> answers[0] <- this.Ask(question, keys[0])
        | _ ->
            try
                Threading.Tasks.Parallel.For(0, keys.Length, fun index -> answers[index] <- this.Ask(question, keys[index])) |> ignore
            with :? AggregateException as failed ->
                // The first to fail, as it failed: what asked sees the failure, not that it was one of many.
                Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed.Flatten().InnerExceptions[0]).Throw()
        answers

    /// Makes `value` the value of `input` for `key`. What read another value of it no longer stands, and an asking
    /// under way is given up. It may be called at any time, from any thread.
    member this.Set(input: Input<'key, 'value>, key: 'key, value: 'value) =
        let fingerprint = input.Fingerprint value
        let kept = this.Told(input, key)
        lock kept.Gate (fun () ->
            let held = kept.Held
            if isNull held || held.Fingerprint <> fingerprint then
                // In this order. An answer being worked out now is written down as a reader of what it read and
                // said to stand before it finds whether a change overtook it (see `Overtaken`): so either it sees
                // this count moved, or the walk below finds it standing among the readers.
                Interlocked.Increment &changes |> ignore
                kept.Held <- Held(Print.CreateFromValue fingerprint, [||], null, box value, true)
                this.Unsettle kept)

    /// Makes `value` the value of `input` for `key`, as `Set` does, without working its fingerprint out: for a value
    /// whose fingerprint costs much, told by one who knows it may have changed. What read the value there was is no
    /// longer known to stand, and is looked at when it is next asked for, which is when the two fingerprints are
    /// worked out and compared. A value told for the first time, that nothing read another value of, never has one.
    member this.SetUnread(input: Input<'key, 'value>, key: 'key, value: 'value) =
        let kept = this.Told(input, key)
        lock kept.Gate (fun () ->
            Interlocked.Increment &changes |> ignore
            kept.Held <- Held(lazy (input.Fingerprint value), [||], null, box value, true)
            this.Unsettle kept)
    /// Loads the value of `input` for `key` again, as it may have changed.
    member this.Reload(input: Input<'key, 'value>, key: 'key) = this.Set(input, key, input.Load key)

    /// Tells the engine of `input`, so that an answer in the store that read it can be found to stand.
    member this.Knows(input: Input<'key, 'value>) =
        if not (kinds.ContainsKey input.Name) then kinds.TryAdd(input.Name, fun text -> this.Told(input, input.Key.OfText text)) |> ignore

    /// Tells the engine of `question`, so that an answer in the store that read it can be found to stand.
    member this.Knows(question: Question<'key, 'answer>) =
        if not (kinds.ContainsKey question.Name) then
            match question.Together with
            | Some work -> groupers.TryAdd(question.Name, fun asker frame held ids -> this.Together(asker, frame, held, question, work, ids)) |> ignore
            | None -> ()
            kinds.TryAdd(question.Name, fun text -> this.Asked(question, question.Key.OfText text)) |> ignore

    /// Asks forward from `changed`, an input whose value is another: each answer that read it, and each that read
    /// one of those, and so on, is no longer known to stand, and is looked at when it is next asked for. An answer
    /// the change doesn't reach stands unlooked at, so a change costs by what it reaches and not by what the engine
    /// holds. One that already isn't known to stand is gone no further from: what read it was reached when it
    /// stopped standing, or never stood on it.
    member private _.Unsettle(changed: Kept) =
        let reached = Stack<Kept>()
        reached.Push changed
        while reached.Count > 0 do
            for KeyValue(reader, _) in reached.Pop().Readers do
                if reader.Stands then
                    reader.Stands <- false
                    reached.Push reader

    /// Writes down that `reader`, an answer, read each of `read`, and no longer reads what it `read before` and
    /// doesn't now: what `Unsettle` goes by.
    member private _.Reads(reader: Kept, before: struct (Kept * Print)[], read: struct (Kept * Print)[]) =
        for struct (asked, _) in read do asked.Readers[reader] <- 0uy
        if not (isNull before) && not (obj.ReferenceEquals(before, read)) then
            for struct (asked, _) in before do
                if not (read |> Array.exists (fun (struct (still, _)) -> obj.ReferenceEquals(still, asked))) then
                    asked.Readers.TryRemove reader |> ignore

    /// What the engine keeps for each key of the kind `name`, by the key: how a key it has met is found without
    /// being written out. `handles` is where the question or input of that kind keeps the engine that last asked it
    /// with this, so that the kind's name is looked up only when another engine has asked since.
    member private this.HandlesOf<'key>(name: string, handles: obj, remember: obj -> unit) : ConcurrentDictionary<ValueTuple<'key>, Kept> =
        match handles with
        | :? (struct (obj * ConcurrentDictionary<ValueTuple<'key>, Kept>)) as known when (let struct (engine, _) = known in obj.ReferenceEquals(engine, this)) ->
            let struct (_, byKey) = known
            byKey
        | _ ->
            let byKey =
                keyed.GetOrAdd(name, fun _ ->
                    // A key that is `()` is null, which no dictionary takes as a key by itself.
                    let keys = EqualityComparer<'key>.Default
                    let comparer =
                        { new IEqualityComparer<ValueTuple<'key>> with
                            member _.Equals(one, other) = keys.Equals(one.Item1, other.Item1)
                            member _.GetHashCode(one) = if obj.ReferenceEquals(one.Item1, null) then 0 else keys.GetHashCode one.Item1 }
                    box (ConcurrentDictionary<ValueTuple<'key>, Kept>(comparer)))
                :?> ConcurrentDictionary<ValueTuple<'key>, Kept>
            remember (box (struct (box this, byKey)))
            byKey

    /// What is kept of `input` for `key`.
    member private this.Told(input: Input<'key, 'value>, key: 'key) : Kept =
        let byKey = this.HandlesOf<'key>(input.Name, input.Handles, fun handles -> input.Handles <- handles)
        match byKey.TryGetValue(ValueTuple<'key> key) with
        | true, kept -> kept
        | false, _ ->
            this.Knows input
            let id = input.Id key
            let kept =
                entries.GetOrAdd(id, fun _ ->
                    Kept(id, true, countsOf input.Name, fun _ ->
                        let kept = entries[id]
                        if isNull kept.Held then
                            lock kept.Gate (fun () ->
                                if isNull kept.Held then
                                    let value = input.Load key
                                    kept.Held <- Held(Print.CreateFromValue(input.Fingerprint value), [||], null, box value, true))
                        kept.Held.Print))
            byKey.TryAdd(ValueTuple<'key> key, kept) |> ignore
            kept

    /// What is kept of `question` for `key`.
    member private this.Asked(question: Question<'key, 'answer>, key: 'key) : Kept =
        let byKey = this.HandlesOf<'key>(question.Name, question.Handles, fun handles -> question.Handles <- handles)
        match byKey.TryGetValue(ValueTuple<'key> key) with
        | true, kept -> kept
        | false, _ ->
            this.Knows question
            let id = question.Id key
            let kept = entries.GetOrAdd(id, fun _ -> Kept(id, false, countsOf question.Name, fun asker -> (this.Ensure(asker, question, key, entries[id], false)).Print))
            byKey.TryAdd(ValueTuple<'key> key, kept) |> ignore
            kept

    /// Whether an input's value has changed since the command's asking `asker` is part of began.
    member private _.Overtaken(asker: Asker) = asker.Started <> Volatile.Read &changes

    /// Whether an asking under way when an input changes is given up, as it is unless this is set to false. An
    /// editor wants it so: the text it asked about is no longer there. A process whose commands each read their own
    /// files, several at once, does not: a change to one command's file would give up every other's asking. An
    /// asking that goes on gives an answer that may be of some inputs as they were and some as they are, as a
    /// command that reads files while they are saved has always given; what it finished after the change is still
    /// not known to stand, and the next asking looks at it.
    member val GivesUp = true with get, set

    member internal this.ReadFrom(asker: Asker, input: Input<'key, 'value>, key: 'key) : 'value =
        if this.GivesUp && this.Overtaken asker then raise AskingGivenUp
        let kept = this.Told(input, key)
        kept.Refresh asker |> ignore
        let held = kept.Held
        asker.Note(kept, held.Print)
        unbox<'value> held.Answer

    /// What the engine keeps of the thing a stored answer read as `id`. Null for a thing of a kind the engine doesn't
    /// know.
    member private _.Named(id: AnswerId) : Kept =
        let struct (kind, key) = id
        match entries.TryGetValue id with
        | true, kept -> kept
        | false, _ ->
            match kinds.TryGetValue kind with
            | true, keptOf -> keptOf key
            | false, _ -> null

    /// Brings what is known of `question` for `key`, which `kept` is of, up to date for `asker`, and gives it. Where
    /// the answer itself is `wanted`, and not only whether it stands, it is there to be read.
    member private this.Ensure(asker: Asker, question: Question<'key, 'answer>, key: 'key, kept: Kept, wanted: bool) : Held =
        // An asking a change has overtaken stops at the next thing it asks.
        if this.GivesUp && this.Overtaken asker then raise AskingGivenUp
        let standing = if kept.Stands then kept.Held else null
        if not (isNull standing) && (standing.Loaded || not wanted) then standing
        else
            // Only an answer this task is working out can have been asked for its own answer.
            if kept.Owner = asker.Task then refuseCycle asker kept.Id
            deep (fun () -> this.Settle(asker, question, key, kept, wanted))

    /// `Ensure`, for an answer not known to stand: takes its gate, and finds it to stand or works it out.
    member private this.Settle(asker: Asker, question: Question<'key, 'answer>, key: 'key, kept: Kept, wanted: bool) : Held =
        let id = kept.Id
        enter asker kept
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
                    if not kept.Sought then
                        kept.Sought <- true
                        if not (isNull store) && isNull kept.Held then
                            match store.Answer id with
                            | ValueSome stored -> kept.Held <- Held(Print.CreateFromValue stored.Fingerprint, null, stored.Read, null, false)
                            | ValueNone -> ()
                    let mutable held = kept.Held
                    // What it read is looked at through an asker of its own, whose notes are thrown away. Each thing is
                    // followed by the engine's handle for it. One taken from the store names what it read, and those
                    // names are found the first time it is looked at: one of a kind the engine doesn't know is no
                    // answer that stands.
                    let looked () =
                        kept.Counts.Look()
                        let checker = Asker(this, [| id |], asker, asker.Task, asker.Started, frame, false)
                        let read =
                            match held.Read with
                            | null -> held.Stored |> Array.map (fun (struct (named, fingerprint)) -> struct (this.Named named, Print.CreateFromValue fingerprint))
                            | read -> read
                        // Each thing as it is now. One that is as it was read has the fingerprint it had, and neither is
                        // worked out; one worked out again since is the one it was if the two come out the same.
                        let now = Array.zeroCreate<Print> read.Length
                        let mutable stands = true
                        let mutable index = 0
                        while stands && index < read.Length do
                            let struct (asked, print) = read[index]
                            if isNull asked then stands <- false
                            else
                                now[index] <- asked.Refresh checker
                                stands <- obj.ReferenceEquals(now[index], print) || now[index].Value = print.Value
                            index <- index + 1
                        if stands then
                            // Written down as having read each thing as it is now, so that what it read before is let go.
                            if isNull held.Read || not (Array.forall2 (fun (struct (_, print)) current -> obj.ReferenceEquals(print, current)) read now) then
                                let read = Array.map2 (fun (struct (asked, _)) current -> struct (asked, current)) read now
                                held <- Held(held.Print, read, null, held.Answer, held.Loaded)
                                kept.Held <- held
                            // One found to stand by a look is written down as a reader of what it read, as one worked
                            // out is: an answer taken from the store has no readers written down until it is looked at.
                            this.Reads(kept, null, held.Read)
                        stands
                    let mutable stands = not (isNull held) && (kept.Stands || looked ())
                    if stands && wanted && not held.Loaded then
                        // It stands and was never read from the store. If its bytes are gone, it is worked out again.
                        match store.Blob held.Fingerprint with
                        | ValueSome bytes ->
                            held <- Held(held.Print, held.Read, held.Stored, box (question.Form.OfBytes bytes), true)
                            kept.Held <- held
                            kept.Counts.Take()
                        | ValueNone -> stands <- false
                    if not stands then
                        let worker = Asker(this, [| id |], asker, asker.Task, asker.Started, frame, false)
                        let answer = question.Answer(worker, key)
                        this.Keep(question, id, kept, answer, worker.Noted())
                    // Said to stand first, and then not if a change overtook the asking: the answer may have read
                    // what changed as it was before. It is kept, and looked at when it is next asked for.
                    kept.Stands <- true
                    if this.Overtaken asker then kept.Stands <- false
                    settled <- true
                with Regroup(target, ids) when obj.ReferenceEquals(target, frame) ->
                    if not (isNull group) && ids = group then
                        invalidOp $"The answers of '{kindOf ids[0]}' that were worked out together are asked to be again"
                    group <- ids
            kept.Held
        finally
            leave kept

    /// Makes `answer`, which read `read`, what is known of `question` as `id`, here and in the store.
    member private this.Keep(question: Question<'key, 'answer>, id: AnswerId, kept: Kept, answer: 'answer, read: struct (Kept * Print)[]) =
        kept.Counts.Answer()
        this.Reads(kept, (match kept.Held with null -> null | before -> before.Read), read)
        if isNull store then
            // Written out, for its fingerprint, only if something that read the answer before this one is looked at.
            kept.Held <- Held(lazy (Fingerprint.ofBytes (ReadOnlySpan(question.Form.Bytes answer))), read, null, box answer, true)
        else
            let bytes = question.Form.Bytes answer
            let fingerprint = Fingerprint.ofBytes (ReadOnlySpan bytes)
            kept.Held <- Held(Print.CreateFromValue fingerprint, read, null, box answer, true)
            // The store holds names, never the engine's handles.
            store.Keep(id, { Fingerprint = fingerprint; Read = read |> Array.map (fun (struct (asked, had)) -> struct (asked.Id, had.Value)) }, bytes)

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
                    enter asker members[index]
                    entered.Add members[index]
            // An answer of the group asked for from inside it is the group asked for its own answer.
            let worker = Asker(this, ids, asker, asker.Task, asker.Started, frame, true)
            let answers = work worker keys
            if answers.Length <> keys.Length then invalidOp $"'{question.Name}' gave {answers.Length} answers for a group of {keys.Length}"
            let read = worker.Noted()
            for index in 0 .. ids.Length - 1 do
                this.Keep(question, ids[index], members[index], answers[index], read)
                members[index].Sought <- true
                members[index].Stands <- true
                if this.Overtaken asker then members[index].Stands <- false
        finally
            for entered in entered do leave entered

    member internal this.AskFrom(asker: Asker, question: Question<'key, 'answer>, key: 'key) : 'answer =
        let kept = this.Asked(question, key)
        // A command's own asker holds nothing: where another task waits for what this one was working out, it waits
        // for that task and asks again.
        let rec ensure () =
            try this.Ensure(asker, question, key, kept, true)
            with Contended gate when isNull asker.Parent ->
                lock gate ignore
                ensure ()
        let held = ensure ()
        // An answer that was worked out while an input changed is not given: it may be of what is no longer there.
        if this.GivesUp && this.Overtaken asker then raise AskingGivenUp
        asker.Note(kept, held.Print)
        unbox<'answer> held.Answer