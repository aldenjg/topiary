using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop;

public sealed class OpenAIService
{
    private readonly string? _apiKey;
    private readonly HttpClient _httpClient;

    public OpenAIService(string? apiKey = null)
    {
        _apiKey = apiKey ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        _httpClient = new HttpClient();
        _httpClient.Timeout = TimeSpan.FromSeconds(30);
        
        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_apiKey);

    public async Task<List<AIInsight>> GenerateInsightsAsync(
        IReadOnlyList<FolderStat> topFolders,
        IReadOnlyList<ExtStat> byExtension,
        ScanProgress progress,
        CancellationToken ct = default)
    {
        if (!IsAvailable)
        {
            return new List<AIInsight>();
        }

        try
        {
            // Prepare aggregated data for AI analysis (privacy-first: no file paths, only statistics)
            var folderData = topFolders
                .Take(20)
                .Select(f => new
                {
                    path = f.Path,
                    sizeGB = f.Bytes / (1024.0 * 1024.0 * 1024.0),
                    fileCount = f.FileCount
                })
                .ToList();

            var extensionData = byExtension
                .Take(20)
                .Select(e => new
                {
                    extension = e.Extension,
                    sizeGB = e.Bytes / (1024.0 * 1024.0 * 1024.0),
                    fileCount = e.FileCount
                })
                .ToList();

            var totalSizeGB = progress.BytesTotal / (1024.0 * 1024.0 * 1024.0);

            var prompt = $@"Analyze this disk space usage data and provide 3-5 actionable insights for smart storage management. Focus on:
1. Identifying opportunities to free up space
2. Detecting unusual patterns or potential issues
3. Recommending optimization strategies
4. Highlighting large folders or file types that could be archived or cleaned

Data Summary:
- Total Size: {totalSizeGB:F2} GB
- Files Scanned: {progress.FilesScanned:N0}
- Directories Scanned: {progress.DirsScanned:N0}

Top Folders (by size):
{JsonSerializer.Serialize(folderData, new JsonSerializerOptions { WriteIndented = true })}

Top File Extensions (by size):
{JsonSerializer.Serialize(extensionData, new JsonSerializerOptions { WriteIndented = true })}

Provide insights in JSON format:
{{
  ""insights"": [
    {{
      ""title"": ""Short descriptive title"",
      ""description"": ""Detailed explanation and recommendation"",
      ""category"": ""cache|media|development|system|documents|other"",
      ""potentialSavingsGB"": 0.0,
      ""priority"": ""high|medium|low""
    }}
  ]
}}

Only include insights that are actionable and meaningful. Be specific about potential savings when possible.";

            var requestBody = new
            {
                model = "gpt-4o-mini",
                messages = new[]
                {
                    new { role = "system", content = "You are a storage optimization expert. Provide concise, actionable insights based on disk usage statistics. Always respond with valid JSON only." },
                    new { role = "user", content = prompt }
                },
                temperature = 0.7,
                response_format = new { type = "json_object" }
            };

            var jsonRequest = JsonSerializer.Serialize(requestBody);
            var content = new StringContent(jsonRequest, Encoding.UTF8, "application/json");

            var response = await _httpClient.PostAsync("https://api.openai.com/v1/chat/completions", content, ct);
            response.EnsureSuccessStatusCode();

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            var apiResponse = JsonSerializer.Deserialize<OpenAIResponse>(responseJson, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (apiResponse?.Choices != null && apiResponse.Choices.Length > 0)
            {
                var messageContent = apiResponse.Choices[0].Message?.Content;
                if (!string.IsNullOrEmpty(messageContent))
                {
                    // Parse JSON response
                    var jsonStart = messageContent.IndexOf('{');
                    var jsonEnd = messageContent.LastIndexOf('}') + 1;
                    
                    if (jsonStart >= 0 && jsonEnd > jsonStart)
                    {
                        var jsonContent = messageContent.Substring(jsonStart, jsonEnd - jsonStart);
                        var aiResponse = JsonSerializer.Deserialize<AIResponse>(jsonContent, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                        if (aiResponse?.Insights != null)
                        {
                            return aiResponse.Insights.Select(i => new AIInsight
                            {
                                Title = i.Title,
                                Description = i.Description,
                                Category = i.Category,
                                PotentialSavingsGB = i.PotentialSavingsGB,
                                Priority = i.Priority
                            }).ToList();
                        }
                    }
                }
            }

            return new List<AIInsight>();
        }
        catch (Exception ex)
        {
            // Log error but don't crash - return empty insights
            System.Diagnostics.Debug.WriteLine($"OpenAI API error: {ex.Message}");
            return new List<AIInsight>();
        }
    }

    private sealed class OpenAIResponse
    {
        public Choice[]? Choices { get; set; }
    }

    private sealed class Choice
    {
        public Message? Message { get; set; }
    }

    private sealed class Message
    {
        public string? Content { get; set; }
    }

    private sealed class AIResponse
    {
        public List<AIInsightData>? Insights { get; set; }
    }

    private sealed class AIInsightData
    {
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = "other";
        public double PotentialSavingsGB { get; set; }
        public string Priority { get; set; } = "medium";
    }
}

public sealed class AIInsight
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "other";
    public double PotentialSavingsGB { get; set; }
    public string Priority { get; set; } = "medium";
}

public sealed record ScanProgress(
    long FilesScanned,
    long DirsScanned,
    long BytesTotal
);

