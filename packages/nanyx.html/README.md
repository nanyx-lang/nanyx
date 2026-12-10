# nanyx.html

HTML views as values for [Nanyx](https://github.com/nanyx-lang/nanyx): a view is a tree of elements and text, whose
event handlers give messages, which the browser host draws and any program can write out as HTML text.

| Module | What it has |
| --- | --- |
| `nanyx.html/html` | `Html`, `text`, `element`, `lazy`, the common elements (`div`, `button`, `input`, `ul`, `li`, ...), each of which takes a block of its children, `children`, `Html.map` and `Html.toString`. |
| `nanyx.html/attribute` | `Attribute`: properties (`class`, `id`, `value`, `href`, ...), flags, styles, `onClick`, `onPointerDown`, `onPointerUp`, `onInput`, `onKeyDown`, `onKeyUp` and `key`. |
| `nanyx.html/key` | `Key`, the key a key handler is given, and `Key.fromName`. |

The compiler ships this package, at its own version. It needs no context and no host.

## Install

```bash
nanyx install nanyx.html
```

A script names it in an `::install nanyx.html` line.

## Use

```nanyx
import (
  nanyx.html/attribute
  nanyx.html/html
)

type Msg = #increment | #decrement

def view: int -> Html(Msg) = { count ->
  div([class("counter")]) {
    button([onClick(#decrement)]) { text("-") }
    text("{count}")
    button([onClick(#increment)]) { text("+") }
  }
}

println(Html.toString(view(3)))
```

## Documentation

[html](https://nanyx.dev/docs/stdlib/html) and [attribute](https://nanyx.dev/docs/stdlib/attribute) in the standard
library reference.
