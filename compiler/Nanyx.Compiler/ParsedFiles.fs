namespace NyxCompiler

open System.Collections.Concurrent
open Parser.Program

/// A source file as it parses, past its mistakes: its items, the names they declare and its module blocks, its doc
/// comments, and the syntax errors found (see `parseModuleFileWithDocsRecovering`).
type internal RecoveredParse = (Module * DeclaredNames * (ModuleName * SourceSpan) list) * Lazy<FileDocComments> * ParseError list

/// Each source file parsed once for a build. A build reads a file before it checks it, for the module it declares and
/// the defs it marks as entry points (see `PackageModules`) and for the files it imports (see `ParallelChecks`), and then
/// checks it, which starts from its syntax too. What the first of them parsed is kept here, by the file's path with the
/// text it was parsed from, for the others; the check takes it away, since a module's check owns its syntax: its nodes'
/// ids are the module's, and a second check of the file must have nodes of its own.
module internal ParsedFiles =
    let private kept = ConcurrentDictionary<string, string * RecoveredParse>()

    /// How many files are kept before all are let go: a file that is read and never checked, as one of a package an
    /// editor only lists, would otherwise be kept for good.
    let private limit = 1024

    /// The file at `filePath`, whose text is `source`, as it parses: as it was parsed before, if it was parsed from this
    /// text and no check has taken it; kept for whoever asks next.
    let read (filePath: string) (source: string) : RecoveredParse =
        match kept.TryGetValue filePath with
        | true, (text, parsed) when text = source -> parsed
        | _ ->
            let parsed = parseModuleFileWithDocsRecovering filePath source
            if kept.Count >= limit then kept.Clear()
            kept[filePath] <- (source, parsed)
            parsed

    /// Lets go of every file kept: for a process about to give its nodes ids from another start (see
    /// `Compiler.writeCheckedLibrary`), which nodes parsed before then don't have.
    let clear () = kept.Clear()

    /// The file at `filePath`, whose text is `source`, parsed now, whatever is kept of it, which is let go: for a check
    /// whose nodes must have ids given after it starts, as one that writes a package's checked file has (see
    /// `CheckedPackages`).
    let afresh (filePath: string) (source: string) : RecoveredParse =
        kept.TryRemove filePath |> ignore
        parseModuleFileWithDocsRecovering filePath source

    /// The file at `filePath`, whose text is `source`, as it parses, for the one check of it that takes this parse: no
    /// one who asks after it is given the same syntax.
    let take (filePath: string) (source: string) : RecoveredParse =
        match kept.TryRemove filePath with
        | true, (text, parsed) when text = source -> parsed
        | _ -> parseModuleFileWithDocsRecovering filePath source
