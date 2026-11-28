namespace Nanyx.Runtime.Recording

open System
open System.IO
open System.Text

/// What a recording is of: the format it is written in, the compiler that wrote it, and the program it is of (see
/// `RecordingFile`). A recording replays only on the compiler that wrote it, for the program it was made of.
type Header =
    { FormatVersion: int
      CompilerVersion: string
      /// A hash of the program's sources, its build options and the compiler's version: the same for a build with debug
      /// probes as for one without, since probes make no import calls the recording holds.
      ProgramHash: byte array }

/// One call of an import the program made, as the recording holds it.
type Call =
    { /// Which line of execution made the call: 0 for the program's one. A program that runs tasks or processes at once
      /// will have others, when the recording holds their interleaving.
      Strand: int
      /// The import called, by the number its `ImportName` entry gives it.
      Import: int
      /// The statement probes the program had passed when it made the call, in a build with debug probes, or 0.
      Step: int64
      /// The call's arguments, each an `i32` or an `i64`, as the program passed them.
      Arguments: int64 list
      /// The bytes the import read from the program's memory: a path, the data written to a file.
      Inputs: byte array list
      /// What the import returned.
      Results: int64 list
      /// What the import wrote into the program's memory, each at its address.
      Outputs: (int * byte array) list }

/// An entry of a recording, after its header.
type Entry =
    /// The import numbered `Id` in the calls that follow: its module and its name.
    | ImportName of id: int * moduleName: string * name: string
    | CallMade of Call
    /// The program ended, with this exit code.
    | Ended of exitCode: int

/// Why a file can't be read as a recording.
type ReadError =
    | NotARecording
    | UnsupportedFormat of version: int
    /// The file ends in the middle of its header.
    | Truncated

