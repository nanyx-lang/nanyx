module TranspilerWasmTests.Features.Hosts.RunTcpReader

open Xunit
open TranspilerWasmTestHelpers

// `tcp.readNext`, which reads a protocol's messages from a connection however they are cut into reads.

/// A program that reads, with `readAll`, every message of a connection whose reads give `pieces`, one each: a message
/// is a byte that says how long it is and then that many, and one of no bytes is malformed. `parses` counts how many
/// times the parser is called.
let private reading (pieces: string) (body: string) =
    $$"""
import nanyx/tcp as tcp & (Connection, Reader, Tcp, TcpError)

def message
  : Array(UInt8), int -> #some(string, int) | #incomplete(int) | #malformed(string)
  = { bytes, start ->
    match array.at(bytes, start)
      | #notFound -> #incomplete(1)
      | #some(0) -> #malformed("a message of no bytes")
      | #some(length) ->
        def end = start + 1 + UInt8.toInt(length)

        if array.length(bytes) < end
          then #incomplete(end - start)
          else #some(string.fromUtf8(Slice.toArray(array.slice(bytes, start + 1..<end))) ?? "?", end)
  }

def reads: list(#some(Array(UInt8)) | TcpError) = {{pieces}}

println(memory {
  mut left = reads
  mut parses = 0

  use Tcp(
    openConnection = { _, _ -> #some(Connection(id = 1)) }
    writeBytes = { _, _ -> ok }
    readBytes = { _, _ ->
      match left
        | [piece, ...rest] ->
          left := rest
          piece
        | [] -> #some(Array[])
    }
    secureConnection = { _, _, _ -> ok }
    closeConnection = { _ -> () }
    borrowConnection = { _, _, _ -> #timeout }
    returnConnection = { _, _ -> () }
  )

  def counted = { bytes, start ->
    parses := parses + 1
    message(bytes, start)
  }

  mut reader = tcp.reader(Connection(id = 1))
  mut texts: list(string) = []
  mut end = "none"

  while end == "none" ->
    match tcp.readNext(reader, counted)
      | #some(text, next) ->
        texts := [text, ...texts]
        reader := next
      | e -> end := "{e}"

  {{body}}
})
"""

[<Fact>]
let ``Run - messages are read however they are cut into reads`` () =
    // Two messages and part of a third in one read, the rest of it in two more, and one alone.
    runSource (reading "[#some(Array[2, 104, 105, 1, 97, 3, 98]), #some(Array[99]), #some(Array[100, 1]), #some(Array[101])]" "(list.reverse(texts), end)")
    |> assertRan "([hi, a, bcd, e], #closed)\n"

[<Fact>]
let ``Run - a message isn't parsed again until the bytes it needs have arrived`` () =
    // Its length comes first, then its 4 bytes one at a time: it is parsed with nothing, with the length, and whole, and
    // then once more with nothing before the connection closes.
    runSource (reading "[#some(Array[4]), #some(Array[97]), #some(Array[98]), #some(Array[99]), #some(Array[100])]" "(texts, parses)")
    |> assertRan "([abcd], 4)\n"

[<Fact>]
let ``Run - a connection closed part-way through a message is closed, and what had arrived is unread`` () =
    runSource (reading "[#some(Array[1, 97, 3, 98])]" "(texts, end, tcp.unread(reader), tcp.connectionOf(reader).id)")
    |> assertRan "([a], #closed, [3, 98], 1)\n"

[<Fact>]
let ``Run - readNext gives what the parser gives for bytes that are no message, and a failure to read`` () =
    runSource (reading "[#some(Array[1, 97, 0])]" "(texts, end)")
    |> assertRan "([a], #malformed(a message of no bytes))\n"

    runSource (reading "[#some(Array[2, 97]), #other(\"reset\")]" "(texts, end)")
    |> assertRan "([], #other(reset))\n"
