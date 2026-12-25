/// Which tests of a test build an edit reaches, told from the build itself, for a process that builds the same tests
/// again and again, as `nanyx test --watch` does, to run only those.
///
/// A test runs the function its def was lowered to and the functions that one names, and so on (see
/// `CoreIrReach.namedBy`): a function is called or made a closure over only by naming it. The passes after lowering
/// keep what each function does, so a test whose functions are all as the build before lowered them does what it did
/// then. Each build is numbered, and each test is given the number of the last build that changed a function it
/// reaches, its stamp: a test whose stamp is the one it last ran with has nothing new to say.
///
/// What runs a test, and is no part of it, is the start function, the test host's code around it and the dispatchers
/// that choose the test by its index (see `NyxCompiler.Attributes.testDispatcher`). A change to the host's code there
/// reaches every test. The dispatchers and the start function change whenever a test is added or taken away, and are
/// written by the compiler from the list of tests, so a change to them reaches none.
module internal Transpiler.Wasm.TestChanges

open System.Collections.Generic
open System.Runtime.CompilerServices
open NyxCompiler
open Transpiler.Wasm.Backend
open Transpiler.Wasm.CoreIr

/// What the last build that was noted had.
type private Seen =
    { Options: WasmOptions
      /// Each function, by its name, with the number of the first build that had it as it is.
      Functions: Dictionary<string, Function * int64>
      /// Each test's stamp, by the name the program knows its def by.
      Tests: Dictionary<string, int64> }

let private gate = obj ()
let mutable private seen: Seen option = None
let mutable private build = 0L

/// The stamps of each root's tests, in their order, as the last build of it with these options gave them.
let private stamps = ConditionalWeakTable<TypedModule, WasmOptions * int64 list>()

/// The names a function names, each once, kept with the function.
let private named = FunctionMemo.Memo(fun func -> CoreIrReach.namedBy func |> List.distinct |> Array.ofList)

/// The names `next` leads to from `from`, those of `from` among them.
let private reached (next: string -> seq<string>) (from: seq<string>) : HashSet<string> =
    let found = HashSet<string>()
    let pending = Stack<string>(from)
    while pending.Count > 0 do
        let name = pending.Pop()
        if found.Add name then
            for following in next name do
                pending.Push following
    found

/// Notes a build of the test root `typed` with `options`, whose functions as they were lowered are `functions` and
/// `start`, and whose defs' functions `rootOf` gives by the name the program knows a def by: each test's stamp is then
/// what `stampsOf` gives. Nothing is noted unless builds are kept (see `LastBuild`), nor of a build that isn't a test
/// build, which lowers no test's def, as nothing reaches one.
let note (options: WasmOptions) (typed: TypedModule) (rootOf: string -> Function option) (functions: Function list) (start: Function option) : unit =
    let typed = RootProgram.ofModule typed
    if LastBuild.Enabled && typed.Tests |> List.exists (fun test -> (rootOf test.Definition).IsSome) then
        lock gate (fun () ->
            build <- build + 1L
            let earlier = seen |> Option.filter (fun earlier -> earlier.Options = options)
            let all = functions @ Option.toList start
            let current = Dictionary<string, Function * int64>(all.Length)
            let changed = HashSet<string>()
            for func in all do
                let stamp =
                    match earlier |> Option.map (fun earlier -> earlier.Functions.TryGetValue func.Name) with
                    | Some(true, (was, stamp)) when obj.ReferenceEquals(was, func) || was = func -> stamp
                    | _ -> build
                if stamp = build then changed.Add func.Name |> ignore
                current[func.Name] <- (func, stamp)
            let earlierStamp (definition: string) =
                match earlier |> Option.map (fun earlier -> earlier.Tests.TryGetValue definition) with
                | Some(true, stamp) -> stamp
                | _ -> build
            let tests = Dictionary<string, int64>()
            if changed.Count = 0 then
                for test in typed.Tests do
                    tests[test.Definition] <- earlierStamp test.Definition
            else
                let names (name: string) : seq<string> =
                    match current.TryGetValue name with
                    | true, (func, _) -> named.Of func
                    | false, _ -> Array.empty
                let namers = Dictionary<string, ResizeArray<string>>()
                for func in all do
                    for name in named.Of func do
                        match namers.TryGetValue name with
                        | true, by -> by.Add func.Name
                        | false, _ -> namers[name] <- ResizeArray [ func.Name ]
                let namedIn (name: string) : seq<string> =
                    match namers.TryGetValue name with
                    | true, by -> by
                    | false, _ -> Seq.empty
                // A test's own functions: its def's, and for a test of rows, what calls that with a row's values (see
                // `NyxCompiler.TestCases.helper`), which holds the rows. None for a def with no function of its own.
                let ownOf (test: Test) : string list option =
                    rootOf test.Definition
                    |> Option.map (fun func -> if test.Row.IsSome then func.Name :: List.ofSeq (namedIn func.Name) else [ func.Name ])
                let own = typed.Tests |> List.map (fun test -> test, ownOf test)
                let everyOwn = own |> List.collect (snd >> Option.defaultValue []) |> List.distinct
                // What runs the tests and is no part of one, nor on the way to one.
                let around =
                    match start with
                    | Some start ->
                        let around = reached names [ start.Name ]
                        around.ExceptWith(reached names everyOwn)
                        around.ExceptWith(reached namedIn everyOwn)
                        around
                    | None -> HashSet<string>()
                let every = start.IsNone || around.Overlaps changed
                let reachedByChange = reached namedIn changed
                for test, own in own do
                    tests[test.Definition] <-
                        match own with
                        | Some own when not every && not (own |> List.exists reachedByChange.Contains) -> earlierStamp test.Definition
                        | _ -> build
            seen <- Some { Options = options; Functions = current; Tests = tests }
            stamps.AddOrUpdate(typed, (options, typed.Tests |> List.map (fun test -> tests[test.Definition]))))

/// The stamp of each of `typed`'s tests, in their order, as the last build of it with `options` that was noted gave
/// them; none for a root no such build was noted of.
let stampsOf (options: WasmOptions) (typed: TypedModule) : int64 list option =
    let typed = RootProgram.ofModule typed
    match stamps.TryGetValue typed with
    | true, (earlier, found) when earlier = options -> Some found
    | _ -> None
