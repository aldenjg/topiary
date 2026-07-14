using System.Text.Json.Serialization;

namespace Topiary.Desktop;

// Messages from Web to C#
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StartScanMessage), "StartScan")]
[JsonDerivedType(typeof(CancelScanMessage), "CancelScan")]
[JsonDerivedType(typeof(OpenPathMessage), "OpenPath")]
[JsonDerivedType(typeof(DrillDownMessage), "DrillDown")]
[JsonDerivedType(typeof(GetDrivesMessage), "GetDrives")]
[JsonDerivedType(typeof(GenerateAIInsightsMessage), "GenerateAIInsights")]
[JsonDerivedType(typeof(SetApiKeyMessage), "SetApiKey")]
public abstract record FromWebMessage;

public sealed record StartScanMessage(string path, string[] excludes) : FromWebMessage;
public sealed record CancelScanMessage : FromWebMessage;
public sealed record OpenPathMessage(string path) : FromWebMessage;
public sealed record DrillDownMessage(string path) : FromWebMessage;
public sealed record GetDrivesMessage : FromWebMessage;
public sealed record GenerateAIInsightsMessage : FromWebMessage;
public sealed record SetApiKeyMessage(string apiKey) : FromWebMessage;

// Messages from C# to Web
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ScanStartedMessage), "ScanStarted")]
[JsonDerivedType(typeof(ScanProgressMessage), "ScanProgress")]
[JsonDerivedType(typeof(ScanBatchMessage), "ScanBatch")]
[JsonDerivedType(typeof(ScanCompleteMessage), "ScanComplete")]
[JsonDerivedType(typeof(ScanErrorMessage), "ScanError")]
[JsonDerivedType(typeof(DrivesMessage), "Drives")]
[JsonDerivedType(typeof(AIInsightsMessage), "AIInsights")]
[JsonDerivedType(typeof(ApiKeyStatusMessage), "ApiKeyStatus")]
public abstract record ToWebMessage;

public sealed record ScanStartedMessage(string path, string engine) : ToWebMessage;
public sealed record ScanProgressMessage(long filesScanned, long dirsScanned, long bytesTotal, double filesPerSec) : ToWebMessage;
public sealed record ScanBatchMessage(FolderStatDto[] topFolders, ExtStatDto[] byExtension, string timestamp) : ToWebMessage;
public sealed record ScanCompleteMessage(long elapsedMs) : ToWebMessage;
public sealed record ScanErrorMessage(string message) : ToWebMessage;
public sealed record DrivesMessage(DriveDto[] drives) : ToWebMessage;
public sealed record AIInsightsMessage(string status, AIInsightDto[] insights, string? error) : ToWebMessage;
public sealed record ApiKeyStatusMessage(bool hasKey) : ToWebMessage;

// DTOs for serialization
public sealed record DriveDto(string Root, string Label, long TotalBytes, long FreeBytes, string Format);
public sealed record FolderStatDto(string Path, long Bytes, long FileCount);
public sealed record ExtStatDto(string Extension, long Bytes, long FileCount);
public sealed record AIInsightDto(string Title, string Description, string Category, double PotentialSavingsGB, string Priority, string Action, string? Path);