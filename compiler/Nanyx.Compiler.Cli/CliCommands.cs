using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using NyxCompiler;
using System.Reflection;
using Transpiler.Wasm;

internal static partial class CliCommands
{
    /// <summary>
    /// Assembles the program <paramref name="wat"/> into <paramref name="wasm"/>; false, said on <paramref name="errors"/>,
    /// when the text can't be assembled, which is a bug in the compiler.
    /// </summary>
    internal static bool TryAssemble(TextWriter errors, string wat, out byte[] wasm)
    {
        try
        {
            wasm = WasmBinary.assemble(wat);
            return true;
        }
        catch (Exception ex) when (ex is WasmBinary.WasmAssemblyError or WatSyntax.WatSyntaxError)
        {
            errors.WriteLine($"Internal error in the compiler, whose WebAssembly can't be assembled ({ex.Message}): report it at https://github.com/nanyx-lang/nanyx/issues");
            wasm = [];
            return false;
        }
    }

    /// <summary>
    /// Writes a build's output to <paramref name="fullPath"/> with <paramref name="write"/>, making its directory if need
    /// be, and gives the path as the shell shows it.
    /// </summary>
    private static string WriteOutput(Shell shell, string fullPath, Action<string> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        write(fullPath);
        return shell.DisplayPath(fullPath);
    }

    /// <summary>
    /// The exit code of a command used wrongly: arguments missing or too many, an option's value not one it takes, or a
    /// path that does not exist. A command exits with 1 when the code it was given has errors or its program fails.
    /// </summary>
    private const int UsageError = 2;

    /// <summary>
    /// Writes the program <paramref name="wat"/> to <paramref name="outputPath"/> in <paramref name="format"/>, making its
    /// directory if need be, and gives the path as the shell shows it; <c>null</c>, said on the shell's stderr, when the
    /// text can't be assembled, which is a bug in the compiler.
    /// </summary>
    private static string? WriteProgram(Shell shell, string wat, ProgramFormat format, string outputPath, FSharpList<string>? shapes = null)
    {
        var fullPath = shell.FullPath(outputPath);
        if (format != ProgramFormat.Binary)
        {
            return WriteOutput(shell, fullPath, path => File.WriteAllText(path, wat));
        }

        return TryAssemble(shell.Error, wat, out var wasm) ? WriteOutput(shell, fullPath, path => File.WriteAllBytes(path, shapes is null ? wasm : WasmBinary.withShapes(shapes, wasm))) : null;
    }

    /// <summary>The extension of a program written in <paramref name="format"/>: <c>.wasm</c>, <c>.wat</c> or <c>.ir</c>.</summary>
    private static string Extension(ProgramFormat format) =>
        format switch
        {
            ProgramFormat.Binary => ".wasm",
            ProgramFormat.Text => ".wat",
            _ => ".ir"
        };

    /// <summary>"Checked greeter (3 files)": what a package build that wrote nothing says.</summary>
    private static string Checked(Package package) => $"Checked {package.Manifest.Name} ({FileCount(package)})";

