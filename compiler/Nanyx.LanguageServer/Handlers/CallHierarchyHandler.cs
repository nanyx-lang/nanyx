using Microsoft.FSharp.Collections;
using Newtonsoft.Json.Linq;
using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using SymbolKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// The call hierarchy (see <see cref="CallHierarchy"/>): the def, local function or context member at the cursor, the
/// defs whose bodies call it, and the defs its body calls, with where each call is written. A call is any name that
/// refers to it, a pipe's or a function passed as a value among them, as Find References finds it: in every file of the
/// package, for a file in one, and of each package under the workspace folders that depends on it, and elsewhere in the
/// document alone. A standard library def is an item, but its own calls are not looked for. Each item carries where its
/// def is declared, by which the server finds it again.
/// </summary>
public sealed class CallHierarchyHandler : CallHierarchyHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;
    private readonly StandardLibrarySource _standardLibrary;
    private readonly WorkspaceIndex _index;
    private readonly ILanguageServerFacade _server;

    public CallHierarchyHandler(
        DocumentStore documents,
        ServerSettings settings,
        StandardLibrarySource standardLibrary,
        WorkspaceIndex index,
        ILanguageServerFacade server)
    {
        _documents = documents;
        _settings = settings;
        _standardLibrary = standardLibrary;
        _index = index;
        _server = server;
    }

    /// <summary>A file searched for calls: its full path, its text and its compile.</summary>
    private sealed record SearchedFile(string Path, string Text, CompileResult Result);

    public override Task<Container<CallHierarchyItem>?> Handle(CallHierarchyPrepareParams request, CancellationToken cancellationToken)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document?.Compiled is not { } compiled)
        {
            return Task.FromResult<Container<CallHierarchyItem>?>(null);
        }

        var files = FilesOf(document);
        var item = CallHierarchy.prepare(
            _settings.TypeNotation, Searched(files), document.FileName, compiled, document.Positions.ToOffset(request.Position));
        return Task.FromResult(item is null || ToItem(item.Value, files) is not { } found ? null : new Container<CallHierarchyItem>(found));
    }

    public override Task<Container<CallHierarchyIncomingCall>?> Handle(CallHierarchyIncomingCallsParams request, CancellationToken cancellationToken)
    {
        if (Resolve(request.Item) is not var (files, symbol))
        {
            return Task.FromResult<Container<CallHierarchyIncomingCall>?>(null);
        }

        var calls = CallHierarchy.incoming(_settings.TypeNotation, Searched(files), symbol)
            .Select(calls => ToItem(calls.Item, files) is { } from
                ? new CallHierarchyIncomingCall { From = from, FromRanges = new Container<Range>(calls.Ranges.Select(span => RangeOf(span, files)).OfType<Range>()) }
                : null)
            .OfType<CallHierarchyIncomingCall>();
        return Task.FromResult<Container<CallHierarchyIncomingCall>?>(new Container<CallHierarchyIncomingCall>(calls));
    }

    public override Task<Container<CallHierarchyOutgoingCall>?> Handle(CallHierarchyOutgoingCallsParams request, CancellationToken cancellationToken)
    {
        if (Resolve(request.Item) is not var (files, symbol))
        {
            return Task.FromResult<Container<CallHierarchyOutgoingCall>?>(null);
        }

        var calls = CallHierarchy.outgoing(_settings.TypeNotation, Searched(files), symbol)
            .Select(calls => ToItem(calls.Item, files) is { } to
                ? new CallHierarchyOutgoingCall { To = to, FromRanges = new Container<Range>(calls.Ranges.Select(span => RangeOf(span, files)).OfType<Range>()) }
                : null)
            .OfType<CallHierarchyOutgoingCall>();
        return Task.FromResult<Container<CallHierarchyOutgoingCall>?>(new Container<CallHierarchyOutgoingCall>(calls));
    }

    /// <summary>
    /// The files searched from <paramref name="document"/>: every file of its package and of the packages under the
    /// workspace folders that depend on it, or the document alone.
    /// </summary>
    private IReadOnlyList<SearchedFile> FilesOf(OpenDocument document) =>
        PackageFilesOf(document.FileName)
        ?? (document.Compiled is { } compiled ? [new SearchedFile(document.FileName, document.Text, compiled)] : []);

    /// <summary>
    /// Every file of the package of the file at <paramref name="file"/> and of the packages under the workspace folders
    /// that depend on it (see <see cref="DocumentStore.CompileWithDependents"/>); <c>null</c> for a file in no package.
    /// </summary>
    private IReadOnlyList<SearchedFile>? PackageFilesOf(string file) =>
        _documents.CompileWithDependents(file, _index.Paths(() => WorkspaceIndex.FoldersOf(_server)))?
            .Select(moduleFile => new SearchedFile(moduleFile.Path, moduleFile.Source, moduleFile.Result))
            .ToList();

    private static FSharpList<Tuple<string, CompileResult>> Searched(IEnumerable<SearchedFile> files) =>
        ListModule.OfSeq(files.Select(file => Tuple.Create(file.Path, file.Result)));

    /// <summary>
    /// The files to search for the calls into and out of <paramref name="item"/>, from the document it is in, if one is
    /// open, or else from the package of its file, and its symbol; <c>null</c> when it is found in none of them.
    /// </summary>
    private (IReadOnlyList<SearchedFile> Files, Symbol Symbol)? Resolve(CallHierarchyItem item)
    {
        if (item.Data is not JObject data || data["file"]?.Value<string>() is not { } file || data["start"]?.Value<int>() is not { } start)
        {
            return null;
        }

        var files = _documents.TryGet(item.Uri) is { } document && document.FileName == file
            ? FilesOf(document)
            : PackageFilesOf(file);
        if (files is null || CallHierarchy.symbolDeclaredAt(Searched(files), file, start, item.Name)?.Value is not { } symbol)
        {
            return null;
        }

        return (files, symbol);
    }

    /// <summary>The editor's item for <paramref name="item"/>; <c>null</c> when it is in no file the editor can open.</summary>
    private CallHierarchyItem? ToItem(CallHierarchy.Item item, IReadOnlyList<SearchedFile> files)
    {
        if (UriOf(item.NameSpan) is not { } uri || RangeOf(item.Span, files) is not { } range || RangeOf(item.NameSpan, files) is not { } name)
        {
            return null;
        }

        var declaration = item.Symbol.Declaration;
        return new CallHierarchyItem
        {
            Name = item.Symbol.Name,
            Kind = item.Symbol.Kind.IsContextMember ? SymbolKind.Method : SymbolKind.Function,
            Detail = item.Type?.Value,
            Uri = uri,
            Range = range,
            SelectionRange = name,
            Data = new JObject { ["file"] = declaration.File, ["start"] = declaration.Start }
        };
    }

    private OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri? UriOf(Parser.Program.SourceSpan span) =>
        SourceLocations.Of(span, _documents, _standardLibrary)?.Uri;

    /// <summary>
    /// Where <paramref name="span"/> is: in the editor's text of its file, if it is open, or else in the text of the file
    /// searched, which a def's span runs over lines of; a name in the standard library is on one line.
    /// </summary>
    private Range? RangeOf(Parser.Program.SourceSpan span, IReadOnlyList<SearchedFile> files)
    {
        if (_documents.TryGetFile(span.File) is (_, var document))
        {
            return document.Positions.ToRange(span.Start, span.End);
        }

        return files.FirstOrDefault(file => file.Path == span.File) is { } searched
            ? new SourcePositions(searched.Text).ToRange(span.Start, span.End)
            : SourceLocations.InFile(span, _standardLibrary)?.Range;
    }

    protected override CallHierarchyRegistrationOptions CreateRegistrationOptions(
        CallHierarchyCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
