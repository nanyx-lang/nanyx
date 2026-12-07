/// The work of the two layouts of the Text spike, examples/text.spike: building a text, looking up a grapheme, and
/// walking all of them, counted as fuel (see `WasmProgram.Work`). The spike's modules are compiled as one program, with
/// functions that build a text of each sample and look up 1,000 of its graphemes in turn. The docs' Work in progress
/// page "Text" shows the table this test prints when it fails.
module TranspilerWasmTests.Features.Text.TextSpikeWork

open System.IO
open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

let private spike = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "examples", "text.spike", "src"))

/// A spike module's definitions, without its header, its imports or its tests.
let private body (file: string) =
    let text = File.ReadAllText(Path.Combine(spike, file)).ReplaceLineEndings "\n"
    let text = text.Substring(0, text.IndexOf "-- Tests ---")
    let text = Regex.Replace(text, @"^module \w+\n", "", RegexOptions.Multiline)
    let text = Regex.Replace(text, @"^import \((.|\n)*?\n\)\n|^import [^\n]*\n", "", RegexOptions.Multiline)
    text.Replace("graphemes.", "")

let private samples =
    [ "English", "The quick brown fox jumps over the lazy dog, then naps for an hour in the sun. "
      "French", "Le café crème est très bon à Noël, n'est-ce pas ? Où est l'hôtel, s'il vous plaît ? "
      "Russian", "Съешь же ещё этих мягких французских булок, да выпей чаю, а потом ещё. "
      "Chinese", "我能吞下玻璃而不伤身体。今天天气很好，我们去公园散步吧。明天见。"
      "Hindi", "मैं काँच खा सकता हूँ और मुझे उससे कोई चोट नहीं पहुँचती। "
      "Chat", "lol 😂😂 see you at 5 👍🏽 bring 🍕 and the 🇬🇧 flag ❤️ ok? " ]

let private bench =
    let cases = samples |> List.mapi (fun i (_, s) -> $"    | {i} -> \"{s}\"") |> String.concat "\n"
    $"""
def sample: int -> string = {{ n ->
  match n
{cases}
    | _ -> ""
}}

def long: int -> string = {{ n -> string.repeat(sample(n), 8) }}

def lookups: int = 1000

def chunkedBuilt: int -> int = {{ n -> Text.length(Text.fromString(long(n))) }}

def chunkedLooked: int -> int = {{ n ->
  def t = Text.fromString(long(n))
  def length = Text.length(t)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k ->
    match Text.at(t, (k * 7919) %% length)
      | #some(g) -> total + string.length(g)
      | #notFound -> total
  }})
}}

def chunkedLooped: int -> int = {{ n ->
  def t = Text.fromString(long(n))
  def length = Text.length(t)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + (k * 7919) %% length }})
}}

def chunkedWalked: int -> int = {{ n -> list.length(Text.graphemes(Text.fromString(long(n)))) }}

def checkpointBuilt: int -> int = {{ n -> CheckpointText.length(CheckpointText.fromString(long(n))) }}

def checkpointLooked: int -> int = {{ n ->
  def t = CheckpointText.fromString(long(n))
  def length = CheckpointText.length(t)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k ->
    match CheckpointText.at(t, (k * 7919) %% length)
      | #some(g) -> total + string.length(g)
      | #notFound -> total
  }})
}}

def segmented: int -> int = {{ n -> list.length(starts(long(n))) }}

def copied: int -> int = {{ n -> array.length(long(n) \toUtf8) }}
"""

/// Each sample's name, and the work per grapheme of segmenting it, building each layout, looking one up in each, and
/// walking them in the chunked layout.
type private Row =
    { Name: string; Graphemes: int; Segment: uint64; BuildChunked: uint64; BuildCheckpoints: uint64
      LookupChunked: uint64; LookupCheckpoints: uint64; Walk: uint64 }

[<Fact>]
let ``Spike - a chunked text finds a grapheme with a tenth of the work one with checkpoints does`` () =
    let source = normalized (body "graphemes.nyx" + "\n" + body "texts.nyx" + "\n" + body "checkpoints.nyx" + "\n" + bench)
    use program = instantiateWasm source []
    let rows =
        samples
        |> List.mapi (fun i (name, _) ->
            let work f = program.Work(f, i)
            let graphemes = program.Call("chunkedBuilt", i)
            let segment = work "segmented"
            let chunkedBuild = work "chunkedBuilt"
            let checkpointBuild = work "checkpointBuilt"
            let loop = work "chunkedLooped" - chunkedBuild
            let chunkedLookup = (work "chunkedLooked" - chunkedBuild - loop) / 1000UL
            let checkpointLookup = (work "checkpointLooked" - checkpointBuild - loop) / 1000UL
            let walk = (work "chunkedWalked" - chunkedBuild) / uint64 graphemes
            { Name = name; Graphemes = graphemes; Segment = segment / uint64 graphemes
              BuildChunked = chunkedBuild / uint64 graphemes; BuildCheckpoints = checkpointBuild / uint64 graphemes
              LookupChunked = chunkedLookup; LookupCheckpoints = checkpointLookup; Walk = walk })
    let table =
        rows
        |> List.map (fun r ->
            $"| {r.Name} | {r.Graphemes} | {r.Segment:N0} | {r.BuildChunked:N0} | {r.BuildCheckpoints:N0} | {r.LookupChunked:N0} | {r.LookupCheckpoints:N0} | {r.Walk:N0} |")
        |> String.concat "\n"
    for r in rows do
        Assert.True(r.LookupChunked * 10UL < r.LookupCheckpoints, $"{r.Name}: a chunked lookup took {r.LookupChunked} fuel, one from a checkpoint {r.LookupCheckpoints}\n{table}")
