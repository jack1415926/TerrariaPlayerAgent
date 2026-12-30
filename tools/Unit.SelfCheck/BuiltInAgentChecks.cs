using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TerrariaPlayerAgent.Common.BuiltInAgent;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Offline fault-injection and protocol checks for the C# built-in LLM runtime.
internal static class BuiltInAgentChecks
{
    public static void Run(CheckRunner r)
    {
        CheckConfigPrivacyAndHotReload(r);
        CheckHttpClientErrorTranslationAndCancellation(r);
        CheckLeaseCoexistence(r);
        CheckMultiTurnChatAndWorldReset(r);
        CheckChatFaultInjection(r);
        CheckStaleGoalNeverCallsModel(r);
        CheckIntentUsesProposalProtocol(r);
        CheckGrowthProposal(r);
        CheckReadBatchAndMultiWriteRejection(r);
        CheckPlanSubmitAndReplanning(r);
        CheckUncertainWriteReconcilesWithoutReplay(r);
    }

    private static LlmSettings ReadySettings(int historyTurns = 2) =>
        new(true, "https://api.deepseek.com", "sk-test-secret-9999", "deepseek-chat", 15, historyTurns, 6);

    private static JsonElement ToJson(object obj)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(obj));
        return doc.RootElement.Clone();
    }

    private static void CheckConfigPrivacyAndHotReload(CheckRunner r)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "tpa-llm-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string? prevKey = Environment.GetEnvironmentVariable("TPA_API_KEY");
        string? prevDsKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        string? prevDisable = Environment.GetEnvironmentVariable("TPA_BUILTIN_AGENT");
        try
        {
            Environment.SetEnvironmentVariable("TPA_API_KEY", null);
            Environment.SetEnvironmentVariable("DEEPSEEK_API_KEY", null);
            Environment.SetEnvironmentVariable("TPA_BUILTIN_AGENT", null);

            var loader = new LlmConfigLoader(tempDir);
            loader.EnsureTemplateExists();
            r.Check("template llm.json created", File.Exists(loader.ConfigPath));
            LlmSettings initial = loader.Load(force: true);
            r.Check("empty remote key is not ready", !initial.IsReady && initial.MaskedKey == "(未配置)");

            // Hot-edit to local Ollama endpoint (keyless local loopback should be ready!)
            File.WriteAllText(loader.ConfigPath, """{"enabled":true,"baseUrl":"http://127.0.0.1:11434/v1","apiKey":"","model":"qwen2.5"}""");
            File.SetLastWriteTimeUtc(loader.ConfigPath, DateTime.UtcNow.AddSeconds(5));
            LlmSettings local = loader.Load();
            r.Check("local loopback Ollama is ready without key", local.IsReady && local.IsLocalEndpoint && local.CompletionsUrl == "http://127.0.0.1:11434/v1/chat/completions");

            // Hot-edit with secret key and verify masking never leaks full key
            File.WriteAllText(loader.ConfigPath, """{"enabled":true,"baseUrl":"https://api.deepseek.com","apiKey":"sk-1234567890abcdef","model":"deepseek-chat"}""");
            File.SetLastWriteTimeUtc(loader.ConfigPath, DateTime.UtcNow.AddSeconds(10));
            LlmSettings remote = loader.Load();
            r.Check("remote key is ready and masked safely",
                remote.IsReady && remote.MaskedKey == "sk-1…cdef" && !remote.StatusSummary(loader.ConfigPath).Contains("1234567890", StringComparison.Ordinal));

            // Preset switching preserves existing apiKey and updates baseUrl + model cleanly
            r.Check("ApplyPreset updates endpoint while preserving apiKey",
                loader.ApplyPreset("openrouter", out LlmSettings switched, out string presetMsg) &&
                switched.BaseUrl == "https://openrouter.ai/api/v1" &&
                switched.Model == "deepseek/deepseek-chat" &&
                switched.ApiKey == "sk-1234567890abcdef" &&
                !presetMsg.Contains("1234567890", StringComparison.Ordinal));
            r.Check("ApplyPreset rejects unknown preset cleanly",
                !loader.ApplyPreset("nonexistent", out _, out string badPresetMsg) && badPresetMsg.Contains("未知模型预设", StringComparison.Ordinal));

            // Malformed JSON surfaces explicit syntax error instead of silently disabling
            File.WriteAllText(loader.ConfigPath, """{"enabled": true, "baseUrl": "https://api.deepseek.com", }""");
            File.SetLastWriteTimeUtc(loader.ConfigPath, DateTime.UtcNow.AddSeconds(15));
            LlmSettings broken = loader.Load(force: true);
            r.Check("malformed llm.json reports JSON syntax issue",
                !broken.IsReady && broken.ValidateIssue()!.Contains("JSON 语法错误", StringComparison.Ordinal) &&
                broken.StatusSummary(loader.ConfigPath).Contains("JSON 语法错误", StringComparison.Ordinal));

            // Placeholder API key and bad URL scheme are rejected explicitly
            File.WriteAllText(loader.ConfigPath, """{"enabled":true,"baseUrl":"https://api.deepseek.com","apiKey":"your-api-key","model":"deepseek-chat"}""");
            File.SetLastWriteTimeUtc(loader.ConfigPath, DateTime.UtcNow.AddSeconds(20));
            LlmSettings placeholder = loader.Load(force: true);
            r.Check("placeholder key rejected explicitly",
                !placeholder.IsReady && placeholder.ValidateIssue()!.Contains("占位符", StringComparison.Ordinal));

            File.WriteAllText(loader.ConfigPath, """{"enabled":true,"baseUrl":"ftp://example.com","apiKey":"sk-real-key-12345","model":"deepseek-chat"}""");
            File.SetLastWriteTimeUtc(loader.ConfigPath, DateTime.UtcNow.AddSeconds(25));
            LlmSettings badUrl = loader.Load(force: true);
            r.Check("invalid URL scheme rejected explicitly",
                !badUrl.IsReady && badUrl.ValidateIssue()!.Contains("baseUrl", StringComparison.Ordinal));

            // Connectivity probe returns structured success/failure without leaking keys
            using var okHttp = new HttpClient(new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"OK"}}]}""")
                })));
            LlmProbeResult okProbe = new OpenAiCompatibleClient(okHttp).ProbeAsync(remote, CancellationToken.None).GetAwaiter().GetResult();
            r.Check("ProbeAsync reports success with timing", okProbe.Ok && okProbe.Message.Contains("成功", StringComparison.Ordinal));

            using var localFailHttp = new HttpClient(new StubHttpHandler((_, _) => throw new HttpRequestException("refused")));
            LlmProbeResult localFail = new OpenAiCompatibleClient(localFailHttp)
                .ProbeAsync(new LlmSettings(true, "http://127.0.0.1:11434/v1", "", "qwen2.5", 15, 6, 8), CancellationToken.None)
                .GetAwaiter().GetResult();
            r.Check("ProbeAsync local loopback error hints local service",
                !localFail.Ok && localFail.ErrorKind == LlmErrorKind.NetworkError && localFail.Message.Contains("本地模型服务", StringComparison.Ordinal));

            Environment.SetEnvironmentVariable("TPA_BUILTIN_AGENT", "0");
            r.Check("TPA_BUILTIN_AGENT=0 disables built-in agent", !loader.Load(force: true).IsReady);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TPA_API_KEY", prevKey);
            Environment.SetEnvironmentVariable("DEEPSEEK_API_KEY", prevDsKey);
            Environment.SetEnvironmentVariable("TPA_BUILTIN_AGENT", prevDisable);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    private static void CheckHttpClientErrorTranslationAndCancellation(CheckRunner r)
    {
        // 401 auth error
        using var authHttp = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("bad key") })));
        var authClient = new OpenAiCompatibleClient(authHttp);
        try
        {
            authClient.SendAsync(new LlmRequest(ReadySettings(), [new("user", "hi")]), CancellationToken.None).GetAwaiter().GetResult();
            r.Check("401 throws LlmException", false);
        }
        catch (LlmException ex)
        {
            r.Check("401 mapped to AuthFailed with friendly Chinese text", ex.Kind == LlmErrorKind.AuthFailed && ex.UserMessage.Contains("鉴权失败", StringComparison.Ordinal));
        }

        // 429 rate limit
        using var limitHttp = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("quota") })));
        var limitClient = new OpenAiCompatibleClient(limitHttp);
        try
        {
            limitClient.SendAsync(new LlmRequest(ReadySettings(), [new("user", "hi")]), CancellationToken.None).GetAwaiter().GetResult();
            r.Check("429 throws LlmException", false);
        }
        catch (LlmException ex)
        {
            r.Check("429 mapped to RateLimited", ex.Kind == LlmErrorKind.RateLimited && ex.UserMessage.Contains("额度", StringComparison.Ordinal));
        }

        // Cancelled via shutdown token
        using var slowHttp = new HttpClient(new StubHttpHandler(async (_, ct) =>
        {
            await Task.Delay(5000, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var slowClient = new OpenAiCompatibleClient(slowHttp);
        using var cts = new CancellationTokenSource(40);
        try
        {
            slowClient.SendAsync(new LlmRequest(ReadySettings(), [new("user", "hi")]), cts.Token).GetAwaiter().GetResult();
            r.Check("cancelled request throws LlmException", false);
        }
        catch (LlmException ex)
        {
            r.Check("shutdown cancel mapped to Cancelled", ex.Kind == LlmErrorKind.Cancelled);
        }

        // Tool-call response parsing
        string sample = """{"choices":[{"finish_reason":"tool_calls","message":{"content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"game_skill","arguments":"{\"skill\":\"query_inventory\",\"arguments\":{}}"}}]}}]}""";
        LlmReply parsed = OpenAiCompatibleClient.ParseResponse(sample);
        r.Check("tool_calls parsed cleanly", parsed.ToolCalls.Count == 1 && parsed.ToolCalls[0].Name == "game_skill" && parsed.ToolCalls[0].Id == "call_1");
    }

    private static void CheckLeaseCoexistence(CheckRunner r)
    {
        int heartbeats = 0;
        bool serverAccepts = false;
        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                if (req.GetProperty("command").GetString() == "host-heartbeat") heartbeats++;
                return Task.FromResult(ToJson(new { ok = true, accepted = serverAccepts }));
            },
            (_, _) => throw new InvalidOperationException("must not call LLM"),
            () => new LlmSettings(true, "https://api.deepseek.com", "", "deepseek-chat", 15, 4, 6),
            _ => null);

        r.Check("unconfigured agent skips heartbeat", !core.HeartbeatOnceAsync(CancellationToken.None).GetAwaiter().GetResult() && heartbeats == 0);

        var readyCore = new BuiltInAgentCore(
            (req, _) =>
            {
                if (req.GetProperty("command").GetString() == "host-heartbeat") heartbeats++;
                return Task.FromResult(ToJson(new { ok = true, accepted = serverAccepts }));
            },
            (_, _) => throw new InvalidOperationException("must not call LLM"),
            () => ReadySettings(),
            _ => null);

        r.Check("remains inactive when the server rejects the lease", !readyCore.HeartbeatOnceAsync(CancellationToken.None).GetAwaiter().GetResult() && !readyCore.LeaseActive);
        serverAccepts = true;
        r.Check("acquires lease when server accepts", readyCore.HeartbeatOnceAsync(CancellationToken.None).GetAwaiter().GetResult() && readyCore.LeaseActive);
    }

    private static void CheckMultiTurnChatAndWorldReset(CheckRunner r)
    {
        string worldSession = "world-A";
        int actorGen = 1;
        var pendingChats = new Queue<(string id, string text, string summary)>(new[]
        {
            ("c1", "外面下雨了吗？", "夜晚、下雨；位置：地表/森林；我生命 100/100"),
            ("c2", "那我们干嘛？", "夜晚、下雨；位置：地表/森林；我生命 100/100"),
            ("c3", "刚才聊到哪了？", "白天；位置：地表/森林；我生命 100/100")
        });
        var capturedRequests = new List<LlmRequest>();
        var results = new List<(string id, string summary)>();

        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "chat-poll")
                {
                    if (pendingChats.Count == 0) return Task.FromResult(ToJson(new { ok = true, accepted = false }));
                    var item = pendingChats.Dequeue();
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, chat = new { item.id, item.text, ambient = new { item.summary } } }));
                }
                if (cmd == "status")
                    return Task.FromResult(ToJson(new { ok = true, state = new { worldSession, actor = new { generation = actorGen } } }));
                if (cmd == "chat-result")
                {
                    results.Add((req.GetProperty("chatId").GetString()!, req.GetProperty("summary").GetString()!));
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true }));
            },
            (llmReq, _) =>
            {
                capturedRequests.Add(llmReq);
                return Task.FromResult(new LlmReply($"回复#{capturedRequests.Count}", [], "stop"));
            },
            () => ReadySettings(historyTurns: 4),
            _ => "你是玩家在 Terraria 世界里的 AI 队友。");

        r.Check("chat turn 1 handled", core.RunConversationTickAsync(CancellationToken.None).GetAwaiter().GetResult());
        r.Check("chat turn 1 has no tools and injects ambient",
            capturedRequests[0].Tools == null &&
            capturedRequests[0].Messages[0].Content!.Contains("夜晚、下雨", StringComparison.Ordinal) &&
            capturedRequests[0].Messages.Count == 2);

        r.Check("chat turn 2 handled", core.RunConversationTickAsync(CancellationToken.None).GetAwaiter().GetResult());
        r.Check("chat turn 2 includes prior turn in multi-turn history",
            capturedRequests[1].Messages.Count == 4 &&
            capturedRequests[1].Messages[1].Content == "外面下雨了吗？" &&
            capturedRequests[1].Messages[2].Content == "回复#1");

        // Switch world -> memory MUST automatically clear!
        worldSession = "world-B";
        r.Check("chat turn 3 handled after world switch", core.RunConversationTickAsync(CancellationToken.None).GetAwaiter().GetResult());
        r.Check("world switch clears prior conversation memory", capturedRequests[2].Messages.Count == 2);
        r.Check("all 3 chat results delivered", results.Count == 3 && results[0].summary == "回复#1");
    }

    private static void CheckChatFaultInjection(CheckRunner r)
    {
        bool sent = false;
        string delivered = "";
        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "chat-poll" && !sent)
                {
                    sent = true;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, chat = new { id = "err1", text = "你好" } }));
                }
                if (cmd == "chat-result")
                {
                    delivered = req.GetProperty("summary").GetString()!;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true, accepted = false }));
            },
            (_, _) => throw new LlmException(LlmErrorKind.RateLimited, "模型请求过于频繁或额度不足，请稍后再试。"),
            () => ReadySettings(),
            _ => null);

        core.RunConversationTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("chat LLM error delivers friendly Chinese message", delivered.Contains("额度不足", StringComparison.Ordinal));
    }

    private static void CheckStaleGoalNeverCallsModel(CheckRunner r)
    {
        string ackStatus = "";
        bool polled = false;
        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "host-poll" && !polled)
                {
                    polled = true;
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true,
                        goal = new { id = "g1", text = "拾取木材", agentMode = "multiplayer_server", worldSession = "w1", controllerToken = "c1", actorSlot = 200, actorGeneration = 1, stopRevision = 3 }
                    }));
                }
                if (cmd == "status")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true,
                        state = new { agentMode = "multiplayer_server", netMode = 2, gameMenu = false, paused = false, worldSession = "w1", controllerToken = "c1", goalId = "g1", stopRevision = 4, actor = new { slot = 200, generation = 1 } }
                    }));
                if (cmd == "goal-ack")
                {
                    ackStatus = req.GetProperty("status").GetString()!;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true }));
            },
            (_, _) => throw new InvalidOperationException("stale goal must never invoke LLM"),
            () => ReadySettings(),
            _ => null);

        core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("stopRevision mismatch acks stale without calling LLM", ackStatus == "stale");
    }

    private static void CheckGrowthProposal(CheckRunner r)
    {
        JsonElement proposal = default;
        var core = new BuiltInAgentCore((request, _) =>
        {
            string command = request.GetProperty("command").GetString()!;
            if (command == "intent-result") proposal = request;
            return Task.FromResult(command switch
            {
                "host-poll" => ToJson(new { accepted = true, intentReady = true }),
                "intent-poll" => ToJson(new { accepted = true, intent = new { id = "growth", round = 0,
                    text = "帮自己换一把好点的镐", facts = new { growth = new { stage = "困难模式前", pick = 35 } } } }),
                "intent-result" => ToJson(new { accepted = true }),
                _ => throw new InvalidOperationException("Unexpected write from growth interpretation")
            });
        }, (request, _) =>
        {
            using var input = JsonDocument.Parse(request.Messages.Last().Content!);
            r.Check("growth facts reach model context without action tools", request.Tools == null &&
                input.RootElement.GetProperty("facts").GetProperty("growth").GetProperty("pick").GetInt32() == 35);
            return Task.FromResult(new LlmReply("""{"outcome":"propose","skill":"prepare_supplies","arguments":{"item":"铁镐","quantity":1,"destination":"equip","wood_budget":0,"source_chest":0}}""", [], null));
        }, () => ReadySettings(), _ => null);
        core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("growth response remains a server proposal", proposal.GetProperty("skill").GetString() == "prepare_supplies" &&
            proposal.GetProperty("outcome").GetString() == "propose" &&
            proposal.GetProperty("arguments").GetProperty("source_chest").GetInt32() == 0);
    }

    private static void CheckIntentUsesProposalProtocol(CheckRunner r)
    {
        foreach (string text in new[] { "劳驾跟紧点", "你和我一块儿走吧" })
        {
            var commands = new List<string>();
            JsonElement result = default;
            var core = new BuiltInAgentCore((request, _) =>
            {
                string command = request.GetProperty("command").GetString()!;
                commands.Add(command);
                if (command == "intent-result") result = request;
                return Task.FromResult(command switch
                {
                    "host-poll" => ToJson(new { accepted = true, intentReady = true }),
                    "intent-poll" => ToJson(new { accepted = true, intent = new
                    {
                        id = "intent1", text, round = 1, lastQuestion = "去哪？", answers = new[] { "跟我走" },
                        skills = new object[]
                        {
                            new { id = "follow", description = "Follow", parameters = Array.Empty<object>() },
                            new { id = "query_chest", description = "Read", parameters = new object[]
                            {
                                new { name = "chest", type = "integer", min = 1, max = 17, required = true },
                                new { name = "item", type = "string", maxLength = 80, required = false }
                            } }
                        }
                    } }),
                    _ => ToJson(new { accepted = false })
                });
            }, (request, _) =>
            {
                r.Check("interpretation receives the player text with no action tools",
                    request.Tools == null && request.Messages.Last().Content!.Contains(text));
                using var context = JsonDocument.Parse(request.Messages.Last().Content!);
                var skills = context.RootElement.GetProperty("skills");
                var parameters = skills[1].GetProperty("parameters");
                r.Check("compact intent preserves only supplied skills, required bounds and optional text length",
                    !context.RootElement.TryGetProperty("id", out JsonElement _) && skills.GetArrayLength() == 2 &&
                    skills[0].GetProperty("id").GetString() == "follow" &&
                    parameters.GetProperty("chest").GetString() == "int[1,17]" &&
                    parameters.GetProperty("item").GetString() == "string<=80?");
                r.Check("interpretation receives the last question, answers and combined clarification option",
                    request.Messages[0].Content!.Contains("chest_quantity") &&
                    request.Messages.Last().Content!.Contains("去哪？") &&
                    request.Messages.Last().Content!.Contains("跟我走"));
                return Task.FromResult(new LlmReply("""{"outcome":"propose","skill":"follow","arguments":{}}""", [], null));
            }, () => ReadySettings(), _ => null);
            core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
            r.Check("different phrases can propose the same server skill without issuing actions",
                commands.SequenceEqual(new[] { "host-poll", "intent-poll", "intent-result" }) &&
                result.GetProperty("round").GetInt32() == 1 && result.GetProperty("skill").GetString() == "follow");
        }
    }

    private static void CheckReadBatchAndMultiWriteRejection(CheckRunner r)
    {
        var dispatchedSkills = new List<string>();
        string finalStatus = "";
        int llmTurn = 0;
        bool polled = false;

        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "host-poll" && !polled)
                {
                    polled = true;
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true,
                        goal = new { id = "g2", text = "查看背包和配方", agentMode = "multiplayer_server", worldSession = "w1", controllerToken = "c1", actorSlot = 200, actorGeneration = 1, stopRevision = 1 }
                    }));
                }
                if (cmd == "status")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true,
                        state = new { agentMode = "multiplayer_server", netMode = 2, gameMenu = false, paused = false, worldSession = "w1", controllerToken = "c1", goalId = "g2", stopRevision = 1, skillProtocol = 1, tick = 100, actor = new { slot = 200, generation = 1, life = 100 } }
                    }));
                if (cmd == "goal-ack") return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                if (cmd == "skill-list")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true, version = 1, authorization = new { },
                        skills = new object[]
                        {
                            new { id = "query_inventory", mode = "read", allowed = true, planAllowed = false },
                            new { id = "craft_item", mode = "write", allowed = true, planAllowed = false },
                            new { id = "collect_wood", mode = "write", allowed = true, planAllowed = false }
                        }
                    }));
                if (cmd == "skill-call")
                {
                    dispatchedSkills.Add(req.GetProperty("skill").GetString()!);
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, data = new { wood = 10 }, reply = "ok" }));
                }
                if (cmd == "goal-result")
                {
                    finalStatus = req.GetProperty("status").GetString()!;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true }));
            },
            (llmReq, _) =>
            {
                llmTurn++;
                if (llmTurn == 1)
                {
                    // Return 1 read + 2 writes in the same turn: read MUST execute, BOTH writes MUST be rejected!
                    return Task.FromResult(new LlmReply(null, [
                        new("t1", "game_skill", """{"skill":"query_inventory","arguments":{}}"""),
                        new("t2", "game_skill", """{"skill":"craft_item","arguments":{"item_id":24}}"""),
                        new("t3", "game_skill", """{"skill":"collect_wood","arguments":{"quantity":4}}""")
                    ], "tool_calls"));
                }
                // Verify both write tool responses reported rejection while read result stayed intact
                bool sawReject = llmReq.Messages.Any(m => m.Role == "tool" && m.Content!.Contains("同一轮最多提交一个写操作", StringComparison.Ordinal));
                r.Check("multi-write rejection message returned to model", sawReject);
                return Task.FromResult(new LlmReply("已查看库存。", [], "stop"));
            },
            () => ReadySettings(),
            _ => null) { PollDelayMs = 5 };

        core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("read ran while both writes were denied before server dispatch",
            dispatchedSkills.Count == 1 && dispatchedSkills[0] == "query_inventory");
        r.Check("goal completed cleanly after rejection recovery", finalStatus == "finished");
    }

    private static void CheckPlanSubmitAndReplanning(CheckRunner r)
    {
        int planVersion = 0;
        int submitCount = 0;
        string finalStatus = "";
        bool polled = false;

        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "host-poll" && !polled)
                {
                    polled = true;
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true,
                        goal = new { id = "g3", text = "计划做木剑", agentMode = "multiplayer_server", worldSession = "w1", controllerToken = "c1", actorSlot = 200, actorGeneration = 1, stopRevision = 2 }
                    }));
                }
                if (cmd == "status")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true,
                        state = new
                        {
                            agentMode = "multiplayer_server", netMode = 2, gameMenu = false, paused = false,
                            worldSession = "w1", controllerToken = "c1", goalId = "g3", stopRevision = 2, skillProtocol = 1,
                            planAuthorization = new { kind = "craft", item = 24 }, tick = 200,
                            actor = new { slot = 200, generation = 1, life = 100 }
                        }
                    }));
                if (cmd == "goal-ack") return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                if (cmd == "skill-list")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true, version = 1, authorization = new { },
                        skills = new object[]
                        {
                            new { id = "query_inventory", mode = "read", allowed = true, planAllowed = false },
                            new { id = "craft_item", mode = "write", allowed = false, planAllowed = true }
                        }
                    }));
                if (cmd == "plan-status")
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, plan = new { id = "p1", goalId = "g3", version = planVersion, observationTick = 200 + planVersion, status = "replanning", description = "等待提交" } }));
                if (cmd == "plan-submit")
                {
                    submitCount++;
                    planVersion++;
                    string st = submitCount == 1 ? "replanning" : "succeeded";
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, plan = new { id = "p1", goalId = "g3", version = planVersion, observationTick = 200 + planVersion, status = st, description = st == "succeeded" ? "木剑已制成" : "需重规划" } }));
                }
                if (cmd == "goal-result")
                {
                    finalStatus = req.GetProperty("status").GetString()!;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true }));
            },
            (_, _) => Task.FromResult(new LlmReply(null, [
                new("p_call", "submit_plan", """{"steps":[{"skill":"craft_item","arguments":{"item_id":24,"quantity":1}}]}""")
            ], "tool_calls")),
            () => ReadySettings(),
            _ => null) { PollDelayMs = 5 };

        core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("plan submitted, replanned once, and succeeded", submitCount == 2 && finalStatus == "succeeded");
    }

    private static void CheckUncertainWriteReconcilesWithoutReplay(CheckRunner r)
    {
        int skillCallCount = 0;
        int skillStatusCount = 0;
        string finalStatus = "";
        bool polled = false;

        var core = new BuiltInAgentCore(
            (req, _) =>
            {
                string cmd = req.GetProperty("command").GetString()!;
                if (cmd == "host-poll" && !polled)
                {
                    polled = true;
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true,
                        goal = new { id = "g4", text = "制作木剑", agentMode = "multiplayer_server", worldSession = "w1", controllerToken = "c1", actorSlot = 200, actorGeneration = 1, stopRevision = 1 }
                    }));
                }
                if (cmd == "status")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true,
                        state = new { agentMode = "multiplayer_server", netMode = 2, gameMenu = false, paused = false, worldSession = "w1", controllerToken = "c1", goalId = "g4", stopRevision = 1, skillProtocol = 1, tick = 100, actor = new { slot = 200, generation = 1, life = 100 } }
                    }));
                if (cmd == "goal-ack") return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                if (cmd == "skill-list")
                    return Task.FromResult(ToJson(new
                    {
                        ok = true, accepted = true, version = 1, authorization = new { },
                        skills = new object[] { new { id = "craft_item", mode = "write", allowed = true, planAllowed = false } }
                    }));
                if (cmd == "skill-call")
                {
                    skillCallCount++;
                    throw new IOException("simulated transport drop after server commit");
                }
                if (cmd == "skill-status")
                {
                    skillStatusCount++;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true, task = new { accepted = true, completed = true, message = "已制作木剑" } }));
                }
                if (cmd == "goal-result")
                {
                    finalStatus = req.GetProperty("status").GetString()!;
                    return Task.FromResult(ToJson(new { ok = true, accepted = true }));
                }
                return Task.FromResult(ToJson(new { ok = true }));
            },
            (_, _) => Task.FromResult(new LlmReply(null, [
                new("w1", "game_skill", """{"skill":"craft_item","arguments":{"item_id":24,"quantity":1}}""")
            ], "tool_calls")),
            () => ReadySettings(),
            _ => null) { PollDelayMs = 5 };

        core.RunGoalTickAsync(CancellationToken.None).GetAwaiter().GetResult();
        r.Check("uncertain write reconciled via skill-status without replaying skill-call",
            skillCallCount == 1 && skillStatusCount == 1 && finalStatus == "succeeded");
    }
}
