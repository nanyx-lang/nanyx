---
title: "Demos"
description: "How the docs site builds and serves its demos, programs for the browser host, and how the Nim demo is written"
order: 10.5
---

A demo is a program for the [browser host](../advanced/hosts#the-browser-host) that the docs site serves as a page of its
own under `/demos`, built with the site. There is one so far, [Nim](/demos/nim). What is still planned for it is on
[Nim demo](../work-in-progress/nim-demo) in Work in progress.

# Where a demo lives

Each demo is a package in `docs/demos/`, with its manifest, its sources and its `static/` files, as `nanyx new --host
nanyx.browser.host` lays one out, so `nanyx run` in its directory serves it on its own, and reloads it as you change it.
A demo is a program written for its page, apart from the examples in `examples/`: `examples/Nim.nyx` is the console
version of the same game, and the two don't share a module.

Its lockfile isn't kept (`docs/.gitignore`). A demo depends only on packages the compiler ships, and the site builds it
with a compiler release while the tests build it with the compiler of the commit, whose copies of those packages differ.

# How the site builds them

Vercel, which builds the site, has no .NET SDK, so the site can't build the compiler; it takes one from a release, as
the [playground](./playground) does. `docs/site/demos.mjs` fetches the command-line `nanyx` of the release the playground
runs, `playgroundRelease` in `docs/site/playground-compiler.mjs`, for the platform it builds on, and keeps it in
`node_modules/.cache` from one build to the next. It runs `nanyx build` in each demo's directory, which writes the
module, the runner's scripts and the package's static files to `out/`, and copies those into `public/demos/<name>/`.
The site build runs it after it unpacks the playground's compiler (`astro.config.mjs`); for `npm run dev`, run
`node site/demos.mjs` first. `NANYX_CLI`, the path of a `nanyx` executable, builds them with that compiler instead, to
try a change to the compiler or a host before it is released.

So a demo can use only what the release the playground runs can compile. A demo that uses something newer waits for the
next release, and for `playgroundRelease` to move to it.

`RunExamplePackageTests.fs` builds each demo with the compiler of the commit, as it builds `examples/counter`, so a change
that breaks one fails a test before a release takes it to the site.

# How the site serves them

The page of a demo, `docs/src/pages/demos/<name>.astro`, stands in for the `index.html` the runner writes: it imports
`nanyx-page.js` from `/demos/<name>/` and starts it in a container of its own. The runner reads every file it needs
relative to its own script, so it runs from there as it does beside its own page, and it titles the page and links the
demo's stylesheets as the package's manifest says. The page has a bar of links back to the docs and to the demo's
source, and nothing else of the site's layout, so the demo's stylesheet styles the whole page.

The runner's worker waits for events with `Atomics.wait`, which needs the page to be cross-origin isolated, so
`docs/vercel.json` serves `/demos/` with `Cross-Origin-Opener-Policy: same-origin` and
`Cross-Origin-Embedder-Policy: require-corp`, as it serves the playground. The page loads nothing from another origin.
`docs/site/playground-test.mjs`, the headless test of the built site, serves it the same way, and plays a move of the
Nim demo.

# The Nim demo

Nim is played by two players, Alice and Bob, who take 1, 2 or 3 sticks from a heap in turn; whoever takes the last stick
wins. The demo's point is that a strategy is a [context](../advanced/contexts): the game's turn, `game.turn`, asks
`move(player, heap)` how many sticks to take, and doesn't know who answers.

- **`game.nyx`** has the rules and the strategies. `Move` is the context, `context Move = (move: (Player, int) -> int)`.
  `turn` plays one turn in whichever `Move` it is given, and, in a checked game, ends the game with `#cheated(player)`
  when the move isn't one the rules allow. `playOut` plays a game to its end. `perfect`, `randomly` and `cheating` are
  plain functions given to the game as `use Move(move = perfect) in turn(game)`.
- **`model.nyx`** has what the page keeps: the heap's size, who plays each side, whether moves are checked, the game,
  and the scores.
- **`main.nyx`** has `update`. The browser host owns the main loop, and a page can't wait in the middle of a call for a
  click, so the game is played one turn per message. A human's click is a `Move` too: `#take(sticks)` plays the turn in
  `use Move(move = { _, _ -> sticks })`. When it is a computer player's turn, `update` calls
  `later({ sleep(700ms); #computerMoves(round, moves) })`, and the message plays the turn in that player's strategy.
  The message carries the game's number and how many moves had been made, so one that arrives after a new game has
  begun, or after the player was switched to Human, is dropped. "Play 100 rounds" plays whole games at once with
  `playOut`, in a `Move` that asks each side's strategy in turn.
- **`view.nyx`** draws it with [`nanyx.html`](../stdlib/html): the strategy menus as rows of buttons, the heap as
  elements the stylesheet, `static/nim.css`, draws as matchsticks, and the scoreboard.

A game starts with Alice to move, and the model starts with Alice played by a human, since the browser host gives
`update` no message before the first event that it could start Alice's move from
([Browser host](../work-in-progress/browser-host#open-questions)). A new game with a computer playing Alice starts her
move at once, as `#newGame` is a message.
