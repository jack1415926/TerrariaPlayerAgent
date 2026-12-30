using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TerrariaPlayerAgent.Common;

// This handler is only compiled into the isolated package. It never touches game objects.
internal sealed class LiveHttp : HttpMessageHandler
{
    private readonly bool fixture;
    private readonly string? folder;
    private readonly int limit;
    private readonly HttpMessageInvoker? transport;
    private int attempts;
    private static readonly object Gate = new();
    internal static int Sent, Blocked, Returned;
    internal static string? Failure;

    public LiveHttp()
    {
        folder = Environment.GetEnvironmentVariable("TPA_LIVE_DIR");
        fixture = Environment.GetEnvironmentVariable("TPA_LIVE_TRANSPORT") == "fixture";
        if (folder == null || !int.TryParse(Environment.GetEnvironmentVariable("TPA_LIVE_MAX_REQUESTS"), out int max)
            || max is < 1 or > 50) return;
        limit = max;
        if (!fixture && Environment.GetEnvironmentVariable("TPA_LIVE_TRANSPORT") == "online")
            transport = new HttpMessageInvoker(new HttpClientHandler { AllowAutoRedirect = false });
    }

    private void Audit(int attempt, string state, object? metrics = null)
    {
        if (folder == null) return;
        string line = JsonSerializer.Serialize(new { time = DateTime.UtcNow, attempt, fixture, state, metrics });
        lock (Gate) File.AppendAllText(Path.Combine(folder, "model.jsonl"), line + "\n");
    }

    // Keep only numeric usage. Missing or malformed usage must not alter the model result.
    private static object Usage(byte[] body, long elapsedMs, long? requestBytes)
    {
        int? input = null, output = null, cached = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                int? Count(string key) => usage.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number &&
                    n.TryGetInt32(out int count) ? count : null;
                input = Count("prompt_tokens");
                output = Count("completion_tokens");
                cached = Count("prompt_cache_hit_tokens");
            }
        }
        catch (JsonException) { }
        return new { elapsedMs, requestBytes, input, output, cached };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        int attempt = Interlocked.Increment(ref attempts);
        if (attempt > limit || (!fixture && transport == null))
        {
            Interlocked.Increment(ref Blocked);
            Audit(attempt, "budget-denied");
            throw new HttpRequestException("LiveTest request budget exhausted");
        }
        try
        {
            token.ThrowIfCancellationRequested();
            Audit(attempt, "start");
            Interlocked.Increment(ref Sent);
            var timer = Stopwatch.StartNew();
            HttpResponseMessage response;
            if (fixture)
            {
                // Deterministic protocol fixture, not a real model. Delay only the first reply.
                await Task.Delay(attempt == 1 ? 1500 : 120, token).ConfigureAwait(false);
                var proposal = new { outcome = "propose", skill = "take_chest", arguments = new { chest = 1, item = "#9", quantity = 8 } };
                var message = new { role = "assistant", content = JsonSerializer.Serialize(proposal) };
                var body = new { choices = new[] { new { message, finish_reason = "stop" } } };
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                };
            }
            else response = await transport!.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) Failure = "HTTP " + (int)response.StatusCode;
            // ReadAsByteArrayAsync buffers the content for the normal LlmClient reader.
            byte[] bytes;
            try { bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false); }
            catch { response.Dispose(); throw; }
            Audit(attempt, "http-" + (int)response.StatusCode,
                Usage(bytes, timer.ElapsedMilliseconds, request.Content?.Headers.ContentLength));
            Interlocked.Increment(ref Returned);
            return response;
        }
        catch (Exception e)
        {
            Failure = e.GetType().Name;
            Audit(attempt, Failure);
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) transport?.Dispose();
        base.Dispose(disposing);
    }
}
