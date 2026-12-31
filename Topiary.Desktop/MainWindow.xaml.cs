using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Topiary.Engine;

namespace Topiary.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly OpenAIService _openAIService;
    private readonly Timer _progressTimer;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// The one scan whose messages count. Everything the host emits carries this
    /// id, and every request from the UI is checked against it, so a batch or an
    /// AI answer from a cancelled scan can never land in a newer one's results.
    /// </summary>
    private ScanSession? _activeScan;

    private AiRequest? _activeAiRequest;
    private RecycleRequest? _recycleRequest;
    private bool _uiConnected;

    public MainWindow()
    {
        InitializeComponent();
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
        try
        {
            await InitializeWebView();
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("WebView2 initialisation failed", ex);
            MessageBox.Show(
                "Topiary could not start its display component (WebView2).\n\n" +
                $"{ex.Message}\n\nInstalling the Microsoft Edge WebView2 Runtime usually fixes this.",
                "Topiary", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // -----------------------------------------------------------------
    // WebView setup and hardening
    // -----------------------------------------------------------------

    private async Task InitializeWebView()
    {
        // WebView2 defaults its user-data folder to the directory holding the
        // executable. Installed builds live in Program Files and run unelevated, so
        // that default is not writable and initialisation fails outright. A
        // per-user location is both writable and correct for a per-user cache.
        var userDataFolder = Path.Combine(Diagnostics.DataDirectory, "WebView2");
        Directory.CreateDirectory(userDataFolder);

        var env = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: userDataFolder);
        await WebView.EnsureCoreWebView2Async(env);

        var core = WebView.CoreWebView2;
        HardenWebView(core);

        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;

        var uiDir = FindUiDirectory();
        if (uiDir is null)
        {
            await ShowUiMissingPage(core);
            return;
        }

        core.SetVirtualHostNameToFolderMapping(
            WebViewSecurity.VirtualHost,
            uiDir,
            CoreWebView2HostResourceAccessKind.Allow);

        Diagnostics.Log.Info($"Loading UI from {uiDir} via {WebViewSecurity.VirtualHost}");
        core.Navigate($"{WebViewSecurity.AppOrigin}/index.html");
    }

    private static void HardenWebView(CoreWebView2 core)
    {
        var settings = core.Settings;

        // The page is a local application document, not a web browser tab.
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.AreHostObjectsAllowed = false;      // the JSON bridge is the only channel
        settings.IsPasswordAutosaveEnabled = false;  // the API key must never reach a password store
        settings.IsGeneralAutofillEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
#endif
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebViewSecurity.IsAllowedNavigation(e.Uri))
            return;

        // Refusing to leave our own origin is what keeps a compromised or
        // redirected page from becoming a foothold in the host process.
        Diagnostics.Log.Warn($"Blocked navigation to an untrusted URI: {e.Uri}");
        e.Cancel = true;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        Diagnostics.Log.Warn($"Blocked new-window request for: {e.Uri}");
        e.Handled = true; // never spawn a browser window from inside the app
    }

    private static string? FindUiDirectory()
    {
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "ui") };

        // Development: the Vite build output, relative to the running binary.
        var probe = AppContext.BaseDirectory;
        for (var i = 0; i < 6 && probe is not null; i++)
        {
            candidates.Add(Path.Combine(probe, "Topiary.UI", "dist"));
            probe = Path.GetDirectoryName(probe.TrimEnd(Path.DirectorySeparatorChar));
        }

        foreach (var candidate in candidates)
        {
            var full = Path.GetFullPath(candidate);
            if (File.Exists(Path.Combine(full, "index.html")))
                return full;
        }

        return null;
    }

    private static async Task ShowUiMissingPage(CoreWebView2 core)
    {
        var directory = Path.Combine(Path.GetTempPath(), "topiary-fallback");
        Directory.CreateDirectory(directory);
        var page = Path.Combine(directory, "index.html");

        await File.WriteAllTextAsync(page, """
            <!DOCTYPE html>
            <html><head><meta charset="utf-8"><title>Topiary</title>
            <style>
              body { font-family: system-ui; padding: 2rem; background: #16171a; color: #e8e8ea; }
              .card { background: #1e1f23; padding: 1.25rem 1.5rem; border-radius: 12px; max-width: 40rem; }
              code { background: #2a2b30; padding: .15rem .4rem; border-radius: 4px; }
            </style></head>
            <body><div class="card">
              <h1>Topiary</h1>
              <p>The user interface has not been built yet. From the repository root run:</p>
              <p><code>cd Topiary.UI &amp;&amp; npm ci &amp;&amp; npm run build</code></p>
              <p>then start the app again.</p>
            </div></body></html>
            """);

        core.SetVirtualHostNameToFolderMapping(
            WebViewSecurity.FallbackHost, directory, CoreWebView2HostResourceAccessKind.Allow);
        core.Navigate($"https://{WebViewSecurity.FallbackHost}/index.html");
    }

    // -----------------------------------------------------------------
    // Message dispatch
    // -----------------------------------------------------------------

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!WebViewSecurity.IsTrustedMessageSource(e.Source))
        {
            Diagnostics.Log.Warn($"Dropped a web message from an untrusted source: {e.Source}");
            return;
        }

        if (!_uiConnected)
        {
            // Recorded once: a support bundle should make it obvious whether the UI
            // ever loaded, or whether the window came up empty.
            _uiConnected = true;
            Diagnostics.Log.Info($"UI connected from {e.Source}");
        }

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
            Diagnostics.Log.Error("Web message handling failed", ex);
            await PostWebMessage(new ScanErrorMessage($"Message handling error: {ex.Message}", terminal: false));
        }
    }

    private async Task HandleWebMessage(FromWebMessage? message)
    {
        switch (message)
        {
            case StartScanMessage start:
                await StartScan(start.path, start.excludes ?? Array.Empty<string>());
                break;
            case CancelScanMessage cancel:
                CancelScan(cancel.scanId);
                break;
            case OpenPathMessage open:
                OpenPath(open.path);
                break;
            case DrillDownMessage drill:
                await DrillDown(drill.scanId, drill.requestId, drill.path);
                break;
            case GetTreemapMessage treemap:
                await SendTreemap(treemap.scanId, treemap.requestId);
                break;
            case GetDrivesMessage:
                await SendDrives();
                break;
            case GenerateAIInsightsMessage generate:
                await GenerateAIInsights(generate.scanId, generate.requestId);
                break;
            case GetAIPreviewMessage preview:
                await SendAIPreview(preview.scanId);
                break;
            case SetAIConsentMessage consent:
                await SetAIConsent(consent.enabled);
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
            case GetAppInfoMessage:
                await SendAppInfo();
                break;
            case ExportDiagnosticsMessage:
                await ExportDiagnostics();
                break;
            case PrepareRecycleMessage prepare:
                await PrepareRecycle(prepare.scanId, prepare.requestId, prepare.path);
                break;
            case ConfirmRecycleMessage confirm:
                await ConfirmRecycle(confirm.requestId);
                break;
            case CancelRecycleMessage cancelRecycle:
                CancelRecycle(cancelRecycle.requestId);
                break;
            case OpenRecycleBinMessage:
                RecycleBin.Open();
                break;
        }
    }

    // -----------------------------------------------------------------
    // Scanning
    // -----------------------------------------------------------------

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

        CancelScan(null);       // stop whatever was running
        CancelAiRequest();      // and any suggestion still in flight for it
        CancelRecycle(null);    // and any deletion not yet confirmed

        var session = new ScanSession(path);
        _activeScan = session;

        var wantsFastScan = ShouldUseFastScan(path);
        Diagnostics.Log.Info($"Scan {session.Id} starting: {path} (mode: {(wantsFastScan ? "fast" : "standard")})");

        try
        {
            if (wantsFastScan)
            {
                try
                {
                    await RunFastScan(session, excludes);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ElevationDeclinedException)
                {
                    await PostWebMessage(new ScanErrorMessage(
                        "Administrator rights were declined, so Topiary used the standard scan instead.",
                        session.Id, terminal: false));
                }
                catch (Exception ex)
                {
                    Diagnostics.Log.Warn($"Fast scan failed for {path}; falling back to the standard walker.", ex);

                    // The outcome first, then the reason. This used to read "The fast
                    // scan could not run (The request is not supported)" - the OS's
                    // words, which name no cause and suggest no remedy.
                    await PostWebMessage(new ScanErrorMessage(
                        $"Topiary used the standard scan instead. {ex.Message}",
                        session.Id, terminal: false));
                }
            }

            await RunScan(session, new Win32WalkerEngine(), excludes,
                engineName: "Standard scan", detail: "Directory walk (no administrator rights needed)");
        }
        catch (OperationCanceledException)
        {
            Diagnostics.Log.Info($"Scan {session.Id} cancelled.");
        }
        catch (DirectoryNotFoundException ex)
        {
            await PostWebMessage(new ScanErrorMessage(ex.Message, session.Id));
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error($"Scan {session.Id} failed", ex);
            await PostWebMessage(new ScanErrorMessage($"Scan error: {ex.Message}", session.Id));
        }
        finally
        {
            if (ReferenceEquals(_activeScan, session))
                _progressTimer.Change(Timeout.Infinite, Timeout.Infinite);
            session.Cancellation.Dispose();
        }
    }

    private async Task RunFastScan(ScanSession session, string[] excludes)
    {
        if (ElevatedScan.IsCurrentProcessElevated())
        {
            // Already elevated (the user started Topiary as administrator): no
            // second process and no extra prompt needed. Ask first whether this
            // volume will allow the read at all, so a refusal is reported as one
            // rather than surfacing from the middle of the record parser.
            if (!MftScanEngine.IsSupported(session.Path))
                throw new RawVolumeReadRefusedException();

            await RunScan(session, new MftScanEngine(), excludes,
                engineName: "Fast scan", detail: "NTFS master file table, read in this process");
            return;
        }

        await RunScan(session, new ElevatedScan.Engine(), excludes,
            engineName: "Fast scan", detail: "NTFS master file table, read by an elevated helper process");
    }

    private async Task RunScan(
        ScanSession session,
        IScanEngine engine,
        string[] excludes,
        string engineName,
        string detail)
    {
        session.Reset(engineName);
        await PostWebMessage(new ScanStartedMessage(session.Id, session.Path, engineName, detail));

        var request = new ScanRequest(session.Path, excludes);
        var stopwatch = Stopwatch.StartNew();

        _progressTimer.Change(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

        await foreach (var batch in engine.ScanAsync(request, session.Cancellation.Token))
        {
            if (!ReferenceEquals(_activeScan, session))
                return; // a newer scan took over while this one was streaming

            session.Update(batch);

            await PostWebMessage(new ScanBatchMessage(
                session.Id,
                batch.TopFolders.Select(ToDto).ToArray(),
                batch.ByExtensionTopN.Select(ToDto).ToArray(),
                batch.LargestFiles.Select(ToDto).ToArray(),
                ToDto(batch.Coverage),
                batch.Timestamp.ToString("O")));
        }

        stopwatch.Stop();
        session.ElapsedMs = stopwatch.ElapsedMilliseconds;

        if (!ReferenceEquals(_activeScan, session))
            return;

        // Send exact final numbers before completing, so the summary matches the last batch.
        var elapsedSec = (DateTime.UtcNow - session.StartedUtc).TotalSeconds;
        await PostWebMessage(new ScanProgressMessage(
            session.Id, session.Files, session.Dirs, session.Bytes, session.Allocated,
            elapsedSec > 0 ? session.Files / elapsedSec : 0));
        await PostWebMessage(new ScanCompleteMessage(session.Id, stopwatch.ElapsedMilliseconds, ToDto(session.Coverage)));

        Diagnostics.Log.Info(
            $"Scan {session.Id} complete via {engineName}: {session.Files:N0} files, " +
            $"{session.Bytes:N0} logical bytes, {session.Allocated:N0} allocated bytes in {stopwatch.ElapsedMilliseconds} ms. " +
            $"Coverage {session.Coverage.Describe()}");
    }

    private void CancelScan(string? scanId)
    {
        var session = _activeScan;
        if (session is null)
            return;
        if (scanId is not null && !string.Equals(scanId, session.Id, StringComparison.Ordinal))
            return; // a stale Stop click for a scan that already ended

        _activeScan = null;
        try { session.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { /* scan already finished */ }
        _progressTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void UpdateProgress(object? state)
    {
        var session = _activeScan;
        if (session is null)
            return;

        var elapsedSec = (DateTime.UtcNow - session.StartedUtc).TotalSeconds;
        var filesPerSec = elapsedSec > 0.2 ? session.Files / elapsedSec : 0;
        _ = PostWebMessage(new ScanProgressMessage(
            session.Id, session.Files, session.Dirs, session.Bytes, session.Allocated, filesPerSec));
    }

    // -----------------------------------------------------------------
    // Drill-down
    // -----------------------------------------------------------------

    private async Task DrillDown(string? scanId, string? requestId, string path)
    {
        var session = _activeScan;
        if (session is null || (scanId is not null && !string.Equals(scanId, session.Id, StringComparison.Ordinal)))
        {
            Diagnostics.Log.Warn($"Ignored a drill-down request for scan {scanId}, which is no longer active.");
            return;
        }

        // Reading a directory is filesystem work; it does not belong on the UI thread.
        var listing = await Task.Run(() => DirectoryExplorer.List(path, session.Index));

        if (!ReferenceEquals(_activeScan, session))
            return;

        await PostWebMessage(new DirectoryListingMessage(
            session.Id,
            requestId ?? string.Empty,
            listing.Path,
            listing.ParentPath,
            listing.Folders.Select(ToDto).ToArray(),
            listing.Files.Select(ToDto).ToArray(),
            listing.DirectFileBytes,
            listing.TruncatedEntries,
            listing.Error));
    }

    private async Task SendTreemap(string scanId, string requestId)
    {
        var session = _activeScan;
        if (session?.Index is not { } index || !string.Equals(scanId, session.Id, StringComparison.Ordinal))
            return;

        TreemapNodeDto[] nodes;
        try
        {
            nodes = await Task.Run(() => TreemapMessage.Flatten(Treemap.Build(index)));
        }
        catch (Exception ex)
        {
            // The tree above it has every number; an empty map is not worth an alarm.
            Diagnostics.Log.Error("Could not build the treemap", ex);
            nodes = Array.Empty<TreemapNodeDto>();
        }

        if (ReferenceEquals(_activeScan, session))
            await PostWebMessage(new TreemapMessage(session.Id, requestId, nodes));
    }

    // -----------------------------------------------------------------
    // Moving things to the Recycle Bin
    // -----------------------------------------------------------------

    private async Task PrepareRecycle(string scanId, string requestId, string path)
    {
        CancelRecycle(null);

        var session = _activeScan;
        if (session is null || session.Index is null ||
            !string.Equals(scanId, session.Id, StringComparison.Ordinal))
        {
            await PostRefusal("Wait for the scan to finish before deleting anything.");
            return;
        }

        if (ElevatedScan.IsCurrentProcessElevated())
        {
            // Windows' own permission checks are part of what makes this safe, and
            // an administrator's window has none.
            await PostRefusal(
                "Topiary is running as administrator, where Windows would not stop a dangerous deletion. " +
                "Close it and open it normally to delete things.");
            return;
        }

        var request = new RecycleRequest(requestId, session.Path);
        _recycleRequest = request;

        try
        {
            var candidate = await Task.Run(() => RecycleBin.PrepareAsync(
                path, session.Path, request.Locations, request.Cancellation.Token));
            if (!ReferenceEquals(_recycleRequest, request))
                return;

            request.Candidate = candidate;
            await PostWebMessage(new RecyclePreparedMessage(
                requestId, candidate.Path, candidate.IsDirectory, candidate.Bytes, candidate.AllocatedBytes,
                candidate.FileCount, candidate.Warning, null));
        }
        catch (OperationCanceledException)
        {
            // The dialog was closed while the folder was being measured.
        }
        catch (Exception ex)
        {
            if (ex is not RecycleRefusedException)
                Diagnostics.Log.Error("Could not prepare a deletion", ex);
            if (!ReferenceEquals(_recycleRequest, request))
                return;
            _recycleRequest = null;
            await PostRefusal(ex is RecycleRefusedException
                ? ex.Message
                : $"Topiary could not check this item, so it will not delete it. {ex.Message}");
        }

        Task PostRefusal(string reason) =>
            PostWebMessage(new RecyclePreparedMessage(requestId, path, false, 0, 0, 0, null, reason));
    }

    private async Task ConfirmRecycle(string requestId)
    {
        var request = _recycleRequest;
        if (request?.Candidate is not { } candidate ||
            !string.Equals(requestId, request.Id, StringComparison.Ordinal))
        {
            Diagnostics.Log.Warn("Ignored a confirmation for a deletion that was not on offer.");
            return;
        }

        _recycleRequest = null; // one confirmation, one deletion

        string? error = null;
        try
        {
            var owner = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            await RecycleBin.RecycleAsync(candidate, request.ScanRoot, request.Locations, owner);
        }
        catch (RecycleRefusedException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Moving an item to the Recycle Bin failed", ex);
            error = ex.Message;
        }

        await PostWebMessage(new RecycleFinishedMessage(requestId, candidate.Path, error));
    }

    /// <summary>Forgets an unconfirmed deletion. Null cancels whichever is pending.</summary>
    private void CancelRecycle(string? requestId)
    {
        var request = _recycleRequest;
        if (request is null || (requestId is not null && !string.Equals(requestId, request.Id, StringComparison.Ordinal)))
            return;
        _recycleRequest = null;
        request.Cancellation.Cancel();
    }

    // -----------------------------------------------------------------
    // AI insights
    // -----------------------------------------------------------------

    private async Task GenerateAIInsights(string? scanId, string? requestId)
    {
        var session = _activeScan;
        requestId ??= Guid.NewGuid().ToString("N");

        if (session is null || (scanId is not null && !string.Equals(scanId, session.Id, StringComparison.Ordinal)))
        {
            Diagnostics.Log.Warn($"Ignored an AI request for scan {scanId}, which is no longer active.");
            return;
        }

        if (!_settingsService.LoadAIConsent())
        {
            await PostAiResult(session.Id, requestId, "consent-required", Array.Empty<AIInsightDto>(), null);
            return;
        }

        if (!_openAIService.IsAvailable)
        {
            await PostAiResult(session.Id, requestId, "unavailable", Array.Empty<AIInsightDto>(), null);
            return;
        }

        if (session.Files == 0)
        {
            await PostAiResult(session.Id, requestId, "error", Array.Empty<AIInsightDto>(),
                "No scan data available yet — run a scan first.");
            return;
        }

        CancelAiRequest();
        var request = new AiRequest(session.Id, requestId);
        _activeAiRequest = request;

        try
        {
            var context = BuildAnalysisContext(session);
            var result = await _openAIService.GenerateInsightsAsync(context, request.Cancellation.Token);

            if (!request.IsStillCurrent(_activeAiRequest, _activeScan?.Id))
            {
                Diagnostics.Log.Info($"Discarded a stale AI result for scan {request.ScanId}.");
                return;
            }

            var insights = result.Insights
                .Select(i => new AIInsightDto(i.Title, i.Description, i.Category, i.PotentialSavingsGB, i.Priority, i.Action, i.Path))
                .ToArray();

            await PostAiResult(request.ScanId, request.RequestId, result.Status, insights, result.Error);
        }
        catch (OperationCanceledException)
        {
            // Only a deliberate cancellation reaches here — a request timeout comes
            // back as a failed result, not an exception. Whoever cancelled is
            // responsible for telling the UI what state it is now in.
            Diagnostics.Log.Info($"AI request {request.RequestId} was cancelled.");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("AI insight generation failed", ex);
            if (request.IsStillCurrent(_activeAiRequest, _activeScan?.Id))
                await PostAiResult(request.ScanId, request.RequestId, "error", Array.Empty<AIInsightDto>(), ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_activeAiRequest, request))
                _activeAiRequest = null;
            request.Cancellation.Dispose();
        }
    }

    private async Task SendAIPreview(string? scanId)
    {
        var session = _activeScan;
        if (session is null || (scanId is not null && !string.Equals(scanId, session.Id, StringComparison.Ordinal)))
            return;

        var payload = OpenAIService.BuildAnalysisInput(BuildAnalysisContext(session));
        await PostWebMessage(new AIPreviewMessage(
            session.Id, _openAIService.Endpoint, _openAIService.Model, payload));
    }

    private async Task SetAIConsent(bool enabled)
    {
        try
        {
            _settingsService.SaveAIConsent(enabled);
            Diagnostics.Log.Info($"AI consent set to {enabled}.");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Could not persist the AI consent setting", ex);
            await PostWebMessage(new ScanErrorMessage($"Could not save that preference: {ex.Message}", terminal: false));
        }

        if (!enabled)
        {
            // Withdrawing consent mid-request has to leave the panel in a usable
            // state, not stuck loading an answer that was just cancelled.
            var cancelled = CancelAiRequest();
            if (cancelled is not null)
            {
                await PostAiResult(
                    cancelled.ScanId, cancelled.RequestId, "consent-required", Array.Empty<AIInsightDto>(), null);
            }
        }

        await PostWebMessage(new AIConsentStatusMessage(_settingsService.LoadAIConsent()));
    }

    /// <summary>
    /// Cancels any AI request in flight and returns it, so the caller can tell the
    /// UI how it ended. A cancelled request sends no result of its own, so without
    /// this the panel would keep showing a spinner for an answer that will never come.
    /// </summary>
    private AiRequest? CancelAiRequest()
    {
        var request = _activeAiRequest;
        _activeAiRequest = null;
        if (request is null)
            return null;
        try { request.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { /* already finished */ }
        return request;
    }

    private AIAnalysisContext BuildAnalysisContext(ScanSession session)
    {
        long driveTotal = 0, driveFree = 0;
        try
        {
            var root = Path.GetPathRoot(session.Path);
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
        catch (Exception ex)
        {
            Diagnostics.Log.Warn("Drive capacity is unavailable; continuing without it.", ex);
        }

        return new AIAnalysisContext(
            session.Path,
            driveTotal,
            driveFree,
            session.TopFolders,
            session.ByExtension,
            new ScanProgress(session.Files, session.Dirs, session.Bytes, session.Allocated),
            session.Coverage);
    }

    private Task PostAiResult(string scanId, string requestId, string status, AIInsightDto[] insights, string? error) =>
        PostWebMessage(new AIInsightsMessage(status, insights, error, scanId, requestId));

    // -----------------------------------------------------------------
    // Everything else the UI asks for
    // -----------------------------------------------------------------

    private async Task BrowseForFolder()
    {
        // WebMessageReceived fires on the dispatcher thread, so the modal
        // dialog can be shown directly.
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to scan" };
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
            Diagnostics.Log.Error("Could not save the API key", ex);
            await PostWebMessage(new ScanErrorMessage($"Failed to save API key: {ex.Message}", terminal: false));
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

    private async Task SendAppInfo()
    {
        await PostWebMessage(new AppInfoMessage(
            Diagnostics.AppVersion,
            ElevatedScan.IsCurrentProcessElevated(),
            Diagnostics.WebView2Version()));
        await PostWebMessage(new AIConsentStatusMessage(_settingsService.LoadAIConsent()));
    }

    /// <summary>
    /// Whether this path is worth reading the master file table for.
    ///
    /// The table is read whole however little of it you asked about, so the fast
    /// scan costs about the same for a folder as for the drive it sits on: on the
    /// reference machine ~11.5 s either way, against 0.06 s for a directory walk of
    /// a 12,500-file folder. It only wins on a whole volume, where it is ~12.3 s
    /// against ~18.7 s and sees the folders a walk cannot open. It also needs NTFS
    /// and administrator rights, neither of which a walk asks for.
    ///
    /// So this is not a preference, and it was a mistake to offer it as one: the
    /// right engine follows from the path, and the user cannot be expected to know
    /// that scanning their Downloads folder the "fast" way is 188 times slower.
    /// </summary>
    internal static bool ShouldUseFastScan(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return false;

            // Anything short of the whole volume is cheaper to walk.
            if (!string.Equals(full.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'),
                    StringComparison.OrdinalIgnoreCase))
                return false;

            // A UNC root has no volume to read raw, whatever it is formatted as.
            if (root.StartsWith(@"\\", StringComparison.Ordinal))
                return false;

            var drive = new DriveInfo(root);
            return drive.IsReady
                && drive.DriveType == DriveType.Fixed
                && string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;   // removable, unformatted, disconnected: walk it
        }
    }

    private async Task ExportDiagnostics()
    {
        try
        {
            var path = await Task.Run(() => Diagnostics.ExportSupportBundle(DescribeSession));
            await PostWebMessage(new DiagnosticsExportedMessage(path, null));
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Could not export diagnostics", ex);
            await PostWebMessage(new DiagnosticsExportedMessage(null, ex.Message));
        }
    }

    private string DescribeSession()
    {
        var session = _activeScan;
        if (session is null)
            return "No scan has been run in this session.";

        return $"""
            Scan id:       {session.Id}
            Root:          {session.Path}
            Engine:        {session.Engine}
            Files:         {session.Files:N0}
            Folders:       {session.Dirs:N0}
            Logical size:  {session.Bytes:N0} bytes
            Size on disk:  {session.Allocated:N0} bytes
            Elapsed:       {session.ElapsedMs:N0} ms
            Coverage:      {session.Coverage.Describe()}
            AI consent:    {_settingsService.LoadAIConsent()}
            API key:       {_openAIService.KeySource}
            """;
    }

    private void OpenPath(string path)
    {
        try
        {
            // Explorer is asked to reveal the path, not to run it: a file path that
            // happens to be an executable is selected, never launched.
            var full = Path.GetFullPath(path);
            var argument = Directory.Exists(full) ? $"\"{full}\"" : $"/select,\"{full}\"";
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = argument,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Warn($"Could not open a path in Explorer: {ex.Message}");
            _ = PostWebMessage(new ScanErrorMessage($"Failed to open path: {ex.Message}", terminal: false));
        }
    }

    // -----------------------------------------------------------------
    // Plumbing
    // -----------------------------------------------------------------

    private static FolderStatDto ToDto(FolderStat f) => new(f.Path, f.Bytes, f.AllocatedBytes, f.FileCount, f.Measured);
    private static ExtStatDto ToDto(ExtStat e) => new(e.Extension, e.Bytes, e.AllocatedBytes, e.FileCount);
    private static FileStatDto ToDto(FileStat f) => new(f.Path, f.Bytes, f.AllocatedBytes);

    internal static CoverageDto ToDto(ScanCoverage c) => new(
        c.ExcludedBytes, c.ExcludedFiles, c.ExcludedDirectories,
        c.UnreadableDirectories, c.SkippedReparsePoints,
        c.DeduplicatedHardLinks, c.DeduplicatedBytes,
        c.ExcludedRoots.ToArray(), c.UnreadableSamples.ToArray(),
        c.CountsHardLinksOnce, c.AllocatedSizeMeasured, c.IsComplete,
        c.FilesystemMetadataBytes);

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
        CancelScan(null);
        CancelAiRequest();
        CancelRecycle(null);
        _progressTimer.Dispose();
        base.OnClosed(e);
    }

    /// <summary>One scan's identity, cancellation, and latest totals.</summary>
    private sealed class ScanSession
    {
        public ScanSession(string path)
        {
            Id = Guid.NewGuid().ToString("N");
            Path = path;
            StartedUtc = DateTime.UtcNow;
            Cancellation = new CancellationTokenSource();
            Coverage = ScanCoverage.Empty;
            TopFolders = Array.Empty<FolderStat>();
            ByExtension = Array.Empty<ExtStat>();
        }

        public string Id { get; }
        public string Path { get; }
        public string Engine { get; private set; } = "";
        public DateTime StartedUtc { get; private set; }
        public CancellationTokenSource Cancellation { get; }

        public long Files;
        public long Dirs;
        public long Bytes;
        public long Allocated;
        public long ElapsedMs;

        public ScanCoverage Coverage { get; private set; }
        public IReadOnlyList<FolderStat> TopFolders { get; private set; }
        public IReadOnlyList<ExtStat> ByExtension { get; private set; }

        /// <summary>Folder index from the completed scan; drill-down reads it.</summary>
        public IScanIndex? Index { get; private set; }

        public void Reset(string engine)
        {
            Engine = engine;
            StartedUtc = DateTime.UtcNow;
            Files = Dirs = Bytes = Allocated = 0;
            Coverage = ScanCoverage.Empty;
            TopFolders = Array.Empty<FolderStat>();
            ByExtension = Array.Empty<ExtStat>();
            Index = null;
        }

        public void Update(ScanBatch batch)
        {
            Files = batch.FilesScanned;
            Dirs = batch.DirsScanned;
            Bytes = batch.BytesTotal;
            Allocated = batch.AllocatedBytesTotal;
            Coverage = batch.Coverage;
            if (batch.TopFolders.Count > 0) TopFolders = batch.TopFolders;
            if (batch.ByExtensionTopN.Count > 0) ByExtension = batch.ByExtensionTopN;
            if (batch.Index is not null) Index = batch.Index;
        }
    }

    /// <summary>One item the user has been asked about, and has not yet confirmed.</summary>
    private sealed class RecycleRequest(string id, string scanRoot)
    {
        public string Id { get; } = id;
        public string ScanRoot { get; } = scanRoot;
        public ProtectedLocations Locations { get; } = ProtectedLocations.ForThisMachine();
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>Set once the item has been checked and measured; nothing can be confirmed before that.</summary>
        public RecycleCandidate? Candidate { get; set; }
    }

    /// <summary>One AI request's identity and cancellation.</summary>
    private sealed class AiRequest
    {
        public AiRequest(string scanId, string requestId)
        {
            ScanId = scanId;
            RequestId = requestId;
            Cancellation = new CancellationTokenSource();
        }

        public string ScanId { get; }
        public string RequestId { get; }
        public CancellationTokenSource Cancellation { get; }

        /// <summary>
        /// A slow answer is only useful if both the request and the scan it describes
        /// are still the current ones; otherwise it belongs to a screen the user left.
        /// </summary>
        public bool IsStillCurrent(AiRequest? active, string? activeScanId) =>
            ReferenceEquals(active, this) && string.Equals(activeScanId, ScanId, StringComparison.Ordinal);
    }
}
