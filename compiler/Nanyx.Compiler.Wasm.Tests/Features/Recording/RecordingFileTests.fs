/// The file a recording is in (see `RecordingFile`): written and read back, a recording cut short, and files that aren't
/// recordings.
module TranspilerWasmTests.Features.Recording.RecordingFile

open System.IO
open Xunit
open Nanyx.Runtime.Recording

let private header = { FormatVersion = RecordingFile.formatVersion; CompilerVersion = "0.55.0"; ProgramHash = Array.init 32 byte }

let private call =
    { Strand = 0
      Import = 1
      Step = 0L
      Arguments = [ 3L; -1L; 4_294_967_296L; System.Int64.MinValue ]
      Inputs = [ "data.txt"B; [||] ]
      Results = [ 0L ]
      Outputs = [ 1024, [| 1uy; 2uy; 3uy |]; -8, [| 255uy |] ] }

let private entries = [ ImportName(0, "wasi_snapshot_preview1", "path_open"); CallMade call; Ended 3 ]

/// The bytes of a recording with `header` and `entries`.
let private written (header: Header) (entries: Entry list) =
    use stream = new MemoryStream()
    use writer = new BinaryWriter(stream)
    RecordingFile.writeHeader writer header
    entries |> List.iter (RecordingFile.writeEntry writer)
    writer.Flush()
    stream.ToArray()

[<Fact>]
let ``A recording is read back as it was written`` () =
    match RecordingFile.read (written header entries) with
    | Ok (read, readEntries) ->
        Assert.Equal(header.CompilerVersion, read.CompilerVersion)
        Assert.Equal<byte array>(header.ProgramHash, read.ProgramHash)
        Assert.Equal<Entry list>(entries, readEntries)
    | Error error -> failwith $"%A{error}"

[<Fact>]
let ``A recording cut short in an entry is read up to it, with no end`` () =
    let bytes = written header entries
    // Cut in the middle of the call: the import's name is read, the call isn't.
    let withName = (written header [ List.head entries ]).Length
    match RecordingFile.read bytes.[.. withName + 5] with
    | Ok (_, readEntries) -> Assert.Equal<Entry list>([ List.head entries ], readEntries)
    | Error error -> failwith $"%A{error}"

[<Fact>]
let ``A kind of entry this version doesn't know ends the reading`` () =
    let bytes = Array.append (written header [ List.head entries ]) [| 99uy; 1uy; 2uy |]
    match RecordingFile.read bytes with
    | Ok (_, readEntries) -> Assert.Equal<Entry list>([ List.head entries ], readEntries)
    | Error error -> failwith $"%A{error}"

[<Fact>]
let ``A file that isn't a recording, one of another format and one cut in its header can't be read`` () =
    Assert.Equal(Error NotARecording, RecordingFile.read "hello"B |> Result.map ignore)
    Assert.Equal(Error(UnsupportedFormat 7), RecordingFile.read (written { header with FormatVersion = 7 } []) |> Result.map ignore)
    let headerOnly = written header []
    Assert.Equal(Error Truncated, RecordingFile.read headerOnly.[.. headerOnly.Length - 4] |> Result.map ignore)
