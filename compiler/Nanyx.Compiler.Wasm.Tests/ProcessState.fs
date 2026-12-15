/// The collection for a test that changes the process's state, as one that turns on the emit cache
/// (`EmitCache.Enabled`) does: `[<Xunit.Collection(TranspilerWasmProcessState.collection)>]`. Its tests run one at a
/// time, after the others, so that no other test's compile comes between two steps of one, as the builds of tests
/// running beside it did between the two compiles of the emit cache's test, dropping what the first compile cached.
module TranspilerWasmProcessState

open Xunit

[<Literal>]
let collection = "Process state"

/// The definition of the collection for tests that change the process's state (see `collection`).
[<CollectionDefinition(collection, DisableParallelization = true)>]
type ProcessStateCollection() =
    class
    end
