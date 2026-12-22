---
title: memorycache
description: A cache of strings by key, each kept for a time in the host's memory, which a server's requests share
order: 12.75
---

A function that keeps something for a while, so as not to ask for it or work it out again, requires `MemoryCache`. The
console and HTTP hosts provide it, and their preludes bring `MemoryCache` into every module of a program. Under the HTTP
host, one request finds there what an earlier one kept, such as a token another server gave
([Caching between requests](../standard-tools/hosts#caching-between-requests)).

`memorycache.get(key)` gives `#some(value)`, or `#notFound` when nothing is kept under the key or its time has passed;
`memorycache.set(key, value, time)` keeps a value for a time; and `memorycache.delete(key)` removes one. A cache may
forget a value sooner, so a program must be able to have it again. `memorycache.fresh` runs a function under a cache of
its own, which a test uses with a `Clock` of its own:

```nanyx
import nanyx/memorycache as memorycache

def exchangeRate: [Console, MemoryCache] string -> string = { currency ->
  match memorycache.get("rate/{currency}")
    | #some(rate) -> rate
    | #notFound ->
      println("Asking the bank for {currency}")
      def rate = "1.17"
      memorycache.set("rate/{currency}", rate, 10min)
      rate
}

@entry
def main = {
  memory {
    mut time = 0s
    use Clock(now = { _ -> Instant.epoch }, ticks = { _ -> time }, sleep = { _ -> () })

    memorycache.fresh {
      println(exchangeRate("EUR"))
      println(exchangeRate("EUR"))
      time := 10min
      println(exchangeRate("EUR"))
    }
  }
}
```

```text
Asking the bank for EUR
1.17
1.17
Asking the bank for EUR
1.17
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

A cache in the host's memory: a function that keeps something for a while, so as not to ask for
it or work it out again, requires [`MemoryCache`](#memorycache), and calls [`get`](#get), [`set`](#set) and [`delete`](#delete). It
suits what can always be had again, such as a token a server gives for an hour or the result of
a slow query.

A host provides `MemoryCache` to the program's entry point, as it provides `Clock`. The HTTP host
under `nanyx run` shares one between the requests it answers, though each has an instance of its
own, until the server stops or the program is reloaded; the console host's lasts as long as the
run. A cache may forget anything at any time, to make room, and a host's component root keeps
nothing, so a program reads what it finds and is ready to find nothing. What must be kept is
`KeyValue`'s, in `nanyx/keyvalue`.

A test runs a function under a cache of its own with [`fresh`](#fresh).

## `MemoryCache`

```nanyx fragment
context MemoryCache = (
  cachedValue: string -> #some(string) | #notFound
  cacheValue: string, string, Time(int) -> ()
  uncacheValue: string -> ()
)
```

A cache of `string` values by `string` keys, each kept for a time. A host supplies one, and
[`fresh`](#fresh) makes one for a test. [`get`](#get), [`set`](#set) and [`delete`](#delete) are how to call it.

- `cachedValue`: The value kept under a key, or `#notFound` when there is none, or its time has passed.
- `cacheValue`: Keeps a value, given second, under the key given first, for a time, in place of what was kept
  there.
- `uncacheValue`: Removes what is kept under a key, if anything is.

## `get`

```nanyx fragment
def get: [MemoryCache] string -> #some(string) | #notFound
```

The value kept under `key`, or `#notFound` when there is none, its time has passed, or the cache
has forgotten it.

## `set`

```nanyx fragment
def set: [MemoryCache] string, string, Time(int) -> ()
```

Keeps `value` under `key` for `time`, in place of what was kept there:
`memorycache.set("token", token, 55min)`. With no time, or less, nothing is kept under it.

Every part of the program shares the cache, so begin a key with what it is for, and put in it
everything the value depends on, such as the user a token was given to.

## `delete`

```nanyx fragment
def delete: [MemoryCache] string -> ()
```

Removes what is kept under `key`, if anything is.

## `fresh`

```nanyx fragment
def fresh: [c, Clock] ([c, MemoryCache] () -> a) -> a
```

Runs `body` under a `MemoryCache` that starts empty, tells the time by the `Clock`'s `ticks`, and
is forgotten when `body` returns: a test gives the code it tests a cache with no host, and with a
`Clock` of its own decides when what is kept there expires.

<!-- End of the generated reference. -->
