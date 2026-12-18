namespace Nanyx.Runtime.Recording

open System
open System.IO
open System.Text

/// A function a trace is of: its module's path and its def's name. A renamed function is another function, so its old
/// traces stay where they are.
type TracedFunction =
    { Module: string
      Name: string }

/// What made the call a trace holds.
type TraceStart =
    /// A test's run, the test named as its report names it.
    | Test of name: string
    /// A request an HTTP handler received.
    | Request of method: string * path: string

/// What a trace is of: the function, what made the call, when, and the compiler that recorded it. A trace is replayed
/// through the code as it is now, so it holds no program hash, as a recording does.
type TraceHeader =
    { Function: TracedFunction
      Start: TraceStart
      MadeAt: DateTimeOffset
      CompilerVersion: string }

/// One call of a function, kept to be shown and replayed in the editor (#3199): its header, then the entries of a
/// recording of the call (see `RecordingFile`).
type Trace =
    { Header: TraceHeader
      Entries: Entry list }

/// Why a file can't be read as a trace.
type TraceReadError =
    | NotATrace
    | UnsupportedTrace of version: int
    /// The recording after the header can't be read.
    | UnreadableRecording of ReadError

/// The file a trace is in: the bytes `NYXTRC`, the format's version, the header, its strings written as `BinaryWriter`
/// writes them, by their UTF-8 length first, and its time in milliseconds since 1970, then a recording of the call, as
/// `RecordingFile` writes one, with an empty program hash.
module TraceFile =
    /// The bytes every trace starts with.
    let magic = "NYXTRC"B

    /// The format this version writes and reads.
    let formatVersion = 1

    /// A trace file's extension.
    let extension = ".nyxtrace"

    let private testTag = 1uy
    let private requestTag = 2uy

    /// Writes the trace of `header` and `entries` to `stream`, leaving it open.
    let write (stream: Stream) (header: TraceHeader) (entries: Entry list) =
        use writer = new BinaryWriter(stream, Encoding.UTF8, true)
        writer.Write magic
        writer.Write formatVersion
        writer.Write header.Function.Module
        writer.Write header.Function.Name
        match header.Start with
        | Test name ->
            writer.Write testTag
            writer.Write name
        | Request(method, path) ->
            writer.Write requestTag
            writer.Write method
            writer.Write path
        writer.Write(header.MadeAt.ToUnixTimeMilliseconds())
        writer.Write header.CompilerVersion
        RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = header.CompilerVersion; ProgramHash = [||] }
        for entry in entries do
            RecordingFile.writeEntry writer entry
        writer.Flush()

    /// The header of the trace `bytes`, and where its recording starts, or why it can't be read.
    let private readHeaderAt (bytes: byte array) : Result<TraceHeader * int, TraceReadError> =
        if bytes.Length < magic.Length || bytes.[0 .. magic.Length - 1] <> magic then Error NotATrace
        else
            use stream = new MemoryStream(bytes, magic.Length, bytes.Length - magic.Length)
            use reader = new BinaryReader(stream, Encoding.UTF8)
            try
                let version = reader.ReadInt32()
                if version <> formatVersion then Error(UnsupportedTrace version)
                else
                    let traced = { Module = reader.ReadString(); Name = reader.ReadString() }
                    let start =
                        match reader.ReadByte() with
                        | tag when tag = testTag -> Some(Test(reader.ReadString()))
                        | tag when tag = requestTag -> Some(Request(reader.ReadString(), reader.ReadString()))
                        | _ -> None
                    match start with
                    | None -> Error NotATrace
                    | Some start ->
                        let madeAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64())
                        let compiler = reader.ReadString()
                        Ok({ Function = traced; Start = start; MadeAt = madeAt; CompilerVersion = compiler }, magic.Length + int stream.Position)
            with
            | :? EndOfStreamException
            | :? ArgumentOutOfRangeException -> Error NotATrace

    /// The header of the trace `bytes`, without its calls, or why it can't be read.
    let readHeader (bytes: byte array) : Result<TraceHeader, TraceReadError> = readHeaderAt bytes |> Result.map fst

    /// The trace `bytes`, or why it can't be read.
    let read (bytes: byte array) : Result<Trace, TraceReadError> =
        readHeaderAt bytes
        |> Result.bind (fun (header, start) ->
            match RecordingFile.read bytes.[start..] with
            | Ok(_, entries) -> Ok { Header = header; Entries = entries }
            | Error error -> Error(UnreadableRecording error))
