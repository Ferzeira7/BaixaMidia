using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace BaixaMidia.Windows.Services;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    public string CombinedOutput => StandardError + "\n" + StandardOutput;
}

/// <summary>
/// Executa ferramentas de linha de comando sem janela. O cancelamento encerra a árvore
/// de processos, e todos os processos ativos são encerrados quando o app fecha.
/// </summary>
public static class ProcessRunner
{
    private static readonly ConcurrentDictionary<int, Process> Running = new();

    public static async Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        Action<string>? onLine,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // Garante saída em UTF-8 do yt-dlp (Python), mesmo com acentos em títulos e pastas.
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stdout) stdout.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderr) stderr.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };

        if (!process.Start())
            throw new InvalidOperationException($"Não foi possível iniciar {System.IO.Path.GetFileName(executable)}.");
        Running[process.Id] = process;
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using (cancellationToken.Register(() => Kill(process)))
                await process.WaitForExitAsync(CancellationToken.None);
            process.WaitForExit();
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Running.TryRemove(process.Id, out _);
        }
    }

    public static void KillAll()
    {
        foreach (var process in Running.Values) Kill(process);
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
    }
}
