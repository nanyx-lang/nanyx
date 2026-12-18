---
title: time
description: Time and Instant, and where to import them from
order: 5.65
---

`nanyx/time` is the public module of `Time`, a length of time measured in its units, and `Instant`, a point in time.
The [prelude](./prelude) puts both in scope everywhere, so a program needs no import to use them; this is the module
they are imported from by name, as a library that selects them does:

```nanyx
import nanyx/time as (Time, Instant)

def timeout: Time(int) = 1500ms

println(timeout)
println(Instant.epoch)
```

It re-exports them from the prelude's files that define them:

| Name | What it is | Reference |
| --- | --- | --- |
| `Time` | a length of time, in `ns`, `us`, `ms`, `s`, `min`, `hr` and `d` | [time](./prelude-time) |
| `Instant` | a point in time, in ISO 8601 | [instant](./prelude-instant) |
