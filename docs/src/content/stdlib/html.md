---
title: html
description: HTML views as values
order: 15.96
---

`Html(a)` is a view whose handlers give messages of type `a`, in the package `nanyx.html`, which the compiler ships;
its attributes are on [attribute](./attribute). A view is built with the element functions and drawn by the browser
host, or written out as HTML text with `Html.toString`, as an HTTP handler can:

```nanyx fragment
def item: string -> Html(a) = { name ->
  li([class("todo")], [text(name)])
}

Html.toString(ul([], [item("Milk & eggs")]))
-- <ul><li class="todo">Milk &amp; eggs</li></ul>
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

HTML views as values, for the browser host to draw and for any program to write out as text.

An [`Html`](#html) is a text node or an element, made with [`text`](#text), with a function for a common
element, or with [`element`](#element) for any other. A common element takes its attributes, which come
from `nanyx.html/attribute`, and then a block of its children: each statement of the block is a
child, in loops and branches too, as `div([class("todo")]) { text("Milk") }`. [`children`](#children) adds
a list of children already made. [`lazy`](#lazy) marks a part the browser host draws again only when its
key changes. [`Html.map`](#htmlmap) turns a part's messages into its parent's, and [`Html.toString`](#htmltostring) writes
a view as HTML.

```nanyx test
import nanyx.html/attribute

def offline = true

def banner: Html(()) = div([class("banner")]) {
  h1([]) { text("No connection") }
  if offline then p([class("hint")]) { text("Check the cable") }
}

assert(
  Html.toString(banner) ==
    "<div class=\"banner\"><h1>No connection</h1><p class=\"hint\">Check the cable</p></div>"
)
```

## `Html`

```nanyx fragment
type Html(a) = #text(string) | #element(string, list(Attribute($0)), list(self($0))) | #lazy(string, (() -> self($0)))
```

A view whose handlers give messages of type `a`: a text node, with its text; an element, with
its tag, its attributes and its children; or a lazy part, with its key and the function that
makes it (see [`lazy`](#lazy)).

## `text`

```nanyx fragment
def text: string -> Html(a)
```

The text node `content`. `Html.toString` escapes it.

## `element`

```nanyx fragment
def element: string, list(Attribute(a)), list(Html(a)) -> Html(a)
```

The element `tag`, with `attributes` and the list `children`: `element("article", [],
[text("...")])`, for an element that has no function of its own, which takes its children as a
list rather than a block. A void element, such as `br`, has no children
and no end tag, so `Html.toString` leaves out any it is given.

## `lazy`

```nanyx fragment
def lazy: (key: string, render: (() -> Html(a))) -> Html(a)
```

The part `render` makes, which the browser host draws again only when `key` changes: while a
view's `key` is the one the page last drew it with, the host doesn't call `render`, writes no
more than a marker for the part, and the page leaves it as it is, so a large part that seldom
changes costs almost nothing a frame. Its handlers go on working.

The key is the promise that the part is the same: it must name everything `render` reads, so
that what it draws changes only when the key does. A level's walls, made from the level, are
`lazy(key = "walls-{level.id}", render = { walls(level) })`; a key that leaves out something
`render` reads draws the part as it was. A key also names the part among the view's lazy parts,
so two in one view need two keys. `render` reads no context, not the clock nor random numbers,
so that it makes the same part each time it is called. In development the host checks now and then that a part it
didn't draw again would have drawn the same, and says on the page's console when it wouldn't.

[`Html.toString`](#htmltostring) writes the part as `render` makes it, and a program other than the browser
host sees it as any view.

## `children`

```nanyx fragment
def children: [Emit(Html(a))] list(Html(a)) -> ()
```

Each of `kids`, a list of children already made, as a child of the element whose block this
is: `ul([]) { children(items \map(row)) }`. A `for` loop in the block does the same, one child
at a time.

```nanyx test
def names: list(Html(())) = [text("Ann"), text("Bo")]

