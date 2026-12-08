/// The grapheme segmenter (`stdlib/nanyx/string.graphemes.nyx`) against Unicode's own test of UAX #29,
/// `GraphemeBreakTest.txt`, of the version whose data the segmenter's tables are generated from, in stdlib/unicode/.
module TranspilerWasmTests.Features.Strings.RunGraphemeBreak

open System
open System.IO
open System.Text
open Xunit
open TranspilerWasmTestHelpers

/// The directory of the Unicode version the tables are generated from: the one directory in stdlib/unicode.
let private unicodeDirectory =
    let root = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "stdlib", "unicode"))
    Directory.GetDirectories(root) |> Array.exactlyOne

/// A case of the test: its line, its code points, and the byte offsets at which a grapheme ends, in UTF-8.
type private Case = { Line: int; Text: string; CodePoints: int list; Ends: int list }

/// Each case in `GraphemeBreakTest.txt`: a line such as `÷ 0061 × 0308 ÷ 0062 ÷`, where `÷` is a break and `×` none.
let private cases =
    File.ReadAllLines(Path.Combine(unicodeDirectory, "GraphemeBreakTest.txt"))
    |> Array.mapi (fun index line -> index + 1, line)
    |> Array.filter (fun (_, line) -> not (line.StartsWith "#") && line.Trim() <> "")
    |> Array.map (fun (number, line) ->
        let fields = line.Substring(0, line.IndexOf '#').Trim().Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries)
        // Each field is a mark or a code point; a mark after a code point says whether a grapheme ends there.
        let codePoints, ends, _ =
            fields
            |> Array.fold
                (fun (codePoints, ends, offset) field ->
                    match field with
                    | "÷" when offset > 0 -> codePoints, offset :: ends, offset
                    | "÷" | "×" -> codePoints, ends, offset
                    | hex ->
                        let codePoint = Convert.ToInt32(hex, 16)
                        codePoint :: codePoints, ends, offset + Encoding.UTF8.GetByteCount(Char.ConvertFromUtf32 codePoint))
                ([], [], 0)
        { Line = number; Text = line; CodePoints = List.rev codePoints; Ends = List.rev ends })
    |> List.ofArray

/// A Nanyx string literal of `codePoints`, each written as an escape.
let private literal (codePoints: int list) =
    "\"" + (codePoints |> List.map (fun c -> $"\\u{{{c:X}}}") |> String.concat "") + "\""

[<Fact>]
let ``Run - the segmenter ends each grapheme where every case of Unicode's GraphemeBreakTest.txt does`` () =
    Assert.True(cases.Length > 800, $"{cases.Length} cases")
    let source =
        normalized
            ($"""import nanyx/string

def ends: string, int, list(int) -> list(int) = {{ s, at, found ->
  if at >= string.length(s) then list.reverse(found) else
    def next = __graphemeEnd(s, at)
    ends(s, next, [next, ...found])
}}

"""
             + (cases |> List.map (fun case -> $"println(ends({literal case.CodePoints}, 0, []))") |> String.concat "\n")
             + "\n")
    let outcome = runSource source
    Assert.True((outcome.ExitCode = 0), $"{outcome.StandardOutput}\n{outcome.StandardError}")
    let printed = outcome.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
    Assert.Equal(cases.Length, printed.Length)
    let failures =
        List.zip cases (List.ofArray printed)
        |> List.choose (fun (case, actual) ->
            let expected = "[" + (case.Ends |> List.map string |> String.concat ", ") + "]"
            if actual = expected then None else Some $"line {case.Line}: expected {expected}, got {actual}: {case.Text}")
    Assert.True(failures.IsEmpty, $"{failures.Length} of {cases.Length} cases differ:\n" + String.concat "\n" failures)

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
let ``Run - finding where each grapheme ends takes work in proportion to the text, and little for ASCII`` () =
    let cases = samples |> List.mapi (fun i (_, s) -> $"    | {i} -> \"{s}\"") |> String.concat "\n"
    let source =
        normalized
            $"""import nanyx/string

def sample: int -> string = {{ n ->
  match n
{cases}
    | _ -> ""
}}

def long: int -> string = {{ n -> string.repeat(sample(n), 8) }}

def count: string, int, int -> int = {{ s, at, found ->
  if at >= string.length(s) then found else count(s, __graphemeEnd(s, at), found + 1)
}}

def segmented: int -> int = {{ n -> count(long(n), 0, 0) }}

def made: int -> int = {{ n -> string.length(long(n)) }}
"""
    use program = instantiateWasm source []
    let perGrapheme =
        samples
        |> List.mapi (fun n (name, _) ->
            // A first call of each, so that neither measurement pays for building the top-level values.
            program.Call("segmented", n) |> ignore
            program.Call("made", n) |> ignore
            let graphemes = uint64 (program.Call("segmented", n))
            name, (program.Work("segmented", n) - program.Work("made", n)) / graphemes)
    let table = perGrapheme |> List.map (fun (name, work) -> $"{name}: {work} fuel a grapheme") |> String.concat "\n"
    // When this was written: 171 for English, 355 to 1,658 for the rest. A grapheme of ASCII takes the fast path, and no
    // grapheme should take much more than its code points' lookups in the tables.
    for name, work in perGrapheme do
        let limit = if name = "English" then 250UL else 2500UL
        Assert.True(work < limit, $"{name}: {work} fuel a grapheme, more than {limit}\n{table}")
