namespace NyxCompiler

open System.Collections.Generic

/// Which files of the packages the compiler ships the checked library keeps a check of, and in what order they are
/// checked when it is written (see `Compiler.writeCheckedLibrary`, which gives the checking itself): the console host's
/// package and the packages it depends on, as an import from a loose script checks them, then each other host's the
/// compiler ships with the packages that one depends on, as a build under that host does, with its prelude. A build
/// under the browser host, say, then reads nanyx.html's modules and the host's own from the library rather than checking
/// them the first time it compiles.
module internal ShippedHostChecks =
    /// `modules` and the packages it depends on, all the way down.
    let rec packages (modules: PackageModules) : PackageModules list = modules :: List.collect packages modules.Dependencies

    /// The file each module of `packages` is checked from, each once. A module in several files is checked from its first,
    /// which brings in the others.
    let private firstFiles (packages: PackageModules list) =
        packages |> List.collect (fun modules -> modules.Modules |> Map.values |> Seq.choose List.tryHead |> List.ofSeq) |> List.distinct

    /// What a script under `host`, whose package's modules are `hostModules`, is compiled with: no files of its own.
    let private scriptUnder (host: Host) (hostModules: PackageModules) : PackageModules =
        { Package = ""
          Root = hostModules.Root
          Files = []
          Modules = Map.empty
          Host = Some host
          HostPackage = Some hostModules
          PublicModules = []
          Dependencies = []
          Referenced = []
          Script = true
          CheckedFile = None
          HostLibrary = false
          DeclaresHost = false
          TestRoot = None
          TestHost = None
          EntryRoot = None }

    /// Each host the compiler ships but the console host, as a script under it is compiled, with its package's modules.
    let private otherHosts () : (PackageModules * PackageModules) list =
        [ for name in ShippedPackages.names () do
              match HostPackages.shipped name, ShippedPackages.tryModules name with
              | Some host, Some hostModules when name <> Hosts.consolePackage -> scriptUnder host hostModules, hostModules
              | _ -> () ]

    /// Checks the files of `consolePackages`, the console host's package and those it depends on, then those of each
    /// other shipped host: `check` checks files under a host's script, or as the library's own compile does for none, and
    /// `kept` gives the check that is then kept of the file with the key `keyOf` gives it. Gives every package checked,
    /// and the check kept of each file, by its key: one of each. A file checked already, as the console host's packages'
    /// are when another host depends on them, is given to `offer` for each later host before its files are checked, to be
    /// kept as that host's own, as a build that reads the library offers it: so it is checked once, and a module that
    /// inlines from it has the types the library keeps for it, not those of a second check, which the library doesn't
    /// keep.
    let checkEach
        (keyOf: string -> string)
        (kept: string -> 'kept option)
        (offer: PackageModules -> string -> 'kept -> unit)
        (check: PackageModules option -> string list -> unit)
        (consolePackages: PackageModules list)
        : PackageModules list * Dictionary<string, 'kept> =
        let written = Dictionary<string, 'kept>()
        let checkAndKeep (under: PackageModules option) (files: string list) =
            check under files
            for file in files do
                let key = keyOf file
                match kept key with
                | Some found when not (written.ContainsKey key) -> written[key] <- found
                | _ -> ()
        checkAndKeep None (firstFiles consolePackages)
        let otherPackages =
            [ for under, hostModules in otherHosts () do
                  for KeyValue(key, found) in written do
                      offer under key found
                  checkAndKeep (Some under) (firstFiles (packages hostModules))
                  yield! packages hostModules ]
        consolePackages @ otherPackages, written
