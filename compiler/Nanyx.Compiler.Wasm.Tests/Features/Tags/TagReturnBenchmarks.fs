/// The cost of the standard library's functions that give or step through a tag with a payload, measured before and
/// after each step of the plan on the Work in progress page "Returning tags without allocating". Run it with
/// `dotnet test Nanyx.Compiler.Wasm.Tests --filter "FullyQualifiedName~TagReturnBenchmarks"`. It writes its table to
/// the file `NANYX_BENCHMARK_OUT` names, or to `nanyx-tag-benchmarks.md` in the temporary folder.
[<Xunit.Collection(Nanyx.TestTiming.collection)>]
module TranspilerWasmTests.Features.Tags.TagReturnBenchmarks

open System
open Xunit
open TranspilerWasmTestHelpers

/// Each function takes `n` and walks `n` values; a `...Setup` function builds what its walk reads, so that the walk's
/// cost is the one's less the other's.
let private source =
    normalized """import nanyx/collections

def seqRange: int -> int = { n -> seq.range(1, n) \seq.fold(0, { acc, x -> acc + x }) }

def seqFrom: int -> int = { n -> seq.from(1) \seq.take(n) \seq.fold(0, { acc, x -> acc + x }) }

def intervalToSeq: int -> int = { n -> Interval.of(1, n) \Interval.toSeq \seq.fold(0, { acc, x -> acc + x }) }

def intervalLoop: int -> int = { n ->
  match Interval.loop(Interval.of(1, n), { i -> if i == n then #found(i) else #continue })
    | #found(i) -> i
    | #done -> 0
}

def reaches: [Iterable(c), Eq(elem)] c, elem -> bool = { xs, target ->
  match loop(xs, { x -> if x == target then #reached else #continue })
    | #reached -> true
    | #done -> false
}

def iterableLoop: int -> int = { n -> if reaches(Interval.of(1, n), n) then n else 0 }

def intervalFor: int -> int = { n ->
  memory {
    mut sum = 0
    for Interval.of(1, n) | i -> sum := sum + i
    sum
  }
}

def intFor: int -> int = { n ->
  memory {
    mut sum = 0
    for 1..n | i -> sum := sum + i
    sum
  }
}

def keys: map(int, int) = seq[0..99] \seq.fold(map.empty, { m, k -> map.insert(m, k, k) })

def mapGet: int -> int = { n ->
  seq[0..n - 1] \seq.fold(0, { acc, i ->
    match map.get(keys, i % 100)
      | #some(v) -> acc + v
      | _ -> acc
  })
}

def mapGetSetup: int -> int = { n -> seq[0..n - 1] \seq.fold(0, { acc, i -> acc + i % 100 }) }

def drained: Deque(int), int -> int = { d, acc ->
  match Deque.popFront(d)
    | #some(x, rest) -> drained(rest, acc + x)
    | #empty -> acc
}

def dequePopFront: int -> int = { n -> drained(Deque.fromList(seq[1..n] \seq.toList), 0) }

def dequePopFrontSetup: int -> int = { n -> Deque.length(Deque.fromList(seq[1..n] \seq.toList)) }

def findIn: list(int), int, int -> int = { xs, i, acc ->
  if i == 0 then acc else
    match list.find(xs, { x -> x == i % 10 })
      | #some(x) -> findIn(xs, i - 1, acc + x)
      | #notFound -> findIn(xs, i - 1, acc)
}

def listFind: int -> int = { n -> findIn([0, 1, 2, 3, 4, 5, 6, 7, 8, 9], n, 0) }

def listToSeq: int -> int = { n -> seq[1..n] \seq.toList \list.toSeq \seq.fold(0, { acc, x -> acc + x }) }

def listToSeqSetup: int -> int = { n -> list.length(seq[1..n] \seq.toList) }

def arrayAt: int -> int = { n ->
  def xs = array.fromList([0, 1, 2, 3, 4, 5, 6, 7, 8, 9])
  seq[0..n - 1] \seq.fold(0, { acc, i ->
    match array.at(xs, i % 10)
      | #some(x) -> acc + x
      | _ -> acc
  })
}

def arrayAtSetup: int -> int = { n -> seq[0..n - 1] \seq.fold(0, { acc, i -> acc + i % 10 }) }
"""

/// What each benchmark measures, the function that runs it, and the one that does its setup alone, if any.
let private benchmarks =
    [ "seq.range(1, n) folded (Enumerable next)", "seqRange", None
      "seq.from(1) taken n and folded", "seqFrom", None
      "Interval.toSeq folded", "intervalToSeq", None
      "Interval.loop over Interval.of(1, n)", "intervalLoop", None
      "Iterable's loop over Interval.of(1, n), as a for calls it", "iterableLoop", None
      "for over Interval.of(1, n) writing a mut (#3521)", "intervalFor", None
      "for over 1..n (counts in place)", "intFor", None
      "map.get that finds its key", "mapGet", Some "mapGetSetup"
      "Deque.popFront until empty", "dequePopFront", Some "dequePopFrontSetup"
      "list.find in a list of 10", "listFind", None
      "list.toSeq folded", "listToSeq", Some "listToSeqSetup"
      "array.at (inlined)", "arrayAt", Some "arrayAtSetup" ]

let private n = 100000

[<Fact; Trait(Nanyx.TestTiming.category, Nanyx.TestTiming.timing)>]
let ``The cost per value of the library's functions that give a tag with a payload`` () =
    use program = instantiateWasm source []
    let fastest (name: string) =
        program.Call(name, n) |> ignore
        List.init 5 (fun _ -> Nanyx.TestTiming.millisecondsOf (fun () -> program.Call(name, n) |> ignore)) |> List.min
    let measure (name: string) = float (program.Work(name, n)), float (fst (allocationsOf program name n)), fastest name
    let rows =
        benchmarks
        |> List.map (fun (label, name, setup) ->
            let work, allocations, ms = measure name
            let work, allocations, ms =
                match setup with
                | Some setup ->
                    let w, a, t = measure setup
                    work - w, allocations - a, ms - t
                | None -> work, allocations, ms
            $"| {label} | {work / float n:F1} | {allocations / float n:F2} | {ms * 1e6 / float n:F1} |")
    let table =
        [ $"n = {n:N0}; per value: fuel, allocations, and nanoseconds (the fastest of 5 runs)"
          ""
          "| Benchmark | Fuel | Allocations | ns |"
          "|---|---|---|---|"
          yield! rows ]
        |> String.concat "\n"
    let path =
        match Environment.GetEnvironmentVariable "NANYX_BENCHMARK_OUT" with
        | null | "" -> IO.Path.Combine(IO.Path.GetTempPath(), "nanyx-tag-benchmarks.md")
        | path -> path
    IO.File.WriteAllText(path, table + "\n")
    // A call gives an int's low 32 bits.
    Assert.Equal(int (int64 n * int64 (n + 1) / 2L), program.Call("seqRange", n))
