module Nanyx.Formatter.Tests.TypeDefinitionTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A record type written with a line break after its bracket has one field per line`` () =
    Assert.Equal(
        lines [ "type Product = ("; "  sku: string"; "  name: string"; "  price: int"; "  stock: int"; ")" ],
        format "type Product = (\n  sku: string, name: string, price: int, stock: int)")
    unchanged (lines [ "type Point = ("; "  x: int"; "  y: int"; ")" ])

[<Fact>]
let ``A record type written with a field after its bracket stays on one line where it fits`` () =
    unchanged "type Point = (x: int, y: int, z: int)\n"
    unchanged "type Product = (sku: string, name: string, price: int, stock: int)\n"
    Assert.Equal("type Point = (x: int, y: int)\n", format "type Point = (x: int,\n  y: int\n)")

[<Fact>]
let ``Field defaults and optional fields are laid out by the line break after the bracket`` () =
    """type FileOptions = (mode: #read | #readwrite = #read,
encoding: #utf8 | #ascii | #binary = #utf8)"""
    |> formatsTo "type FileOptions = (mode: #read | #readwrite = #read, encoding: #utf8 | #ascii | #binary = #utf8)"
    """type FileOptions = (
  mode: #read | #readwrite = #read, encoding: #utf8 | #ascii | #binary = #utf8)"""
    |> formatsTo
        """type FileOptions = (
  mode: #read | #readwrite = #read
  encoding: #utf8 | #ascii | #binary = #utf8
)"""
    unchanged "type Query = (name?: string, limit: int = 10)\n"
    "type Query = (\n  name?: string, limit: int = 10)"
    |> formatsTo
        """type Query = (
  name?: string
  limit: int = 10
)"""

[<Fact>]
let ``A record type's line break after its bracket decides its own fields, not those of a record inside it`` () =
    "type Request = (\n  url: string, retry: (count: int, delay: int))"
    |> formatsTo
        """type Request = (
  url: string
  retry: (count: int, delay: int)
)"""
    unchanged "type Request = (url: string, retry: (count: int, delay: int))\n"

[<Fact>]
let ``A context's members are laid out the same way`` () =
    Assert.Equal(
        lines [ "export context Console = ("; "  print: string -> ()"; "  println: string -> ()"; "  eprint: string -> ()"; "  flush: () -> ()"; ")" ],
        format "export context Console = (\n  print: string -> (), println: string -> (), eprint: string -> (), flush: () -> ())")
    unchanged "context Clock = (now: () -> int, sleep: int -> ())\n"

[<Fact>]
let ``A scoped context is written export scoped context`` () =
    unchanged "scoped context Tx = protected ()\n"
    unchanged "export scoped context Memory = protected ()\n"
    Assert.Equal("export scoped context Memory = protected ()\n", format "export   scoped   context Memory = protected ()")
    // The order of earlier versions is written in the order of this one.
    Assert.Equal("export scoped context Memory = protected ()\n", format "scoped export context Memory = protected ()")

[<Fact>]
let ``Mutable, defaulted and positional fields keep what they say`` () =
    unchanged (lines [ "type Settings = ("; "  int,"; "  mut count: int"; "  label: string"; "  limit: int = 10"; ")" ])

[<Fact>]
let ``A record type with a comment among its fields has one field per line`` () =
    unchanged (lines [ "type Point = ("; "  x: int -- across"; "  -- and then"; "  y: int"; ")" ])
    // Even one written without a line break after its bracket, whose fields would otherwise be joined.
    "type Point = (x: int, -- across\n  y: int)"
    |> formatsTo
        """type Point = (
  x: int -- across
  y: int
)"""

[<Fact>]
let ``A protected or private type keeps its word after the =`` () =
    unchanged "type Email = protected string\n"
    unchanged "export type User = protected (name: string, age: int)\n"
    unchanged "type UserId = private int\n"

[<Fact>]
let ``A type in a scoped context's scope keeps its context before its kind`` () =
    unchanged "export type Cursor = [Tx] protected (row: int)\n"
    Assert.Equal("type MRef(a) = [Memory] protected (value: a)\n", format "type MRef(a) =   [ Memory ]   protected (value: a)")

[<Fact>]
let ``A bounded type keeps its bound between type and its name`` () =
    unchanged "export type [Num(a), ToString(a)] Length(a) = protected (base: a)\n"
    Assert.Equal("type [Convert(a, b)] Bridge(a, b) = (from: a, to: b)\n", format "type [ Convert( a,b ) ] Bridge(a, b) = (from: a, to: b)")
[<Fact>]
let ``A union written over several lines keeps one case per line, each starting with a bar`` () =
    let written = lines [ "type Shape ="; "  | #circle(radius: float)"; "  | #rectangle(width: float, height: float)" ]
    unchanged written
    Assert.Equal(written, format "type Shape = #circle(radius: float)\n  | #rectangle(width: float, height: float)")

[<Fact>]
let ``A union written on one line that fits stays on it`` () =
    unchanged "type Answer = #yes | #no | #maybe\n"
    Assert.Equal("type Answer = #yes | #no\n", format "type Answer = | #yes | #no")

[<Fact>]
let ``A union too long for one line has one case per line, each starting with a bar`` () =
    Assert.Equal(
        lines [ "export type FsError ="; "  | #notFound"; "  | #permissionDenied"; "  | #isDirectory"; "  | #notDirectory"; "  | #alreadyExists"; "  | #other(string)"; "  | #unknown" ],
        format "export type FsError = #notFound | #permissionDenied | #isDirectory | #notDirectory | #alreadyExists | #other(string) | #unknown")

[<Fact>]
let ``A broken union keeps the word after the = on its line`` () =
    unchanged (lines [ "type Token = private"; "  | #word(string)"; "  | #number(int)" ])

[<Fact>]
let ``A record type too long for one line has one field per line`` () =
    Assert.Equal(
        lines [ "type Client = ("; "  baseUrl: string"; "  ingest: (channel: string, event: string) -> #some(id: string) | #error(string)"; ")" ],
        format "type Client = (baseUrl: string, ingest: (channel: string, event: string) -> #some(id: string) | #error(string))")

[<Fact>]
let ``Any other type too long for one line goes on the next one, indented`` () =
    Assert.Equal(
        lines [ "type Handler ="; "  (SomeLongRequestTypeName, AnotherLongContextTypeName, YetAnotherLongTypeName) -> SomeResponseType" ],
        format "type Handler = (SomeLongRequestTypeName, AnotherLongContextTypeName, YetAnotherLongTypeName) -> SomeResponseType")
    unchanged "type Handler = (int, string) -> int\n"

[<Fact>]
let ``A tag's payload of positional types then named fields is written in the tag's own brackets`` () =
    unchanged "type Shape = #circle(float) | #rect(string, width: float, height: float)\n"
