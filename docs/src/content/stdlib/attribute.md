---
title: attribute
description: The properties, styles, handlers and keys of an HTML element
order: 15.97
---

An `Attribute(a)` is given to an element of [html](./html), in the package `nanyx.html`: a property, a flag, a style, a
handler whose message is of type `a`, or a key.

```nanyx fragment
input([inputType("checkbox"), checked(done), onClick(#toggled)])
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The attributes of an HTML element: its properties, its styles, its event handlers and its key.

An [`Attribute`](#attribute) is one of them. A property is a name and a value, as `class` and `"done"`, and
a flag is a property that is there or not, as `disabled`. A style is one CSS declaration, and
an element's styles are written together in its `style`. A handler gives a message when its
event fires: `onClick(#increment)`, or, for a key pressed, the message it makes from the
keyboard's `Key`: `onKeyDown({ key -> #pressed(key) })`. A key attribute names a child among
its siblings, so that the browser host keeps its element across renders. Attributes are given
to an element of `nanyx.html/html`.

## `Attribute`

```nanyx fragment
type Attribute(a) = #property(string, string) | #flag(string, bool) | #style(string, string) | #onClick(a) | #onPointerDown(a) | #onPointerUp(a) | #onInput(string -> a) | #onKeyDown(Key -> a) | #onKeyUp(Key -> a) | #key(string)
```

An attribute of an element whose handlers give messages of type `a`: a property, with its name
and value; a flag, with its name and whether it is there; a style, with its CSS property and
value; a handler for clicks, or for a pointer pressed or let go, with the message it gives; a
handler for input, with the function that makes its message from the input's text; a handler
for a key pressed or let go, with the function that makes its message from the key; or a key,
which names the element.

## `property`

```nanyx fragment
def property: string, string -> Attribute(a)
```

The property `name` with the value `value`: `property("lang", "en")`. `Html.toString` writes it
as `name="value"`, with the value escaped.

## `flag`

```nanyx fragment
def flag: string, bool -> Attribute(a)
```

The flag `name`, there if `on` is true: `flag("disabled", true)`. A flag is a property whose
being there is what it says. `Html.toString` writes it as its bare name, as `<input disabled>`,
if it is there, and leaves it out if it isn't.

## `style`

```nanyx fragment
def style: string, string -> Attribute(a)
```

The CSS declaration of `name` as `value`: `style("color", "red")`. An element's styles are
written in one `style` property, in the order they are given, as `style="color: red; margin: 0"`.

## `class`

```nanyx fragment
def class: string -> Attribute(a)
```

The element's classes, separated by spaces: `class("todo done")`.

## `id`

```nanyx fragment
def id: string -> Attribute(a)
```

The element's `id`.

## `value`

```nanyx fragment
def value: string -> Attribute(a)
```

The value of an input.

## `placeholder`

```nanyx fragment
def placeholder: string -> Attribute(a)
```

The text an empty input shows.

## `inputType`

```nanyx fragment
def inputType: string -> Attribute(a)
```

The kind of an input, its `type`: `inputType("checkbox")`.

## `name`

```nanyx fragment
def name: string -> Attribute(a)
```

The name of an input, as a form sends it.

## `href`

```nanyx fragment
def href: string -> Attribute(a)
```

Where a link goes.

## `src`

```nanyx fragment
def src: string -> Attribute(a)
```

Where an image is loaded from.

## `alt`

```nanyx fragment
def alt: string -> Attribute(a)
```

The text that stands for an image.

## `title`

```nanyx fragment
def title: string -> Attribute(a)
```

The text shown when the pointer rests on the element.

## `checked`

```nanyx fragment
def checked: bool -> Attribute(a)
```

The flag `checked`, there if `on` is true.

## `disabled`

```nanyx fragment
def disabled: bool -> Attribute(a)
```

The flag `disabled`, there if `on` is true.

## `onClick`

```nanyx fragment
def onClick: a -> Attribute(a)
```

A handler that gives `message` when the element is clicked.

## `onPointerDown`

```nanyx fragment
def onPointerDown: a -> Attribute(a)
```

A handler that gives `message` when a pointer, a finger, a pen or a mouse button, is pressed
on the element, and goes on being held: `onPointerDown(#walk(#forward))`. With
[`onPointerUp`](#onpointerup), it makes a button that does something for as long as it is held, as a game's
on-screen pad does. In the browser host, a touch on an element with a pointer handler doesn't
scroll or zoom the page, nor open its menu when held.

## `onPointerUp`

```nanyx fragment
def onPointerUp: a -> Attribute(a)
```

A handler that gives `message` when a pointer pressed on the element lets go: when it is
lifted, when the browser cancels it, as it may for a touch it takes for a gesture, or when it
leaves the element, so a finger dragged off a button lets it go: `onPointerUp(#stop)`. It is
heard only for a pointer that was pressed on the element.

## `onInput`

```nanyx fragment
def onInput: (string -> a) -> Attribute(a)
```

A handler that gives the message `toMessage` makes from the element's text each time it is
changed by input: `onInput({ text -> #renamed(text) })`.

## `onKeyDown`

```nanyx fragment
def onKeyDown: (Key -> a) -> Attribute(a)
```

A handler that gives the message `toMessage` makes from the key pressed, while the element, or
an element in it, has the focus: `onKeyDown({ key -> #pressed(key) })`. Held down, a key is
pressed again each time it repeats. In the browser host, a key handler on the view's outermost
element also hears the keys pressed while nothing in the app has the focus, as in a game; and
the page doesn't scroll for the space bar, the arrows, Page Up, Page Down, Home or End that a
key handler hears, unless the focus is on a field, a button or a link, which uses them, or
Ctrl, Alt or Meta is held.

## `onKeyUp`

```nanyx fragment
def onKeyUp: (Key -> a) -> Attribute(a)
```

A handler that gives the message `toMessage` makes from the key let go, heard as
[`onKeyDown`](#onkeydown) hears a key pressed: `onKeyUp({ key -> #released(key) })`.

## `key`

```nanyx fragment
def key: string -> Attribute(a)
```

The key `name`, which names the element among its siblings, so that the browser host keeps it
across renders, moving it where the siblings are reordered. `Html.toString` leaves it out.

## `Attribute.map`

```nanyx fragment
def Attribute.map: Attribute(a), (a -> b) -> Attribute(b)
```

`attribute` with each message it gives turned by `f`.

<!-- End of the generated reference. -->
