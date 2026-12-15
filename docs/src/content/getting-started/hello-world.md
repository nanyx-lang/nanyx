---
title: "Hello, World!"
description: "Write your first Nanyx program"
order: 3
---

Make sure you've [installed Nanyx](./installation) and have the CLI available. Then, let's create a simple "Hello, World!" program.

Nanyx has the concepts of "hosts" that define what kind of application you're writing but we don't need to worry about that yet; we're going to be building a CLI application and if don't specify a host anywhere then Nanyx will assume you're building a CLI app.

A Nanyx program is either a script, a single file run on its own, or a package, a directory of modules with a manifest. They're not different flavours of the language, only different defaults, and [Files and projects](./files-and-projects) compares them. A script is the quickest way to begin, so let's start there.

# Hello, World!

```bash
touch hello.nyx
```

Open `hello.nyx` in your code editor and add the following code:

```nanyx
println("Hello, Nanyx!")
```

Run your program with:

```bash
nanyx run hello.nyx
# Hello, Nanyx!
```

Wow, that was pretty simple! We can just write statements at the top level of the file. Nanyx keeps the simple case _really_ simple, allowing you to add complexity or change behaviour if you want to.

Up to this point we've been running a single Nanyx file; next, let's create your first Nanyx package and run it.

# Create a package

```bash
nanyx new hello_world
cd hello_world
```

This creates a new project with the following structure:

```
hello_world/
├── hello_world.nyxp
└── src/
    └── main.nyx
```

# Your first program

Open `src/main.nyx` and you'll see:

```nanyx
module main

@entry
def main = {
  println("Hello, World!")
}
```

Notice how, once we move up to a project structure, we have a `module` declaration at the top of our files. This is how we organize code across files in Nanyx. Named modules don't run statements at the top level; instead the program starts at the function marked with the `@entry` attribute.

# Run it

As long as you're in the package directory, you can run the program without specifying the entrypoint file and Nanyx will discover it:

```bash
nanyx run
# Hello, World!
```

# Understanding the code

- `module main` — declares the module name
- `@entry` — marks the function below as the program's entry point
- `def main = { ... }` — the entry point function, which runs in the `Console` context
- `println(...)` — prints a line to standard output

# What's next?

You're ready to explore the language! Head to the [Language Tour](/docs/tour/variables) to learn Nanyx step by step.
