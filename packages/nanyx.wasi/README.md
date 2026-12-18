# nanyx.wasi

A host library for [Nanyx](https://github.com/nanyx-lang/nanyx): the WebAssembly System Interface's calls, written in
Nanyx, which the hosts build their contexts on. It has the WASI preview 1 calls a program run by `nanyx run` makes, , the
`nanyx` runtime's own imports for HTTP, TCP connections and a key-value store, which preview 1 doesn't have, and
the WASI preview 2 interfaces a program built as a component imports: the command line, clocks, files, random numbers
and HTTP.

It is for writing hosts, not programs: a package says it is a host library with `hostLibrary = true`, and only a host
may depend on one. The compiler ships it, and it builds with that compiler only (`nanyx = "=<version>"`). The console,
HTTP and test hosts depend on it.

## Documentation

[Host libraries](https://nanyx.dev/docs/standard-tools/hosts#host-libraries) and
[Writing a host](https://nanyx.dev/docs/standard-tools/hosts#writing-a-host) on the Hosts page.
