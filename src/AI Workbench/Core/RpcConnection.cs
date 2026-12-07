using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio.Core;

/// <summary>One reader, serialized writes, correlated requests. Never logs payloads.</summary>
public sealed class RpcConnection : IDisposable
{
    private readonly TextReader reader;
    private readonly TextWriter writer;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JToken>> pending = new();
    private int nextId;
    private int closed;
    public event Action<JObject>? Notification;
    public event Action<Exception>? Disconnected;
    public Func<JObject, Task<JToken>>? HandleRequest { get; set; }
    public bool IsClosed => Volatile.Read(ref closed) != 0;

    public RpcConnection(TextReader reader, TextWriter writer) { this.reader = reader; this.writer = writer; }

    public async Task<JToken> RequestAsync(string method, JObject? parameters = null, CancellationToken cancellation = default, int timeoutMs = 60000)
    {
        cancellation.ThrowIfCancellationRequested();
        if (IsClosed) throw new IOException(UiText.Get("CodexConnectionClosedReconnectThePanel"));
        var id = Interlocked.Increment(ref nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(timeoutMs);
        using var registration = timeout.Token.Register(() => {
            if (pending.TryRemove(id, out var p)) {
                if (cancellation.IsCancellationRequested) p.TrySetCanceled();
                else p.TrySetException(new TimeoutException(UiText.Get("NoResponseFromCodexTo") + method + UiText.Get("RemoteStateMayHaveChangedReconnectBeforeRetrying")));
            }
        });
        try
        {
            await WriteAsync(new JObject { ["id"] = int.Parse(id), ["method"] = method, ["params"] = parameters ?? new JObject() }, timeout.Token).ConfigureAwait(false);
            return await completion.Task.ConfigureAwait(false);
        }
        finally { pending.TryRemove(id, out _); }
    }

    public Task NotifyAsync(string method) => WriteAsync(new JObject { ["method"] = method, ["params"] = new JObject() });

    public async Task ReadLoopAsync()
    {
        try
        {
            while (!IsClosed)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) throw new EndOfStreamException(UiText.Get("TheCodexProcessExited"));
                var msg = JObject.Parse(line);
                if (msg["method"] != null)
                {
                    if (msg["id"] != null) _ = RespondAsync(msg);
                    else Notification?.Invoke(msg);
                }
                else if (msg["id"] != null && pending.TryRemove(msg["id"]!.ToString(), out var p))
                {
                    if (msg["error"] != null) p.TrySetException(new RpcException(msg["error"]!));
                    else p.TrySetResult(msg["result"] ?? JValue.CreateNull());
                }
            }
        }
        catch (Exception ex) { Close(ex); }
    }

    private async Task RespondAsync(JObject request)
    {
        JObject response;
        try
        {
            if (HandleRequest == null) throw new NotSupportedException(UiText.Get("UnsupportedServerRequest"));
            var result = await HandleRequest(request).ConfigureAwait(false);
            response = new JObject { ["id"] = request["id"]!.DeepClone(), ["result"] = result };
        }
        catch (Exception ex)
        {
            response = new JObject { ["id"] = request["id"]!.DeepClone(), ["error"] = new JObject {
                ["code"] = ex is NotSupportedException ? -32601 : -32603,
                ["message"] = ex is NotSupportedException ? "Unsupported client request" : "Client request cancelled or failed" } };
        }
        try { await WriteAsync(response).ConfigureAwait(false); }
        catch (Exception ex) { Close(ex); }
    }

    private async Task WriteAsync(JObject msg, CancellationToken cancellation = default)
    {
        await writeGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (IsClosed) throw new IOException(UiText.Get("CodexConnectionClosed"));
            await writer.WriteLineAsync(msg.ToString(Formatting.None)).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
        finally { writeGate.Release(); }
    }

    private void Close(Exception reason)
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        foreach (var key in pending.Keys) if (pending.TryRemove(key, out var p)) p.TrySetException(reason);
        Disconnected?.Invoke(reason);
    }
    public void Dispose() => Close(new ObjectDisposedException(nameof(RpcConnection)));
}

public sealed class RpcException : Exception
{
    public int Code { get; }
    public RpcException(JToken error) : base(error["message"]?.ToString() ?? UiText.Get("CodexError")) { Code = (int?)error["code"] ?? -1; }
}
