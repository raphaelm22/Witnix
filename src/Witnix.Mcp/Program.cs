// Witnix.Mcp: an MCP server (stdio) over the user's recordings, for Claude, Copilot, Cursor and
// any other MCP client. It lists, reads and searches; its actions, through the Host (the only
// writer), are turning on live transcription (start_live_transcription) and adding to a
// recording's notes after what is there (add_notes).
// Registered in each client by the app (Settings > Integrations (MCP)).
//
// Usage: Witnix.Mcp [--home <dir>]   (--home: a profile folder other than the user's, for tests)

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Witnix.Core.Settings;
using Witnix.Mcp;

var home = args.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault();
var paths = new AppPaths(home);
using var hostConnection = new HostConnection();
// the settings are read on every call, so a moved recordings folder is followed at once
var library = new RecordingLibrary(() => AppSettings.Load(paths.Settings).Output.Directory, hostConnection, hostConnection, hostConnection);

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders(); // stdout carries the protocol
builder.Services.AddWitnixMcp(library).WithStdioServerTransport();
await builder.Build().RunAsync();