/// The file a recording is in: a header, then entries, appended as the program runs and never rewritten, so that a
/// recording cut short by a crash or a kill holds every call up to it. Each entry starts with a byte that says what it
/// is, and a kind of entry this version doesn't know stops the reader, so a later version can add kinds. Numbers are
/// written as LEB128 varints, signed ones zigzagged, and strings and byte arrays by their length first.
module RecordingFile =
    /// The bytes every recording starts with.
    let magic = "NYXREC"B

    /// The format this version writes and reads.
    let formatVersion = 1

    let private importNameTag = 1uy
    let private callTag = 2uy
    let private endedTag = 3uy

    let private writeUnsigned (writer: BinaryWriter) (value: uint64) =
        let mutable rest = value
        while rest >= 0x80UL do
            writer.Write(byte (rest &&& 0x7FUL) ||| 0x80uy)
            rest <- rest >>> 7
        writer.Write(byte rest)

    let private writeSigned (writer: BinaryWriter) (value: int64) = writeUnsigned writer (uint64 ((value <<< 1) ^^^ (value >>> 63)))

    let private writeBytes (writer: BinaryWriter) (bytes: byte array) =
        writeUnsigned writer (uint64 bytes.Length)
        writer.Write bytes

    let private writeString (writer: BinaryWriter) (text: string) = writeBytes writer (Encoding.UTF8.GetBytes text)

    let private writeList (writer: BinaryWriter) (write: 'a -> unit) (items: 'a list) =
        writeUnsigned writer (uint64 items.Length)
        items |> List.iter write

    /// Writes `header` to `writer`.
    let writeHeader (writer: BinaryWriter) (header: Header) =
        writer.Write magic
        writeUnsigned writer (uint64 header.FormatVersion)
        writeString writer header.CompilerVersion
        writeBytes writer header.ProgramHash

    /// Writes `entry` to `writer`.
    let writeEntry (writer: BinaryWriter) (entry: Entry) =
        match entry with
        | ImportName(id, moduleName, name) ->
            writer.Write importNameTag
            writeUnsigned writer (uint64 id)
            writeString writer moduleName
            writeString writer name
        | CallMade call ->
            writer.Write callTag
            writeUnsigned writer (uint64 call.Strand)
            writeUnsigned writer (uint64 call.Import)
            writeUnsigned writer (uint64 call.Step)
            writeList writer (writeSigned writer) call.Arguments
            writeList writer (writeBytes writer) call.Inputs
            writeList writer (writeSigned writer) call.Results
            writeList writer (fun (address, bytes) -> writeUnsigned writer (uint64 (uint32 address)); writeBytes writer bytes) call.Outputs
        | Ended exitCode ->
            writer.Write endedTag
            writeSigned writer (int64 exitCode)

    /// The reader's place in a recording's bytes, failing with `Truncated` when they end too soon.
    type private Cursor(bytes: byte array) =
        let mutable position = 0
        member _.AtEnd = position >= bytes.Length

        member _.Byte() =
            if position >= bytes.Length then raise (EndOfStreamException())
            position <- position + 1
            bytes.[position - 1]

        member this.Unsigned() =
            let mutable value = 0UL
            let mutable shift = 0
            let mutable more = true
            while more do
                let next = this.Byte()
                if shift > 63 then raise (InvalidDataException "a number in the recording is too long")
                value <- value ||| (uint64 (next &&& 0x7Fuy) <<< shift)
                shift <- shift + 7
                more <- next &&& 0x80uy <> 0uy
            value

        member this.Signed() =
            let value = this.Unsigned()
            int64 (value >>> 1) ^^^ -(int64 (value &&& 1UL))

        member this.Bytes() =
            let length = this.Unsigned()
            if length > uint64 (bytes.Length - position) then raise (EndOfStreamException())
            let read = bytes.[position .. position + int length - 1]
            position <- position + int length
            read

        member this.String() = Encoding.UTF8.GetString(this.Bytes())

        member this.List(read: unit -> 'a) = List.init (int (this.Unsigned())) (fun _ -> read ())

    /// The header and the entries of the recording `bytes`, or why it can't be read. Reading stops at an entry of a kind
    /// this version doesn't know, and at one the file ends in the middle of, as a recording does whose program was killed
    /// while it wrote it: the entries before it are read, and a recording with no `Ended` entry ends early.
    let read (bytes: byte array) : Result<Header * Entry list, ReadError> =
        if bytes.Length < magic.Length || bytes.[0 .. magic.Length - 1] <> magic then Error NotARecording
        else
            let cursor = Cursor(bytes.[magic.Length ..])
            try
                let version = int (cursor.Unsigned())
                if version <> formatVersion then Error (UnsupportedFormat version)
                else
                    let header = { FormatVersion = version; CompilerVersion = cursor.String(); ProgramHash = cursor.Bytes() }
                    let entries = ResizeArray()
                    let mutable reading = true
                    while reading && not cursor.AtEnd do
                        try
                            match cursor.Byte() with
                            | tag when tag = importNameTag -> entries.Add(ImportName(int (cursor.Unsigned()), cursor.String(), cursor.String()))
                            | tag when tag = callTag ->
                                let strand = int (cursor.Unsigned())
                                let import = int (cursor.Unsigned())
                                let step = int64 (cursor.Unsigned())
                                let arguments = cursor.List cursor.Signed
                                let inputs = cursor.List cursor.Bytes
                                let results = cursor.List cursor.Signed
                                let outputs = cursor.List(fun () -> int (uint32 (cursor.Unsigned())), cursor.Bytes())
                                entries.Add(
                                    CallMade
                                        { Strand = strand
                                          Import = import
                                          Step = step
                                          Arguments = arguments
                                          Inputs = inputs
                                          Results = results
                                          Outputs = outputs }
                                )
                            | tag when tag = endedTag -> entries.Add(Ended(int (cursor.Signed())))
                            | _ -> reading <- false
                        with
                        | :? EndOfStreamException
                        | :? InvalidDataException -> reading <- false
                    Ok (header, List.ofSeq entries)
            with
            | :? EndOfStreamException -> Error Truncated
            | :? InvalidDataException -> Error NotARecording
