using Witnix.App.ViewModels;
using Witnix.Contracts;

namespace Witnix.App.Tests;

public sealed class LiveSessionTests
{
    [Fact]
    public void A_draft_that_starts_over_replaces_the_lines_shown()
    {
        var session = new LiveSession("dir");
        session.Add(new LiveUpdate("dir", 0, [new(0, 1, "Bon dia."), new(1, 2, "A todos.")], Draft: true));

        session.Add(new LiveUpdate("dir", 0, [new(0, 1, "Bom dia.")], Draft: true, StartsOver: true));

        Assert.Equal(["Bom dia."], session.Lines.Select(l => l.Text));
    }
}
