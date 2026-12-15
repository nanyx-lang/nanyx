using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using Microsoft.FSharp.Core;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// The compiler as the page calls it: Nanyx source in, the program's WebAssembly binary and its diagnostics out, with
/// how long each stage took.
/// </summary>
public static partial class BrowserCompiler
{
    public static void Main()
    {
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/>, relative to where the compiler looks for the files
    /// it has beside it: the checked library and the shipped packages.
    /// </summary>
    [JSExport]
    public static void AddFile(string path, byte[] bytes)
    {
        var full = System.IO.Path.Combine(System.AppContext.BaseDirectory, path);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, bytes);
    }

    /// <summary>
    /// Where a page's program is, as far as the compiler is concerned: a script of its own, in a directory of the
    /// runtime's in-memory file system that holds nothing else, so that it imports only the standard library and the
    /// packages its directives name.
    /// </summary>
    private const string ScriptPath = "/playground/main.nyx";

    /// <summary>
    /// Where the packages a script's directives name are found: none but those the compiler ships, since a page
    /// downloads no others, read from the compiler's own copies, which a page has no need to pack.
    /// </summary>
    private static readonly PackageStore Store = SeededPackages.inMemory("/playground/cache", "/playground/index", GitHub.unsupported);

    /// <summary>
    /// Makes the linters of the linter packages a page's program turns on, <c>::linter nanyx.lint</c>, which run with the
    /// browser's WebAssembly engine (see <see cref="BrowserLinter"/>).
    /// </summary>
    private static readonly FSharpFunc<LinterPackage, FSharpResult<Linter, string>> MakeLinter =
        FuncConvert.FromFunc((LinterPackage linter) => LintBuilds.make(Store, BrowserLinter.Runner, linter));

    /// <summary>
    /// How a page's program is compiled: its start exported, so that the runner calls it once it can read the module's
    /// memory, and what its <c>dbg</c>s print given to the page, apart from what it writes.
    /// </summary>
    private static readonly Backend.WasmOptions Options =
        new(checkMemory: false, @inline: true, release: false, sourceRoot: FSharpOption<string>.None, places: false, probes: false, crashToRuntime: false, dbgToEmbedder: true, exportStart: true, component: null, componentExports: Microsoft.FSharp.Collections.FSharpList<System.Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, frameCopies: false, showValuesIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty, coverageIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty);

    /// <summary>
    /// Where a page's program of several files is: a package, its manifest at the top of a directory of the runtime's
    /// in-memory file system that holds nothing else, emptied before each compile, so that its files are the page's
    /// alone.
    /// </summary>
    private const string PackageRoot = "/program";

    /// <summary>
    /// <see cref="CompileFiles"/> for a program of one file, <c>main.nyx</c>, whose text is <paramref name="source"/>.
    /// </summary>
    [JSExport]
    public static string Compile(string source) => CompileFiles(["main.nyx"], [source]);

