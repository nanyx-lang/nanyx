/// A served program in a test run whose other tests hold the thread pool's threads (#3820): `nanyx run` serves in the
/// tests' process, and its `HttpListener` takes each request through the pool, so the tests' process keeps a pool that
/// starts a thread as soon as work waits for one (see `ThreadPoolMinimum`).
module TranspilerWasmTests.Features.Hosts.ServeWhilePoolBusy

open System
open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A served program answers its first request while other work holds more of the pool's threads than it starts with`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request -> Response.text(200, "ok") }
"""
    // Work that blocks a pool thread each, more of it than the pool starts with: as the other tests' is.
    use release = new Threading.ManualResetEventSlim(false)
    for _ in 1 .. Environment.ProcessorCount * 6 do
        Threading.ThreadPool.QueueUserWorkItem(fun _ -> release.Wait()) |> ignore
    try
        // `serving` fails if the server hasn't answered within its deadline: a pool that started a thread or two a
        // second for the blocked work would take longer than that to reach the server's request.
        let outcome = serving directory.Path port (fun client -> Assert.Equal("ok", client.GetStringAsync("/").GetAwaiter().GetResult()))
        Assert.Equal(0, outcome.ExitCode)
    finally
        release.Set()
