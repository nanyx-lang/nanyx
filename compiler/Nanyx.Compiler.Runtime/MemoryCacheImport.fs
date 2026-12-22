namespace Nanyx.Runtime

open System
open System.Collections.Generic
open System.Text
open Wasmtime

/// A value a `MemoryCache` keeps, when it expires, by the cache's clock, and its size, its key's among it.
type private CachedValue =
    { Value: byte array
      Until: TimeSpan
      Size: int64 }

/// Values kept under keys for a time, in memory, which the instances of a run, or of a served build, share. It keeps at
/// most `capacity` bytes of keys and values: past that it forgets those that expire soonest, and a value larger than the
/// whole is not kept. `clock` gives the time since some fixed moment, and never goes backwards.
type MemoryCache(capacity: int64, clock: unit -> TimeSpan) =
    let entries = Dictionary<string, CachedValue>(StringComparer.Ordinal)
    /// The entries' keys by when they expire, soonest first.
    let expiring = SortedSet<struct (TimeSpan * string)>(Comparer.Create(fun (struct (until, key)) (struct (until', key')) ->
        match compare until until' with
        | 0 -> StringComparer.Ordinal.Compare(key, key')
        | order -> order))
    let mutable size = 0L

    let remove (key: string) =
        match entries.TryGetValue key with
        | true, entry ->
            entries.Remove key |> ignore
            expiring.Remove(struct (entry.Until, key)) |> ignore
            size <- size - entry.Size
        | _ -> ()

    /// Forgets the entries that expire soonest for as long as `more` says to, given when the soonest does.
    let rec removeSoonest (more: TimeSpan -> bool) =
        if expiring.Count > 0 then
            let struct (until, key) = expiring.Min
            if more until then
                remove key
                removeSoonest more

    let removeExpired () =
        let now = clock ()
        removeSoonest (fun until -> until <= now)

    /// How many bytes of keys and values `nanyx run` keeps.
    static member StandardCapacity = 64L * 1024L * 1024L

    /// A cache that keeps to `StandardCapacity`, by the system's monotonic clock.
    new() = MemoryCache(MemoryCache.StandardCapacity, fun () -> TimeSpan.FromMilliseconds(float Environment.TickCount64))

    member _.Get(key: string) =
        lock entries (fun () ->
            removeExpired ()
            match entries.TryGetValue key with
            | true, entry -> Some entry.Value
            | _ -> None)

    /// Keeps `value` under `key` for `time`, in place of what was kept there; for no time or less, it keeps nothing.
    member _.Set(key: string, value: byte array, time: TimeSpan) =
        lock entries (fun () ->
            removeExpired ()
            remove key
            let entry = { Value = value; Until = clock () + time; Size = int64 (Encoding.UTF8.GetByteCount key + value.Length) }
            if time > TimeSpan.Zero && entry.Size <= capacity then
                removeSoonest (fun _ -> size + entry.Size > capacity)
                entries.[key] <- entry
                expiring.Add(struct (entry.Until, key)) |> ignore
                size <- size + entry.Size)

    member _.Delete(key: string) = lock entries (fun () -> remove key)

/// The runtime's own import for a cache in memory, `nanyx:memorycache`, on which the console and HTTP hosts implement
/// `MemoryCache` (`nanyx/memorycache`) under `nanyx run`. A served program's requests have an instance each and share the
/// cache through these calls; keys and values are UTF-8:
///
/// - `get(key, length) -> i32` keeps the value under the key written in the `length` bytes at `key`, and gives its length
///   in bytes, or -1 when there is none;
/// - `receive(destination)` copies what `get` kept to `destination`, where the program has made room for it;
/// - `set(key, keyLength, value, valueLength, nanoseconds: i64)` keeps the value under the key for that long, in place of
///   what was kept there;
/// - `delete(key, length)` removes what is kept under the key, if anything is.
module MemoryCacheImport =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:memorycache"

    /// Defines `get`, `receive`, `set` and `delete` on `linker`, for one instance, on `cache`: what `get` keeps is this
    /// instance's.
    let define (linker: Linker) (cache: MemoryCache) =
        let kept = ref [||]
        let bytes (memory: Memory) (address: int) (length: int) = memory.GetSpan(int64 address, length).ToArray()
        let text (memory: Memory) (address: int) (length: int) = Encoding.UTF8.GetString(memory.GetSpan(int64 address, length))
        linker.DefineFunction(
            moduleName,
            "get",
            CallerFunc<int, int, int>(fun caller key length ->
                match cache.Get(text (caller.GetMemory "memory") key length) with
                | Some value ->
                    kept.Value <- value
                    value.Length
                | None -> -1))
        linker.DefineFunction(
            moduleName,
            "receive",
            CallerAction<int>(fun caller destination ->
                kept.Value.AsSpan().CopyTo((caller.GetMemory "memory").GetSpan(int64 destination, kept.Value.Length))
                kept.Value <- [||]))
        linker.DefineFunction(
            moduleName,
            "set",
            CallerAction<int, int, int, int, int64>(fun caller key keyLength value valueLength nanoseconds ->
                // A tick is 100 ns. A time of less than one is rounded up to it, so that it isn't none.
                let ticks = if nanoseconds > 0L then max 1L (nanoseconds / 100L) else 0L
                let memory = caller.GetMemory "memory"
                cache.Set(text memory key keyLength, bytes memory value valueLength, TimeSpan.FromTicks ticks)))
        linker.DefineFunction(moduleName, "delete", CallerAction<int, int>(fun caller key length -> cache.Delete(text (caller.GetMemory "memory") key length)))
