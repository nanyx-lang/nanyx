---
title: tcp
description: Connections over TCP, from the Tcp context a host provides, on which a client for a network protocol is written
order: 12.8
---

A function that talks to a server over TCP, such as a client for a database's protocol, requires `Tcp`. The console
and HTTP hosts provide it under `nanyx run`, and their preludes bring `Tcp` into every module of a program
([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp)), so a client is an ordinary package that runs under any
host that provides it.

`tcp.connect(host, port)` opens a connection; `tcp.write(connection, bytes)` sends bytes; `tcp.read(connection, max)`
gives up to `max` bytes of what has arrived, waiting until something has, and no bytes once the other end has closed
the connection; and `tcp.close(connection)` closes it. A connection carries bytes, an `Array(UInt8)`, one byte to an
element. Text goes through `string.toUtf8` and `string.fromUtf8`, and what arrives comes in pieces of any size, so a
client reads its protocol's messages with `tcp.readNext(reader, parse)`, where `parse` says where in the bytes a message
ends, or how many it needs: `readNext` reads until all of one has arrived, and keeps what came after it for the next.

`tcp.fake` runs a function under a `Tcp` whose connections are answered by a function of what is written to them, so a
client's test needs no server:

```nanyx
import nanyx/tcp as tcp

def textOf: Array(UInt8) -> string = { bytes ->
  match string.fromUtf8(bytes)
    | #some(text) -> text
    | #invalidUtf8 -> "?"
}

def ask: [Async, Tcp] string -> string = { question ->
  match tcp.connect("localhost", 7000)
    | #some(connection) ->
      ignore(tcp.write(connection, string.toUtf8(question)))

      def reply = match tcp.read(connection, 1024)
        | #some(bytes) -> textOf(bytes)
        | _ -> "no reply"

      tcp.close(connection)
      reply
    | _ -> "no connection"
}

def shout: Array(UInt8) -> Array(UInt8) = { bytes ->
  string.toUtf8(string.uppercase(textOf(bytes)))
}

@entry
def main = {
  println(tcp.fake(shout, { _ -> ask("hello") }))
}
```

```text
HELLO
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

TCP connections: a client for a network protocol, such as a database's, requires [`Tcp`](#tcp), and
connects, writes and reads through it, so it can be an ordinary package that runs under any host
that provides `Tcp`.

A connection carries bytes, `Array(UInt8)`, in both directions: [`write`](#write) sends them, and [`read`](#read)
gives up to as many as it is asked for of what has arrived, waiting until something has, and no
bytes once the other end has closed the connection. A text protocol turns its text into bytes with
`string.toUtf8`, and bytes back into text with `string.fromUtf8`. What arrives comes in pieces of
any size, so a protocol's messages are read through a [`Reader`](#reader), which keeps what has arrived and
not yet been used: [`readNext`](#readnext) gives the next message, from a function that says where in the bytes
one ends, reading as much more as that takes.

[`secure`](#secure) puts TLS over a connection, so that what it reads and writes is encrypted and the
server is the one named: a client connects, and secures the connection either at once or, as
Postgres's and SMTP's protocols do, once the server has agreed to it.

[`borrow`](#borrow) and [`giveBack`](#giveback) keep a connection open for whoever needs it next: under the HTTP host,
a later request. A client that signs in once it has connected saves doing so again.

The console host and the HTTP host provide `Tcp` to the program's entry point under `nanyx run`.
[`fake`](#fake) runs a function under a `Tcp` whose connections are answered by a function, for a test;
a `use` of `Tcp(openConnection = ..., writeBytes = ..., ...)`, with each of its members, makes any
other. Import the module as `import nanyx/tcp as tcp` to call `tcp.connect`, `tcp.write`,
`tcp.read` and `tcp.close`.

## `Connection`

```nanyx fragment
type Connection = (id: int)
```

A connection [`connect`](#connect) opened, by the number its `Tcp` gave it.

## `TcpError`

```nanyx fragment
type TcpError = #connectionFailed(string) | #cancelled | #other(string)
```

Why a connection couldn't be opened or used: it couldn't be made (with what the system said), the
task it was waited on in was cancelled, as a task `race` lost is, or it failed once made, as when
the other end resets it, described.

## `Trust`

```nanyx fragment
type Trust = #system | #authority(string) | #unchecked
```

How [`secure`](#secure) checks the certificate the server shows: against the certificate authorities the
system trusts, as a browser does; against the ones in `#authority`'s PEM text, one or more
certificates, as for a server whose certificate a private authority signed; or not at all, which
encrypts the connection but can't tell the server from another that claims its name.

