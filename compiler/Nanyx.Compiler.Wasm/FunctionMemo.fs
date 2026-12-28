/// What a pass over the core IR makes of each function from the function alone, kept with the function, by the function
/// itself, the same object, for as long as the function is kept. A process that compiles the same program again and
/// again, as the compile server and `--watch` do, is given back the very function objects it had for the functions an
/// edit didn't touch (see `LowerCache`, `InlineCache`). A pass that keeps what it made of each then makes nothing again
/// of them, and gives back the same objects it gave before, so that the next pass, and the caches of emitting them (see
/// `EmitCache`), are given the same objects in turn. Functions are values that nothing changes, so what a pass made of
/// one is what it would make of it again.
module internal Transpiler.Wasm.FunctionMemo

open System.Runtime.CompilerServices
open Transpiler.Wasm.CoreIr

/// How many times this thread has made something of a function that it hadn't kept, for the tests: what a build after
/// an edit makes is what the edit cost the passes that keep by function (see `Features/Core/EditWorkTests.fs`).
[<Sealed; AbstractClass>]
type Work private () =
    [<System.ThreadStatic; DefaultValue>]
    static val mutable private made: int
    static member Made = Work.made
    static member internal Count() = Work.made <- Work.made + 1

/// What `make` makes of each function, kept with it (see `FunctionMemo`).
[<Sealed>]
type Memo<'out when 'out: not struct>(make: Function -> 'out) =
    let made = ConditionalWeakTable<Function, 'out>()

    /// What `make` makes of `func`, made the first time it is asked for.
    member _.Of(func: Function) : 'out =
        match made.TryGetValue func with
        | true, out -> out
        | false, _ ->
            Work.Count()
            let out = make func
            made.AddOrUpdate(func, out)
            out

/// What `make` makes of each function given what the pass reads of the module as a whole, `context`, kept with the
/// function for the context it was last made for: asked again for the same context, the same object, it is given back.
/// The context is worked out afresh each build, so it is made the same object when it is the same (see `Interned`).
[<Sealed>]
type MemoFor<'context, 'out when 'context: not struct and 'out: not struct>(make: 'context -> Function -> 'out) =
    let made = ConditionalWeakTable<Function, 'context * 'out>()

    /// What `make` makes of `func` given `context`, made the first time it is asked for with that context.
    member _.Of(context: 'context, func: Function) : 'out =
        match made.TryGetValue func with
        | true, (seen, out) when obj.ReferenceEquals(seen, context) -> out
        | _ ->
            Work.Count()
            let out = make context func
            made.AddOrUpdate(func, (context, out))
            out

/// What a pass makes of each function given the facts it reads of the module, `facts` (what it reads of the functions
/// it calls, say), kept with the function for the facts it was last made with: asked again with equal facts, what it
/// made is given back, and otherwise it is made again.
[<Sealed>]
type MemoWhen<'facts, 'out when 'facts: equality and 'out: not struct>() =
    let made = ConditionalWeakTable<Function, 'facts * 'out>()

    /// What `make` makes of `func`, which reads `facts`: made the first time it is asked for with these facts.
    member _.Of(func: Function, facts: 'facts, make: unit -> 'out) : 'out =
        match made.TryGetValue func with
        | true, (seen, out) when seen = facts -> out
        | _ ->
            Work.Count()
            let out = make ()
            made.AddOrUpdate(func, (facts, out))
            out

/// A value a pass works out afresh each build, given back as the object it was given back as last time when it is
/// equal to that, so that a `MemoFor` of it finds what it made for it.
[<Sealed>]
type Interned<'value when 'value: equality and 'value: not struct>() =
    let gate = obj ()
    let mutable last: 'value option = None

    /// `value`, or the equal one given back last time.
    member _.Of(value: 'value) : 'value =
        lock gate (fun () ->
            match last with
            | Some previous when previous = value -> previous
            | _ ->
                last <- Some value
                value)
