/// What the backend works out of one definition, kept with the definition for the next build: a module no build checked
/// again gives a program the same definitions, the same objects, at each build, so what is worked out of each of them
/// alone needn't be worked out again (see Step 4.3.2, in The compiler's architecture). A fact that reads the types of
/// the definition's nodes is kept by its module's check too, since a module checked again may give a definition it
/// kept other types.
module internal Transpiler.Wasm.KeptFacts

open System.Collections.Generic
open System.Runtime.CompilerServices
open NyxCompiler
open Parser.Program

/// The check of the module each definition of `typed`, a program, is from, by the definition's name (see
/// `ProgramSource.Check`): none for a module that wasn't gathered into a program.
let checksOf (typed: TypedModule) : Dictionary<string, int64> =
    let checks = Dictionary<string, int64>()
    for source in typed.Sources do
        for name in source.Definitions do
            checks[name] <- source.Check
    checks

/// A fact of each definition, kept with it under a key: what the fact was worked out for besides the definition
/// itself.
[<Sealed>]
type Kept<'key, 'fact when 'key: equality>() =
    let kept = ConditionalWeakTable<TopLevelItem, 'key * 'fact>()

    /// How many facts were worked out, and not taken as they were kept, for the tests.
    member val WorkedOut = 0 with get, set

    /// The fact of `item` under `key`: as it was kept, or else `work ()`, which is kept.
    member this.Of(item: TopLevelItem, key: 'key, work: unit -> 'fact) : 'fact =
        match kept.TryGetValue item with
        | true, (under, fact) when under = key -> fact
        | _ ->
            this.WorkedOut <- this.WorkedOut + 1
            let fact = work ()
            kept.AddOrUpdate(item, (key, fact))
            fact
