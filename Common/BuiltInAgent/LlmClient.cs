using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TerrariaPlayerAgent.Common.BuiltInAgent;

public sealed record LlmToolCall(string Id, string Name, string ArgumentsJson);

public sealed record LlmMessage(
    string Role,
    string? Content,
    string? ToolCallId = null,
    IReadOnlyList<LlmToolCall>? ToolCalls = null);

public sealed record LlmRequest(
    LlmSettings Settings,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<JsonElement>? Tools = null,
    int? MaxTokens = null,
    int? TimeoutOverrideSeconds = null);

public sealed record LlmReply(
    string? Content,
    IReadOnlyList<LlmToolCall> ToolCalls,
    string? FinishReason);

public sealed record LlmProbeResult(
    bool Ok,
    long ElapsedMs,
    string Message,
    LlmErrorKind? ErrorKind = null);

public enum LlmErrorKind
{
    AuthFailed,
    EndpointOrModelNotFound,
    RateLimited,
    ServerError,
    Timeout,
    NetworkError,
    Cancelled,
    InvalidResponse
}

public sealed class LlmException : Exception
{
    public LlmErrorKind Kind { get; }
    public string UserMessage { get; }

    public LlmException(LlmErrorKind kind, string userMessage, string? detail = null, Exception? inner = null)
        : base(detail ?? userMessage, inner)
    {
        Kind = kind;
        UserMessage = userMessage;
    }

    public static LlmException FromHttpStatus(HttpStatusCode status, string body)
    {
        int code = (int)status;
        return code switch
        {
            401 or 403 => new LlmException(LlmErrorKind.AuthFailed,
                "模型 API 鉴权失败，请检查本机 llm.json 中的 apiKey。", $"HTTP {code}: {Truncate(body)}"),
            404 => new LlmException(LlmErrorKind.EndpointOrModelNotFound,
                "模型接口或模型名称无效，请检查 llm.json 中的 baseUrl 和 model。", $"HTTP {code}: {Truncate(body)}"),
            429 => new LlmException(LlmErrorKind.RateLimited,
                "模型请求过于频繁或额度不足，请稍后再试。", $"HTTP {code}: {Truncate(body)}"),
            >= 500 => new LlmException(LlmErrorKind.ServerError,
                "模型服务端暂时异常，请稍后再试。", $"HTTP {code}: {Truncate(body)}"),
            _ => new LlmException(LlmErrorKind.InvalidResponse,
                $"模型接口返回错误（HTTP {code}）。", $"HTTP {code}: {Truncate(body)}")
        };
    }

    private static string Truncate(string s) => s.Length <= 200 ? s : s[..200];
}

// Stateless OpenAI-compatible /chat/completions client over a single shared HttpClient.
public sealed class OpenAiCompatibleClient
{
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient http;

    public OpenAiCompatibleClient(HttpClient? customClient = null)
    {
        http = customClient ?? SharedHttp;
    }

