# nanyx.cli

The command-line interface for [Nanyx](https://github.com/nanyx-lang/nanyx): the `Console` context, with `print`,
`println`, `eprint`, `eprintln` and `readLine`, and the `Env` context, with a program's arguments, its environment
variables and `exit`. The console host provides both.

| Module | What it has |
| --- | --- |
| `nanyx.cli/console` | `Console`: writing to standard output and error, and reading lines of input. |
| `nanyx.cli/env` | `Env`: `args`, `variable` and `exit`. |

The compiler ships this package, at its own version. A program run by the console host needs no import: the host's
prelude brings these into every module. A library lists `nanyx.cli` in its dependencies and imports the module it
uses.

## Install

```bash
nanyx install nanyx.cli
```

## Use

```nanyx
import nanyx.cli/console

def greet: [Console] string -> () = { name ->
  println("Hello, {name}!")
}
```

## Documentation

[Console](https://nanyx.dev/docs/stdlib/console) and [Env](https://nanyx.dev/docs/stdlib/env) in the standard library
reference.
