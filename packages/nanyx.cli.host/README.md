# nanyx.cli.host

The console host for [Nanyx](https://github.com/nanyx-lang/nanyx): it runs a command-line program, calling its `@entry`,
or a script's statements, with `Console`, `Env`, `FileSystem`, `Http`, `Random`, `Clock` and `Tcp` provided. It is the host a
new package gets, and the one a script runs under.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. It also builds a program as a WebAssembly component, for the `wasi:cli` command world.

## Use

A new package names it in its manifest, which `nanyx new` writes:

```nanyx
package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])
host = (package = "nanyx.cli.host", from = #version("<the compiler's version>"))
```

A script runs under it unless a `::host` line names another.

## Documentation

[The console host](https://nanyx.dev/docs/standard-tools/hosts#the-console-host) on the Hosts page.
