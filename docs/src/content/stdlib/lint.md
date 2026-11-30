---
title: lint
description: The official linter, as a package
order: 17.3
---

`lint` is in `nanyx.lint`, the official linter, `default`, which the compiler ships. Its manifest declares every rule the
[Official style linter](../standard-tools/official-linter) page describes, and implements them all. How linters run is
on [Linters](../deep-dives/linters) and [Lint builds](../deep-dives/lint-builds).

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The official linter, `default`: the rules its manifest declares, written against
`nanyx.analysis` as any linter is.

## `lint`

```nanyx fragment
def lint: [Analysis] Module -> list(Report)
```

The reports of every rule about a module, rule by rule in the order the manifest declares
them.

<!-- End of the generated reference. -->
