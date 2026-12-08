/// `Text` (`stdlib/nanyx/text.nyx`): its graphemes by number, its length, slices and appends, each checked against
/// `string.graphemes`, which segments the same bytes from scratch, on texts whose index has every kind of chunk.
module TranspilerWasmTests.Features.Text.RunText

open Xunit
open TranspilerWasmTestHelpers

/// Definitions that check a text against the graphemes of its string: `check(name, t)` prints the name and `ok`, or
/// the first grapheme that differs.
let private checking =
    """import nanyx/text

def mismatchFrom: Text, list(Grapheme), int -> #none | #at(int) = { t, expected, i ->
  match expected
    | [] -> if Text.at(t, i) == #notFound then #none else #at(i)
    | [g, ...rest] ->
      match Text.at(t, i)
        | #some(found) -> if found == g then mismatchFrom(t, rest, i + 1) else #at(i)
        | #notFound -> #at(i)
}

def check: [Console] string, Text -> () = { name, t ->
  def expected = t \Text.toString \graphemes

  if Text.length(t) != expected.length
    then println("{name}: length {Text.length(t)}, not {expected.length}")
    else
      match mismatchFrom(t, expected, 0)
        | #none -> println("{name}: ok")
        | #at(i) -> println("{name}: grapheme {i} differs")
}

def samples = [
  "plain ASCII text, "
  "我能吞下玻璃而不伤身体。"
  "Le café crème à Noël, "
  "Съешь же ещё этих булок, "
  "मैं काँच खा सकता हूँ। "
  "lol 😂 see 👍🏽 and 🇬🇧 then 👨‍👩‍👧, "
  "a\r\nb\u{600}c"
]

def long: string -> string = { s -> string.repeat(s, 300 // (s \graphemes).length + 1) }
"""

[<Fact>]
let ``Run - a text's graphemes by number are its string's, in every kind of chunk`` () =
    let body =
        """
for samples | s -> check(s, Text.fromString(long(s)))

-- Graphemes of a thousand and one bytes each, so that a chunk of them spans more than 64 KB.
def heavy = string.repeat("e" ++ string.repeat("\u{301}", 500), 130)
check("heavy", Text.fromString(heavy))
check("indexed now", Text.indexedNow(long("Le café crème à Noël, ")))
check("empty", Text.fromString(""))
"""
    runSource (normalized (checking + body))
    |> assertRan (
        ([ "plain ASCII text, "; "我能吞下玻璃而不伤身体。"; "Le café crème à Noël, "; "Съешь же ещё этих булок, "; "मैं काँच खा सकता हूँ। "
           "lol 😂 see 👍🏽 and 🇬🇧 then 👨‍👩‍👧, "; "a\r\nb؀c" ]
         |> List.map (fun s -> s + ": ok\n")
         |> String.concat "")
        + "heavy: ok\nindexed now: ok\nempty: ok\n"
    )

[<Fact>]
let ``Run - a slice is the graphemes between two numbers, on a chunk's start or not`` () =
    let body =
        """
def t = Text.fromString(long("Le café crème à Noël, ") ++ long("मैं काँच खा सकता हूँ। "))

for [(0, 10), (64, 200), (5, 300), (128, 129), (63, 65), (300, 900), (-4, 3), (7, 7), (10, 2)] | (from, until) ->
  check("{from}..{until}", Text.slice(t, from, until))

def middle = Text.slice(t, 64, 400)
check("slice of a slice", Text.slice(middle, 70, 260))
println(Text.slice(t, 0, Text.length(t)) == t)
"""
    runSource (normalized (checking + body))
    |> assertRan
        "0..10: ok\n64..200: ok\n5..300: ok\n128..129: ok\n63..65: ok\n300..900: ok\n-4..3: ok\n7..7: ok\n10..2: ok\nslice of a slice: ok\ntrue\n"

[<Fact>]
let ``Run - an append joins graphemes at the seam, however far the join reaches into the second text`` () =
    let body =
        """
def join: string, string -> Text = { a, b -> Text.append(Text.fromString(a), Text.fromString(b)) }

-- An accent joins the e before it, and a ZWJ an emoji to the one before.
check("accent", join("cafe", "\u{301}!"))
check("zwj", join("👨\u{200D}", "👩 and more"))
-- One regional indicator before a run of them pairs with the run's first, so every pair after it moves.
check("flags", join(long("x 🇬🇧 ") ++ "🇬", string.repeat("🇬🇧", 200) ++ " end"))
-- A Prepend joins what follows it, ASCII too.
check("prepend", join("ab\u{600}", "cd"))
check("CR LF", join(long("é\r"), "\nrest"))
check("plain", join(long("Le café crème à Noël, "), long("Съешь же ещё этих булок, ")))
check("onto empty", join("", long("🇬🇧 x")))
check("empty onto", join(long("🇬🇧 x"), ""))
println(join("ab", "cd") \Text.toString)
println(join("e", "\u{301}") \Text.length)
"""
    runSource (normalized (checking + body))
    |> assertRan "accent: ok\nzwj: ok\nflags: ok\nprepend: ok\nCR LF: ok\nplain: ok\nonto empty: ok\nempty onto: ok\nabcd\n1\n"

