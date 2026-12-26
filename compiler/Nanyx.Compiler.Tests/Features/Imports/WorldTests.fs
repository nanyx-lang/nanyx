module Nanyx.Compiler.Tests.Features.Worlds

open Xunit
open NyxCompiler
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport

// A world (see Step 2.5.3, in The compiler's architecture): a reader and the engine that keeps what is worked out
// from what it read. A file's parse is asked of it.

/// The budgets of this file's scenarios, read from `world.budgets` beside it.
let private budgets = lazy (Budget.read (System.IO.File.ReadAllText(System.IO.Path.Combine(__SOURCE_DIRECTORY__, "world.budgets"))))

/// A path no file is at.
let private path (name: string) = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"world-{System.Guid.NewGuid():N}", name)

let private source = "module demo\n\nexport def one = 1\n"

/// A world that reads nothing: each file's text is told it.
let private world () = World(fun file -> failwith $"read {file}")

[<Fact>]
let ``A build with nothing changed parses nothing, and an edit to one file parses one`` () =
    let world = world ()
    let files = [ for name in [ "a.nyx"; "b.nyx"; "c.nyx" ] -> path name ]
    let parseAll (edited: string option) () =
        for file in files do
            world.Parsed(file, (if Some file = edited then source + "\nexport def two = 2\n" else source)) |> ignore
    MadeUpQuestions.within budgets.Value "three files parsed the first time" (world.Engine.Measure(parseAll None) |> snd)
    MadeUpQuestions.within budgets.Value "the same three asked again, nothing changed" (world.Engine.Measure(parseAll None) |> snd)
    MadeUpQuestions.within budgets.Value "one of the three given other text, and all three asked" (world.Engine.Measure(parseAll (Some files.Head)) |> snd)

[<Fact>]
let ``A file asked for twice with the same text is the same parse, whoever asks`` () =
    let world = world ()
    let file = path "a.nyx"
    let first = world.Parsed(file, source)
    Assert.Same(first, world.Parsed(file, source))

[<Fact>]
let ``A file asked for with other text is parsed from that text`` () =
    let world = world ()
    let file = path "a.nyx"
    let first = world.Parsed(file, source)
    let (items, _, _), _, _ = world.Parsed(file, source + "\nexport def two = 2\n")
    Assert.NotSame(first, world.Parsed(file, source + "\nexport def two = 2\n"))
    Assert.Equal(3, items.Length)

[<Fact>]
let ``Two callers that tell a world two texts for one file at once are each given the parse of their own`` () =
    let world = world ()
    let file = path "a.nyx"
    let texts = [| for index in 1..8 -> source + String.replicate index "\nexport def more = 2\n" |]
    let lengths = Array.zeroCreate texts.Length
    System.Threading.Tasks.Parallel.For(0, 400, fun round ->
        let index = round % texts.Length
        let (items, _, _), _, _ = world.Parsed(file, texts[index])
        lengths[index] <- items.Length) |> ignore
    Assert.Equal<int list>([ for index in 1..8 -> 2 + index ], List.ofArray lengths)

[<Fact>]
let ``Source that is no file's is parsed and not kept`` () =
    let world = world ()
    let first = world.Parsed("", source)
    Assert.NotSame(first, world.Parsed("", source))
    Assert.Equal(0, world.Engine.TimesAnswered "Parsed")

[<Fact>]
let ``A file parsed afresh is no parse the world keeps`` () =
    let world = world ()
    let file = path "a.nyx"
    let kept = world.Parsed(file, source)
    Assert.NotSame(kept, World.ParsedAfresh(file, source))
    Assert.Same(kept, world.Parsed(file, source))

[<Fact>]
let ``A world that has forgotten parses again`` () =
    let world = world ()
    let file = path "a.nyx"
    let kept = world.Parsed(file, source)
    world.Forget()
    Assert.NotSame(kept, world.Parsed(file, source))