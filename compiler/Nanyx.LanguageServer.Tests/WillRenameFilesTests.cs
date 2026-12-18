using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Moving a <c>.nyx</c> file or a folder in the editor (<c>workspace/willRenameFiles</c>): the edits that keep the
/// imports of the moved files by path finding them, from every <c>.nyx</c> file under the workspace folders.
/// </summary>
public sealed class WillRenameFilesTests : LanguageServerTestBase
{
    [Fact]
    public void Server_asks_to_hear_of_nyx_files_and_folders_being_moved()
    {
        var filters = _client.ServerSettings.Capabilities.Workspace?.FileOperations?.WillRename?.Filters;
        Assert.NotNull(filters);
        Assert.Contains(filters, filter => filter.Pattern.Glob == "**/*.nyx" && filter.Pattern.Matches == FileOperationPatternKind.File);
        Assert.Contains(filters, filter => filter.Pattern.Matches == FileOperationPatternKind.Folder);
    }

    [Fact]
    public async Task Moving_a_script_rewrites_the_imports_of_it_in_files_that_are_not_open_and_in_an_open_one_as_the_editor_has_it()
    {
        File.WriteAllText(TempPath("shapes.nyx"), "export def sides: int = 4\n");
        File.WriteAllText(TempPath("tools", "draw.nyx"), "import \"../shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n");
        var main = TempPath("app", "main.nyx");
        File.WriteAllText(main, "println(\"old\")\n");
        await RestartInFolderAsync(Path.GetDirectoryName(TempPath("shapes.nyx"))!);
        var mainUri = DocumentUri.FromFileSystemPath(main);
        var opened = "import \"../shapes.nyx\" as s\n\nprintln(\"{s.sides}\")\n";
        Open(mainUri, opened);

        var edit = await WillMove((TempPath("shapes.nyx"), TempPath("geometry", "shapes.nyx")));

        Assert.NotNull(edit?.Changes);
        var changes = edit.Changes;
        Assert.Equal(
            "import \"../geometry/shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n",
            Applied(File.ReadAllText(TempPath("tools", "draw.nyx")), changes[DocumentUri.FromFileSystemPath(TempPath("tools", "draw.nyx"))]));
        Assert.Equal("import \"../geometry/shapes.nyx\" as s\n\nprintln(\"{s.sides}\")\n", Applied(opened, changes[mainUri]));
    }

    [Fact]
    public async Task Moving_a_folder_moves_each_of_its_scripts()
    {
        File.WriteAllText(TempPath("lib", "util.nyx"), "export def four: int = 4\n");
        File.WriteAllText(TempPath("main.nyx"), "import \"./lib/util\" as util\n\nprintln(\"{util.four}\")\n");
        await RestartInFolderAsync(Path.GetDirectoryName(TempPath("main.nyx"))!);

        var edit = await WillMove((TempPath("lib"), TempPath("shared", "lib")));

        var change = Assert.Single(edit!.Changes!);
        Assert.Equal("import \"./shared/lib/util\" as util\n\nprintln(\"{util.four}\")\n", Applied(File.ReadAllText(TempPath("main.nyx")), change.Value));
    }

    [Fact]
    public async Task A_move_onto_a_file_that_is_there_makes_no_edits()
    {
        File.WriteAllText(TempPath("shapes.nyx"), "export def sides: int = 4\n");
        File.WriteAllText(TempPath("other.nyx"), "export def sides: int = 3\n");
        File.WriteAllText(TempPath("main.nyx"), "import \"./shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n");
        await RestartInFolderAsync(Path.GetDirectoryName(TempPath("main.nyx"))!);

        Assert.Null(await WillMove((TempPath("shapes.nyx"), TempPath("other.nyx"))));
    }

    [Fact]
    public async Task A_move_named_by_a_relative_uri_makes_no_edits()
    {
        File.WriteAllText(TempPath("shapes.nyx"), "export def sides: int = 4\n");
        File.WriteAllText(TempPath("main.nyx"), "import \"./shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n");
        await RestartInFolderAsync(Path.GetDirectoryName(TempPath("main.nyx"))!);

        var edit = await WillMove((new Uri("shapes.nyx", UriKind.Relative), new Uri("geometry/shapes.nyx", UriKind.Relative)));

        Assert.Null(edit);
    }

    /// <summary>Asks the server for the edits of moving each file or folder to its new path, named as an editor names them, by <c>file:</c> URIs.</summary>
    private Task<WorkspaceEdit?> WillMove(params (string From, string To)[] moves) =>
        WillMove(moves.Select(move => (DocumentUri.FromFileSystemPath(move.From).ToUri(), DocumentUri.FromFileSystemPath(move.To).ToUri())).ToArray());

    private async Task<WorkspaceEdit?> WillMove(params (Uri From, Uri To)[] moves) =>
        await _client
            .SendRequest("workspace/willRenameFiles", new WillRenameFilesParams
            {
                Files = new Container<FileRename>(moves.Select(move => new FileRename { OldUri = move.From, NewUri = move.To }))
            })
            .Returning<WorkspaceEdit?>(_cancellation.Token);
}