    /// <summary>
    /// The one path a command was given, or <c>null</c> for none. Paths are taken as a <c>params</c> array only so that
    /// the path can be left out and still be positional.
    /// </summary>
    private static bool TrySinglePath(Shell shell, string[] paths, out string? path)
    {
        path = paths.FirstOrDefault();
        if (paths.Length > 1)
        {
            shell.Error.WriteLine($"{paths.Length} paths were given: give one file, directory or manifest");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The full path of the manifest <paramref name="path"/> names: a .nyxp file, or the manifest of the package a
    /// directory is in, the nearest in it or above it; none means the current directory. What is wrong is written to
    /// stderr, with the exit code it comes to in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindManifest(Shell shell, string? path, out string manifestPath, out int failed)
    {
        manifestPath = string.Empty;
        failed = 0;
        var full = path is null ? shell.Directory : shell.FullPath(path);
        if (File.Exists(full) && full.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase))
        {
            manifestPath = full;
            return true;
        }

        if (!Directory.Exists(full))
        {
            shell.Error.WriteLine($"'{path}' is neither a directory nor a {ManifestModule.extension} manifest");
            failed = UsageError;
            return false;
        }

        var found = ManifestModule.tryFind(full);
        if (found.IsError)
        {
            shell.Error.WriteLine(found.ErrorValue);
            failed = 1;
            return false;
        }

        if (found.ResultValue is null)
        {
            shell.Error.WriteLine($"There is no {ManifestModule.extension} manifest in '{full}' or any directory above it");
            failed = 1;
            return false;
        }

        manifestPath = found.ResultValue.Value;
        return true;
    }

    /// <summary>"1 file", "3 files": how many source files the package has.</summary>
    private static string FileCount(Package package) =>
        package.Sources.Length == 1 ? "1 file" : $"{package.Sources.Length} files";

    /// <summary>
    /// Builds the package, with a stopwatch on stderr naming the file and module the build is on while stderr is a
    /// terminal, and each module's time after it with <paramref name="timings"/> (see <see cref="CompileProgress"/>).
    /// </summary>
    private static PackageBuild BuildPackage(Shell shell, Package package, bool timings)
    {
        using var progress = CompileProgress.Start(shell.Error, $"{package.Manifest.Name} ({FileCount(package)})", shell.DisplayPath, timings);
        var build = PackageModule.buildReporting(progress.Listener, package);
        progress.Finish();
        return build;
    }

    /// <summary>
    /// Compiles a script, as <see cref="Script.compileFile"/> does, with a stopwatch on the shell's stderr while that is
    /// a terminal, and each module's time after it with <paramref name="timings"/> (see <see cref="CompileProgress"/>).
    /// </summary>
    internal static CompileResult CompileScript(Shell shell, string inputFile, bool timings, bool filesInMemory = false)
    {
        using var progress = CompileProgress.Start(shell.Error, shell.DisplayPath(shell.FullPath(inputFile)), shell.DisplayPath, timings);
        // With its files in memory, the script is built from its host's root for that (see `Host.InMemory`).
        var result = filesInMemory
            ? Script.compileFileRehostedMakingIn(FuncConvert.FromFunc<Host, Host>(host => host.InMemory?.Value ?? host), LintRunners.MakerFor(shell.Packages), shell.Packages, progress.Listener, shell.FullPath(inputFile))
            : Script.compileFileMakingIn(LintRunners.MakerFor(shell.Packages), shell.Packages, progress.Listener, shell.FullPath(inputFile));
        progress.Finish();
        return result;
    }

    /// <summary>The manifest of the package whose source file is at <paramref name="path"/>, a full path; null for a script.</summary>
    private static string? ManifestOf(Shell shell, string path) =>
        PackageModule.sourceFilesOf(shell.Packages, path) is not null
        && ManifestModule.tryFind(Path.GetDirectoryName(path)!) is { IsOk: true } found && found.ResultValue is { } manifest
            ? manifest.Value
            : null;

    /// <summary>
    /// Downloads into the package cache the packages from the index that the script <paramref name="inputFile"/> pins
    /// with its <c>::install</c> lines, and the packages they depend on, unless the cache holds them all already (see
    /// <c>Script.pullForRun</c>); false, with each error reported, if they can't be. With <paramref name="listPulled"/>,
    /// as for <c>nanyx pull</c>, it reads the index whatever the cache holds (see <c>Script.pull</c>), and lists each
    /// package on stdout. A file that isn't there is left for its compile to report.
    /// </summary>
    internal static bool TryPullScript(Shell shell, string inputFile, bool listPulled = false)
    {
        var path = shell.FullPath(inputFile);
        if (!File.Exists(path))
        {
            return true;
        }

        var store = PackageStoreModule.downloading(shell.Packages);
        // A file of a package builds as part of it, so the package's lockfile is what's brought up to date, as a build of
        // the package would bring it, rather than a script's pins.
        if (!listPulled && ManifestOf(shell, path) is { } manifest)
        {
            return TryUpdateLockfile(shell, manifest, frozen: false, out _);
        }

        var source = SharedFiles.readText(path);
        var pulled = listPulled ? Script.pull(store, path, source) : Script.pullForRun(store, path, source);
        if (pulled.IsError)
        {
            foreach (var error in pulled.ErrorValue)
            {
                shell.Error.WriteLine($"error: {error}");
            }

            return false;
        }

        if (listPulled)
        {
            foreach (var line in pulled.ResultValue.Lines)
            {
                shell.Out.WriteLine(line);
            }
        }

        PrintWarnings(shell, pulled.ResultValue.Warnings);
        return true;
    }

    /// <summary>Whether a path names a package (its directory or manifest) rather than a file to run as a script.</summary>
    private static bool IsPackagePath(Shell shell, string path) =>
        Directory.Exists(shell.FullPath(path)) || path.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An error, reported, when <paramref name="package"/> is a test package, which has no program to run or build: only
    /// <c>nanyx test</c> builds one. Null for any other package.
    /// </summary>
    private static int? NoProgramInTestPackage(Shell shell, Package package)
    {
        if (!ManifestModule.isTestPackage(package.Manifest))
        {
            return null;
        }

        var why = "It is a test package, which holds the tests of the packages it depends on and no program: run them with `nanyx test`";
        PrintDiagnostics(shell, General(DiagnosticCodes.NothingToRun, package.Manifest.Name, why), shell.Error);
        return 1;
    }

    /// <summary>
    /// A usage error, reported, when <c>--host</c> is given for a script, which names its host with <c>::host</c>; null
    /// when it is not given.
    /// </summary>
    private static int? NoHostForScript(Shell shell, string? host)
    {
        if (host is null)
        {
            return null;
        }

        shell.Error.WriteLine($"`--host` chooses a package's host, and a script names its own with a `::host` directive, as `::host acme.server ../server`, or runs under '{Hosts.consolePackage}' without one: leave out `--host`");
        return UsageError;
    }

    /// <summary>
    /// The package a path names, or the one the shell's directory is in, under the host <paramref name="host"/> names if
    /// it names one (<c>--host</c>), in place of its manifest's; otherwise reports why there is none, or why the host
    /// can't be chosen, and gives the exit code in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindPackage(Shell shell, string? path, string? host, out Package package, out int failed)
    {
        if (!TryFindPackage(shell, path, out package, out failed))
        {
            return false;
        }

        if (host is null)
        {
            return true;
        }

        var chosen = PackageModule.withHost(shell.Packages, shell.Directory, host, package);
        if (chosen.IsError)
        {
            shell.Error.WriteLine($"--host: {chosen.ErrorValue}");
            failed = UsageError;
            return false;
        }

        package = chosen.ResultValue;
        return true;
    }

    /// <summary>
    /// Brings the lockfile of the package a path names, or of the one the shell's directory is in, up to date before it
    /// is built, as <see cref="PackageDependencies.update"/> does: when the manifest asks for something it doesn't lock,
    /// chooses versions again, writes it and downloads what it locks, saying so on stderr. With <paramref name="frozen"/>
    /// (<c>--locked</c>), that is an error. A path that names no package is left for the build to report.
    /// </summary>
    private static bool TryUpdateLockfile(Shell shell, string? path, bool frozen, out int failed)
    {
        failed = 0;
        var full = path is null ? shell.Directory : shell.FullPath(path);
        string? manifestPath = null;
        if (File.Exists(full) && full.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase))
        {
            manifestPath = full;
        }
        else if (Directory.Exists(full) && ManifestModule.tryFind(full) is { IsOk: true } found && found.ResultValue is { } inside)
        {
            manifestPath = inside.Value;
        }

        if (manifestPath is null)
        {
            return true;
        }

        var updated = PackageDependencies.update(PackageStoreModule.downloading(shell.Packages), manifestPath, frozen);
        if (updated.IsError)
        {
            PrintLockFailure(shell, updated.ErrorValue);
            failed = 1;
            return false;
        }

        foreach (var line in updated.ResultValue.Lines)
        {
            shell.Error.WriteLine(line);
        }

        PrintWarnings(shell, updated.ResultValue.Warnings);
        return true;
    }

