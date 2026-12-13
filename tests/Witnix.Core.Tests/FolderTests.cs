using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public sealed class FolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-folders-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static FolderPath Path_(string text) => FolderPath.TryCreate(text)!;

    [Theory]
    [InlineData("Clientes", "Clientes")]
    [InlineData("  Clientes / Acme  ", "Clientes/Acme")]
    [InlineData("a/b/c", "a/b/c")]
    public void A_typed_name_of_up_to_three_levels_is_a_folder(string typed, string expected) =>
        Assert.Equal(expected, FolderPath.TryCreate(typed)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b/c/d")]
    [InlineData(@"a\b")]
    [InlineData("a//b")]
    [InlineData("/a")]
    [InlineData("a/")]
    [InlineData("a\nb")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901")]
    public void A_typed_name_out_of_the_rules_is_refused(string typed) => Assert.Null(FolderPath.TryCreate(typed));

    [Fact]
    public void Sixty_characters_is_still_a_name() => Assert.NotNull(FolderPath.TryCreate(new string('a', 60)));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" / / ", null)]
    [InlineData("a/b/c/d/e", "a/b/c")]
    [InlineData(@"a\b", "a/b")]
    [InlineData("/a//b/", "a/b")]
    [InlineData("a\tb", "a b")]
    public void A_stored_value_out_of_the_rules_is_normalized(string? stored, string? expected) =>
        Assert.Equal(expected, FolderPath.Parse(stored)?.ToString());

    [Fact]
    public void A_stored_name_too_long_is_cut_without_splitting_a_character()
    {
        Assert.Equal(new string('a', 60), FolderPath.Parse(new string('a', 70))!.Name);
        Assert.Equal(new string('a', 59), FolderPath.Parse(new string('a', 59) + "😀x")!.Name);
    }

    [Fact]
    public void Folders_are_the_same_whatever_the_case()
    {
        Assert.Equal(Path_("Clientes/Ágil"), Path_("clientes/ágil"));
        Assert.Equal(Path_("Clientes").GetHashCode(), Path_("CLIENTES").GetHashCode());
        Assert.NotEqual(Path_("Clientes"), Path_("Clientes/Acme"));
    }

    [Fact]
    public void A_new_folder_takes_the_spelling_of_the_ones_there_level_by_level() =>
        Assert.Equal("Clientes/Acme/Nova", Path_("clientes/ACME/Nova").Resolve([Path_("Clientes/Acme"), Path_("Outra")]).ToString());

    [Fact]
    public void All_folders_are_the_listed_and_the_used_ones_with_their_parents_in_tree_order()
    {
        var all = FolderPath.Union([Path_("Zeta"), Path_("Clientes/Acme")], [Path_("clientes"), Path_("Produto/Roadmap"), Path_("Clientes-velhos")]);
        Assert.Equal(["Clientes", "Clientes/Acme", "Clientes-velhos", "Produto", "Produto/Roadmap", "Zeta"], all.Select(f => f.ToString()));
    }

    [Fact]
    public void The_metadata_key_is_the_folder_and_none_removes_it()
    {
        var meta = RecordingMetadata.Start(new RecordingFolder(root), DateTime.Now);
        Assert.Null(meta.Folder);
        meta.Folder = Path_("Clientes/Acme");
        Assert.Equal("Clientes/Acme", (string?)meta.Node["folder"]);
        Assert.Equal(Path_("Clientes/Acme"), meta.Folder);
        meta.Folder = null;
        Assert.False(meta.Node.ContainsKey("folder"));
        meta.Node["folder"] = 7;
        Assert.Null(meta.Folder);
    }

    string ListFile => Path.Combine(root, FolderList.FileName);

    [Fact]
    public void The_list_of_folders_is_read_and_a_missing_one_is_empty()
    {
        Assert.Empty(FolderList.TryRead(root)!);
        File.WriteAllText(ListFile, """{"version":1,"folders":["Clientes/Acme",7,"","a/b/c/d"]}""");
        Assert.Equal(["Clientes/Acme", "a/b/c"], FolderList.TryRead(root)!.Select(f => f.ToString()));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"folders":"x"}""")]
    [InlineData("""{"folders":[],"folders":[]}""")]
    public void A_list_that_cannot_be_understood_is_not_an_empty_one(string text)
    {
        File.WriteAllText(ListFile, text);
        Assert.Null(FolderList.TryRead(root));
    }

    [Fact]
    public void A_held_list_is_not_an_empty_one()
    {
        File.WriteAllText(ListFile, """{"folders":["A"]}""");
        using var held = new FileStream(ListFile, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Null(FolderList.TryRead(root));
    }
}
