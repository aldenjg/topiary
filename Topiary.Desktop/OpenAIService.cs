using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop;

/// <summary>
/// Generates cleanup insights from scan summaries via the OpenAI Responses API
/// with strict structured outputs.
///
/// <para><b>What leaves the machine.</b> The request contains the scan root path,
/// the paths and sizes of the largest folders, file-extension totals, and drive
/// capacity. Folder paths are real paths and can include a user name — individual
/// file names and file contents are never sent. <see cref="BuildAnalysisInput"/>
/// produces exactly the text that is transmitted, and the UI shows it to the user
/// before anything is sent.</para>
///
/// <para><b>Retention.</b> Requests set <c>store: false</c>, so OpenAI does not
/// retain them as application state. This costs the ability to inspect past
/// responses in the OpenAI dashboard, which is the right trade for a disk
/// analyzer.</para>
/// </summary>
public sealed class OpenAIService
{
    private const string DefaultModel = "gpt-5.6-luna";
    private const string ResponsesEndpoint = "https://api.openai.com/v1/responses";

    /// <summary>How long to wait for OpenAI before giving up and saying so.</summary>
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(90);

    private readonly string? _envApiKey;
    private volatile string? _storedApiKey;
    private readonly string _model;
    private readonly HttpClient _httpClient;

    public OpenAIService(string? storedApiKey = null)
    {
        _envApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        _storedApiKey = storedApiKey;
        _model = Environment.GetEnvironmentVariable("TOPIARY_OPENAI_MODEL") is { Length: > 0 } model
            ? model
            : DefaultModel;
        _httpClient = new HttpClient { Timeout = RequestTimeout };
    }

    // The key saved in-app wins — the user chose it explicitly. The
    // OPENAI_API_KEY environment variable is only a fallback so developers can
    // run without saving a key; a stale env var must never shadow a key the
    // user just entered.
    private string? ApiKey =>
        !string.IsNullOrWhiteSpace(_storedApiKey) ? _storedApiKey : _envApiKey;

    public bool IsAvailable => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Where the active key comes from: "stored", "environment", or "none".</summary>
    public string KeySource =>
        !string.IsNullOrWhiteSpace(_storedApiKey) ? "stored"
        : !string.IsNullOrWhiteSpace(_envApiKey) ? "environment"
        : "none";

    /// <summary>Swaps the user-saved key at runtime (null/blank clears it).</summary>
    public void UpdateStoredApiKey(string? apiKey)
    {
        _storedApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
    }

    /// <summary>The endpoint requests are sent to. Shown in the transmission preview.</summary>
    public string Endpoint => ResponsesEndpoint;

    /// <summary>The model requests are sent to. Shown in the transmission preview.</summary>
    public string Model => _model;

    public async Task<AIInsightResult> GenerateInsightsAsync(AIAnalysisContext context, CancellationToken ct = default)
    {
        if (!IsAvailable)
        {
            return AIInsightResult.Unavailable();
        }

        try
        {
            var json = BuildRequestBody(_model, context);
            using var request = new HttpRequestMessage(HttpMethod.Post, ResponsesEndpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            using var response = await _httpClient.SendAsync(request, ct);

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                return AIInsightResult.Failed($"OpenAI API returned {(int)response.StatusCode}: {ExtractApiError(responseJson)}");
            }

            var outputText = ExtractOutputText(responseJson);
            if (outputText is null)
            {
                return AIInsightResult.Failed("OpenAI response contained no output text.");
            }

            var parsed = JsonSerializer.Deserialize<InsightPayload>(outputText, JsonOptions);
            var insights = (parsed?.Insights ?? new List<AIInsight>())
                .Where(i => !string.IsNullOrWhiteSpace(i.Title))
                .ToList();

            return AIInsightResult.Ok(insights);
        }
        catch (OperationCanceledException ex)
        {
            // HttpClient surfaces its own timeout as a cancellation, indistinguishable
            // by type from the user cancelling. Rethrowing both meant a timed-out
            // request sent no answer at all and the panel span forever.
            var timedOut = ClassifyCancellation(ex, ct);
            if (timedOut is not null)
                return timedOut;
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OpenAI API error: {ex}");
            return AIInsightResult.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Tells a request timeout apart from a cancellation the user asked for.
    /// Returns a failure result for the former and null for the latter, which the
    /// caller rethrows.
    /// </summary>
    internal static AIInsightResult? ClassifyCancellation(OperationCanceledException exception, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return null; // the caller cancelled; that is not a failure to report

        _ = exception;
        return AIInsightResult.Failed(
            $"OpenAI did not respond within {RequestTimeout.TotalSeconds:F0} seconds. " +
            "The scan results are unaffected — try again, or continue without suggestions.");
    }

    /// <summary>
    /// The complete request body, as JSON. Extracted so the privacy-relevant parts
    /// — what is sent, and whether OpenAI is allowed to retain it — are verifiable
    /// in a test instead of only by reading the code.
    /// </summary>
    internal static string BuildRequestBody(string model, AIAnalysisContext context)
    {
        var body = new
        {
            model,
            instructions = SystemInstructions,
            input = BuildAnalysisInput(context),
            // Without this the Responses API retains the request and response as
            // application state for 30 days by default. A disk analyzer has no
            // business leaving a copy of someone's folder layout on a server.
            store = false,
            // Suggestions should arrive seconds after the scan, not minutes;
            // low effort is plenty for pattern-matching over aggregates.
            reasoning = new { effort = "low" },
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = "cleanup_insights",
                    strict = true,
                    schema = InsightSchema,
                },
            },
        };

        return JsonSerializer.Serialize(body);
    }

