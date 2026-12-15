# nanyx.lint

The official linter for [Nanyx](https://github.com/nanyx-lang/nanyx): rules that report code that compiles but is
probably a mistake or harder to read than it need be, such as an unused binding, an unused private definition or an
export with no type written, most with a fix. It is written in Nanyx, against
[`nanyx.analysis`](../nanyx.analysis), and runs under the analysis host.

The compiler ships this package, at its own version, with its lint build, so its first lint needs no build.

## Use

A new package turns it on in its manifest, which `nanyx new` writes:

```nanyx
package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])
linters = [(package = "nanyx.lint", from = #version("<the compiler's version>"))]
```

Each rule can be set to `#error`, `#warning`, `#info`, `#hint` or `#off`:

```nanyx
linters = [(package = "nanyx.lint", from = #version("<the compiler's version>"), settings = (rules = (unusedBindings = #error)))]
```

A script turns it on with a `::linter nanyx.lint` line.

## Documentation

[Official linter](https://nanyx.dev/docs/standard-tools/official-linter), which lists its rules, and
[Linters](https://nanyx.dev/docs/standard-tools/linters).
