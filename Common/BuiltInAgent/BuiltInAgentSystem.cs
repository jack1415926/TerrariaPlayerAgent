using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common.BuiltInAgent;

// Thin server-side tModLoader ModSystem hosting the in-process built-in LLM runtime.
// Background tasks NEVER touch Terraria objects; every game read/write crosses the
// game-thread queue into MultiplayerAgentBridge.ProcessRequest.
public sealed class BuiltInAgentSystem : ModSystem
{
    private sealed record PendingExchange(
        JsonElement Request,
        TaskCompletionSource<JsonElement> Completion,
        CancellationToken CancellationToken);

    private readonly ConcurrentQueue<PendingExchange> queue = new();
    private readonly ConcurrentQueue<(int Sender, string Text)> adminReplies = new();
#if TPA_LIVE
    private readonly OpenAiCompatibleClient httpClient = new(new System.Net.Http.HttpClient(new LiveHttp()));
#else
    private readonly OpenAiCompatibleClient httpClient = new();
#endif
    private LlmConfigLoader? configLoader;
    private BuiltInAgentCore? core;
    private CancellationTokenSource? runCts;
    private string tpaDirectory = "";
    private int probeInFlight;

    internal void EnsureStarted(string directory)
    {
        if (Main.netMode != NetmodeID.Server || string.IsNullOrWhiteSpace(directory) ||
            LlmConfigLoader.BuiltInDisabledByEnv)
            return;

        if (runCts != null && !runCts.IsCancellationRequested && tpaDirectory == directory)
            return;

        StopRuntime();
        tpaDirectory = directory;
        configLoader = new LlmConfigLoader(directory);
        configLoader.EnsureTemplateExists();

        runCts = new CancellationTokenSource();
        CancellationToken token = runCts.Token;
        core = new BuiltInAgentCore(
            EnqueueExchangeAsync,
            httpClient.SendAsync,
            () => configLoader.Load(),
            LoadPromptText,
            msg => Mod.Logger.Info(msg));

        LlmSettings initial = configLoader.Load(force: true);
        Mod.Logger.Info($"[TPA-BuiltIn] Initialized (ready={initial.IsReady}, model={initial.Model}, config={configLoader.ConfigPath})");
        _ = Task.Run(() => core.RunLoopsAsync(token), token);
    }

    internal bool OwnsSession(string session) => core?.HostSession == session;

    internal void Dispatch(Func<JsonElement, object> handler)
    {
        int processed = 0;
        while (processed < 12 && queue.TryDequeue(out PendingExchange? item))
        {
            processed++;
            if (item.CancellationToken.IsCancellationRequested)
            {
                item.Completion.TrySetCanceled(item.CancellationToken);
                continue;
            }
            try
            {
                object response = handler(item.Request);
                string json = JsonSerializer.Serialize(response);
                using var doc = JsonDocument.Parse(json);
                item.Completion.TrySetResult(doc.RootElement.Clone());
            }
            catch (Exception ex)
            {
                item.Completion.TrySetException(ex);
            }
        }
    }

    internal string DescribeStatus(bool forceReload)
    {
        if (Main.netMode != NetmodeID.Server) return "[TPA] 仅服务端持有模型配置。";
        if (LlmConfigLoader.BuiltInDisabledByEnv)
            return "[TPA] 内置模型已被环境变量 TPA_BUILTIN_AGENT=0 关闭。本地离线指令仍可使用。";

        if (configLoader == null)
        {
            string dir = Path.Combine(Main.SavePath, "TPA");
            EnsureStarted(dir);
        }
        if (configLoader == null) return "[TPA] 内置模型配置尚未初始化。";

        LlmSettings settings = configLoader.Load(force: forceReload);
        if (forceReload)
        {
            core?.ResetConversationMemory();
            if (settings.IsReady && core != null && runCts is { IsCancellationRequested: false })
                _ = Task.Run(() => core.HeartbeatOnceAsync(runCts.Token), runCts.Token);
        }
        string lease = core?.LeaseActive == true ? "已接管会话" : "待机（未接管会话）";
        return $"[TPA] {settings.StatusSummary(configLoader.ConfigPath)} 当前状态：{lease}。";
    }