    /// <summary>
    /// Reports on stderr each of <paramref name="warnings"/>, once, such as a version a build uses that the index has
    /// unlisted (<c>NYX0051</c>); the command goes on.
    /// </summary>
    private static void PrintWarnings(Shell shell, FSharpList<Diagnostic> warnings)
    {
        if (!warnings.IsEmpty)
        {
            PrintDiagnostics(shell, ListModule.Distinct(warnings), shell.Error);
        }
    }

    /// <summary>Reports why a lockfile can't be brought up to date: a version conflict as a diagnostic, and anything
    /// else as errors.</summary>
    private static void PrintLockFailure(Shell shell, LockFailure failure)
    {
        if (failure is LockFailure.NoVersions conflict)
        {
            PrintDiagnostics(shell, ListModule.OfSeq([conflict.Item]), shell.Error);
            return;
        }

        foreach (var error in ((LockFailure.LockErrors)failure).Item)
        {
            shell.Error.WriteLine($"error: {error}");
        }
    }

    /// <summary>
    /// The package a path names, or the one the shell's directory is in; otherwise reports why there is none, and gives
    /// the exit code in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindPackage(Shell shell, string? path, out Package package, out int failed)
    {
        package = null!;
        failed = UsageError;
        if (path is not null && !File.Exists(shell.FullPath(path)) && !Directory.Exists(shell.FullPath(path)))
        {
            shell.Error.WriteLine($"There is no file or directory '{path}'");
            return false;
        }

        var found = PackageModule.findIn(shell.Packages, path is null ? shell.Directory : shell.FullPath(path));
        if (found.IsError)
        {
            foreach (var error in found.ErrorValue)
            {
                shell.Error.WriteLine(error);
            }

            failed = 1;
            return false;
        }

        // Its linter packages run as lint builds, which the CLI can build and run and the compiler's core can't.
        package = PackageModule.withLinters(LintRunners.MakerFor(shell.Packages), found.ResultValue);
        return true;
    }

