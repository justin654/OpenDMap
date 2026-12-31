using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;

namespace OpenDMap.App;

/// <summary>
/// Local-user-only Named Pipe IPC bridge between <c>OpenDMap.exe --mcp</c> processes and a live running <see cref="MainWindow"/>.
/// </summary>
internal sealed class McpBridgeServer : IDisposable
{
    public static readonly string DefaultPipeName = "OpenDMap-Mcp-"
        + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}")))[..12];

    private readonly MainWindow window;
    private readonly Settings settings;
    private readonly IMcpTarget liveTarget;
    private readonly string pipeName;
    private CancellationTokenSource? listenerCts;
    private Task? listenerTask;
    private int requestsHandled;

    public McpBridgeServer(MainWindow window, Settings settings, string? customPipeName = null)
    {
        this.window = window;
        this.settings = settings;
        pipeName = customPipeName ?? DefaultPipeName;
        liveTarget = new LiveWindowMcpTarget(window, settings);
        SyncWithSettings();
    }

    public string PipeName => pipeName;
    public bool IsListening => listenerCts is { IsCancellationRequested: false };
    public int RequestsHandled => Volatile.Read(ref requestsHandled);
    public string? LastAction { get; private set; }

    public event Action? StateChanged;

    /// <summary>Starts or stops the Named Pipe listener immediately to match <see cref="Settings.McpEnabled"/>.</summary>
    public void SyncWithSettings()
    {
        if (settings.McpEnabled)
            Start();
        else
            Stop();
    }

    public void Start()
    {
        if (IsListening)
            return;
        var cts = new CancellationTokenSource();
        listenerCts = cts;
        listenerTask = Task.Run(() => AcceptLoopAsync(cts.Token));
        NotifyChanged();
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref listenerCts, null);
        if (cts is null)
            return;
        cts.Cancel();
        cts.Dispose();
        NotifyChanged();
    }

    private async Task AcceptLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(stop);
                _ = HandleConnectionAsync(server, stop);
                server = null; // owned by HandleConnectionAsync
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                try { await Task.Delay(250, stop); } catch { break; }
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using (pipe)
        {
            try
            {
                byte[]? reqBytes = await McpBridgeFraming.ReadFrameAsync(pipe, stop);
                if (reqBytes is null)
                    return;

                var req = JsonNode.Parse(reqBytes) as JsonObject;
                string toolName = req?["tool"]?.GetValue<string>() ?? "";
                var args = (req?["arguments"] as JsonObject) ?? new JsonObject();

                var executor = new McpToolExecutor(liveTarget);
                var result = await executor.CallToolAsync(toolName, args, stop);

                Interlocked.Increment(ref requestsHandled);
                LastAction = $"{toolName} ({DateTime.Now:HH:mm:ss})";
                NotifyChanged();

                byte[] replyBytes = JsonSerializer.SerializeToUtf8Bytes(result, McpProtocol.CompactJson);
                await McpBridgeFraming.WriteFrameAsync(pipe, replyBytes, stop);
            }
            catch
            {
                // Client disconnected mid-call
            }
        }
    }

    private void NotifyChanged() => Dispatcher.UIThread.Post(() => StateChanged?.Invoke());

    public void Dispose() => Stop();
}

internal static class McpBridgeClient
{
    /// <summary>
    /// Attempts to execute <paramref name="toolName"/> inside a live open OpenDMap GUI window.
    /// Returns <c>null</c> if no live GUI bridge is currently listening on <paramref name="pipeName"/>.
    /// </summary>
    public static async Task<McpToolResult?> TryCallLiveWindowAsync(
        string pipeName,
        string toolName,
        JsonObject arguments,
        CancellationToken stop)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(160, stop);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var payload = new JsonObject
        {
            ["tool"] = toolName,
            ["arguments"] = arguments.DeepClone(),
        };
        byte[] reqBytes = Encoding.UTF8.GetBytes(payload.ToJsonString(McpProtocol.CompactJson));
        await McpBridgeFraming.WriteFrameAsync(client, reqBytes, stop);

        byte[]? replyBytes = await McpBridgeFraming.ReadFrameAsync(client, stop);
        if (replyBytes is null)
            return null;

        return JsonSerializer.Deserialize<McpToolResult>(replyBytes, McpProtocol.CompactJson);
    }
}

internal static class McpBridgeFraming
{
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken stop)
    {
        byte[] lenBuf = new byte[4];
        if (!await ReadExactAsync(stream, lenBuf, stop))
            return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > McpProtocol.MaxMessageBytes)
            return null;
        byte[] payload = new byte[len];
        return await ReadExactAsync(stream, payload, stop) ? payload : null;
    }

    public static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken stop)
    {
        byte[] lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, payload.Length);
        await stream.WriteAsync(lenBuf, stop);
        await stream.WriteAsync(payload, stop);
        await stream.FlushAsync(stop);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken stop)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int got = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), stop);
            if (got <= 0)
                return false;
            offset += got;
        }
        return true;
    }
}
