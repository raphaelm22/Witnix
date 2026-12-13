using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.Core.Tests;

public class ListFilterTests
{
    static bool Matches(ListFilter filter, string title = "Reunião de Produto", string? folder = null,
        string[]? people = null, string[]? tags = null) =>
        filter.Matches(title, FolderPath.Parse(folder), people ?? [], tags ?? []);

    [Fact]
    public void Nothing_chosen_matches_everything()
    {
        var filter = new ListFilter("  ", [], []);
        Assert.True(filter.IsEmpty);
        Assert.True(Matches(filter));
    }

    [Theory]
    [InlineData("reuniao", true)]
    [InlineData(" PRODUTO ", true)]
    [InlineData("clíentes", true)] // the folder's name
    [InlineData("acme", true)] // and a subfolder's
    [InlineData("vendas", false)]
    public void The_text_is_looked_for_in_the_title_and_the_folders_ignoring_case_and_accents(string text, bool matches) =>
        Assert.Equal(matches, Matches(new ListFilter(text, [], []), folder: "Clientes/Acme"));

    [Fact]
    public void Any_of_the_people_and_any_of_the_tags_but_every_group()
    {
        var filter = new ListFilter("produto", ["Ana", "Bruno"], ["cliente", "interno"]);
        Assert.False(filter.IsEmpty);
        Assert.True(Matches(filter, people: ["bruno"], tags: ["Interno"]));
        Assert.False(Matches(filter, people: ["Carla"], tags: ["interno"]));
        Assert.False(Matches(filter, people: ["Ana"], tags: ["outra"]));
        Assert.False(Matches(filter, title: "Daily", people: ["Ana"], tags: ["cliente"]));
    }

    [Fact]
    public void What_was_asked_does_not_change_with_the_lists_it_came_from()
    {
        List<string> people = ["Ana"], tags = [];
        var filter = new ListFilter("", people, tags);

        people.Clear();
        tags.Add("cliente");

        Assert.False(filter.IsEmpty);
        Assert.True(Matches(filter, people: ["Ana"]));
        Assert.False(Matches(filter, people: ["Bruno"]));
    }

    [Fact]
    public void An_empty_folder_is_found_by_its_name_only_when_the_text_is_all_that_is_asked()
    {
        var acme = FolderPath.Parse("Clientes/Acme")!;
        Assert.True(new ListFilter("acme", [], []).Finds(acme));
        Assert.False(new ListFilter("acme", ["Ana"], []).Finds(acme));
        Assert.False(new ListFilter("", [], []).Finds(acme));
        Assert.False(new ListFilter("vendas", [], []).Finds(acme));
    }
}
