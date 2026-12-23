---
title: "Entry points"
description: "How a host names the attributes that mark a program's entry points, finds the defs they mark, and calls them"
order: 3
---

> **Status: proposal.** Nothing here is built. It answers [#3687](https://github.com/nanyx-lang/nanyx/issues/3687), and
> the questions still open are at the end.

A host takes one entry point today: the def marked `@entry`, which the compiler passes to the host's `run`. That suits a
command-line program. It suits other programs less well:

- **A browser app** is three things, a model, an update and a view, and has to gather them into a record to have one def
  to mark.
- **A functions host**, in the style of Azure Functions, runs a program that is many functions, each with a trigger of
  its own: a request, a schedule, a message on a queue. The platform has to know the triggers before it runs anything.
  This page calls that host [NxFn](https://github.com/nanyx-lang/nxfn), a working title.

So the attributes should be the host's to name. `@entry` is what the console host calls its one entry point, not a word
of the language:

| Host | Attributes | How many of each |
| --- | --- | --- |
| Console | `@entry` | One |
| HTTP | `@entry` | One |
| Browser | `@model`, `@update`, `@view` | One |
| NxFn | `@trigger(...)` | Any number |

# What a program looks like

A browser app marks its parts where they are, in one module or several:

```nanyx fragment
@model
def start: State = (count = 0)

@update
def step: State, Msg -> State = { state, msg ->
  match msg
    | #increment -> state with (count = state.count + 1)
    | #reset -> start
}

@view
def draw: State -> Html(Msg) = { state ->
  button([onClick(#increment)]) { text("{state.count}") }
}
```

A NxFn program marks each function with what triggers it. Each has the type its trigger gives it:

```nanyx fragment
@trigger(Http(method = #get, route = "/orders/{id}"))
def showOrder: [Http] Request -> Response = { request -> ... }

@trigger(Timer(cron = "0 2 * * *"))
def cleanUp: [Clock] Tick -> () = { tick -> ... }

@trigger(Queue(name = "orders", attempts = 3))
def takeOrder: Order -> () = { order -> ... }
```

Each is still an ordinary def. A test calls `takeOrder` with an `Order`, and needs no host.

# What a host declares

A host's manifest names its attributes, in a new field, `entries`:

```nanyx fragment
-- nanyx.cli.host, and any host that leaves the field out
host = (root = "cli.host", entries = (entry = #one))

-- nanyx.browser.host
host = (root = "browser.host", entries = (model = #one, update = #one, view = #one))

-- NxFn
host = (root = "nxfn.host", entries = (trigger = #many))
```

They are in the manifest, not in the root's code, because the compiler reads the manifest before it checks any module.
An attribute the host doesn't have can then be reported with the ones it does, and the editor can complete them.

There are two kinds, and they differ in who puts the entry points together.

## `#one`: the parts of one program

Each `#one` attribute marks exactly one def in the package, and the compiler passes them all to the host's `run`: the
def itself where the host has one attribute, as today, and otherwise a record with a field for each attribute. The
browser app above becomes:

```nanyx fragment
__host.run((model = start, update = step, view = draw))
```

`run`'s type relates the parts to each other, as the browser host's does now: one type variable for the model and one
for the messages, so a `view` of another model than `update`'s is an error. An `#optional` attribute is a field that
[may be absent](../tour/records#fields-that-may-be-absent), such as a browser host's subscriptions.

## `#many`: entry points of their own

A `#many` attribute marks any number of defs, which are independent of each other. Its argument is a value of a type
that has an [attached](../language-guide/attached-definitions) function named after the attribute. So what `@trigger`
takes is any type with a `trigger`:

```nanyx fragment
export type Timer = (cron: string, timezone: string = "UTC")

--| Runs `handle` with the time the schedule came due.
export def Timer.trigger
  : [Async, Clock, Events, Http] Timer, ([Async, Clock, Http] Tick -> a) -> ()
  = { timer, handle -> ... }

export type Queue(m) = (name: string, attempts: int = 5)

--| Runs `handle` with a message from the queue, read as the type it takes.
export def Queue.trigger
  : [Async, Clock, Events, Http, Typed(m)] Queue(m), ([Async, Clock, Http] m -> a) -> ()
  = { queue, handle -> ... }
```

`@trigger(Timer(cron = "0 2 * * *")) def cleanUp` becomes the call `Timer(cron = "0 2 * * *") \trigger(cleanUp)`. It is
an ordinary call, which finds `Timer.trigger` by the type of the value, so it needs no new typing rules:

- **Each trigger has its own handler type.** A timer's takes a `Tick`, an HTTP trigger's gives a `Response`. No list has
  to hold them all, so no type has to cover them all.
- **A handler can take a type of the program's own.** `Queue` is generic in the message, and finds how to read an
  `Order` from its [description](../language-guide/type-arguments#inspecting-a-type).
- **Arguments are checked, and have defaults.** `Timer(crn = "0 2 * * *")` is an error that suggests `cron`, and
  `timezone` is filled in.
- **Each trigger says which contexts its handler may have.** A handler that requires one its trigger doesn't provide is
  `NYX0237`, as an entry point is today.
- **The set is open.** A new trigger is a new type with a `trigger`, and the compiler doesn't change. The type can come
  from the host or from a library ([Triggers from libraries](#triggers-from-libraries)).

Handling the event is the attached function's job, as it is the HTTP host's `run`'s: it reads the event, calls the
handler and gives back the answer.

## Triggers from libraries

Nothing in the call says who declared the type. A library that declares `Kafka` and `Kafka.trigger` has made a trigger,
and a program imports it as it imports anything:

```nanyx fragment
import acme.kafka/kafka as (Kafka, Message)

@trigger(Kafka(topic = "clicks"))
def onClick: Message -> #done | #retry = { message -> ... }
```

That much needs no design beyond the above. Two things do:

- **How a library's trigger gets its event.** A library can't call the runtime, since only a host has `HostRuntime`. So
  the triggers above require `Events` instead, a context the host's `dispatch` would provide: the event as bytes, and a
  way to answer it. The host's own triggers would be written on it too, and a library's would have no less than they do.
  A handler isn't given `Events`, since its trigger's type doesn't list it.
- **How the platform learns to raise it.** The build's list can say that a program has an entry point of type
  `acme.kafka/kafka:Kafka` with a `topic`, but a platform that has never heard of it can't subscribe to anything. Either
  the platform is extended, as Azure Functions is by its extensions, or the library says which of the host's triggers
  its own is made of, as a signed webhook is made of an HTTP request. This is open.

# How the host finds them

There are two readers, at two times. They get the same list.

**The platform, before anything runs.** `nanyx build` writes the entry points in `program.json`, beside the module, with
the settings it writes there today:

```json
{
  "module": "shop.wasm",
  "settings": {},
  "entries": [
    { "index": 0, "attribute": "trigger", "type": "nanyx.nxfn/triggers:Timer",
      "name": "jobs.cleanUp", "arguments": { "cron": "0 2 * * *", "timezone": "UTC" } },
    { "index": 1, "attribute": "trigger", "type": "nanyx.nxfn/triggers:Queue",
      "name": "orders.takeOrder", "arguments": { "name": "orders", "attempts": 3 } }
  ]
}
```

The module carries the same list in a custom section, `nanyx.entries`, as a test build carries its tests in
`nanyx.tests`, for a runtime that is given only the module. What a platform reads, such as Azure's `function.json` or
Spin's `spin.toml`, is made from this list.

This is why the argument is written as its type's constructor with literals in it, as a [field's
attribute](../tour/attributes#attributes-on-fields) is made of literals: the compiler has to know it without running the
program.

**The host, as the program starts.** The root of a host with a `#many` attribute exports `dispatch`, which is given the
list and a function that calls the entry point at an index:

```nanyx fragment
export def dispatch
  : [HostRuntime, Async] (list(Entry), ([Async, Clock, Events, Http] int -> ())) -> ()
  = { entries, call ->
    -- `use`s Clock, Events and Http, as `run` does
    call(Int32.toInt(entryIndex()))
  }
```

Here the host asks the runtime which one this instance is for, through a foreign function of its own, and calls it. So
each event has a fresh instance, as each request has under the HTTP host and each test under the test host, and a crash
ends that event alone. Another host can do otherwise with the same two arguments: match a request's path against the
entries' routes, or start every entry as a task.

```mermaid
flowchart TD
  marked["Defs marked with the host's attributes"] --> build["nanyx build"]
  build --> list["program.json and nanyx.entries"]
  build --> module["The module"]
  list --> platform["The platform sets up the triggers"]
  platform -->|"an event, and an index"| dispatch["The host's dispatch"]
  module --> dispatch
  dispatch -->|"call(index)"| kind["The type's trigger function"]
  kind --> handler["The program's def"]
```

# How the compiler builds it

A test build already does most of this for `@test`: it finds marked defs in every module, gives each an index, calls the
one the host asks for, and lists them in the module ([Test builds](../deep-dives/test-builds)). This makes that
machinery general:

1. `Attributes.applyAttributes` takes the names of the host's attributes, in place of `@entry` alone, and records each
   def they mark, as it records tests. A name the compiler gives a meaning to, such as `@test` or `@component`, can't be
   a host's.
2. For a `#many` attribute, each module with marked defs gets a def that makes the call at an index, as
   `Attributes.testDispatcher` does.
3. The build's root, a file of the compiler's making as a test build's and a library component's are, imports those
   modules and calls `run` or `dispatch`. The parts of one program can then be in several modules.
4. The backend writes the list, as `WasmBinary.withTests` does.

Every source file of the package is searched, whether or not another imports it. A dependency's are not: a library has
no host, so it has no entry points, and an application that wants a library's handler marks a def that calls it.

`NYX0043`, more than one entry point in a package, becomes the error for a second def marked with any `#one` attribute.
A missing one is a new error, at the manifest's host.

In a test build the attributes mark nothing, as `@entry` doesn't today.

## What was tried

The calls the compiler would make were written by hand, in packages of several modules, and run with today's compiler:

- **A timer, a queue and a library's trigger**, each a type with an attached `trigger`, in modules apart from the
  program's. One handler took a record of the program's own, and one wrote no type. All three ran, called by index. A
  handler of the wrong type, a misspelt argument, a context the trigger doesn't provide and a type with no `trigger`
  were each an error at the call, which the compiler would make at the attribute.
- **A model, an update and a view** in three modules, with an empty list as the model and no type on it or on the
  update. It ran, and a view of another model was an error naming both parts.

`HostRuntime`, `Events`, `dispatch`'s runtime import and the build's output were not part of it.

# The other ways

[#3687](https://github.com/nanyx-lang/nanyx/issues/3687) gives two more shapes.

**One entry that is a list**: `@entry def main = [timer("0 2 * * *", cleanUp), queue("orders", takeOrder)]`.

- It needs no compiler change, and any host can offer it today, since `run` can take a list. Routes can be worked out by
  code, not only written out.
- The platform can only learn the triggers by running the program. The list requires no context, so the build could run
  it, once [compile-time evaluation](./compile-time-evaluation) exists.
- A handler is written in one place and registered in another, and one that is left off the list is silently never
  called.
- The compiler sees one entry point, which reaches everything, so it can't tell which handlers an edit changed.

**An export for each**, as `@component` makes. The platform calls each by name.

- It is how WebAssembly components work, so it needs no index and no dispatch.
- An export's type has to cross a component's boundary, so each handler's is WIT's to describe, and a generic one, as
  `queue`'s is, can't be.
- It says nothing about what triggers an export, so it needs the attribute and the list as well.

The proposal is the attribute because it is the only one of the three that the platform can read without running
anything, that keeps each trigger beside its function, and that gives each its own type. A list stays the right shape
where the entries are computed. Exports may be how a component build calls the same entry points (see [Open
questions](#open-questions)).

## How others do it

- **Azure Functions** (.NET) marks each method with a `Function` attribute and its trigger parameter with another, and
  the build [generates the metadata](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide)
  the platform reads. A [custom handler](https://learn.microsoft.com/azure/azure-functions/functions-custom-handlers),
  for any other language, has a hand-written `function.json` for each function, and is sent each event over HTTP.
- **Spin** has a table in its manifest for [each trigger](https://spinframework.dev/v4/triggers), naming the component
  that handles it.
- **Cloudflare Workers** export one handler of each kind, and
  [schedules](https://developers.cloudflare.com/workers/configuration/cron-triggers/) are in a configuration file.

The last two keep the trigger in one file and the function in another, and nothing checks that they agree.

# Plan

1. **Hosts name their attributes**, `#one` only: `entries` in the manifest, with `@entry` the default, and several
   passed to `run` as a record.
2. **The browser host takes `@model`, `@update` and `@view`**, and its examples and docs move to them.
3. **`#many`**: the calls, `dispatch`, and the list in the module and in `program.json`.
4. **A first NxFn**, with HTTP and timer triggers under `nanyx run`, and a way to fire one entry point by hand with an
   event from a file.
5. **A platform**, chosen then: what turns the list into its files, and carries its events to the module.

The first two are useful with no functions host at all.

# Open questions

- **Triggers from libraries**: what `Events` holds, and how a platform learns to raise an event it doesn't know
  ([above](#triggers-from-libraries)).
- **Whether the browser host keeps its record.** Three attributes read well where the parts are in different modules.
  The record keeps them together, and settles the model's type from the outside in, so an unannotated `update` is
  checked against the model, not only compared with it.
- **Set-up shared by the entry points**, such as configuration read once. It could be an `#optional` attribute, such as
  `@setup`, whose value each handler is given. That needs a host with both kinds of attribute, which this page leaves
  out.
- **Arguments that differ between deployments**, such as a queue's name in staging. An argument could name one of the
  manifest's settings. A secret should never be an argument, since the build writes them out.
- **What a failure means.** A crash fails the event, and the platform decides whether to send it again. A handler that
  wants to say so itself needs a result its trigger defines, such as `#done | #retry`.
- **Components.** A component's world may export a function for each type of trigger, called directly by the platform,
  so nothing asks for an index. Each export would have to choose among its type's entries, from what it is called with.
- **Who writes a platform's files.** The host's package could have a function from the list to files, which the build
  runs as it runs a [linter](../deep-dives/lint-builds), or each platform could have a tool of its own.
- **Routes.** Routing stays a [library's job](../deep-dives/hosts#hosts-are-not-frameworks) under the HTTP host. An HTTP
  trigger has a route because the platform routes requests to functions. Whether the HTTP host should offer the same is
  separate.
- **Composite hosts.** A web server with a worker and a nightly job ([Composing hosts](./hosts#composing-hosts)) fits
  `#many`: three entry points of one host, each in an instance of its own. Whether anything is left for composing
  separate hosts to do is open.
