using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TerrariaPlayerAgent.Common.BuiltInAgent;

public sealed record LlmPreset(string Name, string BaseUrl, string Model, bool RequiresKey, string Note);

// Private host-local LLM configuration. Never synced over multiplayer packets.
public sealed record LlmSettings(
    bool Enabled,
    string BaseUrl,
    string ApiKey,
    string Model,
    int TimeoutSeconds,
    int ChatHistoryTurns,
    int MaxGoalTurns,
    string? ConfigIssue = null)
{
    public const string DefaultBaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-chat";

    public static readonly IReadOnlyList<LlmPreset> Presets =
    [
        new("deepseek", "https://api.deepseek.com", "deepseek-chat", true, "DeepSeek 官方接口"),
        new("openai", "https://api.openai.com/v1", "gpt-4o-mini", true, "OpenAI 官方接口"),
        new("ollama", "http://127.0.0.1:11434/v1", "qwen2.5", false, "本机 Ollama（免密钥）"),
        new("openrouter", "https://openrouter.ai/api/v1", "deepseek/deepseek-chat", true, "OpenRouter 聚合接口"),
        new("siliconflow", "https://api.siliconflow.cn/v1", "deepseek-ai/DeepSeek-V3", true, "硅基流动接口"),
    ];

    public static string PresetNamesText => string.Join(" / ", Presets.Select(p => p.Name));

    public static bool TryGetPreset(string? name, out LlmPreset preset)
    {
        string key = (name ?? "").Trim();
        foreach (LlmPreset item in Presets)
        {
            if (string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
            {
                preset = item;
                return true;
            }
        }
        preset = null!;
        return false;
    }

    public bool HasValidUrl =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? uri) &&
        (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase));

    public bool IsLocalEndpoint
    {
        get
        {
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? uri)) return false;
            return uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsPlaceholderKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        string trimmed = key.Trim();
        string lower = trimmed.ToLowerInvariant();
        return lower is "your-api-key" or "your_api_key" or "api-key" or "sk-xxx" or "sk-xxxx" or "changeme" or "placeholder" ||
            lower.StartsWith("sk-your", StringComparison.Ordinal) ||
            trimmed.StartsWith('<') && trimmed.EndsWith('>') ||
            trimmed.Contains("请填写", StringComparison.Ordinal);
    }

    public string? ValidateIssue()
    {
        if (!string.IsNullOrWhiteSpace(ConfigIssue)) return ConfigIssue;
        if (!Enabled) return "llm.json 中 enabled=false，内置模型已手动关闭";
        if (!HasValidUrl) return $"baseUrl 格式无效（须以 http:// 或 https:// 开头，当前：{BaseUrl}）";
        if (string.IsNullOrWhiteSpace(Model)) return "model 为空，请填写模型名称";
        if (!IsLocalEndpoint && string.IsNullOrWhiteSpace(ApiKey)) return "远端接口未填写 apiKey";
        if (!IsLocalEndpoint && IsPlaceholderKey(ApiKey)) return "apiKey 仍是示例占位符，请替换为真实密钥";
        return null;
    }

    public bool IsReady => ValidateIssue() == null;

    public string MaskedKey
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ApiKey)) return IsLocalEndpoint ? "(本地免密钥)" : "(未配置)";
            if (IsPlaceholderKey(ApiKey)) return "(示例占位符)";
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

    public string StatusSummary(string configPath)
    {
        if (IsReady)
            return $"内置模型已就绪：{Model} @ {BaseUrl}（Key: {MaskedKey}，多轮记忆 {ChatHistoryTurns} 轮，超时 {TimeoutSeconds}s）。可用 /tpamp llm test 检测连通。配置文件：{configPath}";
        string reason = ValidateIssue() ?? "配置未就绪";
        return $"内置模型未启用（{reason}；当前仅离线本地队友运行）。可用 /tpamp llm preset <{PresetNamesText}> 切换预设，或本机编辑 {configPath} 后执行 /tpamp llm reload。";
    }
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

            WriteConfigFile(new LlmSettings(true, LlmSettings.DefaultBaseUrl, "", LlmSettings.DefaultModel, 25, 6, 8));
        }
        catch
        {
            // Non-fatal: env vars or later manual creation still work.
        }
    }

    public bool ApplyPreset(string presetName, out LlmSettings updated, out string message)
    {
        updated = Load(force: true);
        if (!LlmSettings.TryGetPreset(presetName, out LlmPreset preset))
        {
            message = $"[TPA] 未知模型预设「{presetName}」。可用预设：{LlmSettings.PresetNamesText}。";
            return false;
        }
        try
        {
            string? dir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // Preserve existing non-placeholder apiKey (or keep file apiKey if present) while switching endpoint/model.
            string existingFileKey = ReadFileApiKey();
            var next = new LlmSettings(
                true,
                preset.BaseUrl,
                existingFileKey,
                preset.Model,
                updated.TimeoutSeconds,
                updated.ChatHistoryTurns,
                updated.MaxGoalTurns);
            WriteConfigFile(next);
            updated = Load(force: true);
            string keyHint = preset.RequiresKey && string.IsNullOrWhiteSpace(updated.ApiKey)
                ? $"请在本机编辑 {configPath} 填入 apiKey 后执行 /tpamp llm test。"
                : "可直接执行 /tpamp llm test 检测连通。";
            message = $"[TPA] 已应用预设 {preset.Name}（{preset.Note}）：{updated.Model} @ {updated.BaseUrl}（Key: {updated.MaskedKey}）。{keyHint}";
            return true;
        }
        catch (Exception ex)
        {
            message = $"[TPA] 写入预设配置失败：{ex.Message}";
            return false;
        }
    }

    public LlmSettings Load(bool force = false)
    {
        if (BuiltInDisabledByEnv)
            return new LlmSettings(false, LlmSettings.DefaultBaseUrl, "", LlmSettings.DefaultModel, 25, 6, 8, "已由环境变量 TPA_BUILTIN_AGENT=0 关闭");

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
        string? issue = null;

        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    enabled = false;
                    issue = "llm.json 根节点须为 JSON 对象（{}）";
                }
                else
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
            catch (JsonException ex)
            {
                enabled = false;
                string loc = ex.LineNumber.HasValue ? $"第 {ex.LineNumber.Value + 1} 行附近" : "格式有误";
                issue = $"llm.json JSON 语法错误（{loc}），请检查引号、逗号或大括号";
            }
            catch (IOException ex)
            {
                enabled = false;
                issue = $"无法读取 llm.json：{ex.Message}";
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
            Math.Clamp(maxGoalTurns, 2, 16),
            issue);
        return cached;
    }

    private string ReadFileApiKey()
    {
        if (!File.Exists(configPath)) return "";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object && TryString(doc.RootElement, "apiKey", out string k))
                return k;
        }
        catch { }
        return "";
    }

    private void WriteConfigFile(LlmSettings settings)
    {
        var payload = new
        {
            enabled = settings.Enabled,
            baseUrl = settings.BaseUrl,
            apiKey = settings.ApiKey,
            model = settings.Model,
            timeoutSeconds = settings.TimeoutSeconds,
            chatHistoryTurns = settings.ChatHistoryTurns,
            maxGoalTurns = settings.MaxGoalTurns
        };
        string tmp = configPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(payload, WriteJson));
        File.Move(tmp, configPath, overwrite: true);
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
