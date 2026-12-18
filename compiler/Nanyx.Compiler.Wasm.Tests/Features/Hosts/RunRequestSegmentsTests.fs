/// `Request.segments` in `nanyx.http` (#3496): a request's path split at its `/`s, each segment percent-decoded after the
/// split, which a handler routes on with string patterns.
module TranspilerWasmTests.Features.Hosts.RunRequestSegments

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// What `nanyx run` prints for the script `source`, which installs `nanyx.http`.
let private printed (source: string) =
    use directory = new TempDirectory()
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source.ReplaceLineEndings "\n")
    let outcome = nanyxIn directory.Path [ "run"; "--check-memory"; "main.nyx" ]
    Assert.True((outcome.ExitCode = 0), outcome.StandardError)
    outcome.StandardOutput.ReplaceLineEndings "\n"

[<Fact>]
let ``A request's segments are its path split at each slash, each decoded after the split`` () =
    let output =
        printed
            """::install nanyx.http

import nanyx.http/request as (Request)

def segmentsOf = { (url: string) -> Request.segments(Request.of(#get, url)) }

println(segmentsOf("http://localhost:3000/todos/17?full=yes#top"))
println(segmentsOf("/a%20b/c%2Fd"))
println(segmentsOf("/"))
println(segmentsOf("http://localhost:3000"))
println(segmentsOf("/todos/"))
println(segmentsOf("/100%25/%zz/caf%C3%A9/%FF"))
"""
    Assert.Equal("[todos, 17]\n[a b, c/d]\n[]\n[]\n[todos, ]\n[100%, %zz, café, %FF]\n", output)

[<Fact>]
let ``A handler routes on the segments with string patterns`` () =
    let output =
        printed
            """::install nanyx.http

import nanyx.http/request as (Request)

def route = { (url: string) ->
  match Request.segments(Request.of(#get, url))
    | ["todos"] -> "all"
    | ["todos", "{id:d}"] -> "todo {id}"
    | ["reports", "{year:04d}-{month:02d}.csv"] -> "report {month}/{year}"
    | ["files", ...rest] -> "files {rest}"
    | _ -> "404"
}

println(route("/todos"))
println(route("/todos/17"))
println(route("/todos/abc"))
println(route("/todos/17/comments"))
println(route("/reports/2026-11.csv"))
println(route("/files/a/b%2Fc"))
"""
    Assert.Equal("all\ntodo 17\n404\n404\nreport 11/2026\nfiles [a, b/c]\n", output)
