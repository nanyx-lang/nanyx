using Consolo;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using Transpiler.Wasm;

internal static partial class CliCommands
{
    /// <summary>
    /// Build a Nanyx package: check every source file the manifest selects, and write its @entry program as a WebAssembly module (.wasm), or as WebAssembly text with --wat.
    /// </summary>
    /// <param name="path">The package's directory or .nyxp manifest; none means the package the current directory is in.</param>
    /// <param name="outputPath">Where to write the program; the default is out/&lt;package name&gt;.wasm (or .wat) beside the manifest.</param>
    /// <param name="wat">Write WebAssembly text (.wat) rather than the binary format (.wasm): the core module, which a component wraps.</param>
    /// <param name="native">Write a native executable for this machine: the program's component compiled ahead of time, with a Wasmtime of its own to run it. It starts at once and needs nothing installed, and runs as sandboxed as under nanyx run, with the current directory as the only directory it can reach. --out names the executable; the component is written beside it.</param>
    /// <param name="core">Write a core module, as nanyx run runs, rather than the WASI 0.3 component that a host with a component root otherwise has written.</param>
    /// <param name="release">Refuse any error. Without it, type and name errors are deferred: the program is written, and reports one if it reaches it.</param>
    /// <param name="timings">Write how long each module took to check to stderr, as a tree of the modules each one imported, and how long the program took to emit. On a terminal, the tree is shown live while the compile runs.</param>
    /// <param name="host">The host to run the package's @entry under, in place of its manifest's host: a host package the compiler ships, such as nanyx.cli.host, or the directory of one. A script names its host with a ::host directive.</param>
    /// <param name="noInline">Compile every call as a call, without inlining: for working on the compiler, to tell whether a misbehaving program is the inliner's doing.</param>
    /// <param name="locked">Refuse to change nanyx.lock: a manifest that asks for something it doesn't lock is an error, as CI wants. Without it, the build chooses versions again and updates nanyx.lock, as nanyx pull does.</param>
    /// <param name="noServer">Run the command in this process, not in the compile server that keeps the compiler warm between commands.</param>
    /// <param name="fresh">Build afresh, rather than leave the output of the last build as it is, which is done while that build said nothing, every file it read reads the same and its output is as it left it.</param>
    [Consolo("build")]
    public static int Build(
        [Consolo("out", Alias = "o")] string? outputPath = null,
        [Consolo("release")] bool release = false,
        [Consolo("locked")] bool locked = false,
        [Consolo("timings")] bool timings = false,
        [Consolo("host")] string? host = null,
        [Consolo("no-inline")] bool noInline = false,
        [Consolo("wat")] bool wat = false,
        [Consolo("core")] bool core = false,
        [Consolo("native")] bool native = false,
        [Consolo("no-server")] bool noServer = false,
        [Consolo("fresh")] bool fresh = false,
        params string[] path)
    {
        // A build that said nothing, of files that all read the same now, whose output is as it left it, is not made
        // again (see `KeptRun`).
        var keeps = !timings && !fresh;
        var options = $"{outputPath}\n{release}\n{locked}\n{host}\n{noInline}\n{wat}\n{core}\n{native}";
        if (keeps && WroteKept("build", path, options))
        {
            return 0;
        }

        int BuildWith(Shell shell) => BuildIn(shell, outputPath, release, path, timings, host, !noInline, wat ? ProgramFormat.Text : ProgramFormat.Binary, locked, core, native: native);
        return ServerClient.TryRun(noServer, out var served) ? served
            : keeps ? KeepingOutputIn(Shell.Process, "build", path, options, host, BuildWith)
            : BuildWith(Shell.Process);
    }

