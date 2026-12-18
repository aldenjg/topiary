using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Bench;

/// <summary>
/// A headless scan runner, so performance numbers in the documentation can be
/// reproduced instead of taken on trust. It reports the same totals the app does,
/// which also makes it a way to check the engines against each other on a real
/// volume: the two must agree.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Console.Error.WriteLine($"error: {options.Error}");
            PrintUsage();
            return 1;
        }

        if (!Directory.Exists(options.Path))
        {
            Console.Error.WriteLine($"error: '{options.Path}' is not a folder.");
            return 1;
        }

        var results = new List<RunResult>();

        for (var run = 1; run <= options.Runs; run++)
        {
            var engine = CreateEngine(options.Engine, options.Path, out var engineName);
            if (engine is null)
            {
                // Three different conditions land here, and naming only the first two
                // sent anyone hitting the third to re-run a command that was already
                // correct. A refused read looks exactly like a successful one until
                // the read is attempted, which is what IsSupported now does.
                Console.Error.WriteLine(
                    "error: the MFT engine could not read this volume. It needs an " +
                    "administrator prompt, an NTFS volume, and a volume that permits " +
                    "direct reads - software filtering raw disk access, typically a " +
                    "kernel anti-cheat driver, refuses them. Pass --engine walker instead.");
                return 2;
            }

            if (!options.Json)
                Console.Error.WriteLine($"run {run}/{options.Runs} — {engineName} — {options.Path}");

            var result = await RunOnce(engine, engineName, options);
            results.Add(result);

            if (!options.Json)
                Console.Error.WriteLine($"  {result.ElapsedMs:N0} ms · {result.FilesScanned:N0} files");
        }

        Report(options, results);
        return 0;
    }

    private static async Task<RunResult> RunOnce(IScanEngine engine, string engineName, Options options)
    {
        var request = new ScanRequest(options.Path, options.Excludes, LargestFileCount: options.LargestFileCount);

        // Peak working set is what decides whether a scan of a five-million-file
        // volume survives on a modest machine, so it is measured, not estimated.
        var process = Process.GetCurrentProcess();
        process.Refresh();

        var stopwatch = Stopwatch.StartNew();
        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request))
            final = batch;
        stopwatch.Stop();

        process.Refresh();

        return new RunResult(
            engineName,
            stopwatch.ElapsedMilliseconds,
            final?.FilesScanned ?? 0,
            final?.DirsScanned ?? 0,
            final?.BytesTotal ?? 0,
            final?.AllocatedBytesTotal ?? 0,
            process.PeakWorkingSet64,
            final?.Coverage.UnreadableDirectories ?? 0,
            final?.Coverage.SkippedReparsePoints ?? 0,
            final?.Coverage.DeduplicatedHardLinks ?? 0,
            final?.Index?.FolderCount ?? 0);
    }

    private static IScanEngine? CreateEngine(string requested, string path, out string name)
    {
        switch (requested)
        {
            case "mft":
                name = "MFT";
                return MftScanEngine.IsSupported(path) ? new MftScanEngine() : null;
            case "walker":
                name = "Win32 walker";
                return new Win32WalkerEngine();
            default:
                if (MftScanEngine.IsSupported(path))
                {
                    name = "MFT";
                    return new MftScanEngine();
                }
                name = "Win32 walker";
                return new Win32WalkerEngine();
        }
    }

    private static void Report(Options options, List<RunResult> results)
    {
        if (options.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(
                new
                {
                    path = options.Path,
                    machine = Environment.MachineName,
                    os = Environment.OSVersion.VersionString,
                    processors = Environment.ProcessorCount,
                    volume = DescribeVolume(options.Path),
                    runs = results,
                },
                new JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        var elapsed = results.Select(r => r.ElapsedMs).OrderBy(v => v).ToList();
        var last = results[^1];

        Console.WriteLine();
        Console.WriteLine($"Path            {options.Path}");
        Console.WriteLine($"Volume          {DescribeVolume(options.Path)}");
        Console.WriteLine($"Engine          {last.Engine}");
        Console.WriteLine($"Machine         {Environment.MachineName}, {Environment.ProcessorCount} logical processors");
        Console.WriteLine($"OS              {Environment.OSVersion.VersionString}");
        Console.WriteLine();
        Console.WriteLine($"Runs            {results.Count}");
        Console.WriteLine($"Elapsed         min {elapsed[0]:N0} ms · median {Median(elapsed):N0} ms · max {elapsed[^1]:N0} ms");
        Console.WriteLine($"Files           {last.FilesScanned:N0}");
        Console.WriteLine($"Folders         {last.DirsScanned:N0}");
        Console.WriteLine($"Logical size    {Gb(last.BytesTotal)} GB");
        Console.WriteLine($"Size on disk    {Gb(last.AllocatedBytesTotal)} GB");
        Console.WriteLine($"Peak memory     {last.PeakWorkingSetBytes / (1024.0 * 1024):N0} MB");
        Console.WriteLine($"Indexed folders {last.IndexedFolders:N0}");
        Console.WriteLine();
        Console.WriteLine($"Unreadable      {last.UnreadableDirectories:N0} folders");
        Console.WriteLine($"Junctions       {last.SkippedReparsePoints:N0} not followed");
        Console.WriteLine($"Hard links      {last.DeduplicatedHardLinks:N0} counted once");

        if (results.Count > 1)
        {
            Console.WriteLine();
            Console.WriteLine("Run 1 is the cold-cache figure only if the file cache was cleared first;");
            Console.WriteLine("later runs are warm. See docs/BENCHMARKS.md for the procedure.");
        }
    }

    private static string DescribeVolume(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return "unknown";
            var drive = new DriveInfo(root);
            return $"{drive.Name} {drive.DriveFormat}, {Gb(drive.TotalSize)} GB total, {Gb(drive.TotalFreeSpace)} GB free";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private static string Gb(long bytes) =>
        (bytes / (1024.0 * 1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture);

    private static long Median(List<long> sorted) =>
        sorted.Count % 2 == 1
            ? sorted[sorted.Count / 2]
            : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    private static void PrintUsage()
    {
        Console.Error.WriteLine("""
            topiary-bench — reproducible scan timings

            Usage:
              topiary-bench <path> [options]

            Options:
              --engine <auto|mft|walker>   Engine to use (default: auto)
              --runs <n>                   Number of runs (default: 1)
              --exclude <name>             Exclude a folder name (repeatable)
              --largest <n>                Largest-file entries to retain (default: 500)
              --json                       Emit machine-readable results

            Examples:
              topiary-bench C:\ --engine walker --runs 3
              topiary-bench C:\ --engine mft --runs 3 --json > mft.json
            """);
    }

    private sealed record RunResult(
        string Engine,
        long ElapsedMs,
        long FilesScanned,
        long DirsScanned,
        long BytesTotal,
        long AllocatedBytesTotal,
        long PeakWorkingSetBytes,
        long UnreadableDirectories,
        long SkippedReparsePoints,
        long DeduplicatedHardLinks,
        int IndexedFolders);

    private sealed record Options(
        string Path,
        string Engine,
        int Runs,
        string[] Excludes,
        int LargestFileCount,
        bool Json,
        string? Error)
    {
        public static Options Parse(string[] args)
        {
            string? path = null;
            var engine = "auto";
            var runs = 1;
            var excludes = new List<string>();
            var largest = 500;
            var json = false;
            string? error = null;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--engine" when i + 1 < args.Length:
                        engine = args[++i].ToLowerInvariant();
                        if (engine is not ("auto" or "mft" or "walker"))
                            error = $"unknown engine '{engine}'";
                        break;
                    case "--runs" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out runs) || runs < 1)
                            error = "--runs needs a positive number";
                        break;
                    case "--exclude" when i + 1 < args.Length:
                        excludes.Add(args[++i]);
                        break;
                    case "--largest" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out largest) || largest < 0)
                            error = "--largest needs a non-negative number";
                        break;
                    case "--json":
                        json = true;
                        break;
                    default:
                        if (arg.StartsWith('-'))
                            error = $"unknown option '{arg}'";
                        else if (path is null)
                            path = arg;
                        else
                            error = "only one path may be given";
                        break;
                }
            }

            return new Options(path ?? string.Empty, engine, runs, excludes.ToArray(), largest, json,
                error ?? (path is null ? "a path is required" : null));
        }
    }
}
