/// `MemoryCache` (`nanyx/memorycache`), which the console and HTTP hosts provide on the runtime's `MemoryCache`, and
/// which `memorycache.fresh` gives a test (see docs/src/content/deep-dives/hosts.md).
module TranspilerWasmTests.Features.Hosts.MemoryCache

open System
open System.IO
open Nanyx.Runtime
open Xunit
open TranspilerWasmTestHelpers

let private bytes (text: string) = Text.Encoding.UTF8.GetBytes text
let private seconds (count: int) = TimeSpan.FromSeconds(float count)

/// A cache of `capacity` bytes whose clock reads what the cell holds.
let private cacheOf (capacity: int64) =
    let now = ref TimeSpan.Zero
    MemoryCache(capacity, fun () -> now.Value), now

let private found (cache: MemoryCache) (key: string) = cache.Get key |> Option.map Text.Encoding.UTF8.GetString

[<Fact>]
let ``A value is kept until its time has passed, or it is replaced or deleted`` () =
    let cache, now = cacheOf 100L
    cache.Set("a", bytes "1", seconds 10)
    cache.Set("b", bytes "2", seconds 20)
    now.Value <- seconds 9
    Assert.Equal(Some "1", found cache "a")
    now.Value <- seconds 10
    Assert.Equal(None, found cache "a")
    Assert.Equal(Some "2", found cache "b")
    cache.Set("b", bytes "3", seconds 20)
    now.Value <- seconds 25
    Assert.Equal(Some "3", found cache "b")
    cache.Delete "b"
    cache.Delete "never kept"
    Assert.Equal(None, found cache "b")
    cache.Set("b", bytes "4", seconds 5)
    cache.Set("b", bytes "5", TimeSpan.Zero)
    Assert.Equal(None, found cache "b")

[<Fact>]
let ``A full cache forgets what expires soonest, and keeps nothing larger than itself`` () =
    let cache, _ = cacheOf 10L
    cache.Set("a", bytes "1234", seconds 30)
    cache.Set("b", bytes "1234", seconds 10)
    cache.Set("c", bytes "1234", seconds 20)
    Assert.Equal<string option list>([ Some "1234"; None; Some "1234" ], [ "a"; "b"; "c" ] |> List.map (found cache))
    // Replacing a value takes its own place, so nothing else is forgotten for it.
    cache.Set("c", bytes "5678", seconds 40)
    Assert.Equal<string option list>([ Some "1234"; Some "5678" ], [ "a"; "c" ] |> List.map (found cache))
    cache.Set("d", bytes "1234567890", seconds 60)
    Assert.Equal<string option list>([ Some "1234"; Some "5678"; None ], [ "a"; "c"; "d" ] |> List.map (found cache))

/// A handler that answers with what is kept under its request's path, and keeps the path's length there for an hour.
let private remembering =
    """module main

import nanyx/memorycache as memorycache

@entry
def main: [MemoryCache] Request -> Response = { request ->
  def path = Request.path(request)
  def before = memorycache.get(path) ?? "nothing"

  match path
    | "/gone" -> memorycache.delete("/héllo")
    | "/crash" ->
      memorycache.set("/kept", "by a crash", 1hr)
      crash("after keeping")
    | _ -> memorycache.set(path, "héllo {path}", 1hr)

  Response.text(200, before)
}
"""

[<Fact>]
let ``A request finds what an earlier one kept, nothing is written but its trace, and the trace replays`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port remembering
    servingWith [] [] directory.Path port (fun client ->
        let get (path: string) = client.GetAsync(path).GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult()
        Assert.Equal("nothing", get "/one")
        Assert.Equal("héllo /one", get "/one")
        Assert.Equal("Internal Server Error", get "/crash")
        Assert.Equal("by a crash", get "/kept"))
    |> ignore
    Assert.False(Directory.Exists(KeyValueImport.directoryIn directory.Path))
    let traced =
        Recording.TraceStore.list directory.Path None
        |> List.find (fun trace -> trace.Header.Start = Recording.Request("GET", "/kept"))
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.True(replayed.ExitCode = 0, replayed.StandardError + replayed.StandardOutput)
    Assert.Contains("by a crash", replayed.StandardOutput)
    // The server's cache is gone with it.
    servingWith [] [ "--no-traces" ] directory.Path port (fun client ->
        Assert.Equal("nothing", client.GetStringAsync("/kept").GetAwaiter().GetResult()))
    |> ignore

let private keeping =
    """import nanyx/memorycache as memorycache

def lookUp: [MemoryCache] string -> string = { key ->
  match memorycache.get(key)
    | #some(value) -> "kept {value}"
    | #notFound ->
      memorycache.set(key, "café", 1hr)
      "made"
}
"""

[<Fact>]
let ``A console program's cache lasts as long as its run`` () =
    use directory = new TempDirectory()
    let source =
        keeping
        + """
println(lookUp("a"))
println(lookUp("a"))
memorycache.delete("a")
println(lookUp("a"))
memorycache.set("a", "", 1hr)
println(lookUp("a"))
memorycache.set("a", "never", 0s)
println(lookUp("a"))
memorycache.set("a", "briefly", 1ms)
sleep(20ms)
println(lookUp("a"))
"""
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source)
    for _ in 1..2 do
        nanyxIn directory.Path [ "run"; "main.nyx" ] |> assertPrinted "made\nkept café\nmade\nkept \nmade\nmade\n"

[<Fact>]
let ``memorycache.fresh tells the time by the Clock it is given`` () =
    let source =
        keeping
        + """
@entry
def main = {
  memory {
    mut time = 0s
    use Clock(now = { _ -> Instant.epoch }, ticks = { _ -> time }, sleep = { by -> time := time + by })

    memorycache.fresh {
      println(lookUp("a"))
      time := 59min
      println(lookUp("a"))
      time := 60min
      println(memorycache.get("a"))
      println(lookUp("a"))
      memorycache.delete("a")
      println(memorycache.get("a"))
    }

    memorycache.fresh { println(memorycache.get("a")) }
  }
}
"""
    use directory = new TempDirectory()
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source)
    nanyxIn directory.Path [ "run"; "main.nyx" ] |> assertPrinted "made\nkept café\n#notFound\nmade\n#notFound\n#notFound\n"
