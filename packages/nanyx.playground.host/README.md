# nanyx.playground.host

The playground host for [Nanyx](https://github.com/nanyx-lang/nanyx): it runs a program in the docs site's
[playground](https://nanyx.dev/playground), in the browser, with a `Console` whose output the page shows and whose
input is empty.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. The playground uses it for every program it runs; nothing else names it.

## Documentation

[The playground host](https://nanyx.dev/docs/standard-tools/hosts#the-playground-host) on the Hosts page, and how the
playground compiles and runs a program in [Playground](https://nanyx.dev/docs/deep-dives/playground).
