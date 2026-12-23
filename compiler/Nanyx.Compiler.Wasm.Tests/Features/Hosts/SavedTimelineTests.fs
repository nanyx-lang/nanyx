/// A browser app's saved timeline (#3779): the host writes the timeline's messages and their effects' answers, without
/// the model, through their types' descriptions (the host's `#timeline`), and an app opened from them (`#opened`)
/// replays them from `init`, then pauses at the last step, for its steps to be looked at.
module TranspilerWasmTests.Features.Hosts.SavedTimeline

open Xunit
open TranspilerWasmTestHelpers
open TranspilerWasmTests.Features.Hosts.BrowserPage

/// Clicks of the handlers `handlers`, in turn, at the start.
let private clicks (handlers: int list) = handlers |> List.map (fun handler -> { At = 0L; Handler = handler; Scope = 0; Text = "" })

/// No request has an answer.
let private noAnswers (url: string) : Answer = failwith $"No answer for {url}"

[<Fact>]
let ``A counter's timeline saves its messages and their answers, without the model`` () =
    use directory = new TempDirectory()
    let run = build directory counter |> runPage (clicks [ 1; 1; 0 ]) [ command 10L 12 0 ] noAnswers
    Assert.Equal(
        "(dropped=false,messages=[(message=#value(#increment),raw=\"[]\"),(message=#value(#increment),raw=\"[]\"),(message=#value(#decrement),raw=\"[]\")])",
        snd (List.last run.Answers))

[<Fact>]
let ``A saved timeline opened replays its messages from the first model, and pauses at its last step with every step to look at`` () =
    use saving = new TempDirectory()
    let saved = build saving counter |> runPage (clicks [ 1; 1; 1 ]) [ command 10L 12 0 ] noAnswers |> fun run -> snd (List.last run.Answers)
    use opening = new TempDirectory()
    // Clicks after it opens go nowhere while it is paused; the timeline has init and the three steps.
    let run =
        build opening counter
        |> runPageCarrying (Some $"(mode=#opened,saved={saved})") (clicks [ 1; 1 ]) [ command 10L 1 0; command 10L 4 2 ] noAnswers
    Assert.Equal<string list>([ "Opened the timeline: replayed its 3 messages" ], run.Reloads)
    Assert.Equal(counterView 3, snd (List.last run.Views))
    Assert.Equal<string list>([ "4"; "2" ], run.Answers |> List.map snd)

[<Fact>]
let ``A timeline opened by a build whose update changed replays its messages through the new code`` () =
    use saving = new TempDirectory()
    let saved = build saving counter |> runPage (clicks [ 1; 1 ]) [ command 10L 12 0 ] noAnswers |> fun run -> snd (List.last run.Answers)
    use opening = new TempDirectory()
    let run =
        build opening (counter.Replace("count + 1", "count + 10"))
        |> runPageCarrying (Some $"(mode=#opened,saved={saved})") [] [] noAnswers
    Assert.Equal(counterView 20, snd (List.last run.Views))
