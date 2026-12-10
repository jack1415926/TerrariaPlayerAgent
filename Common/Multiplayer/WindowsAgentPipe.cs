using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TerrariaPlayerAgent.Common;

[SupportedOSPlatform("windows")]
internal sealed class WindowsAgentPipe : IDisposable
{
    private const int MaxRequestBytes = 16384;
    private readonly CancellationTokenSource stopping = new();
    private readonly ConcurrentQueue<Exchange> pending = new();
    private readonly Task worker;

    private sealed record Exchange(JsonElement Order, TaskCompletionSource<byte[]> Reply);

    internal static string NameFor(string directory) => "tpa-mp-v1-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())))[..24].ToLowerInvariant();

    internal WindowsAgentPipe(string name) => worker = Listen(name, stopping.Token);

    private async Task Listen(string name, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                while (!token.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var exchangeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    exchangeTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                    try { await Serve(pipe, exchangeTimeout.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) when (ex is IOException or JsonException) { }
                    finally { pipe.Disconnect(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!token.IsCancellationRequested)
                    try { await Task.Delay(100, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
            }
        }
    }

    private async Task Serve(NamedPipeServerStream pipe, CancellationToken token)
    {
        byte[] buffer = new byte[MaxRequestBytes];
        int length = 0;
        do
        {
            if (length == buffer.Length) return;
            int received = await pipe.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (received == 0) return;
            length += received;
        } while (!pipe.IsMessageComplete);

        using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
        var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = token.Register(() => reply.TrySetCanceled(token));
        pending.Enqueue(new Exchange(document.RootElement.Clone(), reply));
        byte[] response = await reply.Task.ConfigureAwait(false);
        await pipe.WriteAsync(response.AsMemory(), token).ConfigureAwait(false);
        // DisconnectNamedPipe can discard unread bytes. Let the client consume the reply and close first.
        await pipe.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false);
    }

    // Only the game thread invokes the handler. Expired requests never enter game code.
    internal void Dispatch(Func<JsonElement, object> handle)
    {
        while (pending.TryDequeue(out var exchange))
        {
            if (exchange.Reply.Task.IsCompleted) continue;
            JsonElement order = exchange.Order;
            if (order.ValueKind != JsonValueKind.Object ||
                !order.TryGetProperty("deadlineMs", out JsonElement deadline) || deadline.ValueKind != JsonValueKind.Number ||
                !deadline.TryGetInt64(out long deadlineMs) || deadlineMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            {
                exchange.Reply.TrySetResult(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    id = order.ValueKind == JsonValueKind.Object && order.TryGetProperty("id", out JsonElement id) &&
                         id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                    ok = false, notExecuted = true, error = "Agent pipe request expired before dispatch."
                }));
                continue;
            }
            object answer;
            try { answer = handle(order); }
            catch (Exception ex) { answer = new { ok = false, error = ex.Message }; }
            exchange.Reply.TrySetResult(JsonSerializer.SerializeToUtf8Bytes(answer));
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        _ = worker.ContinueWith(_ => stopping.Dispose(), TaskScheduler.Default);
    }
}