assert(Html.toString(ol([]) { children(names) }) == "<ol>AnnBo</ol>")
```

## `div`

```nanyx fragment
def div: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `div`: a block that groups its children, which its block gives, one a statement.

## `span`

```nanyx fragment
def span: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `span`: an inline element that groups its children.

## `p`

```nanyx fragment
def p: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A paragraph, `p`.

## `h1`

```nanyx fragment
def h1: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A heading of the first level, `h1`.

## `h2`

```nanyx fragment
def h2: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A heading of the second level, `h2`.

## `h3`

```nanyx fragment
def h3: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A heading of the third level, `h3`.

## `a`

```nanyx fragment
def a: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A link, `a`, which goes where its `href` says.

## `button`

```nanyx fragment
def button: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `button`.

## `form`

```nanyx fragment
def form: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `form`.

## `label`

```nanyx fragment
def label: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `label` for an input.

## `ul`

```nanyx fragment
def ul: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A list whose items are not numbered, `ul`. Its items are usually made in a loop in its block:

```nanyx test
def groceries: Html(()) = ul([]) {
  for ["Milk", "Eggs"] | item -> li([]) { text(item) }
}

assert(Html.toString(groceries) == "<ul><li>Milk</li><li>Eggs</li></ul>")
```

## `ol`

```nanyx fragment
def ol: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A list whose items are numbered, `ol`.

## `li`

```nanyx fragment
def li: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

An item of a list, `li`.

## `section`

```nanyx fragment
def section: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `section` of a page.

## `header`

```nanyx fragment
def header: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `header`, of a page or a section.

## `footer`

```nanyx fragment
def footer: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A `footer`, of a page or a section.

## `nav`

```nanyx fragment
def nav: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A block of links that find the way around, `nav`.

## `strong`

```nanyx fragment
def strong: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

Text that is important, `strong`.

## `em`

```nanyx fragment
def em: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

Text that is stressed, `em`.

## `code`

```nanyx fragment
def code: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

A piece of `code`.

## `pre`

```nanyx fragment
def pre: [c] list(Attribute(a)), ([c, Emit(Html(a))] () -> ()) -> Html(a)
```

Text whose spaces and line breaks are kept, `pre`.

## `input`

```nanyx fragment
def input: list(Attribute(a)) -> Html(a)
```

An `input`, which has no children.

## `img`

```nanyx fragment
def img: list(Attribute(a)) -> Html(a)
```

An image, `img`, which has no children.

## `br`

```nanyx fragment
def br: list(Attribute(a)) -> Html(a)
```

A line break, `br`.

## `hr`

```nanyx fragment
def hr: list(Attribute(a)) -> Html(a)
```

A thematic break between paragraphs, `hr`.

## `Html.map`

```nanyx fragment
def Html.map: Html(a), (a -> b) -> Html(b)
```

`html` with each message its handlers give turned by `f`, so that a part's view, as
`Html(TodoMsg)`, can be a child of its parent's, as `Html(Msg)`:
`Html.map(todo.view(item), { msg -> #todo(item.id, msg) })`. A [`lazy`](#lazy) part keeps its key, so
that key must name what `f` depends on too.

## `Html.toString`

```nanyx fragment
def Html.toString: Html(a) -> string
```

`html` written as HTML: `<li class="done">Milk &amp; eggs</li>`. Its text is escaped, `&`, `<`
and `>` as character references, and a property's value too, with `"` as well. A flag that is
there is written as its bare name, as `disabled`, and one that isn't is left out. Its styles
are written together in one `style` property, after its other properties, in the order they
were given. A void element, such as `input`, `br` or `img`, is written with no end tag and no
children. A [`lazy`](#lazy) part is written as `render` makes it. Handlers and keys are left out, so
that an HTTP handler can write the views the browser host draws.

<!-- End of the generated reference. -->