    internal string ApplyPreset(string presetName)
    {
        if (Main.netMode != NetmodeID.Server) return "[TPA] 仅服务端持有模型配置。";
        if (LlmConfigLoader.BuiltInDisabledByEnv)
            return "[TPA] 内置模型已被环境变量 TPA_BUILTIN_AGENT=0 关闭。本地离线指令仍可使用。";
        if (configLoader == null)
            EnsureStarted(Path.Combine(Main.SavePath, "TPA"));
        if (configLoader == null) return "[TPA] 内置模型配置尚未初始化。";

        bool ok = configLoader.ApplyPreset(presetName, out LlmSettings updated, out string message);
        if (ok)
        {
            core?.ResetConversationMemory();
            if (updated.IsReady && core != null && runCts is { IsCancellationRequested: false })
                _ = Task.Run(() => core.HeartbeatOnceAsync(runCts.Token), runCts.Token);
        }
        return message;
    }

    internal string StartConnectivityProbe(int sender)
    {
        if (Main.netMode != NetmodeID.Server) return "[TPA] 仅服务端持有模型配置。";
        if (LlmConfigLoader.BuiltInDisabledByEnv)
            return "[TPA] 内置模型已被环境变量 TPA_BUILTIN_AGENT=0 关闭。本地离线指令仍可使用。";
        if (configLoader == null)
            EnsureStarted(Path.Combine(Main.SavePath, "TPA"));
        if (configLoader == null) return "[TPA] 内置模型配置尚未初始化。";

        LlmSettings settings = configLoader.Load(force: true);
        if (!settings.IsReady)
            return $"[TPA] 无法检测连通性：{settings.ValidateIssue() ?? "配置未就绪"}。";
        if (Interlocked.CompareExchange(ref probeInFlight, 1, 0) != 0)
            return "[TPA] 已有模型连通测试正在进行中，请稍候。";

        CancellationToken token = runCts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                LlmProbeResult result = await httpClient.ProbeAsync(settings, token).ConfigureAwait(false);
                adminReplies.Enqueue((sender, "[TPA] " + result.Message));
            }
            catch (Exception ex)
            {
                adminReplies.Enqueue((sender, $"[TPA] 模型连通测试异常：{ex.Message}"));
            }
            finally
            {
                Interlocked.Exchange(ref probeInFlight, 0);
            }
        }, token);
        return $"[TPA] 正在后台检测模型连通性（{settings.Model} @ {settings.BaseUrl}）…";
    }

    public override void PostUpdateEverything()
    {
        if (Main.netMode != NetmodeID.Server || adminReplies.IsEmpty) return;
        MultiplayerProbe? probe = ModContent.GetInstance<MultiplayerProbe>();
        int sent = 0;
        while (sent < 8 && adminReplies.TryDequeue(out var item))
        {
            sent++;
            probe?.SendAdminReply(item.Sender, item.Text);
        }
    }

    public override void OnWorldUnload() => StopRuntime();
    public override void Unload() => StopRuntime();

    private async Task<JsonElement> EnqueueExchangeAsync(JsonElement request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);
        using CancellationTokenRegistration registration = ct.Register(
            static state => ((TaskCompletionSource<JsonElement>)state!).TrySetCanceled(), tcs);
        queue.Enqueue(new PendingExchange(request, tcs, ct));
        return await tcs.Task.ConfigureAwait(false);
    }

    private string? LoadPromptText(string name)
    {
        // 1. Hot-override file in local TPA/prompts/ (edit & save takes effect immediately without rebuilding).
        if (!string.IsNullOrEmpty(tpaDirectory))
        {
            string overridePath = Path.Combine(tpaDirectory, "prompts", $"{name}.md");
            try
            {
                if (File.Exists(overridePath))
                {
                    string external = File.ReadAllText(overridePath, Encoding.UTF8).Trim();
                    if (external.Length > 0) return external;
                }
            }
            catch { }
        }

        // 2. Bundled prompt asset packed inside the .tmod archive for Workshop players.
        string assetPath = $"agent/prompts/{name}.md";
        try
        {
            if (Mod.FileExists(assetPath))
            {
                string bundled = Encoding.UTF8.GetString(Mod.GetFileBytes(assetPath)).Trim();
                if (bundled.Length > 0) return bundled;
            }
        }
        catch { }

        return null;
    }

    private void StopRuntime()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref runCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        while (queue.TryDequeue(out PendingExchange? item))
            item.Completion.TrySetCanceled();
        while (adminReplies.TryDequeue(out _)) { }
        Interlocked.Exchange(ref probeInFlight, 0);
        core?.ResetConversationMemory();
        core = null;
    }
}
