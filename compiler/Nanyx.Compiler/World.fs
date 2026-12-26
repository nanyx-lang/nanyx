namespace NyxCompiler

open System
open System.Text
open Parser.Program
open Nanyx.Engine

/// A source file as it parses, past its mistakes: its items, the names they declare and its module blocks, its doc
/// comments, and the syntax errors found (see `parseModuleFileWithDocsRecovering`).
type internal RecoveredParse = (Module * DeclaredNames * (ModuleName * SourceSpan) list) * Lazy<FileDocComments> * ParseError list

/// A file as the engine keeps its parse: the file, the text it was parsed from, and the parse.
type internal ParsedText =
    { Path: string
      Source: string
      Parse: RecoveredParse }

/// A world: what reads a file's text, and the engine that keeps what is worked out from what it read (see Step
/// 2.5.3, in The compiler's architecture). The text of a file is an input of the engine, which has one value at a
/// time, so two readers that may give two texts for a file, as the disk and an editor do, are two worlds.
///
/// It asks one question so far, `Parsed`. A build reads a file before it checks it, for the module it declares and
/// the defs it marks as entry points (see `PackageModules`) and for the files it imports (see `ParallelChecks`), and
/// then checks it, which starts from its syntax too. Each is given the same parse, and so is a later check of the
/// file from the same text: its nodes' ids are the file's, whichever check reads them.
///
/// Its engine gives no asking up when a text changes (see `Engine.GivesUp`), unless `givesUp` is set: a process
/// holds many compilations at once, each of files of its own.
[<Sealed>]
type internal World(read: string -> string, givesUp: bool) =
    /// How many files' parses are kept before all are let go: a file that is read and never checked, as one of a
    /// package an editor only lists, would otherwise be kept for good. The engine drops nothing by itself.
    static let limit = 4096
    static let parse (path: string) (source: string) : RecoveredParse = parseModuleFileWithDocsRecovering path source

    let text = Input<string, string>("Text", Key.text, Fingerprint.ofText, read)

    /// A parse is written as its file and the text it is of, so its fingerprint is the text's and nothing of the
    /// tree is written out to make one. Read back, it is parsed again.
    let form: Form<ParsedText> =
        { Bytes = fun parsed -> Encoding.UTF8.GetBytes(parsed.Path + "\n" + parsed.Source)
          OfBytes =
            fun bytes ->
                let written = Encoding.UTF8.GetString bytes
                let path, source = written.Substring(0, written.IndexOf '\n'), written.Substring(written.IndexOf '\n' + 1)
                { Path = path; Source = source; Parse = parse path source } }

    let parsed =
        Question<string, ParsedText>("Parsed", Key.text, form, fun asker path ->
            let source = asker.Read(text, path)
            { Path = path; Source = source; Parse = parse path source })

    let mutable engine = Engine(GivesUp = givesUp)
    let told = Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal)

    new(read) = World(read, false)

    member _.Engine = engine

    /// The file at `path`, whose text is `source`, as it parses, parsed now and kept by nobody: for a check whose
    /// nodes must have ids given after it starts, as one that writes a package's checked file has (see
    /// `CheckedPackages`), and for source that is no file's.
    static member ParsedAfresh(path: string, source: string) : RecoveredParse = parse path source

    /// The file at `path`, whose text in this world is `source`, as it parses: as it was parsed before, if the world
    /// had that text for it. A caller that tells the world another text for the file than the last did has it
    /// parsed again; two that tell it two at once are each given the parse of their own.
    member this.Parsed(path: string, source: string) : RecoveredParse =
        if not (IO.Path.IsPathRooted path) then parse path source
        else
            if told.TryAdd(path, 0uy) && told.Count > limit then this.Forget()
            let engine = engine
            engine.Set(text, path, source)
            let answer = engine.Ask(parsed, path)
            // Another caller told the world another text between the two lines above.
            if String.Equals(answer.Source, source) then answer.Parse else parse path source

    /// Lets go of everything the world keeps: for a process about to give its nodes ids from another start (see
    /// `Compiler.writeCheckedLibrary`), which nodes parsed before then don't have.
    member _.Forget() =
        told.Clear()
        engine <- Engine(GivesUp = givesUp)

module internal World =
    /// The world of the files on disk, which every compilation of the process parses in for now: a compilation is
    /// given a world of its own reader's when its checks are asked of one.
    let disk = World(SharedFiles.readText)
