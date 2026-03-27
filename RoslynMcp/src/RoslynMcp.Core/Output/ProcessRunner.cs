using System.Diagnostics;
using System.IO;
using System.Text;

namespace RoslynMcp.Core.Output;

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// Runs an external process and captures its output.
/// </summary>
public static class ProcessRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

    public static async Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> args,
        string? workingDirectory = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };

        process.Start();

        // Read stdout and stderr concurrently BEFORE waiting for exit.
        // The previous pattern (BeginOutputReadLine + WaitForExitAsync) deadlocks
        // on Windows when the subprocess output exceeds the OS pipe buffer size.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);
        var token = timeoutCts.Token;

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stdeerTask = process.StandardError.ReadToEndAsync(token);

        try
        {
            await Task.WhenAll(stdoutTask, stdeerTask);
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout expired (not caller cancellation) — kill the process
            try { process.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            throw new TimeoutException(
                $"Process '{executable}' exceeded the {DefaultTimeout.TotalSeconds}s timeout and was killed.");
        }

        return new ProcessResult(process.ExitCode, stdoutTask.Result, stdeerTask.Result);
    }
}
