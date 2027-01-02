namespace Nanyx.Runtime

open System.Reflection
open System.Runtime.InteropServices
open Wasmtime

/// What of Wasmtime's own API the compiler calls for a `Config`, where wasmtime-dotnet has no way to say it.
module private WasmtimeConfig =
    /// `WASMTIME_STRATEGY_WINCH`.
    let winch = 2uy

    [<DllImport("wasmtime")>]
    extern void wasmtime_config_strategy_set(nativeint config, byte strategy)

/// The stacks a program runs on. Wasmtime runs WebAssembly on the native stack of the thread that calls into it, and
/// stops a program that recurses too deeply once it has used `guestStack` bytes of it, with a `StackOverflow` trap
/// (see `WasmRunner.trapped`). That check only comes first if the thread has more stack than that left. Otherwise the
/// program reaches the end of the thread's stack first, which Linux and macOS turn into the same trap, but which on
/// Windows stops the whole process (0xC00000FD, #2708). So a program runs on a thread of its own, of `threadStack`
/// bytes, well past the guest's limit, whichever thread called it: Windows gives its main thread 1 MB.
module ProgramStack =
    /// How much stack a program may use before it runs out: Wasmtime's own default, set here so that `threadStack`
    /// is sure to be past it.
    let guestStack = 512 * 1024

    /// The stack of the thread a program runs on: the guest's, and room past it for the runtime's own calls, the host
    /// functions a program calls among them.
    let threadStack = 8 * 1024 * 1024

    /// `config` with the guest's stack limit, `guestStack`.
    let configured (config: Config) : Config = config.WithMaximumStackSize guestStack

    /// Which of Wasmtime's compilers turns a program's WebAssembly into this machine's code.
    type Compiler =
        /// One pass over the WebAssembly, optimising nothing: several times faster to compile, and its code somewhat
        /// slower to run.
        | Winch
        /// The optimising compiler.
        | Cranelift

    /// The compiler a program the compiler runs itself is compiled with, by `run`, `test` and the commands that
    /// watch: Winch, since such a program is compiled again after every edit, and how long that takes is what a
    /// development build is judged by (see The principle, in The compiler's architecture). On a 10,000-line program
    /// Winch takes 0.08 s where Cranelift takes 0.3 s. Cranelift where Winch can't be used: on a machine that is not
    /// x86-64, where Winch has not been tried with the tail calls every program makes, and where the environment
    /// variable `NANYX_WASM_COMPILER` is `cranelift`.
    let compiler : Compiler =
        let asked = System.Environment.GetEnvironmentVariable "NANYX_WASM_COMPILER"
        let cranelift = System.String.Equals(asked, "cranelift", System.StringComparison.OrdinalIgnoreCase)
        if not cranelift && RuntimeInformation.ProcessArchitecture = Architecture.X64 then Winch else Cranelift

    /// `config`, which wasmtime-dotnet can ask only for Cranelift, asked for Winch through Wasmtime's own API, and for
    /// the tail calls Winch leaves off unless it is asked.
    let private withWinch (config: Config) : Config =
        let handle = config.GetType().GetProperty("NativeHandle", BindingFlags.NonPublic ||| BindingFlags.Instance)
        WasmtimeConfig.wasmtime_config_strategy_set((handle.GetValue config :?> SafeHandle).DangerousGetHandle(), WasmtimeConfig.winch)
        config.WithTailCalls true

    /// A new engine for a program the compiler runs, with the guest's stack limit, configured by `configure` too. Its
    /// modules are compiled by `compiler`.
    let engine (configure: Config -> Config) : Engine =
        let config = configured (new Config())
        new Engine(configure (match compiler with Winch -> withWinch config | Cranelift -> config))

    /// A new engine whose modules are compiled by Cranelift, optimising: for a module that is compiled once and kept,
    /// as a linter's is, or whose running is what is measured, as a profiled program's is.
    let optimisingEngine (configure: Config -> Config) : Engine = new Engine(configure (configured (new Config())))

    /// Moves `engine`'s epoch on after `due`, and then every `period`, until it is disposed of, which waits for a tick
    /// under way to end. A timer's tick runs on a thread of the pool, and a timer disposed of does not wait for one
    /// that has begun: it would go on to move the epoch of an engine that has been disposed of since, which ends the
    /// process.
    let ticking (engine: Engine) (due: System.TimeSpan) (period: System.TimeSpan) : System.IDisposable =
        let timer = new System.Threading.Timer((fun _ -> engine.IncrementEpoch()), null, due, period)
        { new System.IDisposable with
            member _.Dispose() =
                use ended = new System.Threading.ManualResetEvent(false)
                if timer.Dispose ended then ended.WaitOne() |> ignore }

    /// Runs `action`, which runs a program, on a thread with a stack of `threadStack` bytes, waiting for it, and gives
    /// its result or raises what it raised.
    let run (action: unit -> 'T) : 'T = Nanyx.LargeStack.runWithStack threadStack action