    private const string SystemInstructions =
        """
        You are a Windows storage analyst embedded in a disk space analyzer. You receive
        aggregated scan statistics (folder sizes, file-extension totals, drive capacity).
        Produce 3-6 cleanup insights, ordered by potential impact.

        Rules:
        - Ground every insight in the supplied numbers. Never invent folders, sizes, or
          file types that are not in the data. Quote real sizes from the data.
        - When an insight concerns a specific folder from the data, set "path" to that
          exact folder path so the app can open it in Explorer; otherwise set it to null.
        - "action" is one short imperative sentence with the concrete next step, naming
          the specific Windows tool or command when one exists (Storage Sense, Disk
          Cleanup, "cleanmgr", "wsl --manage <distro> --set-sparse", "npm cache clean",
          "DISM /Online /Cleanup-Image /StartComponentCleanup", uninstalling via
          Settings > Apps, etc.). Only recommend safe, reversible, or well-known steps.
        - "potentialSavingsGB" is a conservative estimate of what the action could
          realistically free, derived from the data; use 0 if you cannot estimate.
        - Consider drive pressure: if free space is low relative to capacity, prioritize
          insights that free space fastest and say so.
        - Skip generic advice ("delete unused files"), speculation about folders you
          cannot see inside, and anything that risks user data (e.g. never suggest
          deleting Documents, Pictures, or whole user profiles).
        - Windows-specific knowledge you may apply when the data supports it: WinSxS is
          cleaned by DISM not manual deletion; C:\Windows\Installer holds .msi/.msp
          caches (orphans removable with PatchCleaner); .vhdx usually means WSL/Docker
          disks that can be compacted; node_modules and NuGet/pip caches are safely
          rebuildable; browser and shader caches regenerate; Downloads is a common dump
          for stale installers (.exe/.msi/.zip).
        """;

    /// <summary>
    /// Builds the request body verbatim. This is the single source of truth for
    /// what leaves the machine: the UI renders the same string in the "what will be
    /// sent" preview, so the disclosure can never drift from the implementation.
    /// </summary>
    public static string BuildAnalysisInput(AIAnalysisContext context)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        var sb = new StringBuilder();

        sb.AppendLine($"Scan root: {context.ScanPath}");
        sb.AppendLine($"Scanned: {context.Progress.BytesTotal / gb:F1} GB across {context.Progress.FilesScanned:N0} files in {context.Progress.DirsScanned:N0} directories.");
        if (context.Progress.AllocatedBytesTotal > 0)
            sb.AppendLine($"Space actually occupied on disk: {context.Progress.AllocatedBytesTotal / gb:F1} GB.");
        if (!context.CoverageSummary.IsComplete)
            sb.AppendLine($"Coverage: {context.CoverageSummary.Describe()}");

        if (context.DriveTotalBytes > 0)
        {
            var freePct = 100.0 * context.DriveFreeBytes / context.DriveTotalBytes;
            sb.AppendLine($"Drive capacity: {context.DriveTotalBytes / gb:F0} GB total, {context.DriveFreeBytes / gb:F1} GB free ({freePct:F0}% free).");
        }

        sb.AppendLine();
        sb.AppendLine("Largest folders (size | on disk | share of scan | files | path):");
        foreach (var folder in context.TopFolders.Take(25))
        {
            var share = context.Progress.BytesTotal > 0 ? 100.0 * folder.Bytes / context.Progress.BytesTotal : 0;
            sb.AppendLine($"- {folder.Bytes / gb:F2} GB | {folder.AllocatedBytes / gb:F2} GB | {share:F1}% | {folder.FileCount:N0} files | {folder.Path}");
        }

        sb.AppendLine();
        sb.AppendLine("Largest file extensions (size | on disk | files | extension):");
        foreach (var ext in context.ByExtension.Take(25))
        {
            sb.AppendLine($"- {ext.Bytes / gb:F2} GB | {ext.AllocatedBytes / gb:F2} GB | {ext.FileCount:N0} files | {ext.Extension}");
        }