    /// <summary>
    /// Compiles a program of the files <paramref name="paths"/>, relative paths such as <c>greeter.nyxp</c> and
    /// <c>src/main.nyx</c>, whose texts are <paramref name="texts"/>, in the same order: a package when one of them is a
    /// manifest at the top, built as <c>nanyx build</c> builds it, else a script of one file, compiled as
    /// <c>nanyx build</c> compiles one. Either runs under the playground host, <c>nanyx.playground.host</c>: a package
    /// in place of the host its manifest names, as <c>--host</c> puts it, since the page runs no other; a script unless
    /// its <c>::host</c> names another. Gives a JSON object: <c>wasm</c>, the binary in base 64 (absent when there are
    /// errors), <c>diagnostics</c>, each named by its file in a package, and <c>checkMs</c>, <c>emitMs</c> and
    /// <c>assembleMs</c>, the times of parsing and checking, lowering to WebAssembly text, and assembling the binary, and
    /// <c>wat</c>, the WebAssembly text the binary is assembled from (absent when there is none). The module exports its
    /// start, as <c>__nanyx_start</c>, for the playground host's runner to call.
    /// </summary>
    [JSExport]
    public static string CompileFiles(string[] paths, string[] texts)
    {
        var stopwatch = Stopwatch.StartNew();
        var program = CompileProgram(paths, texts);
        var checkMs = stopwatch.Elapsed.TotalMilliseconds;
        var diagnostics = program.Diagnostics.Select(d => (program.IsPackage && FileOf(d) is { } file ? $"{file}: " : "") + $"{d.Code}: {Diagnostics.oneLine(d)}").ToList();
        diagnostics.InsertRange(0, program.Problems);
        string? wasm = null, wat = null;
        double emitMs = 0, assembleMs = 0;
        if (program.Entry is { } entry && program.Problems.Length == 0 && !program.Diagnostics.Any(Diagnostics.isError))
        {
            stopwatch.Restart();
            var emitted = CodeGen.tryTranspileTypedModuleWith(Options, entry);
            emitMs = stopwatch.Elapsed.TotalMilliseconds;
            if (emitted.IsError)
            {
                diagnostics.Add($"{emitted.ErrorValue.Code}: {Diagnostics.oneLine(emitted.ErrorValue)}");
            }
            else
            {
                stopwatch.Restart();
                wat = emitted.ResultValue;
                wasm = System.Convert.ToBase64String(WasmBinary.assemble(wat));
                assembleMs = stopwatch.Elapsed.TotalMilliseconds;
            }
        }

        return JsonSerializer.Serialize(new CompileOutcome(wasm, diagnostics.ToArray(), checkMs, emitMs, assembleMs, wat), OutcomeJson.Default.CompileOutcome);
    }

    /// <summary>
    /// <see cref="CheckFiles"/> for a program of one file, <c>main.nyx</c>, whose text is <paramref name="source"/>.
    /// </summary>
    [JSExport]
    public static string Check(string source) => CheckFiles(["main.nyx"], [source]);

    /// <summary>
    /// Checks a program's files as <see cref="CompileFiles"/> does, without writing WebAssembly, for an editor to show
    /// their diagnostics as the code is typed; and gives a JSON object whose <c>diagnostics</c> are each one's
    /// <c>code</c>, <c>headline</c>, <c>body</c>, whether it is an <c>error</c>, and <c>file</c>, <c>from</c> and
    /// <c>to</c>, the file of <paramref name="paths"/> it is in and where it is in that file's text, or none for one
    /// elsewhere, as in a package the program imports. A problem with the files themselves, such as two scripts and no
    /// manifest, is a diagnostic with no code and no place.
    /// </summary>
    [JSExport]
    public static string CheckFiles(string[] paths, string[] texts)
    {
        var program = CompileProgram(paths, texts);
        var problems = program.Problems.Select(problem => new EditorDiagnostic("", problem, "", true, null, null, null));
        var diagnostics =
            program.Diagnostics
                .Select(d =>
                {
                    var file = FileOf(d);
                    var index = file is null ? -1 : System.Array.IndexOf(paths, file);
                    var length = index < 0 ? 0 : texts[index].Length;
                    var inSource = index >= 0 && d.Span.Value.Start >= 0;
                    int? from = inSource ? System.Math.Min(d.Span.Value.Start, length) : null;
                    int? to = inSource ? System.Math.Min(System.Math.Max(d.Span.Value.End, d.Span.Value.Start), length) : null;
                    return new EditorDiagnostic(d.Code, Diagnostics.headline(d), d.Message, Diagnostics.isError(d), index < 0 ? null : file, from, to);
                });
        return JsonSerializer.Serialize(new CheckOutcome(problems.Concat(diagnostics).ToArray()), OutcomeJson.Default.CheckOutcome);
    }

    /// <summary>
    /// A program's files compiled: its diagnostics, the typed module of its entry, if it has one, whether it is a
    /// package, and the problems with the files themselves, which stop it compiling.
    /// </summary>
    private sealed record CompiledProgram(Diagnostic[] Diagnostics, TypedModule? Entry, bool IsPackage, string[] Problems);

    /// <summary>The page's own files: each program file's path in the in-memory file system, by its path in the page.</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> PageFiles = new();

    /// <summary>
    /// The file of the page's program a diagnostic is in, by its path in the page, or none for one elsewhere, as in the
    /// prelude or a package the program imports.
    /// </summary>
    private static string? FileOf(Diagnostic diagnostic) =>
        FSharpOption<Parser.Program.SourceSpan>.get_IsSome(diagnostic.Span) && PageFiles.TryGetValue(diagnostic.Span.Value.File, out var file) ? file : null;

