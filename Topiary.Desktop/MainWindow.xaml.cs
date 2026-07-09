using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Topiary.Engine;

namespace Topiary.Desktop;

public partial class MainWindow : Window
{
    private readonly IScanEngine _scanEngine;
    private readonly OpenAIService _openAIService;
    private CancellationTokenSource? _scanCancellation;
    private readonly Timer _progressTimer;
    private readonly object _statsLock = new();
    private long _lastFilesScanned;
    private long _lastDirsScanned;
    private long _lastBytesTotal;
    private DateTime _lastStatsUpdate = DateTime.UtcNow;
    private readonly JsonSerializerOptions _jsonOptions;
    
    // Store scan results for AI analysis
    private readonly object _scanResultsLock = new();
    private List<FolderStat> _currentTopFolders = new();
    private List<ExtStat> _currentByExtension = new();
    private ScanProgress _currentProgress = new(0, 0, 0);

    public MainWindow()
    {
        InitializeComponent();
        _scanEngine = new Win32WalkerEngine();
        _openAIService = new OpenAIService();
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
            var messageJson = e.TryGetWebMessageAsString();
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
            case GenerateAIInsightsMessage:
                await GenerateAIInsights();
                break;
        }
    }

    private async Task StartScan(string path, string[] excludes)
    {
        CancelScan(); // Cancel any existing scan

        _scanCancellation = new CancellationTokenSource();

        await PostWebMessage(new ScanStartedMessage(path));

        var request = new ScanRequest(path, excludes);
        var stopwatch = Stopwatch.StartNew();

        _progressTimer.Change(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

        try
        {
            await foreach (var batch in _scanEngine.ScanAsync(request, _scanCancellation.Token))
            {
                lock (_statsLock)
                {
                    _lastFilesScanned = batch.FilesScanned;
                    _lastDirsScanned = batch.DirsScanned;
                    _lastBytesTotal = batch.BytesTotal;
                    _lastStatsUpdate = DateTime.UtcNow;
                }

                // Store results for AI analysis
                lock (_scanResultsLock)
                {
                    _currentTopFolders = batch.TopFolders.ToList();
                    _currentByExtension = batch.ByExtensionTopN.ToList();
                    _currentProgress = new ScanProgress(batch.FilesScanned, batch.DirsScanned, batch.BytesTotal);
                }

                var topFolders = batch.TopFolders.Select(f => new FolderStatDto(f.Path, f.Bytes, f.FileCount)).ToArray();
                var byExtension = batch.ByExtensionTopN.Select(e => new ExtStatDto(e.Extension, e.Bytes, e.FileCount)).ToArray();

                await PostWebMessage(new ScanBatchMessage(topFolders, byExtension, batch.Timestamp.ToString("O")));
            }

            stopwatch.Stop();
            await PostWebMessage(new ScanCompleteMessage(stopwatch.ElapsedMilliseconds));
        }
        catch (OperationCanceledException)
        {
            // Scan was cancelled, no need to report error
        }
        catch (Exception ex)
        {
            await PostWebMessage(new ScanErrorMessage($"Scan error: {ex.Message}"));
        }
        finally
        {
            _progressTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void CancelScan()
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = null;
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
        lock (_statsLock)
        {
            var now = DateTime.UtcNow;
            var elapsed = (now - _lastStatsUpdate).TotalSeconds;
            var filesPerSec = elapsed > 0 ? _lastFilesScanned / elapsed : 0;

            _ = PostWebMessage(new ScanProgressMessage(_lastFilesScanned, _lastDirsScanned, _lastBytesTotal, filesPerSec));
        }
    }

    private async Task GenerateAIInsights()
    {
        if (!_openAIService.IsAvailable)
        {
            await PostWebMessage(new AIInsightsMessage(Array.Empty<AIInsightDto>()));
            return;
        }

        List<FolderStat> topFolders;
        List<ExtStat> byExtension;
        ScanProgress progress;

        lock (_scanResultsLock)
        {
            topFolders = _currentTopFolders.ToList();
            byExtension = _currentByExtension.ToList();
            progress = _currentProgress;
        }

        if (progress.FilesScanned == 0)
        {
            await PostWebMessage(new AIInsightsMessage(Array.Empty<AIInsightDto>()));
            return;
        }

        try
        {
            var insights = await _openAIService.GenerateInsightsAsync(
                topFolders,
                byExtension,
                progress,
                CancellationToken.None);

            var insightDtos = insights.Select(i => new AIInsightDto(
                i.Title,
                i.Description,
                i.Category,
                i.PotentialSavingsGB,
                i.Priority
            )).ToArray();

            await PostWebMessage(new AIInsightsMessage(insightDtos));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AI insights error: {ex.Message}");
            await PostWebMessage(new AIInsightsMessage(Array.Empty<AIInsightDto>()));
        }
    }

    private async Task PostWebMessage(ToWebMessage message)
    {
        var json = JsonSerializer.Serialize(message, _jsonOptions);

        if (WebView.CoreWebView2 != null)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                WebView.CoreWebView2.PostWebMessageAsJson(json);
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelScan();
        _progressTimer.Dispose();
        base.OnClosed(e);
    }
}