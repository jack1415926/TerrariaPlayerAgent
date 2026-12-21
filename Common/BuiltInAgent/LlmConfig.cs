using System;
using System.IO;
using System.Text.Json;

namespace TerrariaPlayerAgent.Common.BuiltInAgent;

// Private host-local LLM configuration. Never synced over multiplayer packets.
public sealed record LlmSettings(
    bool Enabled,
    string BaseUrl,
    string ApiKey,
    string Model,
    int TimeoutSeconds,
    int ChatHistoryTurns,
    int MaxGoalTurns)
{
    public const string DefaultBaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-chat";

    public bool IsLocalEndpoint
    {
        get
        {
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? uri)) return false;
            return uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsReady => Enabled &&
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Model) &&
        (!string.IsNullOrWhiteSpace(ApiKey) || IsLocalEndpoint);

    public string MaskedKey
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ApiKey)) return IsLocalEndpoint ? "(本地免密钥)" : "(未配置)";
            string k = ApiKey.Trim();
            return k.Length <= 8 ? "****" : $"{k[..4]}…{k[^4..]}";
        }
    }

    public string CompletionsUrl
    {
        get
        {
            string trimmed = BaseUrl.Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                return trimmed;
            return trimmed + "/chat/completions";
        }
    }

    public string StatusSummary(string configPath) => IsReady
        ? $"内置模型已就绪：{Model} @ {BaseUrl}（Key: {MaskedKey}，多轮记忆 {ChatHistoryTurns} 轮，超时 {TimeoutSeconds}s）。配置文件：{configPath}"
        : $"内置模型未启用（仅离线本地队友运行）。如需开启在线聊天与规划，请在本机编辑 {configPath} 填入 apiKey（不会同步给其他玩家），修改后自动热加载。";
}

public sealed class LlmConfigLoader
{
    private static readonly JsonSerializerOptions WriteJson = new() { WriteIndented = true };
    private readonly string configPath;
    private DateTime lastWriteUtc = DateTime.MinValue;
    private LlmSettings? cached;

    public LlmConfigLoader(string tpaDirectory)
    {
        configPath = Path.Combine(tpaDirectory, "llm.json");
    }

    public string ConfigPath => configPath;

    public static bool BuiltInDisabledByEnv =>
        Environment.GetEnvironmentVariable("TPA_BUILTIN_AGENT") == "0";

    public void EnsureTemplateExists()
    {
        try
        {
            string? dir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(configPath)) return;

            var template = new
            {
                enabled = true,
                baseUrl = LlmSettings.DefaultBaseUrl,
                apiKey = "",
                model = LlmSettings.DefaultModel,
                timeoutSeconds = 25,
                chatHistoryTurns = 6,
                maxGoalTurns = 8
            };
            File.WriteAllText(configPath, JsonSerializer.Serialize(template, WriteJson));
        }
        catch
        {
            // Non-fatal: env vars or later manual creation still work.
        }
    }

    public LlmSettings Load(bool force = false)
    {
        if (BuiltInDisabledByEnv)
            return new LlmSettings(false, LlmSettings.DefaultBaseUrl, "", LlmSettings.DefaultModel, 25, 6, 8);

        DateTime mtime = File.Exists(configPath) ? File.GetLastWriteTimeUtc(configPath) : DateTime.MinValue;
        if (!force && cached != null && mtime == lastWriteUtc)
            return cached;

        bool enabled = true;
        string baseUrl = EnvOr("TPA_API_BASE_URL", LlmSettings.DefaultBaseUrl);
        string apiKey = EnvOr("TPA_API_KEY", EnvOr("DEEPSEEK_API_KEY", ""));
        string model = EnvOr("TPA_MODEL", LlmSettings.DefaultModel);
        int timeoutSec = ParseInt(Environment.GetEnvironmentVariable("TPA_LLM_TIMEOUT_SEC"), 25);
        int historyTurns = 6;
        int maxGoalTurns = 8;

        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        enabled = en.GetBoolean();
                    if (TryString(root, "baseUrl", out string fileUrl)) baseUrl = fileUrl;
                    if (TryString(root, "apiKey", out string fileKey)) apiKey = fileKey;
                    if (TryString(root, "model", out string fileModel)) model = fileModel;
                    if (TryInt(root, "timeoutSeconds", out int fileTimeout)) timeoutSec = fileTimeout;
                    if (TryInt(root, "chatHistoryTurns", out int fileHist)) historyTurns = fileHist;
                    if (TryInt(root, "maxGoalTurns", out int fileTurns)) maxGoalTurns = fileTurns;
                }
            }
            catch
            {
                enabled = false;
            }
        }

        lastWriteUtc = mtime;
        cached = new LlmSettings(
            enabled,
            baseUrl.Trim(),
            apiKey.Trim(),
            model.Trim(),
            Math.Clamp(timeoutSec, 5, 90),
            Math.Clamp(historyTurns, 0, 12),
            Math.Clamp(maxGoalTurns, 2, 16));
        return cached;
    }

    private static string EnvOr(string name, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, out int value) ? value : fallback;

    private static bool TryString(JsonElement obj, string key, out string value)
    {
        value = "";
        if (!obj.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.String) return false;
        string? text = prop.GetString();
        if (string.IsNullOrWhiteSpace(text)) return false;
        value = text.Trim();
        return true;
    }

    private static bool TryInt(JsonElement obj, string key, out int value)
    {
        value = 0;
        return obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value);
    }
}