        return sb.ToString();
    }

    // Strict structured-output schema: every property required, no extras allowed,
    // enums instead of free-form strings. The API guarantees conforming output.
    private static readonly JsonElement InsightSchema = JsonSerializer.Deserialize<JsonElement>(
        """
        {
          "type": "object",
          "properties": {
            "insights": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string", "description": "Short, specific headline for the insight." },
                  "description": { "type": "string", "description": "1-3 sentences explaining what the data shows and why it matters." },
                  "category": { "type": "string", "enum": ["cache", "media", "development", "system", "documents", "apps", "other"] },
                  "priority": { "type": "string", "enum": ["high", "medium", "low"] },
                  "potentialSavingsGB": { "type": "number", "description": "Conservative estimate of reclaimable space in GB; 0 if unknown." },
                  "action": { "type": "string", "description": "One imperative sentence with the concrete next step." },
                  "path": { "type": ["string", "null"], "description": "Exact folder path from the data this insight refers to, or null." }
                },
                "required": ["title", "description", "category", "priority", "potentialSavingsGB", "action", "path"],
                "additionalProperties": false
              }
            }
          },
          "required": ["insights"],
          "additionalProperties": false
        }
        """);

    /// <summary>
    /// Pulls the generated text out of a Responses API result:
    /// output[] -> item with type "message" -> content[] -> item with type "output_text".
    /// </summary>
    internal static string? ExtractOutputText(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("status", out var status) && status.GetString() != "completed")
        {
            return null;
        }

        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in output.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var itemType) && itemType.GetString() == "message" &&
                item.TryGetProperty("content", out var contents) && contents.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in contents.EnumerateArray())
                {
                    if (part.TryGetProperty("type", out var partType) && partType.GetString() == "output_text" &&
                        part.TryGetProperty("text", out var text))
                    {
                        return text.GetString();
                    }
                }
            }
        }

        return null;
    }

    internal static string ExtractApiError(string responseJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message))
            {
                return message.GetString() ?? "unknown error";
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body; fall through.
        }

        return "unknown error";
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class InsightPayload
    {
        public List<AIInsight>? Insights { get; set; }
    }
}

/// <summary>
/// The scan summary handed to the AI. Folder-level only — no individual file
/// names, no file contents. Folder paths are included verbatim because an
/// insight that cannot name the folder it is about is useless.
/// </summary>
public sealed record AIAnalysisContext(
    string ScanPath,
    long DriveTotalBytes,
    long DriveFreeBytes,
    IReadOnlyList<FolderStat> TopFolders,
    IReadOnlyList<ExtStat> ByExtension,
    ScanProgress Progress,
    ScanCoverage CoverageSummary
);

/// <summary>Turns a <see cref="ScanCoverage"/> into a sentence for humans and for the model.</summary>
public static class CoverageText
{
    public static string Describe(this ScanCoverage coverage)
    {
        // Metadata is not a gap in the scan, but the model is told about it anyway:
        // it explains part of the difference from the volume's used space, and
        // without it the model invents an explanation for that difference.
        var metadata = coverage.FilesystemMetadataBytes > 0
            ? $" {Gb(coverage.FilesystemMetadataBytes)} GB of the volume is filesystem metadata, which belongs to no file."
            : string.Empty;

        if (coverage.IsComplete)
            return "complete — every folder under the scan root was read." + metadata;

        var parts = new List<string>();
        if (coverage.ExcludedBytes > 0)
            parts.Add($"{Gb(coverage.ExcludedBytes)} GB in {coverage.ExcludedDirectories:N0} excluded folders was not counted");
        if (coverage.UnreadableDirectories > 0)
            parts.Add($"{coverage.UnreadableDirectories:N0} folders could not be read (permissions)");
        if (coverage.SkippedReparsePoints > 0)
            parts.Add($"{coverage.SkippedReparsePoints:N0} junctions or symlinks were not followed");
        if (coverage.DeduplicatedHardLinks > 0)
            parts.Add($"{coverage.DeduplicatedHardLinks:N0} hard links were counted once ({Gb(coverage.DeduplicatedBytes)} GB of shared data)");

        return (parts.Count == 0 ? "complete." : "partial — " + string.Join("; ", parts) + ".") + metadata;

        static string Gb(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("F1");
    }
}

public sealed class AIInsight
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "other";
    public string Priority { get; set; } = "medium";
    public double PotentialSavingsGB { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Path { get; set; }
}

/// <summary>
/// Outcome of an insight request. Status is "ok", "unavailable" (no API key),
/// or "error" — the UI renders each state differently instead of guessing.
/// </summary>
public sealed record AIInsightResult(string Status, List<AIInsight> Insights, string? Error)
{
    public static AIInsightResult Ok(List<AIInsight> insights) => new("ok", insights, null);
    public static AIInsightResult Unavailable() => new("unavailable", new List<AIInsight>(), null);
    public static AIInsightResult Failed(string error) => new("error", new List<AIInsight>(), error);
}

public sealed record ScanProgress(
    long FilesScanned,
    long DirsScanned,
    long BytesTotal,
    long AllocatedBytesTotal = 0
);