## `Tcp`

```nanyx fragment
context Tcp = (
  openConnection: [Async] string, int -> #some(Connection) | TcpError
  writeBytes: [Async] Connection, array(UInt8) -> ok | TcpError
  readBytes: [Async] Connection, int -> #some(array(UInt8)) | TcpError
  secureConnection: [Async] Connection, string, Trust -> ok | TcpError
  closeConnection: Connection -> ()
  borrowConnection: [Async] string, string, int -> #some(Connection, #some(array(UInt8)) | #none) | #timeout | TcpError
  returnConnection: Connection, array(UInt8) -> ()
)
```

Connections over TCP, which a host supplies. Its members are what a host implements; code calls
[`connect`](#connect), [`write`](#write), [`read`](#read), [`secure`](#secure), [`close`](#close), [`borrow`](#borrow) and [`giveBack`](#giveback), which are
written on them.

- `openConnection`: Opens a connection to `port` on `host`, waiting until it is open.
- `writeBytes`: Writes `bytes` to `connection`, waiting until they are sent.
- `readBytes`: Up to `max` bytes of what has arrived on `connection`, waiting until something has: none once
  the other end has closed it.
- `secureConnection`: Secures `connection` with TLS, as the server named by the string, checking its certificate
  as `Trust` says, waiting until it is secured.
- `closeConnection`: Closes `connection`.
- `borrowConnection`: Lends a connection kept under the key, the first string, with the bytes it was given back
  with, or one it opens to the port on the host, with `#none`; `#timeout` when as many as may be
  stay lent for too long.
- `returnConnection`: Takes back a borrowed `connection`, with the bytes its next borrower is given.

## `connect`

```nanyx fragment
def connect: [Async, Tcp] string, int -> #some(Connection) | TcpError
```

Opens a connection to `port` on `host`, such as `tcp.connect("localhost", 6379)`, and gives it
once it is open, or why it couldn't be.

## `write`

```nanyx fragment
def write: [Async, Tcp] Connection, array(UInt8) -> ok | TcpError
```

Writes `bytes` to `connection`, and gives `ok` once they are sent.

## `read`

```nanyx fragment
def read: [Async, Tcp] Connection, int -> #some(array(UInt8)) | TcpError
```

Up to `max` bytes of what has arrived on `connection`, once something has: no bytes once the
other end has closed it. What arrives comes in pieces of any size, so a reply may take more than
one read.

## `secure`

```nanyx fragment
def secure: [Async, Tcp] Connection, string, Trust -> ok | TcpError
```

Secures `connection` with TLS, as the server `serverName`, the name its certificate must show,
such as `tcp.secure(connection, "db.example.com", #system)`, and gives `ok` once it is: what it
reads and writes afterwards is encrypted. `trust` says how the certificate is checked. A
certificate that fails the check, or a server that doesn't speak TLS, is `#other`, saying why.
Secure a connection with no read or write waiting on it.

## `close`

```nanyx fragment
def close: [Tcp] Connection -> ()
```

Closes `connection`. A read or a write on it afterwards fails.

## `borrow`

```nanyx fragment
def borrow: [Async, Tcp] string, string, int -> #some(Connection, #some(array(UInt8)) | #none) | #timeout | TcpError
```

Borrows a connection to `port` on `host`, kept under `key`: one given back under the same key,
with the bytes it was given back with, or, when none is idle, one just opened, with `#none`. No one
else has it until it is given back with [`giveBack`](#giveback), or closed. It is `#timeout` when as many
connections as the host allows under the key stay lent for too long.

`key` says which connections are interchangeable, so it names everything that makes one unlike
another: the server, and who is signed in, with something that proves it, such as a hash of the
password. An idle connection the server has closed isn't lent, but one can still fail as it is
used, as any can.

## `giveBack`

```nanyx fragment
def giveBack: [Tcp] Connection, array(UInt8) -> ()
```

Gives back `connection`, which [`borrow`](#borrow) gave, for the next to borrow it, with `kept`, what they
must know to go on using it. The connection is closed to whoever gives it back. Give back only
one that the next can use as if it were new: with no reply still to read but those they expect,
and nothing left over, such as an open transaction. Close any other. One that wasn't borrowed is
closed.

## `Reader`

```nanyx fragment
type Reader = private (connection: Connection, held: array(UInt8), at: int)
```

What has arrived on a connection and not yet been used, which [`reader`](#reader-1) starts and [`readNext`](#readnext)
takes messages from. A reader doesn't change: each message comes with the reader to read the next
one from, and an earlier one isn't to be used again.

## `reader`

```nanyx fragment
def reader: Connection -> Reader
```

A reader of `connection` that holds nothing yet. A connection has one at a time: what a reader holds,
another, or [`read`](#read), would miss.

## `connectionOf`

```nanyx fragment
def connectionOf: Reader -> Connection
```

The connection `reader` reads, to write to or to close.

## `unread`

```nanyx fragment
def unread: Reader -> array(UInt8)
```

The bytes `reader` holds: those that have arrived and that no message has used.

## `readNext`

```nanyx fragment
def readNext: [c, Async, Tcp] Reader, ([c] (array(UInt8), int) -> #some(a, int) | #incomplete(int) | r) -> #some(a, Reader) | #closed | TcpError | r
```

The next message on `reader`'s connection, and the reader to read the one after it from, waiting until
all of it has arrived.

`parse` finds the message. It is given bytes and the place in them where the message starts, and gives
`#some(message, end)`, with the place where the next starts; or `#incomplete(size)` when they hold only
part of it, with how many bytes, counted from its start, it is known to need, 1 when it can't say; or
anything else, such as why the bytes are no message, which `readNext` then gives as it is. It isn't
called again until that many bytes have arrived, so a protocol that writes a message's length at its
front has it read once, however many pieces it comes in.

`#closed` is when the other end closed the connection before a whole message arrived, or before any of
it did. A failure to read is a [`TcpError`](#tcperror).

```nanyx fragment
-- A message is a byte that says how long it is, then that many bytes.
def message: Array(UInt8), int -> #some(Array(UInt8), int) | #incomplete(int) = { bytes, start ->
  match array.at(bytes, start)
    | #notFound -> #incomplete(1)
    | #some(length) ->
      def end = start + 1 + UInt8.toInt(length)

      if array.length(bytes) < end
        then #incomplete(end - start)
        else #some(Slice.toArray(array.slice(bytes, start + 1..<end)), end)
}

match tcp.readNext(tcp.reader(connection), message)
  | #some(first, rest) -> ...
  | #closed -> ...
  | e -> ...
```

## `fake`

```nanyx fragment
def fake: [c] ([c] array(UInt8) -> array(UInt8)), ([c, Tcp] () -> a) -> a
```

Runs `body` under a `Tcp` whose connections are answered by `answer`, with no network: a test
gives the code it tests a server with no host. Each connection is opened at once, to any host and
port, and secured at once, whatever its server's name, with nothing encrypted; each write on it is passed to `answer`, whose bytes the reads that follow give, up to as
many as each read asks for. A read with nothing left to give gives no bytes, as when the other end
has closed the connection. A connection given back is kept until it is borrowed again, and any number
may be borrowed.

<!-- End of the generated reference. -->
