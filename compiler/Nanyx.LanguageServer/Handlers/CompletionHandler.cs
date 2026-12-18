using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TextEdit = OmniSharp.Extensions.LanguageServer.Protocol.Models.TextEdit;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Offers the names in scope at the cursor, with their types, the members of the contexts in scope there, and the
/// language's keywords, what fits the type expected at the cursor first (see <see cref="FitRank"/>); after a dot, the fields
/// of a record or the names under a prefix (an import's alias, a type's attached definitions); where a <c>with</c>
/// names the fields it updates, the fields of the record (see <see cref="CompletionContext.UpdatedPath"/>); and in an import, the
/// standard library's modules and the files beside the document (see <see cref="ImportPaths"/>); after a <c>#</c>, the tags
/// the code there expects (see <see cref="Tags"/>); and on a script's
/// <c>::install</c> or <c>::host</c> line, the packages the index lists (see <see cref="Packages"/>), then the versions of
/// the package it names (see <see cref="Versions"/>). Completion is asked
/// for while the user types, when the text often does not parse, so these come from the document's last compile that
/// was typed, at the place there nearest the cursor (see <see cref="OpenDocument.NearestInLastGood"/>): a name
/// declared since is not offered until the text parses again. Nothing is offered in a comment or a string, or where a
/// <c>def</c> names something new. A name declared with a doc comment has it as its documentation. A <c>.nyxp</c>
/// manifest is offered its fields, a host's settings, tags and a dependency's versions instead, read from its text (see
/// <see cref="ManifestItems"/>).
/// </summary>
public sealed class CompletionHandler : CompletionHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;
    private readonly StandardLibrarySource _standardLibrary;

    public CompletionHandler(DocumentStore documents, ServerSettings settings, StandardLibrarySource standardLibrary)
    {
        _documents = documents;
        _settings = settings;
        _standardLibrary = standardLibrary;
    }

    public override Task<CompletionList> Handle(CompletionParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    // Every item is sent complete, so there is nothing left to resolve.
    public override Task<CompletionItem> Handle(CompletionItem request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private CompletionList Compute(CompletionParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document is null)
        {
            return new CompletionList();
        }

        var text = document.Positions.NormalizedText;
        var cursor = document.Positions.ToOffset(request.Position);
        if (document.IsManifest)
        {
            return ManifestItems(document, cursor);
        }

        if (CompletionContext.ImportPathAt(text, cursor) is { } import)
        {
            return ImportPaths(request.TextDocument.Uri, document, import, cursor);
        }

        if (CompletionContext.DirectiveVersionAt(text, cursor) is { } version)
        {
            return Versions(document, version, cursor);
        }

        if (CompletionContext.DirectivePackageAt(text, cursor) is { } package)
        {
            return Packages(document, package, cursor);
        }

        var wordStart = CompletionContext.WordStart(text, cursor);
        if (CompletionContext.StartsShorthandMember(text, wordStart))
        {
            return ShorthandMembers(document, wordStart);
        }

        if (CompletionContext.MemberPath(text, wordStart) is { } path)
        {
            return Members(request.TextDocument.Uri, document, path, wordStart - 1 - string.Join('.', path).Length);
        }

        if (CompletionContext.PipedPath(text, wordStart) is { } piped)
        {
            return PipeTargets(request.TextDocument.Uri, document, piped, wordStart);
        }

        if (CompletionContext.UpdatedPath(text, wordStart) is { } updated)
        {
            return Members(request.TextDocument.Uri, document, updated.Path, updated.Start, fieldsOnly: true);
        }

        if (CompletionContext.TagAt(text, wordStart) is { } tag)
        {
            return Tags(request.TextDocument.Uri, document, tag.Hash, tag.InPattern, cursor);
        }

        if (!CompletionContext.OffersNames(text, wordStart))
        {
            return new CompletionList();
        }

        var names = document.LastGood is { Compiled: { } compiled } lastGood
            && document.NearestInLastGood(wordStart) is { } offset
                ? NamesInScope(lastGood, compiled, offset, lastGood.DocReader(request.TextDocument.Uri, offset, _standardLibrary))
                : [];
        // Where a named argument or field goes, those the call or literal doesn't give yet come first.
        var namedArguments = NamedArguments(document, text, wordStart);
        // The words the language reserves are offered wherever a name is.
        var keywords = Parser.Program.Keywords.reserved.Select(keyword => new CompletionItem
        {
            Label = keyword,
            Kind = CompletionItemKind.Keyword,
            SortText = $"3{keyword}"
        });
        return new CompletionList(namedArguments.Concat(names).Concat(keywords));
    }

    /// <summary>
    /// Where a named argument or field goes, first in a call's brackets or a literal's of a named type, or after a comma
    /// there (see <see cref="CompletionContext.NamedArgumentAt"/>): the named parameters or fields it doesn't give yet, as
    /// <c>x = </c>, those with no default first, then those with one, then those marked optional, also as <c>x? = </c>
    /// (see <see cref="NyxCompiler.SignatureHelp.namedArgumentsAt"/>). What is called, or the type the literal makes, is
    /// read from the document's last compile that was typed. None elsewhere.
    /// </summary>
    private IEnumerable<CompletionItem> NamedArguments(OpenDocument document, string text, int wordStart)
    {
        if (CompletionContext.NamedArgumentAt(text, wordStart) is not { } call
            || document.LastGood is not { Compiled: { } compiled }
            || document.NearestInLastGood(call.Open) is not { } offset)
        {
            return [];
        }

        var callee = call.Callee.Length > 0 ? FSharpOption<string>.Some(call.Callee) : FSharpOption<string>.None;
        return NyxCompiler.SignatureHelp.namedArgumentsAt(_settings.TypeNotation, compiled, offset, callee, offset, ListModule.OfSeq(call.Named))
            .Select(item => new CompletionItem
            {
                Label = item.Item1,
                InsertText = item.Item2,
                Detail = item.Item3,
                Kind = CompletionItemKind.Field,
                // Before any name.
                SortText = $"!{item.Item4}{item.Item1}"
            });
    }

    /// <summary>
    /// After a <c>#</c> at <paramref name="hash"/>, the tags the code there expects (see <see cref="TagCompletion.at"/>),
    /// read from the document's last compile that was typed, at the place there nearest the <c>#</c>: in a match arm's
    /// pattern, the tags of the value matched that no earlier arm matches; where a value goes, the tags of the type
    /// expected; else every tag the module writes or its types declare. Each replaces the tag written so far, its payload
    /// a snippet, and has the union it is one of as its detail, its payload's type beside its name, and its doc comment.
    /// </summary>
    private CompletionList Tags(DocumentUri uri, OpenDocument document, int hash, bool inPattern, int cursor)
    {
        if (document.LastGood is not { Compiled: { } compiled } lastGood || document.NearestInLastGood(hash) is not { } offset)
        {
            return new CompletionList();
        }

        var docs = lastGood.DocReader(uri, offset, _standardLibrary);
        return new CompletionList(TagCompletion.at(_settings.TypeNotation, compiled, offset, inPattern)
            .Select((tag, index) => new CompletionItem
            {
                Label = $"#{tag.Name}",
                Kind = CompletionItemKind.EnumMember,
                Detail = tag.Union?.Value,
                LabelDetails = tag.Payload?.Value is { } payload ? new CompletionItemLabelDetails { Detail = $"({payload})" } : null,
                Documentation = tag.UnionType is null ? null : Markdown(docs.ForPart(tag.Name, tag.UnionType)?.Value),
                InsertTextFormat = InsertTextFormat.Snippet,
                FilterText = $"#{tag.Name}",
                // In the order the union, or the module, writes them.
                SortText = index.ToString("D4"),
                TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = document.Positions.ToRange(hash, cursor), NewText = tag.Snippet })
            }));
    }

    /// <summary>
    /// What can be written at the cursor in a manifest (see <see cref="ManifestEditing.completionsAt"/>): the fields of
    /// the record there, a host's settings with their defaults, or the tags where a tag goes, each replacing what is
    /// written of it before the cursor; in a <c>from</c>'s <c>#version(...)</c>, the package's versions (see
    /// <see cref="ManifestVersions"/>).
    /// </summary>
    private CompletionList ManifestItems(OpenDocument document, int cursor) =>
        ManifestEditing.versionAt(document.Positions.NormalizedText, cursor) is { } version
            ? ManifestVersions(document, version.Value)
            : new(ManifestEditing.completionsAt(_settings.PackageStore(), document.FileName, document.Positions.NormalizedText, cursor)
            .Select(item => new CompletionItem
            {
                Label = item.Label,
                Kind = item.IsTag ? CompletionItemKind.EnumMember : CompletionItemKind.Field,
                Detail = item.Detail?.Value,
                Documentation = item.Description?.Value is { } markdown
                    ? new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = markdown })
                    : null,
                TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = document.Positions.ToRange(item.Start, cursor), NewText = item.Label })
            }));

    /// <summary>
    /// The versions of the package a manifest's <c>from = #version(...)</c> is written for, each as a quoted string that
    /// replaces the string written so far: the version of it the compiler ships, if it ships one, which needs no download,
    /// then those the index lists that a new resolution could choose (see <see cref="Script.choosableIn"/>), newest first.
    /// None with no network, or for a package the index doesn't list.
    /// </summary>
    private CompletionList ManifestVersions(OpenDocument document, ManifestVersion version)
    {
        var store = _settings.PackageStore();
        var range = document.Positions.ToRange(version.Start, version.End);
        var shipped = PackageStoreModule.seededCopy(store, version.Package)?.Value.Version;
        var listed = Script.choosableIn(store, version.Package).Reverse().Where(found => !found.Equals(shipped));
        var versions = (shipped is null ? listed : listed.Prepend(shipped)).ToList();
        return new CompletionList(versions.Select((found, index) => new CompletionItem
        {
            Label = $"\"{found}\"",
            Kind = CompletionItemKind.Value,
            Detail = found.Equals(shipped) ? $"{version.Package}, shipped with the compiler"
                : index == (shipped is null ? 0 : 1) ? $"{version.Package}, newest"
                : version.Package,
            FilterText = $"\"{found}\"",
            SortText = index.ToString("D4"),
            TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = range, NewText = $"\"{found}\"" })
        }));
    }

    /// <summary>
    /// The versions of the package a script's <c>::install</c> or <c>::host</c> line names that the package index lists
    /// and a new resolution could choose (see <see cref="Script.choosableIn"/>), newest first, each replacing what is
    /// written of the version so far. A script names the exact version it uses, so these are exact versions.
    /// </summary>
    private CompletionList Versions(OpenDocument document, DirectiveVersion version, int cursor)
    {
        var range = document.Positions.ToRange(cursor - version.Written.Length, cursor);
        var versions = Script.choosableIn(_settings.PackageStore(), version.Package).Reverse().ToList();
        return new CompletionList(versions.Select((found, index) => new CompletionItem
        {
            Label = found.ToString(),
            Kind = CompletionItemKind.Value,
            Detail = index == 0 ? $"{version.Package}, newest" : version.Package,
            SortText = index.ToString("D4"),
            TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = range, NewText = found.ToString() })
        }));
    }

    /// <summary>
    /// The packages a script's <c>::install</c> or <c>::host</c> line can name: those the package index lists and those the
    /// compiler ships (see <see cref="Script.packagesIn"/>), the hosts, whose names end <c>.host</c>, on a <c>::host</c>
    /// line, and the rest on a <c>::install</c>. Each replaces what is written of the name so far with the name and a
    /// space, where its version goes, and asks for what follows, so the editor offers its versions next, newest first
    /// (see <see cref="Versions"/>).
    /// </summary>
    private CompletionList Packages(OpenDocument document, DirectivePackage package, int cursor)
    {
        var range = document.Positions.ToRange(cursor - package.Written.Length, cursor);
        var names = Script.packagesIn(_settings.PackageStore())
            .Where(name => name.EndsWith(".host", StringComparison.Ordinal) == package.IsHost);
        return new CompletionList(names.Select(name => new CompletionItem
        {
            Label = name,
            Kind = CompletionItemKind.Module,
            TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = range, NewText = $"{name} " }),
            Command = new Command { Name = "editor.action.triggerSuggest", Title = "Suggest" }
        }));
    }

    /// <summary>
    /// What can follow the import path written up to <paramref name="cursor"/>: the standard library's public modules
    /// after <c>nanyx/</c>, a level at a time (<c>nanyx/string.</c> offers the modules under <c>text</c>), and in quotes
    /// the <c>.nyx</c> files and folders beside the document, or in the folder the path has reached. An untitled
    /// document has no folder, so it is offered no files. Each item replaces only the part of the path after its last
    /// <c>/</c> (or <c>.</c>, in a module's path), and a folder or a level of modules asks for the next part. A module
    /// or file has its module's doc comment as its documentation (see <see cref="Documentation.ofModule"/>).
    /// </summary>
    private CompletionList ImportPaths(DocumentUri uri, OpenDocument document, ImportPath import, int cursor)
    {
        var written = import.Written;
        var separator = import.IsFile ? written.LastIndexOf('/') : written.LastIndexOfAny(['/', '.']);
        var range = document.Positions.ToRange(cursor - (written.Length - separator - 1), cursor);
        string? ModuleDoc(string moduleFile) =>
            Documentation.ofModule(moduleFile, span => SourceLocations.LinkTo(uri, document, span, _standardLibrary)!)?.Value;
        CompletionItem Item(string label, CompletionItemKind kind, string insert, string? documentation = null) => new()
        {
            Label = label,
            Kind = kind,
            TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = range, NewText = insert }),
            Documentation = documentation is null
                ? null
                : new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = documentation }),
            // A folder or a level of modules is only part of a path: the editor asks again for what follows it.
            Command = insert == label ? null : new Command { Name = "editor.action.triggerSuggest", Title = "Suggest" }
        };

        if (import.IsFile)
        {
            if (document.FileName.Length == 0 || Path.GetDirectoryName(document.FileName) is not { } documentFolder)
            {
                return new CompletionList();
            }

            var folder = Path.GetFullPath(Path.Combine(documentFolder, written[..(separator + 1)]));
            if (!Directory.Exists(folder))
            {
                return new CompletionList();
            }

            var folders = Directory.GetDirectories(folder)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('.'))
                .Select(name => Item(name, CompletionItemKind.Folder, $"{name}/"));
            var files = Directory.GetFiles(folder, "*.nyx")
                .Select(Path.GetFullPath)
                .Where(file => !string.Equals(file, document.FileName, StringComparison.OrdinalIgnoreCase))
                .Select(file => Item(Path.GetFileName(file), CompletionItemKind.File, Path.GetFileName(file), ModuleDoc(file)));
            return new CompletionList(folders.Concat(files));
        }

        var prefix = StandardLibrary.importPrefix;
        if (!written.StartsWith(prefix, StringComparison.Ordinal))
        {
            // Only the standard library's modules are imported by name, so far.
            return written.Contains('/')
                ? new CompletionList()
                : new CompletionList(Item(StandardLibrary.packageName, CompletionItemKind.Module, prefix));
        }

        var level = written[prefix.Length..(separator + 1)];
        return new CompletionList(
            StandardLibrary.publicModuleNames
                .Where(name => name.StartsWith(level, StringComparison.Ordinal))
                .Select(name => name[level.Length..])
                .GroupBy(rest => rest.Split('.')[0])
                .Select(group => group.Contains(group.Key)
                    ? Item(group.Key, CompletionItemKind.Module, group.Key, ModuleDoc($"{prefix}{level}{group.Key}.nyx"))
                    : Item(group.Key, CompletionItemKind.Module, $"{group.Key}.")));
    }

    /// <summary>
    /// What can follow <paramref name="path"/> and a dot (see <see cref="Completion.membersAt"/>), where the path
    /// starts at <paramref name="pathStart"/>, or, where the names of the fields a <c>with</c> updates go
    /// (<paramref name="fieldsOnly"/>), only the fields of the record it names. A record whose fields were added since
    /// the last good compile offers the fields it had then.
    /// </summary>
    private CompletionList Members(DocumentUri uri, OpenDocument document, IReadOnlyList<string> path, int pathStart, bool fieldsOnly = false)
    {
        if (document.LastGood is not { Compiled: { } compiled } lastGood
            || document.NearestInLastGood(pathStart) is not { } offset)
        {
            return new CompletionList();
        }

        var docs = lastGood.DocReader(uri, offset, _standardLibrary);
        return new CompletionList(
            Completion.membersAt(_settings.TypeNotation, compiled, offset, ListModule.OfSeq(path))
                .Where(member => !fieldsOnly || member.Kind.IsField)
                .Select(member => MemberItem(member, docs)));
    }

    /// <summary>
    /// What can follow the dot that starts a shorthand lambda's body at <paramref name="wordStart"/> (see
    /// <see cref="Completion.implicitArgumentMembersAt"/>): the members of the lambda's argument.
    /// </summary>
    private CompletionList ShorthandMembers(OpenDocument document, int wordStart)
    {
        if (document.LastGood?.Compiled is not { } compiled || document.NearestInLastGood(wordStart) is not { } offset)
        {
            return new CompletionList();
        }

        return new CompletionList(
            Completion.implicitArgumentMembersAt(_settings.TypeNotation, compiled, offset)
                .Select(member => MemberItem(member, null)));
    }

    private static CompletionItem MemberItem(Completion.Member member, Documentation.Reader? docs) => new()
    {
        Label = member.Name,
        Kind = member.Kind.IsField ? CompletionItemKind.Field
            : member.Kind.IsProperty ? CompletionItemKind.Property
            : member.Kind.IsPrefix ? CompletionItemKind.Module
            : member.IsFunction ? CompletionItemKind.Function
            : CompletionItemKind.Variable,
        Detail = member.Type?.Value,
        Documentation = member.Symbol is { } symbol ? DocumentationOf(docs, symbol.Value)
            : member.Kind.IsField ? Markdown(docs?.ForPart(member.Name, member.Record)?.Value)
            : null,
        SortText = $"{FitRank(member.Fit)}{member.Name}"
    };

    /// <summary>
    /// Where an item sorts by how its type fits the type expected where it is written (see <see cref="Completion.Fit"/>):
    /// <c>0</c> for a value of that type, <c>1</c> for a function whose result is, and <c>2</c> for anything else.
    /// </summary>
    private static char FitRank(FSharpOption<Completion.Fit>? fit) =>
        fit is null ? '2' : fit.Value.IsValue ? '0' : '1';

    /// <summary>
    /// What a pipe can call (see <see cref="Completion.pipeTargetsAt"/>): the definitions attached to the type of
    /// the value <paramref name="piped"/> names, then the functions in scope.
    /// </summary>
    private CompletionList PipeTargets(DocumentUri uri, OpenDocument document, IReadOnlyList<string> piped, int wordStart)
    {
        if (document.LastGood is not { Compiled: { } compiled } lastGood
            || document.NearestInLastGood(wordStart) is not { } offset)
        {
            return new CompletionList();
        }

        var docs = lastGood.DocReader(uri, offset, _standardLibrary);
        return new CompletionList(
            Completion.pipeTargetsAt(_settings.TypeNotation, compiled, offset, ListModule.OfSeq(piped))
                .Select(target => new CompletionItem
                {
                    Label = target.Name,
                    Kind = target.IsFunction ? CompletionItemKind.Function : CompletionItemKind.Variable,
                    Detail = target.Type?.Value,
                    Documentation = DocumentationOf(docs, target.Symbol),
                    SortText = $"{(target.IsAttached ? 0 : 1)}{target.Name}"
                }));
    }

    /// <summary>The items for the names in scope at <paramref name="offset"/> in <paramref name="lastGood"/>.</summary>
    private IEnumerable<CompletionItem> NamesInScope(OpenDocument lastGood, CompileResult compiled, int offset, Documentation.Reader docs) =>
        Completion.typedNamesInScope(_settings.TypeNotation, compiled, offset).Select(name => NameItem(name, lastGood.FileName, docs));

    /// <summary>
    /// The item for a name. Names sort first by how their types fit the type expected where they are written (see
    /// <see cref="FitRank"/>), then nearest first: locals, parameters, pattern variables and the members of the
    /// contexts in scope, then the file's top-level defs and import aliases, then what imports and the prelude bring
    /// in. A context's member says which context it is of.
    /// </summary>
    private static CompletionItem NameItem(Completion.NameInScope name, string fileName, Documentation.Reader docs)
    {
        var symbol = name.Symbol;
        var group =
            Completion.isLocal(symbol) || symbol.Kind.IsContextMember ? 0
            : symbol.Declaration.File == fileName ? 1
            : 2;
        return new CompletionItem
        {
            Label = symbol.Name,
            Kind = symbol.Kind.IsImportedModule ? CompletionItemKind.Module
                : name.IsFunction ? CompletionItemKind.Function
                : CompletionItemKind.Variable,
            Detail = name.Type?.Value,
            LabelDetails = name.Context is { } context ? new CompletionItemLabelDetails { Description = context.Value } : null,
            Documentation = DocumentationOf(docs, symbol),
            SortText = $"{FitRank(name.Fit)}{group}{symbol.Name}"
        };
    }

    /// <summary>The doc comment of <paramref name="symbol"/>, as Markdown, or null if it has none.</summary>
    private static StringOrMarkupContent? DocumentationOf(Documentation.Reader? docs, Symbol symbol) =>
        Markdown(docs?.ForSymbol(symbol)?.Value);

    /// <summary>A doc comment, <paramref name="markdown"/>, as an item's documentation, or null if there is none.</summary>
    private static StringOrMarkupContent? Markdown(string? markdown) =>
        markdown is null ? null : new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = markdown });
    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSyncHandler.Selector,
            ResolveProvider = false,
            // Members are offered as soon as the dot is typed, what a pipe can call as soon as its `\` is, and the
            // next part of an import path as soon as its `/` or opening quote is; names as soon as a name is started,
            // by the editor.
            TriggerCharacters = new Container<string>(".", "\\", "/", "\"", "#")
        };
}
