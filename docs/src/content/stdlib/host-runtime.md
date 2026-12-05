---
title: host.runtime
description: The privileged layer a host is written on
order: 14
---

Only a host imports it, through [`nanyx/host`](host), as the console host the compiler ships, `nanyx.cli.host/cli.host`, does. How hosts work, and how to write one, is described in [Hosts](../advanced/hosts).

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

The capability a host is written on: what lets it call the foreign functions its embedder provides
(those declared with `@extern`) and reach the module's linear memory (with `nanyx/host.memory`).

[`HostRuntime`](#hostruntime) is provided only to the host, the package whose modules run the program's entry point (as
the console host, `nanyx.cli.host`, does). Anywhere else, requiring it is an error, so a library can only reach
the outside world through the contexts the host chose to provide.

## `HostRuntime`

```nanyx fragment
context HostRuntime = protected ()
```

The capability that marks the host. It has no members: every foreign function, and every function
of `nanyx/host.memory`, requires it, so only the host's code can call them.

## `shown`

```nanyx fragment
def shown: [HostRuntime] a -> string
```

`value` as `dbg` writes it, whatever its type: `(count = 2, message = #none)`. A host shows a
program's values with it, as the browser host's timeline gives its models and messages to the page.

<!-- End of the generated reference. -->
