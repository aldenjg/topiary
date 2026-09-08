using System.IO;
using System.Reflection;
using System.Text;

namespace Topiary.Desktop;

/// <summary>
/// Local-only diagnostics: a small rolling log plus a one-click support bundle.
/// Nothing is ever uploaded — the export is a plain text file the user can read
/// in full before deciding to attach it to a bug report.
/// </summary>
public static class Diagnostics
{
    private const int MaxLogBytes = 512 * 1024;
    private const int KeptLogFiles = 3;

    public static string AppVersion { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Everything Topiary writes at runtime lives under here, never beside the
    /// executable: installed builds sit in Program Files and run unelevated.
    /// </summary>
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Topiary");

    public static string LogDirectory { get; } = Path.Combine(DataDirectory, "logs");

    public static Logger Log { get; } = new(Path.Combine(LogDirectory, "topiary.log"));

    /// <summary>
    /// Writes a support bundle next to the logs and returns its path. Contents are
    /// deliberately narrow: app/OS versions, the active engine, scan totals, and
    /// recent log lines. The only user data it can contain is the folder path the
    /// user chose to scan.
    /// </summary>
    public static string ExportSupportBundle(Func<string> describeSession)
    {
        Directory.CreateDirectory(LogDirectory);
        var path = Path.Combine(LogDirectory, $"topiary-support-{DateTime.Now:yyyyMMdd-HHmmss}.txt");

        var report = new StringBuilder();
        report.AppendLine("Topiary support information");
        report.AppendLine("===========================");
        report.AppendLine($"Generated:        {DateTimeOffset.Now:u}");
        report.AppendLine($"Topiary version:  {AppVersion}");
        report.AppendLine($"OS:               {Environment.OSVersion.VersionString} ({RuntimeArchitecture})");
        report.AppendLine($".NET runtime:     {Environment.Version}");
        report.AppendLine($"Processors:       {Environment.ProcessorCount}");
        report.AppendLine($"Elevated:         {ElevatedScan.IsCurrentProcessElevated()}");
        report.AppendLine($"WebView2 runtime: {WebView2Version()}");
        report.AppendLine($"Data directory:   {DataDirectory}");
        report.AppendLine();
        report.AppendLine("Session");
        report.AppendLine("-------");
        report.AppendLine(SafeInvoke(describeSession));
        report.AppendLine();
        report.AppendLine("Drives");
        report.AppendLine("------");
        report.AppendLine(DescribeDrives());
        report.AppendLine();
        report.AppendLine("Recent log");
        report.AppendLine("----------");
        report.AppendLine(Log.ReadRecent(400));

        File.WriteAllText(path, report.ToString());
        return path;
    }

    public static string WebView2Version()
    {
        try
        {
            return Microsoft.Web.WebView2.Core.CoreWebView2Environment
                .GetAvailableBrowserVersionString() ?? "not installed";
        }
        catch (Exception)
        {
            return "not installed";
        }
    }

    private static string RuntimeArchitecture =>
        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString();

    private static string DescribeDrives()
    {
        var builder = new StringBuilder();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                builder.AppendLine(
                    $"{drive.Name}  {drive.DriveType,-9} {drive.DriveFormat,-6} " +
                    $"{drive.TotalSize / (1024.0 * 1024 * 1024):F1} GB total, " +
                    $"{drive.TotalFreeSpace / (1024.0 * 1024 * 1024):F1} GB free");
            }
        }
        catch (Exception ex)
        {
            builder.AppendLine($"(could not enumerate drives: {ex.Message})");
        }
        return builder.ToString().TrimEnd();
    }

    private static string SafeInvoke(Func<string> describe)
    {
        try { return describe(); }
        catch (Exception ex) { return $"(unavailable: {ex.Message})"; }
    }

    public sealed class Logger
    {
        private readonly string _path;
        private readonly object _gate = new();

        internal Logger(string path) => _path = path;

        public void Info(string message) => Write("INFO ", message, null);
        public void Warn(string message, Exception? error = null) => Write("WARN ", message, error);
        public void Error(string message, Exception? error = null) => Write("ERROR", message, error);

        private void Write(string level, string message, Exception? error)
        {
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}";
            if (error is not null)
                line += Environment.NewLine + "    " + error.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");

            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    RollIfNeeded();
                    File.AppendAllText(_path, line + Environment.NewLine);
                }
                catch (Exception)
                {
                    // Logging must never be the thing that breaks the app.
                }
            }
            System.Diagnostics.Debug.WriteLine(line);
        }

        private void RollIfNeeded()
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length < MaxLogBytes)
                return;

            for (var i = KeptLogFiles - 1; i >= 1; i--)
            {
                var from = $"{_path}.{i}";
                var to = $"{_path}.{i + 1}";
                if (File.Exists(from))
                    File.Move(from, to, overwrite: true);
            }
            File.Move(_path, $"{_path}.1", overwrite: true);
        }

        public string ReadRecent(int lines)
        {
            lock (_gate)
            {
                try
                {
                    if (!File.Exists(_path))
                        return "(no log entries yet)";
                    var all = File.ReadAllLines(_path);
                    return string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Length - lines)));
                }
                catch (Exception ex)
                {
                    return $"(could not read log: {ex.Message})";
                }
            }
        }
    }
}
