using System.Text.Json.Serialization;

namespace Topiary.Desktop;

// ---------------------------------------------------------------------------
// Messages from Web to C#
//
// Anything tied to a particular scan carries that scan's id. The host discards
// requests for a scan that is no longer the active one, so a late click on a
// stale result can never act on the wrong data.
// ---------------------------------------------------------------------------

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StartScanMessage), "StartScan")]
[JsonDerivedType(typeof(CancelScanMessage), "CancelScan")]
[JsonDerivedType(typeof(OpenPathMessage), "OpenPath")]
[JsonDerivedType(typeof(DrillDownMessage), "DrillDown")]
[JsonDerivedType(typeof(GetDrivesMessage), "GetDrives")]
[JsonDerivedType(typeof(GenerateAIInsightsMessage), "GenerateAIInsights")]
[JsonDerivedType(typeof(GetAIPreviewMessage), "GetAIPreview")]
[JsonDerivedType(typeof(SetAIConsentMessage), "SetAIConsent")]
[JsonDerivedType(typeof(SetApiKeyMessage), "SetApiKey")]
[JsonDerivedType(typeof(GetApiKeyStatusMessage), "GetApiKeyStatus")]
[JsonDerivedType(typeof(BrowseForFolderMessage), "BrowseForFolder")]
[JsonDerivedType(typeof(GetAppInfoMessage), "GetAppInfo")]
[JsonDerivedType(typeof(ExportDiagnosticsMessage), "ExportDiagnostics")]
public abstract record FromWebMessage;

/// <summary>
/// <paramref name="mode"/> is "standard" (unprivileged directory walk) or "fast"
/// (raw MFT read, which needs administrator rights and may trigger a UAC prompt).
/// </summary>
public sealed record StartScanMessage(string path, string[] excludes, string? mode = null) : FromWebMessage;
public sealed record CancelScanMessage(string? scanId = null) : FromWebMessage;
public sealed record OpenPathMessage(string path) : FromWebMessage;
public sealed record DrillDownMessage(string path, string? scanId = null, string? requestId = null) : FromWebMessage;
public sealed record GetDrivesMessage : FromWebMessage;
public sealed record GenerateAIInsightsMessage(string? scanId = null, string? requestId = null) : FromWebMessage;
public sealed record GetAIPreviewMessage(string? scanId = null) : FromWebMessage;
public sealed record SetAIConsentMessage(bool enabled) : FromWebMessage;
public sealed record SetApiKeyMessage(string apiKey) : FromWebMessage;
public sealed record GetApiKeyStatusMessage : FromWebMessage;
public sealed record BrowseForFolderMessage : FromWebMessage;
public sealed record GetAppInfoMessage : FromWebMessage;
public sealed record ExportDiagnosticsMessage : FromWebMessage;

// ---------------------------------------------------------------------------
// Messages from C# to Web
// ---------------------------------------------------------------------------

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ScanStartedMessage), "ScanStarted")]
[JsonDerivedType(typeof(ScanProgressMessage), "ScanProgress")]
[JsonDerivedType(typeof(ScanBatchMessage), "ScanBatch")]
[JsonDerivedType(typeof(ScanCompleteMessage), "ScanComplete")]
[JsonDerivedType(typeof(ScanErrorMessage), "ScanError")]
[JsonDerivedType(typeof(DrivesMessage), "Drives")]
[JsonDerivedType(typeof(DirectoryListingMessage), "DirectoryListing")]
[JsonDerivedType(typeof(AIInsightsMessage), "AIInsights")]
[JsonDerivedType(typeof(AIPreviewMessage), "AIPreview")]
[JsonDerivedType(typeof(AIConsentStatusMessage), "AIConsentStatus")]
[JsonDerivedType(typeof(ApiKeyStatusMessage), "ApiKeyStatus")]
[JsonDerivedType(typeof(FolderPickedMessage), "FolderPicked")]
[JsonDerivedType(typeof(AppInfoMessage), "AppInfo")]
[JsonDerivedType(typeof(DiagnosticsExportedMessage), "DiagnosticsExported")]
public abstract record ToWebMessage;

