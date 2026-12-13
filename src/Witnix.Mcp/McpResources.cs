using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Witnix.Mcp;

static class McpServerSetup
{
    /// The server without its transport: stdio in the exe, streams in the tests.
    public static IMcpServerBuilder AddWitnixMcp(this IServiceCollection services, RecordingLibrary library) =>
        services.AddSingleton(library)
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "witnix", Title = "Witnix", Version = typeof(RecordingLibrary).Assembly.GetName().Version?.ToString(3) ?? "0" };
                o.ServerInstructions = McpResources.Instructions;
            })
            .WithTools<RecordingTools>()
            .WithPrompts<MeetingPrompts>()
            .WithListResourcesHandler((_, _) => ValueTask.FromResult(McpResources.List(library)))
            .WithListResourceTemplatesHandler((_, _) => ValueTask.FromResult(McpResources.Templates()))
            .WithReadResourceHandler((ctx, _) => ValueTask.FromResult(McpResources.Read(library, ctx.Params?.Uri ?? "")));
}

/// Each transcribed recording as a resource, witnix://recording/{id}, so a client can attach a
/// whole meeting to the conversation (in Claude Code: @witnix:witnix://recording/...).
static class McpResources
{
    public const string Scheme = "witnix://recording/";

    /// The newest ones; older meetings are found through the tools.
    const int Listed = 200;

    public const string Instructions =
        "Witnix holds the user's recorded meetings (Teams, Zoom, Meet...), transcribed with who said what. " +
        "Use search_recordings to answer questions about what was discussed or decided, list_recordings to find a meeting by date, title or folder, " +
        "and get_transcript to read one; get_transcript('live') reads the meeting being recorded right now, so far (when its live transcription is off, it says so: ask the user before calling start_live_transcription, which costs memory and CPU during the meeting). " +
        "When the user asks to save a summary, minutes or notes to a meeting, add_notes adds them after the notes there (it never changes those). " +
        "Times are the user's local time. When you quote or rely on a meeting, cite its title, date and the [HH:MM:SS]. " +
        "\"The user\" in a transcript is the person you are talking to.";

    public static ListResourcesResult List(RecordingLibrary library) => new()
    {
        Resources = library.All().Where(e => e.HasTranscript).Take(Listed).Select(e => new Resource
        {
            Uri = Scheme + e.Id,
            Name = e.Id,
            Title = $"{e.Title} ({e.StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)})",
            Description = "Transcript of the meeting, with speakers and the user's notes",
            MimeType = "text/plain",
        }).ToList(),
    };

    public static ListResourceTemplatesResult Templates() => new()
    {
        ResourceTemplates =
        [
            new ResourceTemplate
            {
                UriTemplate = Scheme + "{id}",
                Name = "recording",
                Title = "Meeting transcript",
                Description = "A recording's transcript by id (see list_recordings), or 'latest'",
                MimeType = "text/plain",
            },
        ],
    };

    public static ReadResourceResult Read(RecordingLibrary library, string uri)
    {
        if (!uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            throw new McpException($"Unknown resource '{uri}'");
        var entry = library.Find(Uri.UnescapeDataString(uri[Scheme.Length..]));
        return new ReadResourceResult
        {
            Contents = [new TextResourceContents { Uri = uri, MimeType = "text/plain", Text = library.Transcript(entry) }],
        };
    }
}
