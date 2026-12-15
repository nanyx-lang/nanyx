# nanyx.analysis.host

The analysis host for [Nanyx](https://github.com/nanyx-lang/nanyx): it runs a linter written in Nanyx over a module,
giving it the module's syntax tree as [`nanyx.analysis`](../nanyx.analysis) data and reading back its findings and
fixes. `nanyx check`, `build`, `run`, `test` and the language server run the linters a package names under it.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. Nothing names it: a linter package is built under it whenever a manifest's `linters`, or a
script's `::linter` line, names that linter.

## Documentation

[Linters](https://nanyx.dev/docs/standard-tools/linters), and how a linter is built in
[Lint builds](https://nanyx.dev/docs/deep-dives/lint-builds).
