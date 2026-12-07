/// The work and memory of the layouts of the Text spike, examples/text.spike: building a text, looking up a grapheme,
/// walking all of them, and the bytes each layout holds a text in. Work is counted as fuel (see `WasmProgram.Work`). The
/// spike's modules are compiled as one program, with functions that build a text of each sample in each layout and
/// look up 1,000 of its graphemes in turn. The docs' Work in progress page "Text" shows the tables this test prints when
/// it fails.
module TranspilerWasmTests.Features.Text.TextSpikeWork

open System.IO
open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

let private spike = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "examples", "text.spike", "src"))

/// The spike's modules, in an order in which each comes after those it imports.
let private modules = [ "graphemes"; "views"; "texts"; "checkpoints"; "arrays"; "fixed"; "sizes" ]

/// A spike module's definitions, without its header, its imports or its tests, and with the names it reads from the
/// others unqualified, since they are all compiled as one module.
let private body (name: string) =
    let text = File.ReadAllText(Path.Combine(spike, $"{name}.nyx")).ReplaceLineEndings "\n"
    let text = match text.IndexOf "-- Tests ---" with -1 -> text | at -> text.Substring(0, at)
    let text = Regex.Replace(text, @"^module \w+\n", "", RegexOptions.Multiline)
    let text = Regex.Replace(text, @"^import \((.|\n)*?\n\)\n|^import [^\n]*\n", "", RegexOptions.Multiline)
    Regex.Replace(text, @"\b(graphemes|views|sizes)\.(?=[a-z])", "")

let private samples =
    [ "English", "The quick brown fox jumps over the lazy dog, then naps for an hour in the sun. "
      "French", "Le café crème est très bon à Noël, n'est-ce pas ? Où est l'hôtel, s'il vous plaît ? "
      "Russian", "Съешь же ещё этих мягких французских булок, да выпей чаю, а потом ещё. "
      "Chinese", "我能吞下玻璃而不伤身体。今天天气很好，我们去公园散步吧。明天见。"
      "Hindi", "मैं काँच खा सकता हूँ और मुझे उससे कोई चोट नहीं पहुँचती। "
      "Chat", "lol 😂😂 see you at 5 👍🏽 bring 🍕 and the 🇬🇧 flag ❤️ ok? " ]

/// The layouts, each with how it is built from `s` and how grapheme `i` of the built text `t` is looked up.
let private layouts =
    [ "View", "s \\toUtf8", "graphemeAt(s, t, i)"
      "Chunked", "Text.fromString(s)", "Text.at(t, i)"
      "Eager", "Text.indexedNow(s)", "Text.at(t, i)"
      "Checkpoints", "CheckpointText.fromString(s)", "CheckpointText.at(t, i)"
      "Array", "GraphemeArray.fromString(s)", "GraphemeArray.at(t, i)"
      "Fixed", "FixedText.fromString(s)", "FixedText.at(t, i)" ]

/// The functions that build a text of sample `n` in the layout `name`, `built<name>`; that build one and look up its
/// first grapheme, `primed<name>`, which builds a lazy index; and that do that and then look up 1,000 of its graphemes,
/// `looked<name>`.
let private layoutSource (name: string, build: string, lookup: string) =
    $"""
def built{name}: int -> int = {{ n ->
  def s = long(n)
  def t = {build}
  if count(n) > 0 then 1 else 0
}}

def primed{name}: int -> int = {{ n ->
  def s = long(n)
  def t = {build}
  match {lookup.Replace(", i)", ", 0)")}
    | #some(g) -> string.length(g)
    | #notFound -> 0
}}

def looked{name}: int -> int = {{ n ->
  def s = long(n)
  def t = {build}
  def length = count(n)
  def first =
    match {lookup.Replace(", i)", ", 0)")}
      | #some(g) -> string.length(g)
      | #notFound -> 0
  seq[0..lookups - 1] \seq.fold(first, {{ total, k ->
    def i = (k * 7919) %% length
    match {lookup}
      | #some(g) -> total + string.length(g)
      | #notFound -> total
  }})
}}
"""

let private bench =
    let cases = samples |> List.mapi (fun i (_, s) -> $"    | {i} -> \"{s}\"") |> String.concat "\n"
    let perLayout = layouts |> List.map layoutSource |> String.concat "\n"
    $"""
def sample: int -> string = {{ n ->
  match n
{cases}
    | _ -> ""
}}

def long: int -> string = {{ n -> string.repeat(sample(n), 8) }}

def counts: array(int) = array.fromList(list.map(list.init(6, {{ n -> n }}), {{ n -> list.length(starts(long(n))) }}))

def count: int -> int = {{ n -> array.at(counts, n) \someOr(0) }}

def lookups: int = 1000

def looped: int -> int = {{ n ->
  def length = count(n)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + (k * 7919) %% length }})
}}

def segmented: int -> int = {{ n -> list.length(starts(long(n))) }}

def made: int -> int = {{ n -> string.length(long(n)) }}

def lazyRead: int -> int = {{ n ->
  def ready = Lazy.ready(n)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + Lazy.value(ready) }})
}}

def plainRead: int -> int = {{ n ->
  def plain = (value = n)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + plain.value }})
}}

def walkedChunked: int -> int = {{ n -> list.length(Text.graphemes(Text.fromString(long(n)))) }}

def stringBytes: int -> int = {{ n -> string.length(long(n)) }}

def chunkedIndex: int -> int = {{ n -> Text.indexBytes(Text.fromString(long(n))) }}

def checkpointIndex: int -> int = {{ n -> CheckpointText.indexBytes(CheckpointText.fromString(long(n))) }}

def arrayBytes: int -> int = {{ n -> GraphemeArray.bytes(GraphemeArray.fromString(long(n))) }}

def fixedBytes: int -> int = {{ n -> FixedText.bytes(FixedText.fromString(long(n))) }}

def fixedWidth: int -> int = {{ n -> FixedText.width(FixedText.fromString(long(n))) }}

def pythonBytes: int -> int = {{ n -> python(long(n)) }}

def rakuBytes: int -> int = {{ n -> raku(long(n)) }}
{perLayout}"""

