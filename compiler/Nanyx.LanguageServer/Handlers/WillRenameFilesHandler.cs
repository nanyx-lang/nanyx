using Microsoft.FSharp.Collections;
using NyxCompiler.Refactorings;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Moving a <c>.nyx</c> file, or a folder of them, in the editor (<c>workspace/willRenameFiles</c>): the edits that keep
/// every import of a moved file by its path finding it, and a moved file's own imports finding theirs, searched for in
/// every <c>.nyx</c> file under the workspace folders, an open file as the editor has it (see
/// <c>NyxCompiler.Refactorings.MoveFile</c>). The editor makes them before it moves the files. A move the refactoring
/// refuses makes no edits, and says why in a warning; the files are moved all the same.
/// </summary>
public sealed class WillRenameFilesHandler : WillRenameFilesHandlerBase
{
    private readonly WorkspaceIndex _index;
    private readonly DocumentStore _documents;
    private readonly ILanguageServerFacade _server;

    public WillRenameFilesHandler(WorkspaceIndex index, DocumentStore documents, ILanguageServerFacade server)
    {
        _index = index;
        _documents = documents;
        _server = server;
    }

    public override Task<WorkspaceEdit?> Handle(WillRenameFilesParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private WorkspaceEdit? Compute(WillRenameFilesParams request)
    {
        var moves = request.Files
            .Where(file => IsFile(file.OldUri) && IsFile(file.NewUri))
            .SelectMany(file => Moved(DocumentStore.FileNameOf(file.OldUri), DocumentStore.FileNameOf(file.NewUri)))
            .ToList();
        if (moves.Count == 0)
        {
            return null;
        }

        // Every file under the workspace folders, an open one as the editor has it, and each moved file, wherever it is.
        var texts = new Dictionary<string, string>(DocumentStore.FilePaths);
        foreach (var (path, text, _) in _index.Files(() => WorkspaceIndex.FoldersOf(_server)))
        {
            texts[path] = text;
        }

        foreach (var (path, _) in moves.Where(move => !texts.ContainsKey(move.Old) && File.Exists(move.Old)))
        {
            texts[path] = NyxCompiler.SharedFiles.readText(path);
        }

        foreach (var path in texts.Keys.ToList())
        {
            if (_documents.TryGetFile(path) is var (_, document))
            {
                texts[path] = document.Text;
            }
        }

        var result = MoveFile.edits(
            ListModule.OfSeq(texts.Select(entry => Tuple.Create(entry.Key, entry.Value))),
            ListModule.OfSeq(moves.Select(move => Tuple.Create(move.Old, move.New))));
        if (result.IsError)
        {
            _server.Window.ShowWarning($"Nanyx: the imports of the moved files weren't changed: {result.ErrorValue}");
            return null;
        }

        var changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>();
        foreach (var (path, edits) in result.ResultValue)
        {
            var positions = new SourcePositions(texts[path].ReplaceLineEndings("\n"));
            var uri = _documents.TryGetFile(path)?.Uri ?? DocumentUri.FromFileSystemPath(path);
            changes[uri] = edits.Select(edit => new TextEdit { Range = positions.ToRange(edit.Span.Start, edit.Span.End), NewText = edit.NewText }).ToList();
        }

        return changes.Count == 0 ? null : new WorkspaceEdit { Changes = changes };
    }

    /// <summary>
    /// Whether <paramref name="uri"/> is a <c>file:</c> URI. A relative one, as a bare path such as <c>/tmp/a.nyx</c>
    /// is read on Linux, has no scheme, and asking for it throws.
    /// </summary>
    private static bool IsFile(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeFile;

    /// <summary>
    /// The files moving <paramref name="from"/> to <paramref name="to"/> moves: the file, or each <c>.nyx</c> file
    /// in the folder, at any depth, to the same place in the new folder.
    /// </summary>
    private static IEnumerable<(string Old, string New)> Moved(string from, string to) =>
        Directory.Exists(from)
            ? Directory.EnumerateFiles(from, "*.nyx", SearchOption.AllDirectories).Select(file => (file, Path.Combine(to, Path.GetRelativePath(from, file))))
            : from.EndsWith(".nyx", StringComparison.OrdinalIgnoreCase) ? [(from, to)] : [];

    protected override WillRenameFilesRegistrationOptions CreateRegistrationOptions(
        FileOperationsWorkspaceClientCapabilities capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            Filters = new Container<FileOperationFilter>(
                new FileOperationFilter { Scheme = "file", Pattern = new FileOperationPattern { Glob = "**/*.nyx", Matches = FileOperationPatternKind.File } },
                new FileOperationFilter { Scheme = "file", Pattern = new FileOperationPattern { Glob = "**", Matches = FileOperationPatternKind.Folder } })
        };
}
