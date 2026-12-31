using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>One content item returned by an MCP tool call (text or base64-encoded PNG image).</summary>
internal sealed record McpContentBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("text"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonPropertyName("data"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null,
    [property: JsonPropertyName("mimeType"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MimeType = null)
{
    public static McpContentBlock OfText(string text) => new("text", Text: text);
    public static McpContentBlock OfPng(ReadOnlySpan<byte> pngBytes) =>
        new("image", Data: Convert.ToBase64String(pngBytes), MimeType: "image/png");
}

/// <summary>Result of executing an MCP tool.</summary>
internal sealed record McpToolResult(
    [property: JsonPropertyName("content")] IReadOnlyList<McpContentBlock> Content,
    [property: JsonPropertyName("isError")] bool IsError = false)
{
    public static McpToolResult Fail(string message) => new([McpContentBlock.OfText(message)], IsError: true);
    public static McpToolResult Text(string text) => new([McpContentBlock.OfText(text)]);

    public static McpToolResult Json(object payload, byte[]? png = null)
    {
        string json = JsonSerializer.Serialize(payload, McpProtocol.CompactJson);
        return png is { Length: > 0 }
            ? new([McpContentBlock.OfText(json), McpContentBlock.OfPng(png)])
            : new([McpContentBlock.OfText(json)]);
    }
}

/// <summary>Metadata and schema for an exposed MCP tool.</summary>
internal sealed record McpToolDefinition(
    string Name,
    string Description,
    JsonObject InputSchema,
    bool IsWriteTool = false,
    bool RequiresExport = false);

internal interface IMcpExecutor
{
    IReadOnlyList<McpToolDefinition> Tools { get; }
    Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken stop);
}

/// <summary>
/// Implements the Model Context Protocol (MCP) JSON-RPC 2.0 server transport over arbitrary streams (stdio or tests).
/// Automatically supports both newline-delimited JSON (MCP 2024-11-05 / 2025-03-26 stdio spec) and Content-Length framing.
/// </summary>
internal static class McpProtocol
{
    public const int MaxMessageBytes = 16 * 1024 * 1024;
    public const string DefaultProtocolVersion = "2024-11-05";

    public static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private const string ServerInstructions =
        "OpenDMap MCP server for Conquer Online map editing. " +
        "Coordinates use Conquer's isometric cell grid (0..Width-1, 0..Height-1) where +X runs down-right (\\) and +Y runs down-left (/). " +
        "Players can jump up to 16 Euclidean cells over 1-cell walls unless blocked by thick barriers or >210 height cliffs (use audit_map to check jump leaks). " +
        "Use search_library / search_textures before placing assets, build_autotile for seamless walls/fences/rooms, scatter_foliage for natural groves, " +
        "and render_preview to visually inspect the map canvas as a PNG image.";

    public static async Task ServeAsync(Stream input, Stream output, IMcpExecutor executor, CancellationToken stop)
    {
        using var writeLock = new SemaphoreSlim(1, 1);
        bool useContentLength = false;

        while (!stop.IsCancellationRequested)
        {
            var read = await ReadMessageAsync(input, stop);
            if (read is not var (rawBytes, wasContentLength))
                break;

            useContentLength = wasContentLength;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(rawBytes);
            }
            catch (JsonException ex)
            {
                await WriteMessageAsync(output, MakeError(null, -32700, $"Invalid JSON: {ex.Message}"), useContentLength, writeLock, stop);
                continue;
            }

            if (root is JsonObject single)
            {
                var reply = await HandleSingleAsync(single, executor, stop);
                if (reply is not null)
                    await WriteMessageAsync(output, reply, useContentLength, writeLock, stop);
            }
            else if (root is JsonArray batch)
            {
                var replies = new JsonArray();
                foreach (var item in batch)
                {
                    if (item is not JsonObject obj)
                    {
                        replies.Add(MakeError(null, -32600, "Invalid Request"));
                        continue;
                    }
                    if (await HandleSingleAsync(obj, executor, stop) is { } r)
                        replies.Add(r);
                }
                if (replies.Count > 0)
                    await WriteMessageAsync(output, replies, useContentLength, writeLock, stop);
            }
            else
            {
                await WriteMessageAsync(output, MakeError(null, -32600, "Expected JSON object"), useContentLength, writeLock, stop);
            }
        }
    }

    private static async Task<JsonObject?> HandleSingleAsync(JsonObject req, IMcpExecutor executor, CancellationToken stop)
    {
        bool hasId = req.TryGetPropertyValue("id", out JsonNode? idNode);
        string? method = req["method"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(method))
            return hasId ? MakeError(idNode, -32600, "Missing method") : null;

        // Notifications (no id) never receive a response
        if (!hasId)
            return null;

        var @params = req["params"] as JsonObject;
        try
        {
            return method switch
            {
                "initialize" => MakeResult(idNode, HandleInitialize(@params)),
                "ping" => MakeResult(idNode, new JsonObject()),
                "resources/list" => MakeResult(idNode, new JsonObject { ["resources"] = new JsonArray() }),
                "resources/templates/list" => MakeResult(idNode, new JsonObject { ["resourceTemplates"] = new JsonArray() }),
                "prompts/list" => MakeResult(idNode, new JsonObject { ["prompts"] = new JsonArray() }),
                "tools/list" => MakeResult(idNode, HandleToolsList(executor)),
                "tools/call" => await HandleToolsCallAsync(idNode, @params, executor, stop),
                _ => MakeError(idNode, -32601, $"Method not found: {method}"),
            };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MakeError(idNode, -32603, ex.GetBaseException().Message);
        }
    }

    private static JsonObject HandleInitialize(JsonObject? @params)
    {
        string requested = @params?["protocolVersion"]?.GetValue<string>() ?? DefaultProtocolVersion;
        string negotiated = requested is "2025-03-26" or "2024-11-05" ? requested : DefaultProtocolVersion;
        string version = typeof(McpProtocol).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

        return new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "OpenDMap",
                ["version"] = version,
            },
            ["instructions"] = ServerInstructions,
        };
    }

    private static JsonObject HandleToolsList(IMcpExecutor executor)
    {
        var arr = new JsonArray();
        foreach (var t in executor.Tools)
        {
            arr.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["inputSchema"] = t.InputSchema.DeepClone(),
            });
        }
        return new JsonObject { ["tools"] = arr };
    }

    private static async Task<JsonObject> HandleToolsCallAsync(JsonNode? idNode, JsonObject? @params, IMcpExecutor executor, CancellationToken stop)
    {
        string? name = @params?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
            return MakeError(idNode, -32602, "Missing tool name");

        var args = (@params?["arguments"] as JsonObject) ?? new JsonObject();
        McpToolResult result;
        try
        {
            result = await executor.CallToolAsync(name, args, stop);
        }
        catch (Exception ex) when (FileProblems.Is(ex) || ex is ArgumentException or InvalidOperationException or JsonException)
        {
            result = McpToolResult.Fail(ex.GetBaseException().Message);
        }

        var node = JsonSerializer.SerializeToNode(result, CompactJson)!;
        return MakeResult(idNode, node);
    }

    private static JsonObject MakeResult(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    private static JsonObject MakeError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    private static async Task<(byte[] Payload, bool ContentLength)?> ReadMessageAsync(Stream input, CancellationToken stop)
    {
        var lineBuf = new List<byte>(256);
        while (true)
        {
            lineBuf.Clear();
            int b;
            while ((b = await ReadByteAsync(input, stop)) >= 0)
            {
                if (b == '\n')
                    break;
                lineBuf.Add((byte)b);
                if (lineBuf.Count > MaxMessageBytes)
                    throw new InvalidDataException("MCP message exceeded 16 MB maximum size.");
            }
            if (b < 0 && lineBuf.Count == 0)
                return null;

            // Trim trailing \r and leading whitespace
            int end = lineBuf.Count;
            while (end > 0 && lineBuf[end - 1] is (byte)'\r' or (byte)' ' or (byte)'\t')
                end--;
            int start = 0;
            while (start < end && lineBuf[start] is (byte)' ' or (byte)'\t')
                start++;
            if (start >= end)
                continue; // skip blank keepalive lines

            // Remove UTF-8 BOM if present on the very first line
            if (end - start >= 3 && lineBuf[start] == 0xEF && lineBuf[start + 1] == 0xBB && lineBuf[start + 2] == 0xBF)
                start += 3;
            if (start >= end)
                continue;

            // Mode 1: Newline-delimited JSON-RPC (standard MCP stdio framing)
            if (lineBuf[start] is (byte)'{' or (byte)'[')
                return ([.. lineBuf.Skip(start).Take(end - start)], false);

            // Mode 2: Content-Length header framing
            string headerLine = Encoding.ASCII.GetString(lineBuf.ToArray(), start, end - start);
            if (!headerLine.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(headerLine.AsSpan("Content-Length:".Length).Trim(), out int contentLen)
                || contentLen < 0 || contentLen > MaxMessageBytes)
                throw new InvalidDataException($"Unexpected MCP framing header: {headerLine}");

            // Consume remaining HTTP-style headers until blank line (\r\n or \n)
            while (true)
            {
                int lineChars = 0;
                int hb;
                while ((hb = await ReadByteAsync(input, stop)) >= 0 && hb != '\n')
                {
                    if (hb != '\r')
                        lineChars++;
                }
                if (hb < 0)
                    return null;
                if (lineChars == 0)
                    break;
            }

            byte[] payload = new byte[contentLen];
            int offset = 0;
            while (offset < contentLen)
            {
                int got = await input.ReadAsync(payload.AsMemory(offset, contentLen - offset), stop);
                if (got <= 0)
                    return null;
                offset += got;
            }
            return (payload, true);
        }
    }

    private static async ValueTask<int> ReadByteAsync(Stream stream, CancellationToken stop)
    {
        byte[] one = ArrayPool<byte>.Shared.Rent(1);
        try
        {
            int got = await stream.ReadAsync(one.AsMemory(0, 1), stop);
            return got == 0 ? -1 : one[0];
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(one);
        }
    }

    private static async Task WriteMessageAsync(Stream output, JsonNode message, bool contentLength, SemaphoreSlim gate, CancellationToken stop)
    {
        byte[] jsonBytes = Encoding.UTF8.GetBytes(message.ToJsonString(CompactJson));
        await gate.WaitAsync(stop);
        try
        {
            if (contentLength)
            {
                byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {jsonBytes.Length}\r\n\r\n");
                await output.WriteAsync(header, stop);
                await output.WriteAsync(jsonBytes, stop);
            }
            else
            {
                await output.WriteAsync(jsonBytes, stop);
                await output.WriteAsync("\n"u8.ToArray(), stop);
            }
            await output.FlushAsync(stop);
        }
        finally
        {
            gate.Release();
        }
    }
}
