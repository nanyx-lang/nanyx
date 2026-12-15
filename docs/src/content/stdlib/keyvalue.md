---
title: keyvalue
description: A store of strings by key, from the KeyValue context a host provides, in which a request handler keeps state between requests
order: 12.7
---

A function that keeps something beyond the run it is in requires `KeyValue`, a store of `string` values by `string`
keys. The HTTP host provides one, and its prelude brings `KeyValue` into every module of a program it serves: a request
handler keeps there what a later request reads, since each request is answered by a fresh instance of the program
([Keeping state between requests](../standard-tools/hosts#keeping-state-between-requests)).

`get(key)` gives `#some(value)`, or `#notFound` when nothing is kept under the key; `set(key, value)` keeps a value in
place of what was there; `delete(key)` removes one; and `keys()` lists the keys, in order. `keyvalue.inMemory` runs a
function under a store kept in memory, starting from the entries it is given, so a test needs no host and no file:

```nanyx
import nanyx/keyvalue as keyvalue & (KeyValue)

def rename: [KeyValue] string, string -> () = { from, to ->
  match get(from)
    | #some(value) ->
      set(to, value)
      delete(from)
    | #notFound -> ()
}

@entry
def main = {
  keyvalue.inMemory(
    [("draft", "Hello"), ("other", "x")]
    { _ ->
      rename("draft", "final")
      println(keys())
      println(get("final"))
    }
  )
}
```

```text
[final, other]
#some(Hello)
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

A key-value store: a function that keeps something beyond the run it is in, such as a request
handler that keeps state from one request to the next, requires [`KeyValue`](#keyvalue), and calls its
members.

A host provides `KeyValue` to the program's entry point, as it provides `Clock`: the HTTP host
keeps what is set in a file in the project's `.nanyx` under `nanyx run`. [`inMemory`](#inmemory) runs a
function under a `KeyValue` that keeps its entries in memory, for a test; a `use` of
`KeyValue(get = ..., set = ..., delete = ..., keys = ...)` makes any other.

The HTTP host's prelude makes `get`, `set`, `delete` and `keys` names every module of a program
sees; elsewhere, import it with `import nanyx/keyvalue as keyvalue & (KeyValue)` to call them, and
`keyvalue.inMemory`.

## `KeyValue`

```nanyx fragment
context KeyValue = (
  get: string -> #some(string) | #notFound
  set: string, string -> ()
  delete: string -> ()
  keys: () -> list(string)
)
```

A store of `string` values by `string` keys. A host supplies one, and [`inMemory`](#inmemory) makes one
for a test.

- `get`: The value kept under `key`, or `#notFound` when there is none.
- `set`: Keeps `value` under `key`, in place of what was kept there.
- `delete`: Removes what is kept under `key`, if anything is.
- `keys`: The keys something is kept under, in order.

## `inMemory`

```nanyx fragment
def inMemory: [c] list((string, string)), ([c, KeyValue] () -> a) -> a
```

Runs `body` under a `KeyValue` that keeps its entries in memory, starting from `entries`, and
forgets them when `body` returns: a test gives the code it tests a store with no host and no file.

<!-- End of the generated reference. -->
