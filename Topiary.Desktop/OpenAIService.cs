using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop;

/// <summary>
/// Generates cleanup insights from aggregated scan statistics via the OpenAI
/// Responses API with strict structured outputs. Privacy-first: only folder
/// paths, extension totals, and drive-level numbers are sent — never individual
/// file names or contents.
/// </summary>
public sealed class OpenAIService
{
    private const string DefaultModel = "gpt-5.6-luna";
    private const string ResponsesEndpoint = "https://api.openai.com/v1/responses";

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
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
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

    public async Task<AIInsightResult> GenerateInsightsAsync(AIAnalysisContext context, CancellationToken ct = default)
    {
        if (!IsAvailable)
        {
            return AIInsightResult.Unavailable();
        }

        try
        {
            var requestBody = new
            {
                model = _model,
                instructions = SystemInstructions,
                input = BuildAnalysisInput(context),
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

            var json = JsonSerializer.Serialize(requestBody);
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OpenAI API error: {ex}");
            return AIInsightResult.Failed(ex.Message);
        }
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

    internal static string BuildAnalysisInput(AIAnalysisContext context)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        var sb = new StringBuilder();

        sb.AppendLine($"Scan root: {context.ScanPath}");
        sb.AppendLine($"Scanned: {context.Progress.BytesTotal / gb:F1} GB across {context.Progress.FilesScanned:N0} files in {context.Progress.DirsScanned:N0} directories.");

        if (context.DriveTotalBytes > 0)
        {
            var freePct = 100.0 * context.DriveFreeBytes / context.DriveTotalBytes;
            sb.AppendLine($"Drive capacity: {context.DriveTotalBytes / gb:F0} GB total, {context.DriveFreeBytes / gb:F1} GB free ({freePct:F0}% free).");
        }

        sb.AppendLine();
        sb.AppendLine("Largest folders (size | share of scan | files | path):");
        foreach (var folder in context.TopFolders.Take(25))
        {
            var share = context.Progress.BytesTotal > 0 ? 100.0 * folder.Bytes / context.Progress.BytesTotal : 0;
            sb.AppendLine($"- {folder.Bytes / gb:F2} GB | {share:F1}% | {folder.FileCount:N0} files | {folder.Path}");
        }

        sb.AppendLine();
        sb.AppendLine("Largest file extensions (size | files | extension):");
        foreach (var ext in context.ByExtension.Take(25))
        {
            sb.AppendLine($"- {ext.Bytes / gb:F2} GB | {ext.FileCount:N0} files | {ext.Extension}");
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

/// <summary>Aggregated, privacy-safe context handed to the AI for analysis.</summary>
public sealed record AIAnalysisContext(
    string ScanPath,
    long DriveTotalBytes,
    long DriveFreeBytes,
    IReadOnlyList<FolderStat> TopFolders,
    IReadOnlyList<ExtStat> ByExtension,
    ScanProgress Progress
);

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
    long BytesTotal
);