    /// <summary>
    /// Whether a debug build runs or writes a file's program in spite of its errors: it has errors, and each is a type
    /// or name error the compiler deferred, to be reported if the program reaches it.
    /// </summary>
    private static bool ErrorsDeferred(CompileResult result) =>
        result.Typed is not null && !result.TypeChecked && result.ErrorsDeferred;

    /// <summary>Whether a debug build runs or writes a package's program in spite of its errors, as for a file.</summary>
    private static bool ErrorsDeferred(PackageBuild build) => HasErrors(build.Diagnostics) && build.ErrorsDeferred;

    /// <summary>" with 2 deferred errors" when <paramref name="deferred"/>, to follow what a debug build says it did.</summary>
    private static string WithDeferred(bool deferred, FSharpList<Diagnostic> diagnostics) =>
        deferred ? $" with {DeferredErrors(diagnostics)}" : "";

    /// <summary>"2 deferred errors": the errors among <paramref name="diagnostics"/>, every one of them deferred.</summary>
    private static string DeferredErrors(FSharpList<Diagnostic> diagnostics)
    {
        var count = diagnostics.Count(diagnostic => diagnostic.Severity.IsError);
        return $"{count} deferred error{(count == 1 ? "" : "s")}";
    }

    private static int Execute(Shell shell, string inputFile, Target target, string? outputPath, bool release = false, MemoryCheck memoryCheck = MemoryCheck.Off, bool timings = false, string[]? programArguments = null, bool inlineCalls = true, ProgramFormat format = ProgramFormat.Binary, string[]? allowedDirectories = null, string? profile = null, bool yieldAtEveryWait = false, string? dbgTo = null, bool filesInMemory = false, bool showValues = false, DebugMode? debug = null, RecordMode? record = null, bool noTraces = false)
    {
        if (string.IsNullOrWhiteSpace(inputFile))
        {
            shell.Error.WriteLine("No file was given: give a .nyx file");
            return UsageError;
        }

        if (!File.Exists(shell.FullPath(inputFile)))
        {
            PrintDiagnostics(shell, General(DiagnosticCodes.FileNotFound, inputFile, "There is no file at this path"), shell.Error);
            return UsageError;
        }

        if (target == Target.Parse)
        {
            return RunParse(shell, inputFile);
        }

        if (target == Target.Run)
        {
            return RunScript(shell, inputFile, memoryCheck, timings, programArguments, inlineCalls, allowedDirectories, profile, yieldAtEveryWait, dbgTo, filesInMemory, showValues, debug, record, noTraces);
        }

        // Script mode: the file's :: directives say what a package's manifest would. What it needs is pulled first, as
        // for a run, so that a check or a build needs no `nanyx pull` before it.
        if (!TryPullScript(shell, inputFile))
        {
            return 1;
        }

        var result = CompileScript(shell, inputFile, timings);

        shell.Out.WriteLine($"Phase: {result.Phase}");
        PrintDiagnostics(shell, result.Diagnostics, shell.Out);

        return target switch
        {
            Target.Check => RunCheck(shell, result, inputFile),
            Target.Wasm => RunWasm(shell, result, inputFile, outputPath, release, format),
            _ => UnsupportedTarget(shell, target.ToString())
        };
    }

