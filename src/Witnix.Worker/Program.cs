// Witnix.Worker: inference only (VAD, Whisper, diarization). Started by the Host, which
// passes the pipe name on the command line and a one-time secret on stdin.
//
// Usage: Witnix.Worker --pipe <name> [--home <dir>]   (--home: a profile folder other than the user's, for tests)

using System.Diagnostics;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Worker;
using Witnix.Worker.Models;

var pipe = args.SkipWhile(a => a != "--pipe").Skip(1).FirstOrDefault();
if (pipe is null)
{
    Console.Error.WriteLine("usage: Witnix.Worker --pipe <name>");
    return 2;
}
var secret = Console.ReadLine();
if (string.IsNullOrEmpty(secret))
{
    Console.Error.WriteLine("no secret on stdin");
    return 2;
}

// Inference must never starve the capture in the Host or the meeting app: CPU below normal,
// memory low (paged out first when RAM is short).
ProcessPriority.Lower();

using var exit = new CancellationTokenSource();
// The Worker belongs to the Host: when its stdin closes (the Host exited), stop.
_ = Task.Run(() =>
{
    while (Console.ReadLine() is not null) { }
    exit.Cancel();
});

var home = args.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault();
var paths = new AppPaths(home);
using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
http.DefaultRequestHeaders.UserAgent.ParseAdd("Witnix/" + WorkerService.AppVersion);
var models = new ModelStore(paths.Models, paths.Runtimes, ModelStore.DefaultHuggingFaceCache, http);
var engine = new InferenceEngine(models, paths.OpenVinoCache);

// one service per connection, so each connection must authenticate itself; models are shared
await Ipc.ServeAsync<IWorkerApi>(pipe, () => new WorkerService(secret, exit, models, engine), exit.Token);

// Ended at once, without releasing the models or unloading the native libraries: after GPU
// inference (OpenVINO on Intel graphics) that teardown never finishes, and a Worker killed in
// the middle of it can stay stuck in the driver, holding its memory until a reboot. Windows
// frees the process's memory, GPU allocations and files itself when it ends.
http.Dispose();
using (var self = Process.GetCurrentProcess()) self.Kill();
return 0;
