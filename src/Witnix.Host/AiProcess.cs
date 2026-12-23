using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Witnix.Host;

/// One run of an AI tool: the input on its standard input, the answer on its standard output.
static class AiProcess
{
    /// Cancelling, or going past the limit (TimeoutException), kills it with its children.
    public static async Task<(int Exit, string Output, string Error)> RunAsync(string path, IReadOnlyList<string> arguments, string input,
        string directory, TimeSpan limit, CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("It did not start: " + path);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit);
        // killed, its pipes close, so whatever below waits on them ends
        await using var killing = stop.Token.Register(() => Kill(process));
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // it ended without reading it all: what it wrote says why
        }
        await process.WaitForExitAsync(CancellationToken.None);
        var result = (process.ExitCode, await output, await error);
        ct.ThrowIfCancellationRequested();
        if (stop.IsCancellationRequested) throw new TimeoutException();
        return result;
    }

    static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            HostLog.Write("the AI tool could not be stopped: " + e.Message);
        }
    }
}
