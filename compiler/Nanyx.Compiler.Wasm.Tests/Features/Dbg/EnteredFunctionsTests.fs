/// The functions a run that shows its values enters (#3440): it lists each function of the program's own files before it
/// runs, and reports the first entry of each it enters, so that an editor fades those it didn't, though a function that
/// only did unit work showed no value.
module TranspilerWasmTests.Features.Dbg.EnteredFunctions

open System.IO
open System.Text.Json
open Xunit
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A function a channel or a replay lists: where it starts and ends, and the def it is the value of, if any.
type private Listed = { Line: int; Column: int; EndLine: int; EndColumn: int; Name: string option }

let private listed (json: JsonElement) =
    { Line = json.GetProperty("line").GetInt32()
      Column = json.GetProperty("column").GetInt32()
      EndLine = json.GetProperty("endLine").GetInt32()
      EndColumn = json.GetProperty("endColumn").GetInt32()
      Name = match json.TryGetProperty "name" with | true, name -> Some(name.GetString()) | _ -> None }

/// Where a function an entry names starts.
let private start (json: JsonElement) = json.GetProperty("line").GetInt32(), json.GetProperty("column").GetInt32()

/// A script whose `main` calls `twice` and `greet`, which shows no value, through a local function and a lambda, and
/// never calls `unused` or the local `never`.
let private script =
    """
def twice = { x: int -> x * 2 }
def unused = { x: int -> x + 1 }
def greet = { name: string -> println("hi {name}") }
def main = {
  def helper = { n: int -> n + 1 }
  def never = { n: int -> n - 1 }
  println(list.map([1, 2, 3], { n -> twice(helper(n)) }))
  greet("ada")
}
main()
"""

[<Fact>]
let ``--show-values lists each function before the run and reports each it enters once`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" (script.TrimStart().ReplaceLineEndings "\n")
    let outcome = nanyxIn directory.Path [ "run"; "--show-values"; "--dbg-to"; "hits.jsonl"; "main.nyx" ]
    Assert.Equal("", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)
    let lines =
        File.ReadAllLines(Path.Combine(directory.Path, "hits.jsonl"))
        |> Array.map (fun line -> JsonDocument.Parse(line).RootElement)
        |> List.ofArray
    let ofKind (kind: string) = lines |> List.filter (fun json -> json.GetProperty("kind").GetString() = kind)
    // Listed first, each by its full path, as the run's values are.
    let main = Path.GetFullPath(Path.Combine(directory.Path, "main.nyx"))
    Assert.All(ofKind "function", fun json -> Assert.Equal(main, json.GetProperty("file").GetString()))
    Assert.True(lines |> List.takeWhile (fun json -> json.GetProperty("kind").GetString() = "function") |> List.length = (ofKind "function").Length)
    Assert.Equal<Listed list>(
        [ { Line = 1; Column = 13; EndLine = 1; EndColumn = 32; Name = Some "twice" }
          { Line = 2; Column = 14; EndLine = 2; EndColumn = 33; Name = Some "unused" }
          { Line = 3; Column = 13; EndLine = 3; EndColumn = 53; Name = Some "greet" }
          { Line = 4; Column = 12; EndLine = 9; EndColumn = 2; Name = Some "main" }
          { Line = 5; Column = 16; EndLine = 5; EndColumn = 35; Name = Some "helper" }
          { Line = 6; Column = 15; EndLine = 6; EndColumn = 34; Name = Some "never" }
          { Line = 7; Column = 31; EndLine = 7; EndColumn = 56; Name = None } ],
        ofKind "function" |> List.map listed |> List.sortBy (fun f -> f.Line, f.Column))
    // `greet` showed no value, but ran; the lambda ran three times, and is reported once.
    Assert.Equal<(int * int) list>([ 1, 13; 3, 13; 4, 12; 5, 16; 7, 31 ], ofKind "entered" |> List.map start |> List.sort)
    Assert.All(ofKind "entered", fun json -> Assert.False(json.TryGetProperty("value") |> fst))

[<Fact>]
let ``A replayed test lists the functions after start, and its test the ones it entered`` () =
    use directory = new TempDirectory()
    directory.Write "checks.nyx" "def shout = { text: string -> text ++ \"!\" }\ndef whisper = { text: string -> text }\n\n@test\ndef `shouts` = {\n  assert(shout(\"hi\") == \"hi!\")\n}\n"
    Assert.Equal(0, (nanyxIn directory.Path [ "test"; "checks.nyx" ]).ExitCode)
    let trace = (Nanyx.Runtime.Recording.TraceStore.list directory.Path None |> List.exactlyOne).Path
    let lines =
        (nanyxIn directory.Path [ "traces"; "replay"; trace; "--format"; "json" ]).StandardOutput.Split('\n', System.StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun line -> JsonDocument.Parse(line).RootElement)
    Assert.Equal<string list>([ "start"; "functions"; "test"; "summary" ], lines |> Array.map (fun json -> json.GetProperty("type").GetString()) |> List.ofArray)
    let functions = lines.[1].GetProperty("functions").EnumerateArray() |> List.ofSeq
    Assert.Equal<(string * int * int * string option) list>(
        [ "checks.nyx", 1, 13, Some "shout"; "checks.nyx", 2, 15, Some "whisper"; "checks.nyx", 5, 16, Some "shouts" ],
        functions |> List.map (fun json -> json.GetProperty("file").GetString(), json.GetProperty("line").GetInt32(), json.GetProperty("column").GetInt32(), (listed json).Name))
    let test = lines.[2]
    Assert.Equal<(int * int) list>([ 1, 13; 5, 16 ], test.GetProperty("entered").EnumerateArray() |> Seq.map start |> Seq.sort |> List.ofSeq)
    // An entry has no value to show.
    Assert.All(test.GetProperty("dbg").EnumerateArray(), fun hit -> Assert.NotEqual<string>("entered", hit.GetProperty("kind").GetString()))
    Assert.DoesNotContain("[checks.nyx:1] \n", test.GetProperty("output").GetString())

[<Fact>]
let ``A build that shows no values enters nothing`` () =
    let wat = transpileWatWith { WasmOptions.Default with DbgToEmbedder = true } (script.ReplaceLineEndings "\n")
    Assert.DoesNotContain("entered", wat)