    /// <summary>
    /// Compiles a program's files (see <see cref="CompileFiles"/>): a script, at <see cref="ScriptPath"/>'s place, or a
    /// package, written under <see cref="PackageRoot"/> and built from there.
    /// </summary>
    private static CompiledProgram CompileProgram(string[] paths, string[] texts)
    {
        PageFiles.Clear();
        var bad = paths.FirstOrDefault(path => !IsRelativeFile(path));
        if (bad is not null || paths.Length != texts.Length || paths.Distinct().Count() != paths.Length)
        {
            var why = bad is not null ? $"The file name '{bad}' isn't a relative path inside the program." : "The program names a file twice.";
            return new([], null, false, [why]);
        }

        var manifests = paths.Where(path => !path.Contains('/') && path.EndsWith(ManifestModule.extension, System.StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length == 0)
        {
            if (paths.Length != 1)
            {
                return new([], null, false, [$"A program of several files is a package, and needs a manifest, a {ManifestModule.extension} file beside its src folder."]);
            }

            PageFiles[ScriptPath] = paths[0];
            var result = Script.compileUnder(Hosts.playgroundPackage, MakeLinter, Store, ScriptPath, texts[0]);
            return new(result.Diagnostics.ToArray(), FSharpOption<TypedModule>.get_IsSome(result.Typed) ? result.Typed.Value : null, false, []);
        }

        if (manifests.Length > 1)
        {
            return new([], null, true, [$"A package has one manifest, and this one has {manifests.Length}: {string.Join(", ", manifests)}."]);
        }

        if (System.IO.Directory.Exists(PackageRoot))
        {
            System.IO.Directory.Delete(PackageRoot, recursive: true);
        }

        for (var i = 0; i < paths.Length; i++)
        {
            var full = System.IO.Path.Combine(PackageRoot, paths[i]);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllText(full, texts[i]);
            PageFiles[full] = paths[i];
        }

        var found = PackageModule.findIn(Store, System.IO.Path.Combine(PackageRoot, manifests[0]));
        var hosted = found.IsError
            ? FSharpResult<Package, string>.NewError(string.Join("\n", found.ErrorValue))
            : PackageModule.withHost(Store, PackageRoot, Hosts.playgroundPackage, PackageModule.withLinters(MakeLinter, found.ResultValue));
        if (hosted.IsError)
        {
            return new([], null, true, hosted.ErrorValue.Split('\n'));
        }

        var build = PackageModule.build(hosted.ResultValue);
        var entry = PackageModule.entryResult(build);
        var typed = entry is not null && FSharpOption<TypedModule>.get_IsSome(entry.Value.Typed) ? entry.Value.Typed.Value : null;
        var problems = entry is null ? [$"{hosted.ResultValue.Manifest.Name} has no `@entry`, so there is nothing to run."] : System.Array.Empty<string>();
        return new(build.Diagnostics.ToArray(), typed, true, problems);
    }

    /// <summary>Whether <paramref name="path"/> names a file inside a program: relative, by <c>/</c>, with no <c>.</c> or <c>..</c> part.</summary>
    private static bool IsRelativeFile(string path) =>
        path.Length > 0 && !path.Contains('\\') && !path.StartsWith('/') && !path.Contains(':') && path.Split('/').All(part => part is not ("" or "." or ".."));
}

public sealed record CompileOutcome(string? wasm, string[] diagnostics, double checkMs, double emitMs, double assembleMs, string? wat);

/// <summary>
/// A diagnostic as the editor shows it: its code, headline and body, and the file it is in and where it is in that file,
/// if it is in one of the program's.
/// </summary>
public sealed record EditorDiagnostic(string code, string headline, string body, bool error, string? file, int? from, int? to);

public sealed record CheckOutcome(EditorDiagnostic[] diagnostics);

[System.Text.Json.Serialization.JsonSerializable(typeof(CompileOutcome))]
[System.Text.Json.Serialization.JsonSerializable(typeof(CheckOutcome))]
internal sealed partial class OutcomeJson : System.Text.Json.Serialization.JsonSerializerContext
{
}
