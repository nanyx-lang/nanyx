# nanyx.test.host

The test host for [Nanyx](https://github.com/nanyx-lang/nanyx): `nanyx test` builds a package's or a script's `@test`
definitions under it, and runs each test in an instance of its own, with a time limit, capturing what it prints. A test
gets a `Console` of its own; one marked `@test(#io)` gets the real `Console`, `Env` and `FileSystem`, its files kept in
memory under `--files-in-memory`.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. Nothing names it: `nanyx test` uses it whatever host the package's program runs under.

## Use

```nanyx
@test
def `adds up` = {
  assert(1 + 2 == 3)
}
```

```bash
nanyx test
```

## Documentation

[The test host](https://nanyx.dev/docs/standard-tools/hosts#the-test-host) on the Hosts page,
[`nanyx test`](https://nanyx.dev/docs/standard-tools/command-line#nanyx-test), and how a test build is made in
[Test builds](https://nanyx.dev/docs/deep-dives/test-builds).
