---
title: key
description: The keys of a keyboard, as a key handler is given them
order: 15.98
---

A `Key` is what a key handler of [attribute](./attribute), `onKeyDown` or `onKeyUp`, in the package `nanyx.html`, is
given: a character, a key with a name of its own, such as an arrow, or another, by the name the browser gives it.

```nanyx fragment
div([onKeyDown({ key -> #pressed(key) })], [text("Press a key")])
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The keys of a keyboard, as a key handler of `nanyx.html/attribute` is given them.

A [`Key`](#key) is a character, as `#character("a")`, a key with a name of its own, as `#arrowUp`,
or another, by the name the browser gives it, as `#other("Shift")`. [`Key.fromName`](#keyfromname) reads the
name the browser gives a key, its `KeyboardEvent.key`.

## `Key`

```nanyx fragment
type Key = #character(string) | #space | #enter | #escape | #tab | #backspace | #delete | #arrowUp | #arrowDown | #arrowLeft | #arrowRight | #other(string)
```

A key: one that types a character, with the character, as the shift key leaves it, so `"a"` or
`"A"`; the space bar, enter, escape, tab, backspace, delete and the four arrows; or another, with
the name the browser gives it, such as `"Shift"`, `"F5"` or `"PageDown"`.

## `Key.fromName`

```nanyx fragment
def Key.fromName: string -> Key
```

The key the browser names `name`, its `KeyboardEvent.key`: `Key.fromName("ArrowUp")` is
`#arrowUp`, `Key.fromName(" ")` is `#space`, `Key.fromName("q")` is `#character("q")` and
`Key.fromName("Shift")` is `#other("Shift")`. A name of one character, one Unicode scalar value,
is a character's key.

<!-- End of the generated reference. -->