    /// <summary>
    /// The diagnostics `run` shows: errors and warnings. Info and hints are suggestions for when the code is being
    /// worked on, so `check` and the editor show them, but running a program does not.
    /// </summary>
    private static FSharpList<Diagnostic> WorthStoppingFor(FSharpList<Diagnostic> diagnostics) =>
        ListModule.OfSeq(diagnostics.Where(diagnostic => !diagnostic.Severity.IsInfo && !diagnostic.Severity.IsHint));

    /// <summary>
    /// Writes <paramref name="diagnostics"/> to <paramref name="writer"/>, one of <paramref name="shell"/>'s, with their
    /// files shown as <see cref="Shell.DisplayPath"/> shows them. None is said in so many words only on stdout.
    /// </summary>
    private static void PrintDiagnostics(Shell shell, FSharpList<Diagnostic> diagnostics, TextWriter writer)
    {
        if (diagnostics.IsEmpty)
        {
            if (writer == shell.Out)
            {
                writer.WriteLine("No diagnostics.");
            }

            return;
        }

        // As Rust lays out its errors: the severity, code and headline, then where it is, as editors and terminals
        // link to a place, then the line of source with the span underlined (see `SourceExcerpt`), then the body, the
        // related locations and the suggestions:
        //
        //     error NYX0205: Missing context 'Console'
        //       --> wrapped.nyx:4:3
        //        |
        //      4 |   println("hi")
        //        |   ^^^^^^^
        //        = 'println' requires the context 'Console', which 'wrapped' does not declare: ...
        //
        // A related location, a place that explains the error, is shown the same way under a note with its label:
        //
        //        = note: 'x' is first defined here
        //       --> main.nyx:1:5
        //        |
        //      1 | def x = 1
        //        |     ^
        //
        // On a terminal, the severity, headline and underline are in its colour. In the run's box, only the gutter is
        // dimmed, so diagnostics keep their colours.
        var box = (writer as RunBox.Writer)?.Box;
        writer = box?.Diagnostics ?? writer;
        var colour = box?.InColour ?? Terminal.InColour(writer);
        var sources = new Dictionary<string, string?>();
        var first = true;
        foreach (var diagnostic in diagnostics)
        {
            // A blank line between diagnostics, so each is seen as one.
            if (!first)
            {
                writer.WriteLine();
            }

            first = false;
            // A critical diagnostic, such as a missing file, is an error that stops everything: it is shown as one.
            var severity = diagnostic.Severity.IsCritical ? "error" : diagnostic.Severity.ToString().ToLowerInvariant();
            var escape = colour ? SeverityColour(diagnostic.Severity) : null;
            string Coloured(string text) => escape is null ? text : $"\u001b[{escape}m{text}\u001b[0m";
            writer.WriteLine($"{Coloured($"{severity} {diagnostic.Code}: {Diagnostics.headline(diagnostic)}")}");

            // The gutter is as wide as the widest line number shown, so that every excerpt's bars line up.
            var gutter = new string(' ', new[] { diagnostic.Span?.Value }
                .Concat(diagnostic.Related.Select(related => (Parser.Program.SourceSpan?)related.Item1))
                .Where(span => span is not null)
                .Select(span => (span!.StartLine + 1).ToString().Length)
                .DefaultIfEmpty(0)
                .Max());
            if (diagnostic.Span is not null)
            {
                WritePlace(diagnostic.Span.Value);
            }

            writer.WriteLine($" {gutter} = {diagnostic.Message}");
            foreach (var related in diagnostic.Related)
            {
                writer.WriteLine($" {gutter} = note: {related.Item2}");
                WritePlace(related.Item1);
            }

            foreach (var suggestion in diagnostic.Suggestions)
            {
                writer.WriteLine($" {gutter} = help: {suggestion}");
            }

            // Where `span` is, then its line with the span underlined, if its file can be read.
            void WritePlace(Parser.Program.SourceSpan span)
            {
                if (!sources.TryGetValue(span.File, out var source))
                {
                    source = SourceExcerpt.SourceOf(span.File);
                    sources[span.File] = source;
                }

                writer.WriteLine($" {gutter}--> {FormatLocation(shell, span)}");
                foreach (var line in source is null ? [] : SourceExcerpt.Lines(span, source, Coloured, gutter.Length))
                {
                    writer.WriteLine($" {line}");
                }
            }
        }
    }