public sealed record ScanStartedMessage(string scanId, string path, string engine, string engineDetail) : ToWebMessage;

public sealed record ScanProgressMessage(
    string scanId,
    long filesScanned,
    long dirsScanned,
    long bytesTotal,
    long allocatedBytesTotal,
    double filesPerSec) : ToWebMessage;

public sealed record ScanBatchMessage(
    string scanId,
    FolderStatDto[] topFolders,
    ExtStatDto[] byExtension,
    FileStatDto[] largestFiles,
    CoverageDto coverage,
    string timestamp) : ToWebMessage;

public sealed record ScanCompleteMessage(string scanId, long elapsedMs, CoverageDto coverage) : ToWebMessage;
/// <summary>
/// <paramref name="terminal"/> distinguishes "the scan has stopped" from "here is
/// something you should know while it continues" — for example that Topiary fell
/// back to the standard scan after elevation was declined. Treating a notice as
/// terminal left the UI showing a finished scan as still running, and vice versa.
/// </summary>
public sealed record ScanErrorMessage(string message, string? scanId = null, bool terminal = true) : ToWebMessage;
public sealed record DrivesMessage(DriveDto[] drives) : ToWebMessage;

public sealed record DirectoryListingMessage(
    string scanId,
    string requestId,
    string path,
    string? parentPath,
    FolderStatDto[] folders,
    FileStatDto[] files,
    long directFileBytes,
    long truncatedEntries,
    string? error) : ToWebMessage;

public sealed record AIInsightsMessage(
    string status,
    AIInsightDto[] insights,
    string? error,
    string? scanId = null,
    string? requestId = null) : ToWebMessage;

/// <summary>The exact text that would be sent to OpenAI, shown before anything leaves the machine.</summary>
public sealed record AIPreviewMessage(string scanId, string endpoint, string model, string payload) : ToWebMessage;

public sealed record AIConsentStatusMessage(bool enabled) : ToWebMessage;
public sealed record ApiKeyStatusMessage(bool hasKey, string source) : ToWebMessage;
public sealed record FolderPickedMessage(string? path) : ToWebMessage;

public sealed record AppInfoMessage(
    string version,
    bool isElevated,
    bool fastScanAvailable,
    string webView2Version) : ToWebMessage;

public sealed record DiagnosticsExportedMessage(string? path, string? error) : ToWebMessage;

// ---------------------------------------------------------------------------
// DTOs for serialization
// ---------------------------------------------------------------------------

public sealed record DriveDto(string Root, string Label, long TotalBytes, long FreeBytes, string Format);
/// <summary>
/// <paramref name="Measured"/> is false for a folder the scan never reached, so
/// the UI can say "not scanned" instead of showing a misleading zero.
/// </summary>
public sealed record FolderStatDto(string Path, long Bytes, long AllocatedBytes, long FileCount, bool Measured);
public sealed record ExtStatDto(string Extension, long Bytes, long AllocatedBytes, long FileCount);
public sealed record FileStatDto(string Path, long Bytes, long AllocatedBytes);

/// <summary>
/// How complete a scan is. The UI uses this to label results as exact or partial
/// instead of implying every byte on the volume was accounted for.
/// </summary>
public sealed record CoverageDto(
    long ExcludedBytes,
    long ExcludedFiles,
    long ExcludedDirectories,
    long UnreadableDirectories,
    long SkippedReparsePoints,
    long DeduplicatedHardLinks,
    long DeduplicatedBytes,
    string[] ExcludedRoots,
    string[] UnreadableSamples,
    bool CountsHardLinksOnce,
    bool AllocatedSizeMeasured,
    bool IsComplete,
    // Space the filesystem spends on its own structures. Occupied, but attributable
    // to no user-visible file — kept apart from ExcludedBytes so the UI never calls
    // NTFS bookkeeping an "excluded folder".
    long FilesystemMetadataBytes = 0);

public sealed record AIInsightDto(
    string Title,
    string Description,
    string Category,
    double PotentialSavingsGB,
    string Priority,
    string Action,
    string? Path);
