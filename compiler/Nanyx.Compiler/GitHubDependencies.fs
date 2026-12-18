namespace NyxCompiler

open System.Collections.Generic
open System.IO

/// A package or a file from GitHub that a build reads, as fetching it found it: its name, the package's or the module's,
/// where it is, and whether it was downloaded just now rather than found in the package cache.
type FetchedReference =
    { Name: string
      Reference: GitHubReference
      Downloaded: bool }

    /// `acme.web github:acme/web@1a2b3c4`, as a script's `::install` writes it, with the commit cut short.
    override this.ToString() =
        $"{this.Name} github:{this.Reference}@{this.Reference.Commit.Substring(0, min 7 this.Reference.Commit.Length)}"

/// Fetching into the package cache the packages and files on GitHub a build reads, which a build itself only reads
/// from the cache (see `GitHub.cached`): `nanyx pull` fetches them, and so do `nanyx run`, `build`, `check` and `test`
/// before they build, as they download the packages from the index they need.
module GitHubDependencies =
    /// Fetches with the GitHub fetcher of `store` each package and file on GitHub that `dependencies` and `files` name,
    /// and those that the manifests of the packages they reach name in turn, on GitHub or by their path: each as it was
    /// found, once, in the order they are reached; or why one can't be fetched. A reference not yet pinned to a commit
    /// is left for the build to report, as is a package that has no manifest that reads.
    let fetch (store: PackageStore) (dependencies: Dependency list) (files: FileReference list) : Result<FetchedReference list, string list> =
        let visited = HashSet<string>()
        let fetched = ResizeArray<FetchedReference>()
        let errors = ResizeArray<string>()
        let pinned (reference: GitHubReference) = GitHub.isCommit reference.Commit
        let fetchOne (name: string) (reference: GitHubReference) (cachedAt: string) (get: unit -> Result<string, FetchFailure>) =
            let wasCached = File.Exists cachedAt || Directory.Exists cachedAt
            match get () with
            | Result.Ok found ->
                fetched.Add { Name = name; Reference = reference; Downloaded = not wasCached }
                Some found
            | Result.Error failure ->
                let why =
                    match failure with
                    | FetchFailed message -> message
                    | failure -> GitHub.describe failure
                errors.Add $"'{name}', '{reference}', can't be fetched from GitHub: {why}"
                None
        let rec walk (dependencies: Dependency list) (files: FileReference list) =
            for file in files do
                let reference = file.Reference
                match reference.File with
                | Some path when pinned reference && visited.Add $"{reference}@{reference.Commit}" ->
                    let at = GitHub.fileIn store.Cache reference.Repository reference.Commit path
                    fetchOne file.Module reference at (fun () -> store.GitHub.FetchFile reference.Repository reference.Commit path) |> ignore
                | _ -> ()
            for dependency in dependencies do
                match dependency.Source with
                | OnGitHub reference when pinned reference && visited.Add $"{reference}@{reference.Commit}" ->
                    let at = GitHub.treeIn store.Cache reference.Repository reference.Commit
                    fetchOne dependency.Name reference at (fun () -> store.GitHub.FetchTree reference.Repository reference.Commit)
                    |> Option.iter within
                | AtPath directory when visited.Add(Path.GetFullPath directory) -> within directory
                | _ -> ()
        and within (directory: string) =
            match Manifest.tryReadIn directory with
            | Some manifest -> walk manifest.Dependencies manifest.Files
            | None -> ()
        walk dependencies files
        if errors.Count = 0 then Result.Ok(List.ofSeq fetched) else Result.Error(List.ofSeq errors)

    /// `fetch` for the package whose manifest is `manifest`: what its `dependencies` and `modules` name.
    let fetchFor (store: PackageStore) (manifest: Manifest) : Result<FetchedReference list, string list> =
        fetch store manifest.Dependencies manifest.Files
