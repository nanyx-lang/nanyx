module TranspilerWasmTests.Features.StdLib.KeyValue

open Xunit
open TranspilerWasmTestHelpers

// `nanyx/keyvalue`: the `KeyValue` context, which the HTTP host provides on the runtime's `nanyx:keyvalue`, and which
// `keyvalue.inMemory`, or a `use`, gives a test with no host and no file (#3399).

[<Fact>]
let ``Run - inMemory gives a function a store that starts from the entries given`` () =
    let source =
        """import nanyx/keyvalue as keyvalue & (KeyValue)

def bump: [KeyValue] string -> int = { key ->
  def n =
    match get(key)
      | #some(text) ->
        match int.fromString(text)
          | #some(n) -> n
          | #invalidInt -> 0
      | #notFound -> 0

  set(key, "{n + 1}")
  n + 1
}

@entry
def main = {
  keyvalue.inMemory([("b", "café"), ("a", "1")], { _ ->
    println(bump("a"))
    println(bump("c"))
    println(get("b"))
    println(keys())
    delete("b")
    delete("missing")
    println(get("b"))
    println(keys())
  })
}
"""
    runSource source |> assertRan "2\n1\n#some(café)\n[a, b, c]\n#notFound\n[a, c]\n"

[<Fact>]
let ``Run - each inMemory store is its own`` () =
    let source =
        """import nanyx/keyvalue as keyvalue & (KeyValue)

@entry
def main = {
  keyvalue.inMemory([], { _ -> set("kept", "yes") })
  keyvalue.inMemory([], { _ -> println(get("kept")) })
}
"""
    runSource source |> assertRan "#notFound\n"

[<Fact>]
let ``Run - a use of KeyValue makes any other store`` () =
    let source =
        """import nanyx/keyvalue as (KeyValue)

def greeting: [KeyValue] () -> string = { _ ->
  match get("name")
    | #some(name) -> "Hello, {name}!"
    | #notFound -> "Hello!"
}

@entry
def main = {
  use KeyValue(get = { _ -> #some("Ada") }, set = { _, _ -> () }, delete = { _ -> () }, keys = { _ -> ["name"] })
  println(greeting())
}
"""
    runSource source |> assertRan "Hello, Ada!\n"
