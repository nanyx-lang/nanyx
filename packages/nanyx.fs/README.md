# nanyx.fs

The file system interface for [Nanyx](https://github.com/nanyx-lang/nanyx): the `FileSystem` context, which a host
provides, and the modules that read and write files and directories through it.

| Module | What it has |
| --- | --- |
| `nanyx.fs/filesystem` | The `FileSystem` context and `FsError`. |
| `nanyx.fs/file` | Reading, writing, appending to and deleting files, and reading them line by line. |
| `nanyx.fs/dir` | Listing, making and deleting directories. |
| `nanyx.fs/path` | `Path`: making, joining and taking paths apart. |

The compiler ships this package, at its own version. The console host provides `FileSystem` to a program's entry point,
and the test host gives each `#io` test one of its own.

## Install

```bash
nanyx install nanyx.fs
```

A script names it in an `::install nanyx.fs` line.

## Use

```nanyx
import (
  nanyx.fs/file as file
  nanyx.fs/path as path
)

match file.read(path.of("config.json"))
  | #some(text) -> println(text)
  | #notFound -> println("No config file")
  | e -> println("Couldn't read the config: {e}")
```

A function that reads or writes files declares `[Async, FileSystem]` in its type.

## Documentation

[File system](https://nanyx.dev/docs/stdlib/filesystem), [file](https://nanyx.dev/docs/stdlib/file),
[dir](https://nanyx.dev/docs/stdlib/dir) and [path](https://nanyx.dev/docs/stdlib/path) in the standard library
reference.
