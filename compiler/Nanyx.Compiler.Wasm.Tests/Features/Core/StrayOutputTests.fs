module TranspilerWasmTests.Features.Core.StrayOutput

open System.IO
open Xunit

// The compiler's libraries write nothing to the console themselves: what a command says is the command's, through the
// streams it is given, so that a tool that reads a command's output reads only that. A line of timings written while
// measuring a change was once left in the backend, and every build wrote it to stderr.

/// The F# sources of the compiler's libraries, the projects beside this one that a command calls into.
let private librarySources () =
    let compiler = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", ".."))
    [ "Nanyx.Parser"; "Nanyx.Engine"; "Nanyx.Compiler"; "Nanyx.Compiler.Wasm" ]
    |> List.collect (fun project -> Directory.GetFiles(Path.Combine(compiler, project), "*.fs", SearchOption.AllDirectories) |> List.ofArray)
    |> List.filter (fun file -> not (file.Contains(Path.DirectorySeparatorChar.ToString() + "obj" + Path.DirectorySeparatorChar.ToString())))

[<Fact>]
let ``Stray output - no library of the compiler's writes to the console`` () =
    let writes = [ "eprintf"; "printfn "; "Console.Error"; "Console.Out"; "Console.Write"; "stderr."; "stdout." ]
    let sources = librarySources ()
    Assert.True(sources.Length > 100, $"Found {sources.Length} sources, which is too few to be the compiler's")
    let found =
        [ for file in sources do
            for number, line in File.ReadAllLines file |> Array.indexed do
                if writes |> List.exists line.Contains then $"{Path.GetFileName file}:{number + 1}: {line.Trim()}" ]
    Assert.Equal<string list>([], found)
