using System.Diagnostics;

namespace SQLDiff.Api.Migrations;

public static class WorkerLauncher
{
    public static int Start(string jobId)
    {
        if (!Guid.TryParseExact(jobId, "N", out _)) throw new InvalidOperationException("Invalid job identifier.");
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
        if (!string.Equals(Path.GetFileNameWithoutExtension(executable), "SQLDiff.Desktop", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Launch background jobs from the desktop EXE, or run a CLI worker explicitly.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        info.ArgumentList.Add("--worker"); info.ArgumentList.Add("--job"); info.ArgumentList.Add(jobId);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Worker could not start."); return process.Id;
    }
}
