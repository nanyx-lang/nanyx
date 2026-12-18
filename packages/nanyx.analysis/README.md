# nanyx.analysis

The types a [Nanyx](https://github.com/nanyx-lang/nanyx) linter is written against: the syntax tree of the module it
reads, as data, and what a linter reports, its findings and the edits that fix them.

| Module | What it has |
| --- | --- |
| `nanyx.analysis/syntax` | A module's syntax tree: its items, statements, expressions, patterns and types, each with its span. |
| `nanyx.analysis/analysis` | What a linter is given, and what it gives back: findings, their severities and their fixes. |

The compiler ships this package, at its own version. A linter package depends on it, and is run under the analysis
host, [`nanyx.analysis.host`](../nanyx.analysis.host). The official linter, [`nanyx.lint`](../nanyx.lint), is one.

## Install

```bash
nanyx install nanyx.analysis
```

## Documentation

[Linters](https://nanyx.dev/docs/standard-tools/linters), and [analysis](https://nanyx.dev/docs/stdlib/analysis) and
[syntax](https://nanyx.dev/docs/stdlib/syntax) in the standard library reference.
