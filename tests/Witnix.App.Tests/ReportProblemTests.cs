namespace Witnix.App.Tests;

/// The "report a problem" link: a new issue from the AI-content template.
public class ReportProblemTests
{
    [Fact]
    public void The_link_opens_a_new_issue_from_the_ai_content_template_with_the_version()
    {
        var uri = new Uri(ReportProblem.Url("1.1.1"));

        Assert.Equal("github.com", uri.Host);
        Assert.Equal("/raphaelm22/Witnix/issues/new", uri.AbsolutePath);
        Assert.Contains("template=ai_output.yml", uri.Query);
        Assert.Contains("version=1.1.1", uri.Query);
    }

    [Fact]
    public void A_development_build_leaves_the_version_blank()
    {
        Assert.DoesNotContain("version=", ReportProblem.Url(null));
    }

    [Fact]
    public void The_issue_template_the_link_names_exists()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Witnix.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        Assert.True(File.Exists(Path.Combine(dir, ".github", "ISSUE_TEMPLATE", "ai_output.yml")));
    }
}