[<Fact>]
let ``Run - texts are equal and order as their strings do`` () =
    let source =
        normalized
            """import nanyx/text

def a = Text.fromString("abc")
def b = Text.append(Text.fromString("a"), Text.fromString("bc"))
println(a == b)
-- A set of texts fails to compile for now (#4020), so this counts distinct texts with `==` alone.
println(list.distinct([a, b, Text.fromString("x")]) \list.length)
println([Text.fromString("b"), a] \list.sort \list.map { t -> t \Text.toString })
println(Text.isEmpty(Text.fromString("")))
"""
    runSource source |> assertRan "true\n2\n[abc, b]\ntrue\n"

/// Samples of text, each repeated to a few hundred graphemes: ASCII, accented Latin, Cyrillic, CJK, Devanagari, and chat
/// with emoji.
let private samples =
    [ "English", "The quick brown fox jumps over the lazy dog, then naps for an hour in the sun. "
      "French", "Le café crème est très bon à Noël, n'est-ce pas ? Où est l'hôtel, s'il vous plaît ? "
      "Russian", "Съешь же ещё этих мягких французских булок, да выпей чаю, а потом ещё. "
      "Chinese", "我能吞下玻璃而不伤身体。今天天气很好，我们去公园散步吧。明天见。"
      "Hindi", "मैं काँच खा सकता हूँ और मुझे उससे कोई चोट नहीं पहुँचती। "
      "Chat", "lol 😂😂 see you at 5 👍🏽 bring 🍕 and the 🇬🇧 flag ❤️ ok? " ]

[<Fact>]
let ``Run - a text builds its index once, and finds a grapheme by number in the same work wherever it is`` () =
    let cases = samples |> List.mapi (fun i (_, s) -> $"    | {i} -> \"{s}\"") |> String.concat "\n"
    let source =
        normalized
            $"""import nanyx/text

def sample: int -> string = {{ n ->
  match n
{cases}
    | _ -> ""
}}

def long: int -> string = {{ n -> string.repeat(sample(n), 8) }}

def lookups: int = 1000

def made: int -> int = {{ n -> Text.fromString(long(n)) \Text.toString \string.length }}

def indexed: int -> int = {{ n -> Text.fromString(long(n)) \Text.length }}

def lookAt: Text, int -> int = {{ t, i ->
  match Text.at(t, i)
    | #some(g) -> g \Grapheme.toString \string.length
    | #notFound -> 0
}}

def looped: int -> int = {{ n ->
  def t = Text.fromString(long(n))
  def length = Text.length(t)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + (k * 7919) %% length }})
}}

def looked: int -> int = {{ n ->
  def t = Text.fromString(long(n))
  def length = Text.length(t)
  seq[0..lookups - 1] \seq.fold(0, {{ total, k -> total + lookAt(t, (k * 7919) %% length) }})
}}
"""
    use program = instantiateWasm source []
    let measured =
        samples
        |> List.mapi (fun n (name, _) ->
            // A first call of each, so that no measurement pays for building the top-level values.
            for f in [ "made"; "indexed"; "looped"; "looked" ] do
                program.Call(f, n) |> ignore
            let graphemes = uint64 (program.Call("indexed", n))
            let build = (program.Work("indexed", n) - program.Work("made", n)) / graphemes
            let lookup = (program.Work("looked", n) - program.Work("looped", n)) / 1000UL
            name, build, lookup)
    let table =
        measured
        |> List.map (fun (name, build, lookup) -> $"{name}: {build} fuel a grapheme to build the index, {lookup} a lookup")
        |> String.concat "\n"
    // When this was written: 1,790 to 5,161 fuel a grapheme to build the index, segmenting included, and 1,389 to 1,992 a
    // lookup, with the grapheme's string it makes. The spike measured 1,420 to 2,930 a lookup with a lazy index.
    for name, build, lookup in measured do
        Assert.True(build < 8000UL, $"{name}: {build} fuel a grapheme to build the index\n{table}")
        Assert.True(lookup < 3000UL, $"{name}: {lookup} fuel a lookup\n{table}")
