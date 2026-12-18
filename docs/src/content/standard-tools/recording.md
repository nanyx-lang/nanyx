---
title: "Recording and replay"
description: "Recording a run with nanyx run --record, and running it again exactly with --replay"
order: 7
---

`nanyx run --record <file>` runs a program and records everything it reads from outside as it runs: its arguments and
environment variables, the files it reads and lists, the time, the random numbers, and the responses to its HTTP
requests. `nanyx run --replay <file>` runs it again, answering each of those reads from the recording instead, so the
replay does exactly what the recorded run did, whatever the files, the environment, the clock and the servers it asked
hold now. A replay sends no requests: each is answered as it was, and where the recorded run found it answered, so tasks
that wait on requests take their turns as they did. A bug seen once can be run again as often as you need:

```text
nanyx run --record bug.rec tool.nyx -- --verbose
nanyx run --replay bug.rec tool.nyx
```

A replay is given the recorded run's arguments, so none need to be given again. What the program writes to its standard
output and standard error is written again, as it was. Nothing else it does reaches outside: a file it writes isn't
written, and one it deletes isn't deleted.

# What a recording holds

**A recording holds everything the program read, in full**: the whole of each file it read, all its environment
variables, not only those it asked for, its arguments, and each HTTP request it sent with its response. `--record` says so when it starts. Check what is in a
recording before you share it: it may hold secrets, such as an API key in an environment variable. A recording has no
size limit, so a program that reads a large file makes a large recording.

The recording is written as the program runs, a call at a time, so a run that crashes, or is killed, keeps every call up
to where it stopped. A replay of a recording that was cut short runs up to where it ends, and stops there.

# When a recording replays

A recording replays only on the compiler that made it, for the program it was made of: a change to the program's code,
or to the options it was built with, means the recording is of another program, which the replay refuses
([NYX0320](./errors#nyx0320-recording-of-another-program)), unless the replay goes on live where it diverges
([Going on live](#going-on-live)). Debug probes don't count, so a recording made by `nanyx run` can be replayed by a
build with them.

A replay checks each read the program makes against the recording before it answers it: what is read, and from where,
such as a file's path. One that differs stops the program there, naming the call and what differs
([NYX0321](./errors#nyx0321-replay-that-diverged)). That can't happen for a program that is the same and reads only what
was recorded, so it means the recording was changed, or the program read something a recording doesn't hold.

# Going on live

`--live`, given with `--replay`, has a replay go on where it diverges rather than stop: where the program asks for
something the recording doesn't have, or the recording ends, it reads that for real, and everything after it, with the
state the replay reached. So a program whose code has changed since the recording, which `--live` lets replay, is given
the recorded run's inputs as far as it asks for them alike, and carries on from there:

```text
nanyx run --replay bug.rec --live tool.nyx
```

Where it went live is written to standard error: the call, how many recorded calls it had answered, why, and the
program's stack there. A program that ends before the recording does ends as it ends. `--live` can't be given with
`--debug` yet.

# What can't be recorded yet

- A program that is served, such as an HTTP host's, since it doesn't run once
  ([NYX0323](./errors#nyx0323-run-that-cant-be-recorded)).
- How tasks interleave, beyond waiting on requests: a program whose tasks run at once, once async has them, will need
  the recording to hold that ([#1890](https://github.com/nanyx-lang/nanyx/issues/1890)).
- A run with `--profile`, `--check-memory`, `--memory` or `--dbg-to`. A run with `--debug` can be recorded, or
  replayed, and the debugger shows the calls it made ([A recorded run](./debugger#a-recorded-run)).

How the runtime records and replays a run is described in [Recording and replay](../deep-dives/recording).
