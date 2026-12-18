---
title: host
description: What a host package is written on
order: 13.9
---

`nanyx/host` is the public module a host package, or a host library, imports for what only a host can do. A program
never imports it. It re-exports each of these from the library's file that defines it:

| Module | What it is | Reference |
| --- | --- | --- |
| `host.runtime` | the privileged layer a host is written on, and `HostRuntime` | [host.runtime](./host-runtime) |
| `host.memory` | a host's access to linear memory, for the foreign functions it calls | [host.memory](./host-memory) |
| `host.async` | a host's calls that wait on the host while the program's other tasks run | [host.async](./host-async) |

See [Writing a host](../standard-tools/hosts#writing-a-host).
