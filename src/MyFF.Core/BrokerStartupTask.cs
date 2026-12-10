using System.Diagnostics;

namespace MyFF.Core;

/// <summary>
/// Queries and toggles the scheduled task that launches MyFF.Broker at logon.
/// Modifying a highest-privilege task requires elevation, so the UI delegates this to the broker.
/// </summary>
public static class BrokerStartupTask
{
    public const string TaskName = @"\myFF\myFF Broker";

    public static bool? GetEnabled()
    {
        var (exitCode, stdout, _) = RunSchtasks($"/Query /TN \"{TaskName}\" /XML");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            return null;

        // Task Scheduler XML defaults <Enabled> to true when omitted.
        if (stdout.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public static FirmwareResult<bool> SetEnabled(bool enabled)
    {
        var flag = enabled ? "/ENABLE" : "/DISABLE";
        var (exitCode, _, stderr) = RunSchtasks($"/Change /TN \"{TaskName}\" {flag}");
        if (exitCode == 0)
            return FirmwareResult<bool>.Success(enabled);

        var msg = string.IsNullOrWhiteSpace(stderr)
            ? $"schtasks exited with {exitCode}"
            : stderr.Trim();
        return FirmwareResult<bool>.Failure((uint)Math.Max(1, exitCode), msg);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunSchtasks(string arguments)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (proc is null)
                return (-1, string.Empty, "failed to start schtasks.exe");

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            return (proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }
}
