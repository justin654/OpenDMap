using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;

namespace OpenDMap.App;

/// <summary>A tool call sent from an <c>OpenDMap.exe --mcp</c> process to the running window.</summary>
internal sealed record McpBridgeRequest(string Tool, JsonObject? Arguments);

/// <summary>
/// Local-user-only named pipe between <c>OpenDMap.exe --mcp</c> processes and the running <see cref="MainWindow"/>.
/// Each connection carries one length-prefixed <see cref="McpBridgeRequest"/> and its <see cref="McpToolResult"/>.
/// </summary>
internal sealed class McpBridgeServer : IDisposable
{
    public static readonly string DefaultPipeName = "OpenDMap-Mcp-"
        + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}")))[..12];

    private readonly Settings settings;
    private readonly McpToolExecutor executor;
    private CancellationTokenSource? listening;
    private int requestsHandled;

    public McpBridgeServer(MainWindow window, Settings settings, string? pipeName = null)
    {
        this.settings = settings;
        PipeName = pipeName ?? DefaultPipeName;
        executor = new(new LiveWindowMcpTarget(window, settings));
        SyncWithSettings();
    }

    public event Action? StateChanged;

    public string PipeName { get; }
    public bool IsListening => listening is not null;
    public int RequestsHandled => Volatile.Read(ref requestsHandled);
    public string? LastAction { get; private set; }

    /// <summary>Starts or stops listening to match <see cref="Settings.McpEnabled"/>.</summary>
    public void SyncWithSettings()
    {
        if (settings.McpEnabled == IsListening)
            return;
        if (settings.McpEnabled)
        {
            listening = new CancellationTokenSource();
            var stop = listening.Token;
            _ = Task.Run(() => AcceptAsync(stop));
        }
        else
        {
            Stop();
        }
        NotifyChanged();
    }

    public void Dispose() => Stop();

    private void Stop()
    {
        listening?.Cancel();
        listening?.Dispose();
        listening = null;
    }

    private async Task AcceptAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                _ = AnswerAsync(pipe, stop);
                pipe = null; // AnswerAsync owns it now
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250, CancellationToken.None);
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using (pipe)
        {
            try
            {
                if (await McpPipeFrames.ReadAsync(pipe, stop) is not { } bytes)
                    return;
                var request = JsonSerializer.Deserialize<McpBridgeRequest>(bytes, McpProtocol.CompactJson)!;
                var result = await executor.CallToolAsync(request.Tool, request.Arguments ?? [], stop);
                Interlocked.Increment(ref requestsHandled);
                LastAction = $"{request.Tool} ({DateTime.Now:HH:mm:ss})";
                NotifyChanged();
                await McpPipeFrames.WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(result, McpProtocol.CompactJson), stop);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or JsonException)
            {
                // The caller went away mid-call.
            }
        }
    }

    private void NotifyChanged() => Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
}

internal static class McpPipeFrames
{
    /// <summary>Runs a tool in the window listening on <paramref name="pipeName"/>; null when none listens.</summary>
    public static async Task<McpToolResult?> TryCallAsync(string pipeName, string tool, JsonObject arguments, CancellationToken stop)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(160, stop);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        await WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new McpBridgeRequest(tool, arguments), McpProtocol.CompactJson), stop);
        return await ReadAsync(pipe, stop) is { } reply ? JsonSerializer.Deserialize<McpToolResult>(reply, McpProtocol.CompactJson) : null;
    }

    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken stop)
    {
        byte[] header = new byte[4];
        if (await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, stop) < 4)
            return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > McpProtocol.MaxMessageBytes)
            return null;
        byte[] payload = new byte[length];
        return await stream.ReadAtLeastAsync(payload, length, throwOnEndOfStream: false, stop) < length ? null : payload;
    }

    public static async Task WriteAsync(Stream stream, byte[] payload, CancellationToken stop)
    {
        byte[] frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        await stream.WriteAsync(frame, stop);
        await stream.FlushAsync(stop);
    }
}
