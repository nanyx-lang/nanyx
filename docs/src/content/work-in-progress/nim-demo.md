---
title: "Nim demo"
description: "What is left of the Nim demo, a playable game of Nim in the browser that shows contexts as swappable effects"
order: 3
---

The [Nim demo](/demos/nim) is built: the game of Nim in a page of the docs site, on the
[browser host](../advanced/hosts#the-browser-host), with a strategy menu for each player (Perfect, Random, Cheating or
Human), moves by buttons for a human, a pause before a computer player's move, a "Check moves" switch that catches a
cheat, and a scoreboard that plays a hundred rounds at once between two computer players. How it is written, built and
served is on [Demos](../deep-dives/demos) in the Deep dives section. Its console version, `examples/Nim.nyx`, after the
Nim examples in Hillerström and Lindley's "Liberating effects with rows and handlers" (TyDe 2016), runs in the
[playground](/playground). This page keeps what is left.

# Plan

1. **The game tree** for a small heap, drawn as figure 1 of the paper draws it: each node a player to move, each edge a
   number of sticks taken, each leaf a winner. `examples/Nim.nyx` builds it as text with `gameTree`.
2. **The source pane**: beside the game, the Nanyx source of the strategy each player is using, short enough to read,
   with a link that opens the whole program in the playground.

# Open questions

- **How the tree draws.** Plain elements are enough for sticks and buttons. The tree may want SVG, which `nanyx.html`
  has no elements for yet; nested lists, styled as a tree, would do without.
- **Which source the pane shows.** The page version's own `game.nyx`, which the site would have to give the page
  as text, or the console version, which the playground already has as an example.
