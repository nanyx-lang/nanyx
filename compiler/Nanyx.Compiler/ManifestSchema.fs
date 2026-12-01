namespace NyxCompiler

/// What the value of a field of a `.nyxp` manifest is, as far as the editor's hover and completion need to know (see
/// `ManifestEditing`).
type ManifestShape =
    /// A record with these fields.
    | FieldsOf of ManifestField list
    /// A list of values of this shape: `dependencies` is a list of records.
    | ListOf of ManifestShape
    /// A record that sets rules' severities, each field a rule and its value a severity tag, `(unusedBindings =
    /// #error)`: the rules are these, where they are known.
    | Severities of Rule list
    /// The settings a program gives its host, which the host's own manifest declares, with their defaults (see
    /// `HostSettings`).
    | SettingsOfHost
    /// A tag, one of these, written without their `#`.
    | TagOf of string list
    /// Anything else: a string, a number, `true` or `false`, a list of strings.
    | Plain

/// A field of a manifest's record.
and ManifestField =
    { Name: string
      /// What it is, in Markdown, as the Packages page of the tour says.
      Description: string
      Shape: ManifestShape }

/// The fields of a `.nyxp` manifest, each with what it is: the fields `Manifest` reads, and what the editor says of
/// them. A package's manifest is described on the Packages page of the tour; a host's or a linter's declaration on the
/// Hosts and Linters pages.
module ManifestSchema =
    let private field name description shape =
        { Name = name; Description = description; Shape = shape }

    /// The severities a rule can be given, by name, `off` turning it off. A manifest writes them as tags, `#error`.
    let severities =
        [ "error", Some Severity.Error
          "warning", Some Severity.Warning
          "info", Some Severity.Info
          "hint", Some Severity.Hint
          "off", None ]

    let private package =
        [ field "name" "The package's name, lower case with words separated by dots, as `acme.web`. Code imports its modules by it: `import acme.web/http`." Plain
          field "version" "The package's version, a semantic version, as `1.2.0`." Plain
          field "sources" "Globs, relative to the manifest, that select the package's source files, each of which declares a named module: `**/*.nyx` if the manifest doesn't say." Plain
          field "tests" "Globs that select the package's test files, which are part of it in a test build alone. A manifest that gives `tests` and no `sources` is a test package's." Plain
          field "description" "What the package is for, in a sentence, which the package index shows. A package to publish needs one." Plain
          field "license" "The terms the package may be used under, an SPDX license expression, as `MIT` or `MIT OR Apache-2.0`. A package to publish needs one." Plain
          field "repository" "The GitHub repository whose releases are the package's versions, as `acme/web`, for a package to publish." Plain
          field "nanyx" "The oldest compiler the package builds with, as `0.65`, or the one compiler it builds with, as `=0.65.0`, as a host's is." Plain
          field
              HostPackages.field
              "Declares the package a host: its root module, which exports `run`, its prelude, and the settings it takes."
              (FieldsOf
                  [ field HostPackages.rootField "The host's root module, which exports `run`, the function that runs a program's `@entry`." Plain
                    field HostPackages.preludeField "The module whose exports every module of a program the host runs sees without importing them." Plain
                    field HostPackages.settingsField "The settings a program may give the host in its own manifest's `host`, each with its default: `(port = 3000)`." Plain
                    field
                        HostPackages.componentField
                        "The root a WASI 0.3 component is built from, and the world it is written against."
                        (FieldsOf
                            [ field HostPackages.rootField "The component root, which exports `run` as the host's root does." Plain
                              field HostPackages.worldField "The world the component root is written against, as WIT names it: `wasi:cli/command@0.3.0`." Plain
                              field HostPackages.libraryField "The world a library component, a package with `@component` defs and no `@entry`, is built in." Plain ])
                    field HostPackages.filesInMemoryField "The root whose `run` runs a program with its files in memory, for `nanyx run --files-in-memory`." Plain ])
          field HostLibraries.field "`true` for a package that hosts are written on, whose modules may require `HostRuntime`." Plain
          field
              LinterPackages.field
              "Declares the package a linter: the module that exports its `lint`, its name, and its rules."
              (FieldsOf
                  [ field LinterPackages.rootField "The module that exports the linter's `lint`." Plain
                    field LinterPackages.nameField "The first part of the codes of the linter's rules: `acme` in `acme/noTodo`." Plain
                    field
                        LinterPackages.rulesField
                        "The linter's rules, each with its `id`, its `title` and its default `severity`."
                        (ListOf(
                            FieldsOf
                                [ field "id" "The rule's id, in camelCase, as `noTodo`: the second part of its code." Plain
                                  field "title" "The rule's title, which every diagnostic it reports has." Plain
                                  field "severity" "How serious the rule's diagnostics are unless a project says otherwise." (TagOf(LinterPackages.defaultSeverities |> List.map fst))
                                  field "unnecessary" "`true` if what the rule reports is code that does nothing, which an editor draws faded." Plain
                                  field "description" "What the rule checks, and why." Plain ]
                        )) ]) ]

    /// Where a package an entry names is found, as its `from` says, by `what`, the package it names.
    let private from (what: string) (tags: string list) (description: string) =
        field "from" $"Where {what} is found: {description}" (TagOf tags)

    let private dependency =
        [ field "package" "The package's name, which its own manifest gives it too. Code imports its modules by it." Plain
          from
              "the package"
              [ "path"; "version"; "github" ]
              "in a directory, relative to the manifest, `#path(\"../core\")`; from the package index, at the versions to accept, `#version(\"1.2\")`, which accepts `1.2.0` and every later `1.x`; or in a GitHub repository, pinned to a commit, `#github(repo = \"acme/web\", commit = \"<SHA>\")`. A package the compiler ships needs none." ]

    let private gitHubModule =
        [ field "name" "The name of the module the file is in this package: `import retry`." Plain
          from "the file" [ "github" ] "a file in a GitHub repository, pinned to a commit, `#github(repo = \"acme/snippets/retry.nyx\", commit = \"<SHA>\")`." ]

    let private linter =
        [ field "package" "The linter's package, as `nanyx.lint`, the official linter." Plain
          from
              "the linter"
              [ "path"; "version" ]
              "in a directory, relative to the manifest, `#path(\"../lint\")`, or from the package index, `#version(\"1.0\")`. A linter the compiler ships needs none."
          field
              "settings"
              "The linter's settings: `rules` sets its rules' severities, as `(rules = (unusedBindings = #error))`."
              (FieldsOf [ field "rules" "The severities of the linter's rules, by id, each `#error`, `#warning`, `#info`, `#hint` or `#off`." (Severities []) ]) ]

    let private host =
        [ field "package" "The host's package, as `nanyx.cli.host` or `nanyx.http.host`." Plain
          from
              "the host"
              [ "path"; "version" ]
              "in a directory, relative to the manifest, `#path(\"../server\")`, or from the package index, at its version, `#version(\"1.0.0\")`. A host the compiler ships needs none, which means the one it ships."
          field "settings" "The settings the host takes, which its manifest declares with their defaults, as the HTTP host's `(port = 8080)`." SettingsOfHost ]

    /// The fields of a manifest.
    let manifest =
        [ field "package" "The package: its `name` and `version`, which files are its `sources` and `tests`, and for a package to publish, its `repository` and the `nanyx` it builds with." (FieldsOf package)
          field
              "dependencies"
              "The packages this one depends on, each with where it is found: in a directory, `(package = \"acme.core\", from = #path(\"../core\"))`, from the package index, at a version, `(package = \"acme.web\", from = #version(\"1.2\"))`, or on GitHub, pinned to a commit."
              (ListOf(FieldsOf dependency))
          field
              "modules"
              "The files on GitHub this package depends on, each a module of it by its `name`: `(name = \"retry\", from = #github(repo = \"acme/snippets/retry.nyx\", commit = \"<SHA>\"))`."
              (ListOf(FieldsOf gitHubModule))
          field "linters" "The linter packages that check this package's code, as `[(package = \"nanyx.lint\")]`, each with the severities its `settings` give its rules." (ListOf(FieldsOf linter))
          field "lint" "The severities of the linter host's own checks, as `(unusedAllows = #off)`." (Severities Linters.host.Rules)
          field "host" "The host the package's `@entry` runs under: one the compiler ships, as `(package = \"nanyx.cli.host\")`, or one found where its `from` says. A package with no host is a library." (FieldsOf host)
          field
              "formatter"
              "How `nanyx format` and the editor lay out the package's code."
              (FieldsOf
                  [ field "lineWidth" "The width the formatter fits lines to." Plain
                    field "indentSize" "How many spaces one level of indentation is." Plain ]) ]

    /// The fields of the records `shape` holds: its own, or those of the records a list of them holds.
    let rec fieldsOf (shape: ManifestShape) : ManifestField list =
        match shape with
        | FieldsOf fields -> fields
        | ListOf element -> fieldsOf element
        | _ -> []

    /// The fields of the record the fields `path` lead to from the manifest's, through lists: `[ "dependencies" ]` is the
    /// fields of a dependency.
    let fieldsAt (path: string list) : ManifestField list =
        path
        |> List.fold
            (fun fields name -> fields |> List.tryFind (fun field -> field.Name = name) |> Option.map (_.Shape >> fieldsOf) |> Option.defaultValue [])
            manifest

    /// The names of `fields`, in order.
    let names (fields: ManifestField list) = fields |> List.map _.Name
