using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Topiary.Engine;

namespace Topiary.Desktop;

public partial class MainWindow : Window
{
    private readonly IScanEngine _walkerEngine;
    private readonly IScanEngine _mftEngine;
    private readonly SettingsService _settingsService;
    private readonly OpenAIService _openAIService;
    private CancellationTokenSource? _scanCancellation;
    private readonly Timer _progressTimer;
    private readonly object _statsLock = new();
    private long _lastFilesScanned;
    private long _lastDirsScanned;
    private long _lastBytesTotal;
    private DateTime _scanStartTime = DateTime.UtcNow;
    private readonly JsonSerializerOptions _jsonOptions;
    
    // Store scan results for AI analysis
    private readonly object _scanResultsLock = new();
    private string _currentScanPath = string.Empty;
    private List<FolderStat> _currentTopFolders = new();
    private List<ExtStat> _currentByExtension = new();
    private ScanProgress _currentProgress = new(0, 0, 0);

    public MainWindow()
    {
        InitializeComponent();
        _walkerEngine = new Win32WalkerEngine();
        _mftEngine = new MftScanEngine();
        _settingsService = new SettingsService();
        _openAIService = new OpenAIService(_settingsService.LoadApiKey());
        _progressTimer = new Timer(UpdateProgress, null, Timeout.Infinite, Timeout.Infinite);

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await InitializeWebView();
    }

    private async Task InitializeWebView()
    {
        var env = await CoreWebView2Environment.CreateAsync();
        await WebView.EnsureCoreWebView2Async(env);

        // Set up message handler
        WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

        // Find the UI directory
        var uiDir = Path.Combine(AppContext.BaseDirectory, "ui");

        if (!Directory.Exists(uiDir))
        {
            // Development mode - try multiple possible UI locations
            var possiblePaths = new[]
            {
                Path.Combine(Directory.GetCurrentDirectory(), "..", "Topiary.UI", "dist"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "Topiary.UI", "dist"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "..", "Topiary.UI", "dist"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "..", "..", "Topiary.UI", "dist"),
                Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Topiary.UI", "dist"))
            };

            foreach (var sourcePath in possiblePaths)
            {
                var fullPath = Path.GetFullPath(sourcePath);
                if (Directory.Exists(fullPath) && File.Exists(Path.Combine(fullPath, "index.html")))
                {
                    uiDir = fullPath;
                    break;
                }
            }

            if (!Directory.Exists(uiDir) || !File.Exists(Path.Combine(uiDir, "index.html")))
            {
                // Create a simple fallback HTML
                var fallbackHtml = @"<!DOCTYPE html>
<html>
<head>
    <title>Topiary</title>
    <style>
        body { font-family: system-ui; padding: 2rem; background: #1a1a1a; color: white; }
        .message { background: #333; padding: 1rem; border-radius: 8px; }
    </style>
</head>
<body>
    <div class='message'>
        <h1>Topiary</h1>
        <p>UI not found. Please build the React UI first:</p>
        <pre>cd Topiary.UI && npm run build</pre>
    </div>
</body>
</html>";
                var tempPath = Path.Combine(Path.GetTempPath(), "topiary-fallback.html");
                await File.WriteAllTextAsync(tempPath, fallbackHtml);
                
                // Use virtual host mapping for fallback too
                var tempDir = Path.GetDirectoryName(tempPath)!;
                WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "topiary-fallback.local",
                    tempDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                WebView.CoreWebView2.Navigate("https://topiary-fallback.local/topiary-fallback.html");
                return;
            }
        }

        // Get absolute path
        uiDir = Path.GetFullPath(uiDir);
        
        // Use virtual host mapping to avoid CORS issues
        // This maps a virtual hostname to the local folder, allowing files to be served
        // through HTTP-like protocol without CORS restrictions
        const string virtualHost = "app.topiary.local";
        WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            virtualHost,
            uiDir,
            CoreWebView2HostResourceAccessKind.Allow);

        // Navigate to the virtual host URL
        System.Diagnostics.Debug.WriteLine($"Loading UI from: {uiDir} via {virtualHost}");
        WebView.CoreWebView2.Navigate($"https://{virtualHost}/index.html");
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            // The UI posts JSON objects; WebMessageAsJson handles both objects and strings.
            // (TryGetWebMessageAsString throws ArgumentException for non-string messages.)
            var messageJson = e.WebMessageAsJson;
            if (string.IsNullOrEmpty(messageJson)) return;

            var message = JsonSerializer.Deserialize<FromWebMessage>(messageJson, _jsonOptions);
            await HandleWebMessage(message);
        }
        catch (Exception ex)
        {
            await PostWebMessage(new ScanErrorMessage($"Message handling error: {ex.Message}"));
        }
    }

