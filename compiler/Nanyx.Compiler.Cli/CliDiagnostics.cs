using Microsoft.FSharp.Collections;
using NyxCompiler;

/// <summary>Printing diagnostics, as Rust lays out its errors, for every command.</summary>
internal static partial class CliCommands
{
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

    /// <summary>
    /// Reports on stderr, before a command compiles, that the checked library beside the compiler is another build's
    /// (<c>NYX0313</c>), so that the compile checks the standard library from its source; the command goes on.
    /// </summary>
    private static void WarnOfCheckedLibrary(Shell shell) => PrintWarnings(shell, Compiler.checkedLibraryWarnings());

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
}
