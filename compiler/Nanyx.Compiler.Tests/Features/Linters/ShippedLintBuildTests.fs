/// The official linter's lint build ships with the compiler, written by its build with the checked library, so that the
/// first lint after an upgrade loads it rather than building it (#3261, see `LintBuilds.shippedDirectory`).
module Nanyx.Compiler.Tests.Features.Linters.ShippedLintBuild

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The official linter's package, as a script's `::linter nanyx.lint` reads it from `store`.
let private officialIn (store: PackageStore) =
    match Package.scriptLinters store Parser.Program.SourceSpan.none [ LintBuilds.officialEntry ] with
    | [ linter ], [] -> linter
    | _, errors -> failwith $"nanyx.lint can't be read: %A{errors}"

/// A runner whose assembling fails the test: what a lint build that is only loaded must not call.
let private loadingOnly : LintRunner =
    { Assemble = fun _ -> failwith "the shipped lint build was built again"
      Load = fun _ -> Error "not loaded" }

[<Fact>]
let ``The first lint with the official linter loads the lint build the compiler ships, and builds nothing`` () =
    use package = new TempPackage([])
    let store = storeOf package
    let linter = officialIn store
    let sha = okOf (LintBuilds.shaOf store linter |> Result.mapError List.singleton)
    let built = LintBuilds.count ()
    match LintBuilds.wasmOf store loadingOnly linter sha with
    | Ok(wasm, found) ->
        Assert.Equal(LintBuilds.Shipped, found)
        Assert.NotEmpty(wasm)
    | Error reason -> failwith reason
    Assert.Equal(built, LintBuilds.count ())
    // Nor is it put in the package cache, which a build would be.
    Assert.False(File.Exists(LintBuilds.cacheFile store sha))

[<Fact>]
let ``A shipped lint build is read only for the files it was built from, and by the build of the compiler that wrote it`` () =
    use package = new TempPackage([])
    let store = storeOf package
    let sha = okOf (LintBuilds.shaOf store (officialIn store) |> Result.mapError List.singleton)
    Assert.True((LintBuilds.shippedIn LintBuilds.shippedDirectory sha).IsSome)
    // Other files, as a compiler built from changed sources has, have another SHA-256.
    Assert.True((LintBuilds.shippedIn LintBuilds.shippedDirectory (String.replicate 64 "0")).IsNone)
    // A copy another build of the compiler wrote is passed over, and the lint build built from scratch.
    let copy = package.Path "lint-builds"
    Directory.CreateDirectory copy |> ignore
    File.Copy(Path.Combine(LintBuilds.shippedDirectory, sha + ".wasm"), Path.Combine(copy, sha + ".wasm"))
    File.WriteAllText(Path.Combine(copy, "build"), "another build")
    Assert.True((LintBuilds.shippedIn copy sha).IsNone)
    File.Copy(Path.Combine(LintBuilds.shippedDirectory, "build"), Path.Combine(copy, "build"), true)
    Assert.True((LintBuilds.shippedIn copy sha).IsSome)

[<Fact>]
let ``The compiler's build keeps a shipped lint build whose compiler, backend and files are as they were`` () =
    use package = new TempPackage([])
    let store = storeOf package
    let linter = officialIn store
    let directory = package.Path "lint-builds"
    let mutable assembled = 0
    let counting : LintRunner =
        { Assemble =
            fun _ ->
                assembled <- assembled + 1
                [| byte assembled |]
          Load = fun _ -> Error "not loaded" }
    let write backend =
        match LintBuilds.writeShipped directory store backend counting linter with
        | Ok() -> ()
        | Error reason -> failwith reason
    write "backend"
    Assert.Equal(1, assembled)
    // A change elsewhere, as the formatter's, leaves the assemblies as they were: nothing is built again.
    write "backend"
    Assert.Equal(1, assembled)
    let sha = okOf (LintBuilds.shaOf store linter |> Result.mapError List.singleton)
    Assert.Equal<byte array>([| 1uy |], (LintBuilds.shippedIn directory sha).Value)
    // A changed backend may assemble it differently, so it is built again.
    write "another backend"
    Assert.Equal(2, assembled)
    Assert.Equal<byte array>([| 2uy |], (LintBuilds.shippedIn directory sha).Value)