    /// <summary>
    /// The diagnostic <paramref name="code"/> about the whole command, not a place in a file, its headline naming
    /// <paramref name="subject"/>, as the one diagnostic to print.
    /// </summary>
    private static FSharpList<Diagnostic> General(DiagnosticCode code, string subject, string message) =>
        ListModule.Singleton(Diagnostics.about(subject, Diagnostics.general(code, message)));

    /// <summary>The ANSI colour a diagnostic of <paramref name="severity"/> is shown in: bold red, yellow or cyan.</summary>
    private static string SeverityColour(Severity severity) =>
        severity.IsError || severity.IsCritical ? "1;31" : severity.IsWarning ? "33" : "36";

    /// <summary>"path/to/file.nyx:3:9": where a span starts, its path as the shell shows it, with lines and columns from 1.</summary>
    private static string FormatLocation(Shell shell, Parser.Program.SourceSpan span) =>
        $"{shell.DisplayPath(span.File)}:{span.StartLine + 1}:{span.StartColumn + 1}";

    /// <summary>
    /// Lowers a successfully type-checked program to WebAssembly text with <paramref name="options"/>, reporting failures
    /// to <paramref name="errors"/>. With <paramref name="errorsDeferred"/>, a program whose errors were all deferred to
    /// traps is lowered too. With <paramref name="timings"/>, how long the lowering took goes to the shell's stderr,
    /// after the modules' times (see <see cref="CompileProgress"/>).
    /// </summary>
    private static bool TryEmitWat(
        Shell shell, CompileResult result, TextWriter errors, out string wat, CodeGen.WasmOptions options, bool errorsDeferred = false, bool timings = false)
    {
        wat = string.Empty;

        if (result.Typed is null || (HasErrors(result.Diagnostics) && !errorsDeferred))
        {
            return false;
        }

        // What the backend cannot compile is reported where it is written, like any other error.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var emitted = CodeGen.tryTranspileTypedModuleWith(options, result.Typed.Value);
        if (timings)
        {
            shell.Error.WriteLine($"Emitted the program in {stopwatch.Elapsed.TotalSeconds:0.000}s");
        }

        if (emitted.IsError)
        {
            PrintDiagnostics(shell, ListModule.OfSeq(new[] { emitted.ErrorValue }), errors);
            return false;
        }

        wat = emitted.ResultValue;
        return true;
    }

    private static bool HasErrors(FSharpList<Diagnostic> diagnostics)
    {
        return diagnostics.Any(Diagnostics.isError);
    }

    private static int UnsupportedTarget(Shell shell, string target)
    {
        shell.Error.WriteLine($"Unknown target '{target}'");
        return UsageError;
    }
}
