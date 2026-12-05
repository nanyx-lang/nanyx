---
title: "Proposal: Nim demo"
description: "A playable game of Nim in the browser, to show contexts as swappable effects"
order: 3
---

This page proposes a small demo: the game of Nim, played in the browser, with each player's strategy chosen from a
menu. It shows what contexts are for better than any explanation does: the game's rules are written once, and a
strategy, including a human clicking buttons, is a context the game is run with. Its first version runs in the
[playground](../standard-tools/playground), and its full version needs the [browser host](../advanced/hosts#the-browser-host).

# Where it starts

`examples/Nim.nyx` has the game, after the Nim examples in Hillerström and Lindley's "Liberating effects with
rows and handlers" (TyDe 2016), reworked for Nanyx contexts:

- A strategy is a context, `context Move = (move: (Player, int) -> int)`: how many sticks a player takes from a heap.
  `game: [Move] int -> Player` plays a game from a heap of `n` and gives back the winner. It doesn't know who is
  playing.
- `perfect` and `cheating` are two strategies, plain functions of type `(Player, int) -> int`, given to the game as
  `use Move(move = perfect) in game(7)`.
- `checkedGame` wraps every move in a check, so an illegal move ends the game with `#cheated(player)`.
- `bobChooses` is a strategy that requires another context, `Choose`, so the same game runs once per choice.
- `gameTree` builds the tree of every possible game, as figure 1 of the paper shows it.
- A scoreboard plays a round for each of Bob's choices and counts wins. Bob flips a coin for each choice, with
  [`random.coinToss`](../stdlib/random).

It runs with `nanyx run examples/Nim.nyx`. Since [contexts are not types](../advanced/contexts#declaring-a-context),
a reusable strategy is a handler function, not a named instance of `Move`. It needs only `Console` and `Random`, both of
which the [playground host](../advanced/hosts#the-playground-host) provides.

# The demo

**In the playground** (a console program): the example as it is, `examples/Nim.nyx`, which is in the playground's
Examples menu under "Examples: Contexts and effects", as every program in the repository's `examples` directory is. You
edit a strategy, press Run and see who wins, the game tree and the scoreboard.

**In a page of its own** (a browser app): `nanyx.dev/demos/nim`. Decided: **demos live on the docs site under
`/demos`**, built with it, for now.

- A heap of sticks, and a menu for each player: Perfect, Random, Cheating or Human.
- A human player takes 1, 2 or 3 sticks with buttons; a computer player moves after a short pause, so you can follow
  it.
- A "Check moves" switch, which plays the game through `checkedGame`, so a cheating player is caught instead of
  winning.
- A scoreboard over many quick rounds between two computer players.
- The game tree for a small heap, drawn as the paper draws it.
- Beside it, the Nanyx source of the strategy being used, short enough to read, with a link that opens the whole
  program in the playground.

# What the page version needs

**The browser host**, which owns the main loop. A program for it is an `init`, `update` and `view`, as in Elm, not a
procedure that runs to the end ([Hosts](./hosts#a-browser-host)). That changes the shape of a game with a human in it:
`move: (Player, int) -> int` is a call that returns a number, and a page can't wait in the middle of a call for a
click. So the page version is a state machine:

- The model is the heap, whose turn it is, both players' strategies and the scores.
- `update` handles a click on a stick button as the human's move, and a timer message as a computer player's move. A
  computer move still comes from the same strategies, given to the game with `use Move(...)` inside `update`.
- The rules (whose turn is next, when the game ends, what counts as cheating) are written again in the page version, as
  they are in the console one.

Decided: **the console and page versions are two programs**, each written for its host, rather than one module of
rules that both import. The page version still shows that a strategy is a context: the same strategies are given to
the game with `use Move(...)`, only the loop around them differs.

**`Random` in a page.** The console and HTTP hosts provide [`Random`](../stdlib/random) from the operating system, and
the playground host from a seed the page gives it; the browser host provides it from `crypto.getRandomValues`.

**Views and a timer**: buttons, text and a few shapes for the sticks and the tree, from
[`nanyx.html`](../stdlib/html), and a computer player's pause, a task `later` starts
([Browser host](./browser-host#effects-in-update)).

# Plan

1. **The page version**, on the [browser host](./browser-host): the menus, human moves, the "Check moves" switch and
   the scoreboard ([#3685](https://github.com/nanyx-lang/nanyx/issues/3685)).
2. **The game tree view**, and the source pane with its playground link.

# Open questions

- **How it draws.** Plain DOM elements are enough for sticks and buttons. The game tree may want SVG, which
  `nanyx.html` has no elements for yet.
- **How `/demos` is built.** The docs site builds the demo's package with the compiler it already fetches for the
  playground, and serves the page with the cross-origin isolation headers the browser host needs, as it serves the
  playground's route. [Lost Ping](./browser-host#plan), a game, is the second demo to go there.
