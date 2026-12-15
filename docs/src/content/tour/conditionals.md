---
title: "Conditionals"
description: "Choosing between branches with if, which is an expression"
order: 1.6
---

`if` is an expression with a `then` branch and an `else` branch:

```nanyx fragment
def label = if count == 0 then "empty" else "has items"

if cond then
  someCode()
else
  someOtherCode()
```

When there are more than two cases, use the multi-branch form. This is sugar for a `match` where each arm is a boolean condition, tested in order, with `else` as the final catch-all:

```nanyx fragment
if
  | cond1 ->
    someCode()
  | cond2 ->
    someOtherCode()
  | else ->
    yetMoreCode()
```

As with a single-branch `if`, the `else` arm may be left out when the branches are unit; if no condition holds, the `if` is `()`. An arm's condition may also be a pattern test with `is` (`| get(3) is #some(v) -> ...`), which binds the pattern's names in that arm.

`if` can also test a value against a pattern with `is`, as in `if get(3) is #some(v) then println("got {v}")`; see [Pattern matching](./pattern-matching#if-matching). The test is a `bool` expression that can go anywhere, not only in an `if` ([Tests anywhere](./pattern-matching#tests-anywhere)).
