---
title: "Browser host"
description: "What the browser host, which runs an Elm-style app in a web page, still lacks, and the open questions"
order: 3
---

The browser host, `nanyx.browser.host`, is built: a program's entry is a record of `init`, `update` and `view`, drawn
with [`nanyx.html`](../stdlib/html), `update` does effects through contexts and starts what it shouldn't wait for with
`later`, whose result comes back to it as a message, `nanyx build` writes the module and the page that runs it in a
web worker with the package's `static/` files beside it, titled and styled as the `title` and `stylesheets` settings say,
`nanyx run` serves the page and reloads it after a change, or restyles it after a change to a stylesheet, and
`nanyx new --host nanyx.browser.host` starts
one. How to use it is in [The browser host](../standard-tools/hosts#the-browser-host), and how it works in
[Hosts](../deep-dives/hosts#how-its-built) in the Deep dives section. This page keeps what it still lacks.

# Plan

1. **Nim**, [`examples/nim.page`](https://github.com/nanyx-lang/nanyx/tree/main/examples/nim.page), the [Nim demo](./nim-demo)'s
   page: each player's strategy, Perfect, Random, Cheating or Human, is a context the game is played in, a human's
   click among them, and a computer player moves after a pause, `later({ sleep(700ms); #computerMoves(round, moves) })`.
   It is built, and served at `/demos/nim` from the first release that has it ([Demos](../deep-dives/demos)).
2. **Lost Ping**, [`examples/lostping`](https://github.com/nanyx-lang/nanyx/tree/main/examples/lostping), the second
   demo: an endless runner, the robot Ping jumping cables and ducking packets in a server room, played with keys or a
   tap, on a tick each frame that `later` sends, with the tests of its rules in `nanyx test`. It is built, and the docs
   site serves it at `/demos/lost-ping` from the first release that has it, which [Demos](/demos) then lists.
3. **Stowage**, [`examples/stowage`](https://github.com/nanyx-lang/nanyx/tree/main/examples/stowage), the third demo:
   a falling-crate puzzle, loads of crates lowered into a ship's hold and each full row shipped out, played with keys
   or pads on a phone. Its loop ticks only when the load is due to fall,
   `later({ sleep(Game.untilFall(game)); #tick(run) })`, so the page draws a view only for a fall or a key. It is built,
   and `/demos/stowage` serves it from the first release that has it.
4. **Glowworm**, [`examples/glowworm`](https://github.com/nanyx-lang/nanyx/tree/main/examples/glowworm), the fourth: a
   worm crawling a grid in a cave, eating fireflies, steered with keys or a pad of buttons, on a tick only when it is
   next due to crawl. It is built, and served at `/demos/glowworm` from the first release that has it.
5. **Overdue**, [`examples/overdue`](https://github.com/nanyx-lang/nanyx/tree/main/examples/overdue), the fifth: a
   first-person walk through a library at closing time, drawn in 3D with CSS transforms, finding stray books before the
   doors lock. Its shelves, its books and its pad are lazy parts of the view, so a frame writes only the camera, the
   clock and the lights, about 500 bytes, and on a phone its pad is held with `onPointerDown` and `onPointerUp`. It is
   built, and served at `/demos/overdue` from the first release that has it.
6. **Thaw**, [`examples/thaw`](https://github.com/nanyx-lang/nanyx/tree/main/examples/thaw), the sixth: a block
   breaker, an ember bounced off a brazier to melt a wall of ice, through four walls. The brazier slides for as long as
   a key or a pad button is held, on a tick each frame, and the ember moves in slices of at most 4ms, so that it can't
   pass through a block between two. The wall is a lazy part of the view, keyed by the score, which changes exactly
   when a block is hit. It is built, and served at `/demos/thaw` from the first release that has it.
7. **Unfold**, [`examples/unfold`](https://github.com/nanyx-lang/nanyx/tree/main/examples/unfold), the seventh and the
   first that isn't a game: a JSON playground on [`nanyx.json`](../stdlib/json), a package from the index. The text in
   a `textarea` is read with `json.parse` at each input, and a mistake is shown on its line, with a caret under its
   column. The document is a tree whose arrays and objects fold, a lazy part of the view keyed by a count of the changes
   to the document and to what is folded, or formatted text, and its Query tab runs a small part of jq's language,
   `.books[] | select(.year > 1900) | .title`, read and run in `query.nyx` and tested with `nanyx test`. An input's text
   reaches the program cut to 64 KB ([#4115](https://github.com/nanyx-lang/nanyx/issues/4115)). It is built, and served
   at `/demos/unfold` from the first release that has it.
8. **Reckon**, [`examples/reckon`](https://github.com/nanyx-lang/nanyx/tree/main/examples/reckon), the eighth: a
   spreadsheet whose cells know their units, so `5 km / 25 min` is a speed and `5 km + 25 min` an error. A formula is
   read once, when it is typed, by a recursive-descent parser; the sheet keeps the cells that read each cell, and a
   change works out again only the cells it reaches, in an order where each comes after the cells it reads, by Kahn's
   algorithm, and marks those that can't be put in order as in a cycle. Every change can be undone and redone. Each row
   is a lazy part of the view. While a formula is typed in the formula bar, the view leaves the field's value to it,
   since a key handler's view setting the value races what is typed
   ([#4120](https://github.com/nanyx-lang/nanyx/issues/4120)). It is built, and served at `/demos/reckon` from the first
   release that has it.
9. **A `browser` template**, when `nanyx new` has [templates](./templates): what `--host nanyx.browser.host` makes
   today, a counter, is the start of one.

Keeping the model across a change to the code is [Hot reloading](./hot-reloading)'s, and going back through an app's
messages and models is [Time-travel debugging](./time-travel-debugging)'s.

# Open questions

- **Work at the start.** `init` is a value, so an app that loads something when it starts has nothing to call `later`
  from: it needs a first message, which the host doesn't give. An `init` that may be a function under `Later`, or a
  message the host gives `update` before the first event, would do. The Nim demo starts with a human to move first for
  this reason: with a computer player first, nothing would start their move.
- **Storage that outlives the page.** The host keeps nothing between visits: a game's record, such as the games played
  and the streak of [Tumbler](https://github.com/nanyx-lang/nanyx/tree/main/examples/tumbler)'s client, lasts only as
  long as the page. The host could provide [`KeyValue`](../stdlib/keyvalue), as the HTTP host does under `nanyx run`,
  kept in the page's `localStorage`: the worker can't reach `localStorage` itself, so the runner would answer its
  calls, as it does `fetch`'s, and a test gives it `keyvalue.inMemory`
  ([#3861](https://github.com/nanyx-lang/nanyx/issues/3861)).
- **What a request can carry.** A response's body is read as text, and its headers are those `fetch` lets a page see,
  which a server of another origin limits with CORS. A body that isn't text needs `nanyx.http` to have one.
- **`Log`.** The plan had the host provide a `Log` that writes to the browser's console, but the standard library has
  no `Log` context yet. Until it has one, `dbg` is the way to the console.
- **More events.** Clicks, pointers pressed and let go, input and keys have handlers. Others, such as a form's submit
  (which wants its default prevented) and focus, need `nanyx.html` attributes and the runner to listen for them; an
  event whose data isn't text needs more than `eventTextLength` and `takeEventText` to pass it. A key handler is
  given the key alone: the modifiers held with it (Shift is in the character), and whether it repeats, aren't passed
  yet. Which keys keep their default is the page's rule, by the key and the focus, since the handler runs too late to
  say; an app that wants a key's default kept, or prevented, has no say yet.
- **A pointer that moves.** `onPointerDown` and `onPointerUp` say a pointer was pressed and let go, not where it is: a
  first-person game's mouse-look wants the pointer locked to the page (`requestPointerLock`) and each move's
  `movementX` and `movementY` given to `update`, and a drag wants each move's position. Both need an event that carries
  numbers, which the host passes as text today, and a way to ask for the lock, which only a click may do.
- **A tick each frame.** A game's tick is `later({ sleep(16ms); #tick })`, which isn't the page's animation frame.
  Measured with Lost Ping in headless Chromium, about 1.2 KB of view a frame, the ticks of a deployed page come 16.6 ms
  apart at the median and 20 ms at the 99th percentile, and in development, where the timeline keeps each step, 29 ms
  at the 99th; the page patches a view in 0.1 ms. So a game moves by the time since its last tick, read from `ticks()`,
  not by the tick. A game whose world moves in steps needn't tick each frame: Stowage sleeps until its load's next fall,
  so it draws a view for each key and each fall, about eight a second played by a bot pressing seven keys a second and
  little more than one a second left alone, of about 4 KB each, patched in 0.4 ms on average. Glowworm, which sleeps
  until its worm is next due to crawl, 70ms to 150ms, crawls within 1 ms of when it is due nine times in ten,
  deployed, and 13 ms late at the 99th percentile, which the next crawl makes up. A tick on
  `requestAnimationFrame` from the host would line its frames up with the screen's, if that's ever seen to judder.
- **A page that's hidden.** The worker's timers aren't the page's, so a game keeps ticking in a tab that's hidden. A
  `visibilitychange` message, as a key's, would let it pause itself.
- **Drawing large views.** A part marked `lazy` is drawn again only when its key changes ([Large
  views](../standard-tools/hosts#large-views)); the rest of a view is written whole as JSON and patched whole into the page.
  Later steps: `lazyOn(value, render)`, which compares a value with `Eq` rather than a key the app writes, once a value's
  type can be hidden in the view ([Existential types](./existential-types)) or the host can compare values by their type
  descriptions; and a diff the host works out itself and sends as patches, or a binary encoding, once they are measured to
  matter. An input's text over 64 KiB is cut short.
- **A page that isn't cross-origin isolated.** Without `SharedArrayBuffer` the worker can't block, and the page says so
  in place of the app. WebAssembly's JavaScript Promise Integration would let the host's wait suspend the module
  instead, on the page itself with no worker, where a browser supports it.
- **Typed styles.** A view styles an element with `class(...)` and stylesheets, or `style(name, value)`, whose names and
  values are strings. Typed style properties, `color(red)` or a record of them, could check them, at the cost of
  writing CSS's properties out in `nanyx.html`. Measured lengths, `2rem`, would want [units](../language-guide/units-of-measure).
- **A template's stylesheet.** `nanyx new --host nanyx.browser.host` makes an unstyled counter; the template could give it
  a `static/` stylesheet as `examples/counter` has.
- **Several entry points.** [Entry points](./entry-points) proposes that an app mark its parts with `@model`, `@update`
  and `@view`, in place of the `@entry` record ([#4340](https://github.com/nanyx-lang/nanyx/issues/4340)). A host can
  [name those attributes](../standard-tools/hosts#naming-its-entry-points) already.
