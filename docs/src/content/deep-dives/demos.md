---
title: "Demos"
description: "How the site's demos, apps for the browser host, are written: the Nim demo's strategies as contexts"
order: 10.5
---

The site's [demos](/demos) are apps for the [browser host](../standard-tools/hosts#the-browser-host), each a package in the
repository's `examples` directory. How the site builds and serves them is under "The demos" on
[Playground](./playground); this page says how a demo is written. Lost Ping, Stowage, Glowworm, Overdue, Thaw, Unfold
and Reckon are described in the [browser host's plan](../work-in-progress/browser-host#plan); what is left of the Nim demo is on
[Nim demo](../work-in-progress/nim-demo).

# The Nim demo

[`examples/nim.page`](https://github.com/nanyx-lang/nanyx/tree/main/examples/nim.page), served at `/demos/nim`, is the
game of Nim: Alice and Bob take 1, 2 or 3 sticks from a heap in turn, and whoever takes the last stick wins. Its point
is that a strategy is a [context](../language-guide/contexts): a turn asks `move(player, heap)` how many sticks to take, and
doesn't know who answers. It is a program of its own, apart from the console version, `examples/Nim.nyx`; the two
don't share a module.

- **`game.nyx`** has the rules and the strategies. `Move` is the context,
  `context Move = (move: (Player, int) -> int)`. `turn` plays one turn in whichever `Move` it is given, and, in a checked
  game, ends the game with `#cheated(player)` when the move isn't one the rules allow. `playOut` plays a game to its end.
  `perfect`, `randomly` and `cheating` are plain functions, given to the game as `use Move(move = perfect) in turn(game)`.
- **`model.nyx`** has what the page keeps: the heap's size, who plays each side, whether moves are checked, the game,
  and the scores.
- **`main.nyx`** has `update`. The browser host owns the main loop, and a page can't wait in the middle of a call for a
  click, so the game is played one turn per message. A human's click is a `Move` too: `#take(sticks)` plays the turn in
  `use Move(move = { _, _ -> sticks })`. When it is a computer player's turn, `update` calls
  `later({ sleep(700ms); #computerMoves(round, moves) })`, and that message plays the turn in the player's strategy. The
  message carries the game's number and how many moves had been made, so one that arrives after a new game has begun is
  dropped, and one for a player switched to Human in the meantime moves nothing. "Play 100 rounds" plays whole games at
  once with `playOut`, in a `Move` that asks each side's strategy in turn.
- **`view.nyx`** draws it with [`nanyx.html`](../stdlib/html): the strategy menus as rows of buttons, the heap as
  elements that `static/nim.css` draws as matchsticks, the moves so far, and the scoreboard.

`update` calls `later` itself, rather than in a function of its own that requires `Later(Msg)`, since the backend can't
yet compile a function that requires a parameterised context at a named type
([#3756](https://github.com/nanyx-lang/nanyx/issues/3756)).

A game starts with Alice to move, and the model starts with Alice played by a human, since the browser host gives
`update` no message before the first event that it could start Alice's move from
([Browser host](../work-in-progress/browser-host#open-questions)). A new game with a computer playing Alice starts her
move at once, since `#newGame` is a message.