    /// <summary>What <c>nanyx build</c> does, run in <paramref name="shell"/>.</summary>
    internal static int BuildIn(Shell shell, string? outputPath, bool release, string[] path, bool timings = false, string? host = null, bool inlineCalls = true, ProgramFormat format = ProgramFormat.Binary, bool locked = false, bool core = false, bool development = false, bool native = false)
    {
        using var phases = PhaseReport.Start(shell.Error, timings);
        using var checks = ModuleChecks.Start(shell);
        if (!TrySinglePath(shell, path, out var single))
        {
            return UsageError;
        }

        if (native && (core || format == ProgramFormat.Text))
        {
            shell.Error.WriteLine($"--native writes a component compiled to native code, so it can't be given with {(core ? "--core" : "--wat")}.");
            return UsageError;
        }

        // --out names the executable, and the component goes beside it with the extension .wasm, so the two can't share
        // that name.
        if (native && outputPath is not null && Path.GetExtension(outputPath).Equals(".wasm", StringComparison.OrdinalIgnoreCase))
        {
            shell.Error.WriteLine($"With --native, --out names the executable, and its component is written beside it as .wasm: give a name without .wasm, such as {Path.ChangeExtension(outputPath, null)}.");
            return UsageError;
        }

        var refused = outputPath is not null ? "--out" : host is not null ? "--host" : null;
        if (ForEachMember(shell, single, "Built", member => BuildIn(shell with { Kept = null }, null, release, [member], timings, null, inlineCalls, format, locked, core, development, native), refused) is { } project)
        {
            shell.Kept?.Drop();
            return project;
        }

        if (!TryUpdateLockfile(shell, single, locked, out var failed) || !TryFindPackage(shell, single, host, out var package, out failed))
        {
            return failed;
        }

        if (NoProgramInTestPackage(shell, package) is { } testPackage)
        {
            return testPackage;
        }

        // A host with a component root builds a WASI 0.3 component from it, unless a core module is asked for.
        var asComponent = core ? null : PackageModule.asComponent(package);
        var component = asComponent?.Value.Host.Value.Component.Value;
        if (asComponent is not null)
        {
            package = asComponent.Value;
        }

        var build = BuildPackage(shell, package, timings);
        // Only a build that says nothing is kept (see `KeptRun`), and only under a host the compiler ships, whose
        // runner and WIT are the compiler's: another host's are files of its own. A server's client is a second build.
        if (!build.Diagnostics.IsEmpty || ClientOf(package) is not null
            || (package.Host is { } built && ShippedPackages.tryDisplay(built.Value.Directory) is null))
        {
            shell.Kept?.Drop();
        }

        PrintDiagnostics(shell, build.Diagnostics, shell.Out);
        var deferred = !release && ErrorsDeferred(build);
        if (HasErrors(build.Diagnostics) && !deferred)
        {
            return 1;
        }

        var entry = PackageModule.entryResult(build);
        // A package with no @entry whose modules mark defs @component is a library component, built from a root that
        // imports those modules, in the host's world for libraries.
        var library = entry is null && component is not null ? PackageModule.libraryResult(build) : null;
        if (library is not null)
        {
            if (component!.Library is null)
            {
                shell.Error.WriteLine($"{package.Manifest.Name} has @component defs and no @entry, so it is a library component, but its host {package.Host.Value.Package} has no world for libraries: name one in its manifest, as `component = (..., library = \"nanyx:console/library\")`, or build it with --core.");
                return 1;
            }

            // The root is made up, so an error in it is the compiler's; the package's own were printed above.
            if (!library.Value.Diagnostics.IsEmpty)
            {
                PrintDiagnostics(shell, library.Value.Diagnostics, shell.Out);
                if (HasErrors(library.Value.Diagnostics))
                {
                    return 1;
                }
            }

            entry = library;
        }

        if (entry is null)
        {
            // With no program to write, the build is only a check, and errors fail it.
            shell.Out.WriteLine($"{Checked(package)}; it has no {Hosts.shownEntries(package.Host).Replace("`", "")}, so no program was written.");
            return deferred ? 1 : 0;
        }

        // The functions the component exports, from the program's definitions marked @component, in the WIT package
        // the manifest's name and version give.
        var witPackage = ComponentInterface.packageName(package.Manifest.Name, package.Manifest.Version);
        var functions = component is null || entry.Value.Typed is null
            ? FSharpList<ComponentFunction>.Empty
            : ComponentInterface.functions(entry.Value.Typed.Value);
        // And the functions it imports, from its definitions marked @import that it calls.
        var imports = component is null || entry.Value.Typed is null
            ? FSharpList<ComponentFunction>.Empty
            : ComponentInterface.imports(entry.Value.Typed.Value);
        var exports = ListModule.OfSeq(functions.Select(function => Tuple.Create(ComponentInterface.exportName(witPackage, function.Export), function)));
        if (!TryEmitWat(shell, entry.Value, shell.Out, out var wat, new Backend.WasmOptions(false, inlineCalls, release, SourceRoot(package.Manifest.Root), true, false, crashToRuntime: false, dbgToEmbedder: false, exportStart: component is null && package.Host is { } builtUnder && builtUnder.Value.ExportsStart, component: component is null ? null : FSharpOption<ComponentEntry>.Some(library is null ? ComponentEntryModule.ofWorld(component.World) : ComponentEntry.Library), componentExports: exports, yieldAtEveryWait: false, frameDrops: false, showValuesIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty, coverageIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty), deferred, timings))
        {
            return 1;
        }

        if (native && (component is null || library is not null))
        {
            shell.Error.WriteLine(component is null
                ? $"--native needs a host with a component root, and {package.Host?.Value.Package ?? package.Manifest.Name} has none."
                : $"{package.Manifest.Name} is a library component, with no @entry, so it can't be a native executable.");
            return 1;
        }

        // A native build's --out names the executable, and its component is written beside it.
        var outputFile = native && !string.IsNullOrWhiteSpace(outputPath)
            ? Path.ChangeExtension(outputPath!, Extension(format))
            : string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(package.Manifest.Root, "out", package.Manifest.Name + Extension(format))
            : outputPath!;
        var written = component is null || format == ProgramFormat.Text
            ? WriteProgram(shell, wat, format, outputFile, development && entry.Value.Typed is not null && package.Host is { } carrying && carrying.Value.ExportsStart ? ShapeHashes.ofEntry(entry.Value.Typed.Value) : null)
            : WriteComponent(shell, wat, package.Host.Value, library is null ? component.World : component.Library!.Value, witPackage, functions, imports, outputFile);
        if (written is null)
        {
            return 1;
        }

        if (native)
        {
            var executable = string.IsNullOrWhiteSpace(outputPath) ? NativeExecutable.PathFor(shell.FullPath(outputFile)) : shell.FullPath(outputPath!);
            if (!NativeExecutable.TryWrite(shell, shell.FullPath(outputFile), executable))
            {
                return 1;
            }

            written = shell.DisplayPath(executable);
        }

        // The files that run a program built for the host, such as a page and its scripts, go beside the module, and so
        // do the package's static files, such as its stylesheets, for a host that has such files.
        if (library is null && package.Host is { } programHost)
        {
            var directory = Path.GetDirectoryName(shell.FullPath(outputFile))!;
            HostPackages.writeRunner(programHost.Value, HostSettings.all(programHost.Value, package.Manifest.Host), directory, Path.GetFileName(outputFile));
            if (programHost.Value.Runner is not null)
            {
                HostPackages.writeStatic(package.Manifest.Root, directory);
                shell.Kept?.Reads(Path.Combine(package.Manifest.Root, HostPackages.staticDirectory));
            }
        }

        shell.Kept?.Wrote(Path.GetDirectoryName(shell.FullPath(outputFile))!);

        var world = component is null ? null : functions.IsEmpty && imports.IsEmpty && library is null ? component.World : ComponentInterface.qualified(witPackage, ComponentInterface.worldName(functions));
        var kind = world is null ? "" : native ? $", a native executable of {world}" : $", a component of {world}";
        shell.Out.WriteLine($"Built {package.Manifest.Name} ({FileCount(package)}){WithDeferred(deferred, build.Diagnostics)}{kind}: {written}");
        // A server's client is built into its `out` too (see `ServeClient`).
        return library is null && ClientOf(package) is { } client ? BuildClient(shell, package, client) : 0;
    }

    /// <summary>
    /// Writes the program <paramref name="wat"/>, the core module of a component, to <paramref name="outputPath"/> as a
    /// component of <paramref name="hostWorld"/>, a world of <paramref name="host"/>'s component root, and gives the path
    /// as the shell shows it; <c>null</c>, said on the shell's stderr, when it can't be built, with wit-component's
    /// reason. A program that exports <paramref name="functions"/> of its own, or imports <paramref name="imports"/>, is a
    /// component of a world of <paramref name="witPackage"/>'s that includes the host's, whose WIT is written to a wit
    /// directory beside the component.
    /// </summary>
    private static string? WriteComponent(Shell shell, string wat, Host host, string hostWorld, string witPackage, FSharpList<ComponentFunction> functions, FSharpList<ComponentFunction> imports, string outputPath)
    {
        var fullPath = shell.FullPath(outputPath);
        var witDirectory = host.WitDirectory;
        var world = hostWorld;
        if (!functions.IsEmpty || !imports.IsEmpty)
        {
            witDirectory = Path.Combine(Path.GetDirectoryName(fullPath)!, "wit");
            world = ComponentInterface.write(host.WitDirectory, hostWorld, witPackage, functions, imports, witDirectory);
        }

        if (!TryAssemble(shell.Error, wat, out var wasm))
        {
            return null;
        }

        var built = Componentizer.componentize(wasm, witDirectory, world);
        if (built.IsError)
        {
            shell.Error.WriteLine($"The program can't be built as a component of {hostWorld}: {built.ErrorValue}");
            shell.Error.WriteLine("Build it with --core for a core module, as nanyx run runs.");
            return null;
        }

        return WriteOutput(shell, fullPath, path => File.WriteAllBytes(path, built.ResultValue));
    }
}
