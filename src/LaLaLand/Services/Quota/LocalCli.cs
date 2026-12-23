using System.Diagnostics;
using System.Text;

namespace LaLaLand.Services.Quota;

/// <summary>Finds and starts the command-line tools of the subscriptions, always hidden and by full path.</summary>
internal static class LocalCli
{
    /// <summary>Looks through PATH, never in the current directory.</summary>
    public static string? Find(string name, params string[] extraDirectories) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(extraDirectories).Where(Path.IsPathFullyQualified)
            .SelectMany(d => new[] { Path.Combine(d, name + ".exe"), Path.Combine(d, name + ".cmd") })
            .FirstOrDefault(File.Exists);

    public static Process Start(string path, string arguments, string workingDirectory, params (string Name, string Value)[] environment)
    {
        bool script = !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase); // npm installs .cmd shims
        var info = new ProcessStartInfo
        {
            FileName = script ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : path,
            Arguments = script ? $"/d /s /c \"\"{path}\" {arguments}\"" : arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = workingDirectory,
        };
        foreach (var (name, value) in environment)
            info.Environment[name] = value;
        var process = Process.Start(info) ?? throw new QuotaException("无法启动命令行工具");
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None); // keep it from blocking
        return process;
    }

    public static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { }
    }
}