    public async Task<LlmReply> SendAsync(LlmRequest req, CancellationToken cancellationToken)
    {
        if (!req.Settings.IsReady)
            throw new LlmException(LlmErrorKind.AuthFailed, "内置模型尚未配置，请在 llm.json 中填写 apiKey。");

        string payloadJson = SerializeRequest(req);
        int timeoutSec = Math.Clamp(req.TimeoutOverrideSeconds ?? req.Settings.TimeoutSeconds, 5, 90);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, req.Settings.CompletionsUrl)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(req.Settings.ApiKey))
            httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", req.Settings.ApiKey);

        HttpResponseMessage response;
        string body;
        try
        {
            response = await http.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            using (response)
            {
                body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw LlmException.FromHttpStatus(response.StatusCode, body);
            }
        }
        catch (LlmException)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new LlmException(LlmErrorKind.Cancelled, "模型请求已取消。", inner: ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new LlmException(LlmErrorKind.Timeout, "模型响应超时，请稍后再试。", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            string msg = req.Settings.IsLocalEndpoint
                ? $"无法连接到本地模型服务，请确认服务已启动且地址为 {req.Settings.BaseUrl}。"
                : $"无法连接到模型服务，请检查网络、代理或 baseUrl（{req.Settings.BaseUrl}）。";
            throw new LlmException(LlmErrorKind.NetworkError, msg, ex.Message, ex);
        }

        return ParseResponse(body);
    }

    public async Task<LlmProbeResult> ProbeAsync(LlmSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.IsReady)
            return new LlmProbeResult(false, 0, $"配置未就绪：{settings.ValidateIssue() ?? "请检查 llm.json"}。", LlmErrorKind.AuthFailed);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            int timeoutSec = Math.Clamp(Math.Min(settings.TimeoutSeconds, 15), 5, 15);
            var req = new LlmRequest(settings, [new LlmMessage("user", "Reply OK.")], MaxTokens: 4, TimeoutOverrideSeconds: timeoutSec);
            await SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            return new LlmProbeResult(true, sw.ElapsedMilliseconds,
                $"模型连通测试成功（{sw.ElapsedMilliseconds} ms，{settings.Model} @ {settings.BaseUrl}）。");
        }
        catch (LlmException ex)
        {
            sw.Stop();
            return new LlmProbeResult(false, sw.ElapsedMilliseconds,
                $"模型连通测试失败（{sw.ElapsedMilliseconds} ms）：{ex.UserMessage}", ex.Kind);
        }
    }

    public static string SerializeRequest(LlmRequest req)
    {
        using var ms = new System.IO.MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("model", req.Settings.Model);
            w.WriteNumber("temperature", 0.4);
            if (req.MaxTokens is > 0) w.WriteNumber("max_tokens", req.MaxTokens.Value);

            w.WriteStartArray("messages");
            foreach (LlmMessage msg in req.Messages)
            {
                w.WriteStartObject();
                w.WriteString("role", msg.Role);
                if (msg.Content != null) w.WriteString("content", msg.Content);
                else w.WriteNull("content");
                if (!string.IsNullOrEmpty(msg.ToolCallId))
                    w.WriteString("tool_call_id", msg.ToolCallId);
                if (msg.ToolCalls is { Count: > 0 })
                {
                    w.WriteStartArray("tool_calls");
                    foreach (LlmToolCall tc in msg.ToolCalls)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", tc.Id);
                        w.WriteString("type", "function");
                        w.WriteStartObject("function");
                        w.WriteString("name", tc.Name);
                        w.WriteString("arguments", tc.ArgumentsJson);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();

            if (req.Tools is { Count: > 0 })
            {
                w.WriteStartArray("tools");
                foreach (JsonElement tool in req.Tools)
                    tool.WriteTo(w);
                w.WriteEndArray();
                w.WriteString("tool_choice", "auto");
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static LlmReply ParseResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                throw new LlmException(LlmErrorKind.InvalidResponse, "模型返回内容为空。");

            JsonElement first = choices[0];
            string? finishReason = first.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String
                ? fr.GetString() : null;
            if (!first.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
                throw new LlmException(LlmErrorKind.InvalidResponse, "模型响应缺少 message 字段。");

            string? content = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() : null;
            var toolCalls = new List<LlmToolCall>();
            if (msg.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement tc in tcs.EnumerateArray())
                {
                    string id = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    if (!tc.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object) continue;
                    string name = fn.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                        ? nEl.GetString() ?? "" : "";
                    string args = fn.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String
                        ? aEl.GetString() ?? "{}" : "{}";
                    if (name.Length > 0) toolCalls.Add(new LlmToolCall(id, name, args));
                }
            }
            return new LlmReply(content, toolCalls, finishReason);
        }
        catch (LlmException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new LlmException(LlmErrorKind.InvalidResponse, "模型返回了无法解析的 JSON。", ex.Message, ex);
        }
    }
}
