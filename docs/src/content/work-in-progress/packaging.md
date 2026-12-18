---
title: "Packaging"
description: "What is still planned and open for packages: the editor, projects, offline builds, mirroring and ownership"
order: 32
---

Packages, their dependencies, versions and publishing are described for users in
[Packages and projects](../tour/packages) and under [Packages](../standard-tools/command-line#packages) on The nanyx
command. How the package index, the lockfile and the cache work, and why they are built that way, is on
[The package index](../deep-dives/package-index), and how the package commands are built on
[The nanyx command](../deep-dives/command-line#packages). This page keeps what is still planned or undecided. Work is
tracked under the [`packaging`](https://github.com/nanyx-lang/nanyx/labels/packaging) label.

# Plan

1. **The official linter as a shipped package**, once its contract exists
   ([#1343](https://github.com/nanyx-lang/nanyx/issues/1343)).
2. **Ownership in the index.** Recording a namespace owner's GitHub account ID, so that a claim survives a rename,
   and the publishers an organisation grants ([Package ownership and locking](./package-ownership-and-locking)).
   The owner check compares a namespace with the repository owner's current login.
3. **Mirroring artifacts**, so that a deleted release can't break builds ([Open questions](#open-questions)).
4. **A service behind the index.** When pull requests become the bottleneck, a small service can take over
   registration and syncing behind an upload API with tokens, and keep writing the same static index. The client, the
   lockfile and every existing package are unaffected.
5. **The rest of projects.** A [project](../tour/packages#projects) groups packages, and `nanyx check`, `build`,
   `test`, `pull` and `run` work on them in its directory ([#1386](https://github.com/nanyx-lang/nanyx/issues/1386)).
   Still to come:
   - **One lockfile.** The project's packages are resolved together, to one version of each dependency, in a
     `nanyx.lock` beside the `.nyxproj`, and a command in a package's directory finds it by walking up, as Cargo's
     workspaces do. Today each package of a project keeps its own lockfile, so two can lock different versions.
   - **Editors.** The language server reads the project, to know its packages before a file of each is opened.
   - **Lists built from it.** The docs site lists the examples that are projects by their `.nyxproj`, not by hand
     (`exampleWorkspaces` in `docs/site/examples.mjs`).
   - **`nanyx new`** makes a project, and adds a package to one.
   - **Publishing.** `nanyx publish` in a project's directory publishes its packages that changed, a dependency
     first.
6. **Editor support** ([#866](https://github.com/nanyx-lang/nanyx/issues/866)). The language server resolves imports
   exactly as the CLI does, from the manifest, lockfile and cache. When the manifest changes, the extension offers to
   run `nanyx pull`. Go-to-definition into a dependency opens the cached source read-only.
7. **The CLI's remaining parts.** `nanyx update`, which upgrades a locked version on purpose
   ([#2265](https://github.com/nanyx-lang/nanyx/issues/2265)); `nanyx build --offline`, which stops a build that would
   update the lockfile from reaching the index ([#2266](https://github.com/nanyx-lang/nanyx/issues/2266)); `nanyx pull`
   checking what it downloads, so that the first build after it is fast too; and `nanyx manifest` in forms other than
   `--json`.
8. **Tests at publish.** `nanyx publish` runs the package's tests, as [`nanyx test`](../standard-tools/command-line#nanyx-test)
   does, and a failing test stops it before anything is released
   ([#3323](https://github.com/nanyx-lang/nanyx/issues/3323)).

# Open questions

- **Mirroring.** The index, at `https://packages.nanyx.dev/`, points at release assets on packages' own
  repositories. Should artifacts be mirrored (to object storage or a project-owned repository) so a deleted release
  can't break builds?
- **Hosts and capabilities.** Should a package declare the contexts it requires in its manifest, so the index can
  show "this package needs `FileSystem`" before anyone installs it?
- **Private packages.** Should the client support more than one index (a company's own) from the start? The
  static protocol makes it cheap: a list of index URLs in user configuration.