/// The source the test compiles: the spike's modules and the functions that measure them.
let private source = normalized ((modules |> List.map body |> String.concat "\n") + bench)

[<Fact>]
let ``Spike - a chunked text finds a grapheme with far less work than a view or checkpoints do`` () =
    use program = instantiateWasm source []
    // Each function is called once first, so that no measurement pays for the top-level values the first call reads.
    for n in 0 .. samples.Length - 1 do
        for f in [ "looped"; "made"; "segmented"; "walkedChunked"; "lazyRead"; "plainRead" ] @ (layouts |> List.collect (fun (l, _, _) -> [ $"built{l}"; $"primed{l}"; $"looked{l}" ])) do
            program.Call(f, n) |> ignore
    let measured =
        samples
        |> List.mapi (fun n (name, _) ->
            let work f = program.Work(f, n)
            let graphemes = uint64 (program.Call("segmented", n))
            let loop = work "looped"
            let copy = work "made"
            let build layout = work $"built{layout}" - copy
            let lookup layout = (work $"looked{layout}" - work $"primed{layout}" - loop) / 1000UL
            let builds = layouts |> List.map (fun (layout, _, _) -> layout, build layout / graphemes)
            let lookups = layouts |> List.map (fun (layout, _, _) -> layout, lookup layout)
            // The first lookup in a lazily indexed text builds its index, so it is given per grapheme.
            let firstLookup = (work "primedChunked" - work "builtChunked") / graphemes
            let walk = (work "walkedChunked" - work "builtChunked") / graphemes
            let call f = program.Call(f, n)
            let bytes = call "stringBytes"
            let memory =
                [ "String", bytes
                  "Chunked", bytes + call "chunkedIndex"
                  "Checkpoints", bytes + call "checkpointIndex"
                  "Array", call "arrayBytes"
                  "Fixed", call "fixedBytes"
                  "Fixed's width", call "fixedWidth"
                  "Python, by code point", call "pythonBytes"
                  "Raku", call "rakuBytes" ]
            name, graphemes, (work "segmented" - copy) / graphemes, builds @ [ "first lookup, Chunked", firstLookup ], lookups, walk, memory)
    let row (cells: string list) = "| " + String.concat " | " cells + " |"
    let header (cells: string list) = row cells + "\n" + row (cells |> List.map (fun _ -> "---"))
    let number (n: uint64) = $"{n:N0}"
    let work =
        header ([ "Sample"; "Segment" ] @ (layouts |> List.map (fun (l, _, _) -> $"Build, {l}")) @ [ "First lookup, Chunked" ] @ (layouts |> List.map (fun (l, _, _) -> $"Lookup, {l}")) @ [ "Walk" ])
        + "\n"
        + (measured
           |> List.map (fun (name, _, segment, builds, lookups, walk, _) ->
               row ([ name; number segment ] @ (builds |> List.map (snd >> number)) @ (lookups |> List.map (snd >> number)) @ [ number walk ]))
           |> String.concat "\n")
    let memory =
        let (_, _, _, _, _, _, first) = List.head measured
        header ([ "Sample"; "Graphemes" ] @ List.map fst first)
        + "\n"
        + (measured
           |> List.map (fun (name, graphemes, _, _, _, _, m) -> row ([ name; number graphemes ] @ (m |> List.map (fun (_, b) -> $"{b:N0}"))))
           |> String.concat "\n")
    let lazyRead = (program.Work("lazyRead", 0) - program.Work("plainRead", 0)) / 1000UL
    let tables = work + "\n\n" + memory + $"\n\nReading a lazy value already worked out, less reading a record's field: {lazyRead} fuel"
    match System.Environment.GetEnvironmentVariable "NANYX_TEXT_SPIKE_TABLES" with
    | null -> ()
    | path -> File.WriteAllText(path, tables)
    for (name, _, _, _, lookups, _, _) in measured do
        let of' layout = lookups |> List.find (fst >> (=) layout) |> snd
        let chunked, checkpoints, view = of' "Chunked", of' "Checkpoints", of' "View"
        Assert.True(chunked * 2UL < checkpoints, $"{name}: a chunked lookup took {chunked} fuel, a lookup from a checkpoint {checkpoints}\n{tables}")
        Assert.True(chunked * 10UL < view, $"{name}: a chunked lookup took {chunked} fuel, one through a view {view}\n{tables}")