    private async Task HandleWebMessage(FromWebMessage? message)
    {
        switch (message)
        {
            case StartScanMessage start:
                await StartScan(start.path, start.excludes);
                break;
            case CancelScanMessage:
                CancelScan();
                break;
            case OpenPathMessage open:
                OpenPath(open.path);
                break;
            case DrillDownMessage drill:
                // TODO: Implement drill-down functionality
                break;
            case GetDrivesMessage:
                await SendDrives();
                break;
            case GenerateAIInsightsMessage:
                await GenerateAIInsights();
                break;
            case SetApiKeyMessage setKey:
                await SetApiKey(setKey.apiKey);
                break;
            case GetApiKeyStatusMessage:
                await PostWebMessage(new ApiKeyStatusMessage(_openAIService.IsAvailable, _openAIService.KeySource));
                break;
            case BrowseForFolderMessage:
                await BrowseForFolder();
                break;
        }
    }

    private async Task BrowseForFolder()
    {
        // WebMessageReceived fires on the dispatcher thread, so the modal
        // dialog can be shown directly.
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a folder to scan"
        };

        var picked = dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        await PostWebMessage(new FolderPickedMessage(picked));
    }

    private async Task SetApiKey(string apiKey)
    {
        try
        {
            _settingsService.SaveApiKey(apiKey);
            _openAIService.UpdateStoredApiKey(apiKey);
            await PostWebMessage(new ApiKeyStatusMessage(_openAIService.IsAvailable, _openAIService.KeySource));
        }
        catch (Exception ex)
        {
            await PostWebMessage(new ScanErrorMessage($"Failed to save API key: {ex.Message}"));
        }
    }

    private async Task SendDrives()
    {
        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveDto(d.Name, d.VolumeLabel, d.TotalSize, d.TotalFreeSpace, d.DriveFormat))
            .ToArray();

        await PostWebMessage(new DrivesMessage(drives));
    }

    private async Task StartScan(string path, string[] excludes)
    {
        path = (path ?? string.Empty).Trim().Trim('"');
        if (path.Length == 2 && path[1] == ':')
            path += "\\"; // "C:" refers to the drive's current directory; the user means the root

        if (!Directory.Exists(path))
        {
            await PostWebMessage(new ScanErrorMessage($"Path not found or not accessible: {path}"));
            return;
        }

        CancelScan(); // Cancel any existing scan

        var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;

        var useMft = MftScanEngine.IsSupported(path);

        try
        {
            try
            {
                await RunScan(useMft ? _mftEngine : _walkerEngine, path, excludes, useMft, cancellation.Token);
            }
            catch (Exception ex) when (useMft && ex is not OperationCanceledException)
            {
                // Raw MFT access failed (volume state changed, unexpected layout, ...).
                // The directory walker needs no privileges, so retry with it.
                Debug.WriteLine($"MFT scan failed, falling back to Win32 walker: {ex}");
                await RunScan(_walkerEngine, path, excludes, useMft: false, cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Scan was cancelled, no need to report error
        }
        catch (DirectoryNotFoundException ex)
        {
            await PostWebMessage(new ScanErrorMessage(ex.Message));
        }
        catch (Exception ex)
        {
            await PostWebMessage(new ScanErrorMessage($"Scan error: {ex.Message}"));
        }
        finally
        {
            // Only tear down if a newer scan hasn't already taken over the timer.
            if (ReferenceEquals(_scanCancellation, cancellation))
            {
                _progressTimer.Change(Timeout.Infinite, Timeout.Infinite);
                _scanCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private async Task RunScan(IScanEngine engine, string path, string[] excludes, bool useMft, CancellationToken ct)
    {
        lock (_statsLock)
        {
            _lastFilesScanned = 0;
            _lastDirsScanned = 0;
            _lastBytesTotal = 0;
            _scanStartTime = DateTime.UtcNow;
        }

        await PostWebMessage(new ScanStartedMessage(path, useMft ? "MFT fast scan" : "Win32 walker"));

        var request = new ScanRequest(path, excludes);
        var stopwatch = Stopwatch.StartNew();

        _progressTimer.Change(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

        await foreach (var batch in engine.ScanAsync(request, ct))
        {
            lock (_statsLock)
            {
                _lastFilesScanned = batch.FilesScanned;
                _lastDirsScanned = batch.DirsScanned;
                _lastBytesTotal = batch.BytesTotal;
            }

            // Store results for AI analysis
            lock (_scanResultsLock)
            {
                _currentScanPath = path;
                _currentTopFolders = batch.TopFolders.ToList();
                _currentByExtension = batch.ByExtensionTopN.ToList();
                _currentProgress = new ScanProgress(batch.FilesScanned, batch.DirsScanned, batch.BytesTotal);
            }

            var topFolders = batch.TopFolders.Select(f => new FolderStatDto(f.Path, f.Bytes, f.FileCount)).ToArray();
            var byExtension = batch.ByExtensionTopN.Select(e => new ExtStatDto(e.Extension, e.Bytes, e.FileCount)).ToArray();

            await PostWebMessage(new ScanBatchMessage(topFolders, byExtension, batch.Timestamp.ToString("O")));
        }

        stopwatch.Stop();

        // Send exact final numbers before completing, so the summary matches the last batch.
        long files, dirs, bytes;
        double elapsedSec;
        lock (_statsLock)
        {
            files = _lastFilesScanned;
            dirs = _lastDirsScanned;
            bytes = _lastBytesTotal;
            elapsedSec = (DateTime.UtcNow - _scanStartTime).TotalSeconds;
        }
        await PostWebMessage(new ScanProgressMessage(files, dirs, bytes, elapsedSec > 0 ? files / elapsedSec : 0));
        await PostWebMessage(new ScanCompleteMessage(stopwatch.ElapsedMilliseconds));
    }

    private void CancelScan()
    {
        var cancellation = _scanCancellation;
        _scanCancellation = null;
        if (cancellation is not null)
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { /* scan already finished */ }
        }
        _progressTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _ = PostWebMessage(new ScanErrorMessage($"Failed to open path: {ex.Message}"));
        }
    }

    private void UpdateProgress(object? state)
    {
        long files, dirs, bytes;
        double elapsedSec;
        lock (_statsLock)
        {
            files = _lastFilesScanned;
            dirs = _lastDirsScanned;
            bytes = _lastBytesTotal;
            elapsedSec = (DateTime.UtcNow - _scanStartTime).TotalSeconds;
        }

        var filesPerSec = elapsedSec > 0.2 ? files / elapsedSec : 0;
        _ = PostWebMessage(new ScanProgressMessage(files, dirs, bytes, filesPerSec));
    }

    private async Task GenerateAIInsights()
    {
        if (!_openAIService.IsAvailable)
        {
            await PostWebMessage(new AIInsightsMessage("unavailable", Array.Empty<AIInsightDto>(), null));
            return;
        }

        string scanPath;
        List<FolderStat> topFolders;
        List<ExtStat> byExtension;
        ScanProgress progress;

        lock (_scanResultsLock)
        {
            scanPath = _currentScanPath;
            topFolders = _currentTopFolders.ToList();
            byExtension = _currentByExtension.ToList();
            progress = _currentProgress;
        }

        if (progress.FilesScanned == 0)
        {
            await PostWebMessage(new AIInsightsMessage("error", Array.Empty<AIInsightDto>(), "No scan data available yet — run a scan first."));
            return;
        }

        long driveTotal = 0, driveFree = 0;
        try
        {
            var root = Path.GetPathRoot(scanPath);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    driveTotal = drive.TotalSize;
                    driveFree = drive.TotalFreeSpace;
                }
            }
        }
        catch (Exception)
        {
            // Drive info is best-effort context; insights work without it.
        }

        try
        {
            var context = new AIAnalysisContext(scanPath, driveTotal, driveFree, topFolders, byExtension, progress);
            var result = await _openAIService.GenerateInsightsAsync(context, CancellationToken.None);

            var insightDtos = result.Insights.Select(i => new AIInsightDto(
                i.Title,
                i.Description,
                i.Category,
                i.PotentialSavingsGB,
                i.Priority,
                i.Action,
                i.Path
            )).ToArray();

            await PostWebMessage(new AIInsightsMessage(result.Status, insightDtos, result.Error));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AI insights error: {ex.Message}");
            await PostWebMessage(new AIInsightsMessage("error", Array.Empty<AIInsightDto>(), ex.Message));
        }
    }

    private async Task PostWebMessage(ToWebMessage message)
    {
        var json = JsonSerializer.Serialize(message, _jsonOptions);

        // WebView is a WPF control with thread affinity — it must only be touched on
        // the dispatcher thread. This method is also called from timer threads.
        await Dispatcher.InvokeAsync(() =>
        {
            WebView.CoreWebView2?.PostWebMessageAsJson(json);
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelScan();
        _progressTimer.Dispose();
        base.OnClosed(e);
    }
}