using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenDMap.App;

/// <summary>One content item returned by an MCP tool call: text, or a base64-encoded PNG image.</summary>
internal sealed record McpContentBlock(string Type, string? Text = null, string? Data = null, string? MimeType = null);

/// <summary>Result of executing an MCP tool.</summary>
internal sealed record McpToolResult(IReadOnlyList<McpContentBlock> Content, bool IsError = false)
{
    public static McpToolResult Fail(string message) => new([new("text", message)], IsError: true);

    public static McpToolResult Json(object payload, byte[]? png = null) =>
        new([new("text", JsonSerializer.Serialize(payload, McpProtocol.CompactJson)),
            .. png is null ? [] : new[] { new McpContentBlock("image", Data: Convert.ToBase64String(png), MimeType: "image/png") }]);
}

internal delegate Task<McpToolResult> McpCall(string name, JsonObject arguments, CancellationToken stop);

/// <summary>
/// The Model Context Protocol (MCP) JSON-RPC 2.0 server over a pair of streams (stdio or tests). Reads both newline-delimited
/// JSON (the MCP stdio framing) and Content-Length framing, and answers in the framing of each request.
/// </summary>
internal static class McpProtocol
{
    public const int MaxMessageBytes = 16 * 1024 * 1024;
    private const string DefaultProtocolVersion = "2024-11-05";

    public static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private const string ServerInstructions =
        "OpenDMap MCP server for Conquer Online map editing. " +
        "Coordinates use Conquer's isometric cell grid (0..Width-1, 0..Height-1) where +X runs down-right (\\) and +Y runs down-left (/). " +
        "Players can jump up to 16 Euclidean cells over 1-cell walls unless blocked by thick barriers or >210 height cliffs (use audit_map to check jump leaks). " +
        "Use search_library / search_textures before placing assets, build_autotile for seamless walls/fences/rooms, scatter_foliage for natural groves, " +
        "and render_preview to visually inspect the map canvas as a PNG image.";

    public static async Task ServeAsync(Stream input, Stream output, McpCall call, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && await ReadMessageAsync(input, stop) is ({ } bytes, var contentLength))
        {
            if (await ReplyAsync(bytes, call, stop) is { } reply)
                await WriteMessageAsync(output, reply, contentLength, stop);
        }
    }

    private static async Task<JsonNode?> ReplyAsync(byte[] bytes, McpCall call, CancellationToken stop)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(bytes);
        }
        catch (JsonException ex)
        {
            return Error(null, -32700, $"Invalid JSON: {ex.Message}");
        }
        if (root is not JsonArray batch)
            return root is JsonObject single ? await HandleAsync(single, call, stop) : Error(null, -32600, "Expected JSON object");

        var replies = new JsonArray();
        foreach (var item in batch)
        {
            if ((item is JsonObject request ? await HandleAsync(request, call, stop) : Error(null, -32600, "Invalid Request")) is { } reply)
                replies.Add(reply);
        }
        return replies.Count > 0 ? replies : null;
    }

    private static async Task<JsonObject?> HandleAsync(JsonObject request, McpCall call, CancellationToken stop)
    {
        // Notifications (no id) never receive a response.
        if (!request.TryGetPropertyValue("id", out var id))
            return null;
        string? method = request["method"] is JsonValue v && v.TryGetValue(out string? m) ? m : null;
        var parameters = request["params"] as JsonObject;
        try
        {
            return method switch
            {
                null or "" => Error(id, -32600, "Missing method"),
                "initialize" => Result(id, Initialize(parameters)),
                "ping" => Result(id, new JsonObject()),
                "resources/list" => Result(id, new JsonObject { ["resources"] = new JsonArray() }),
                "resources/templates/list" => Result(id, new JsonObject { ["resourceTemplates"] = new JsonArray() }),
                "prompts/list" => Result(id, new JsonObject { ["prompts"] = new JsonArray() }),
                "tools/list" => Result(id, new JsonObject { ["tools"] = new JsonArray([.. McpToolExecutor.Tools.Select(Listing)]) }),
                "tools/call" => await CallAsync(id, parameters, call, stop),
                _ => Error(id, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            return Error(id, -32603, ex.GetBaseException().Message);
        }
    }

    private static JsonObject Initialize(JsonObject? parameters)
    {
        string requested = parameters?["protocolVersion"]?.GetValue<string>() ?? DefaultProtocolVersion;
        return new JsonObject
        {
            ["protocolVersion"] = requested is "2025-03-26" ? requested : DefaultProtocolVersion,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "OpenDMap",
                ["version"] = typeof(McpProtocol).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            },
            ["instructions"] = ServerInstructions,
        };
    }

    private static JsonNode Listing(McpTool tool) => new JsonObject
    {
        ["name"] = tool.Name,
        ["description"] = tool.Description,
        ["inputSchema"] = tool.Schema.DeepClone(),
    };

    private static async Task<JsonObject> CallAsync(JsonNode? id, JsonObject? parameters, McpCall call, CancellationToken stop)
    {
        string? name = parameters?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
            return Error(id, -32602, "Missing tool name");
        var result = await call(name, parameters?["arguments"] as JsonObject ?? [], stop);
        return Result(id, JsonSerializer.SerializeToNode(result, CompactJson)!);
    }

    private static JsonObject Result(JsonNode? id, JsonNode result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    private static async Task<(byte[] Payload, bool ContentLength)?> ReadMessageAsync(Stream input, CancellationToken stop)
    {
        while (await ReadLineAsync(input, stop) is { } raw)
        {
            string line = Encoding.UTF8.GetString(raw).Trim().TrimStart('\uFEFF');
            if (line.Length == 0)
                continue; // blank keepalive line
            if (line[0] is '{' or '[')
                return (Encoding.UTF8.GetBytes(line), false);
            return await ReadContentAsync(input, line, stop) is { } payload ? (payload, true) : null;
        }
        return null;
    }

    private static async Task<byte[]?> ReadContentAsync(Stream input, string header, CancellationToken stop)
    {
        const string Prefix = "Content-Length:";
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(header.AsSpan(Prefix.Length).Trim(), out int length) || length is < 0 or > MaxMessageBytes)
            throw new InvalidDataException($"Unexpected MCP framing header: {header}");

        byte[]? line;
        do
            line = await ReadLineAsync(input, stop);
        while (line is not (null or [] or [(byte)'\r']));

        byte[] payload = new byte[length];
        return line is not null && await input.ReadAtLeastAsync(payload, length, throwOnEndOfStream: false, stop) >= length ? payload : null;
    }

    /// <summary>Reads up to the next '\n'; null at the end of the stream.</summary>
    private static async Task<byte[]?> ReadLineAsync(Stream input, CancellationToken stop)
    {
        var line = new List<byte>();
        byte[] one = new byte[1];
        int got;
        while ((got = await input.ReadAsync(one, stop)) == 1 && one[0] != '\n')
        {
            line.Add(one[0]);
            if (line.Count > MaxMessageBytes)
                throw new InvalidDataException("MCP message exceeded 16 MB maximum size.");
        }
        return got == 0 && line.Count == 0 ? null : [.. line];
    }

    private static async Task WriteMessageAsync(Stream output, JsonNode message, bool contentLength, CancellationToken stop)
    {
        byte[] json = Encoding.UTF8.GetBytes(message.ToJsonString(CompactJson));
        byte[] frame = contentLength ? [.. Encoding.ASCII.GetBytes($"Content-Length: {json.Length}\r\n\r\n"), .. json] : [.. json, (byte)'\n'];
        await output.WriteAsync(frame, stop);
        await output.FlushAsync(stop);
    }
}

/// <summary>
/// Tool arguments are positional records: the JSON Schema a client sees is made from the record's constructor, and calls are
/// deserialized straight into it. A parameter without a default value is required; <see cref="DescriptionAttribute"/> describes it.
/// </summary>
internal static class McpSchema
{
    public static readonly JsonSerializerOptions Arguments = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly Dictionary<Type, string> Simple = new()
    {
        [typeof(string)] = "string",
        [typeof(int)] = "integer",
        [typeof(double)] = "number",
        [typeof(bool)] = "boolean",
    };

    public static JsonObject Of(Type type, string? description = null)
    {
        var parameters = type.GetConstructors().Single().GetParameters();
        var schema = Described(new JsonObject { ["type"] = "object" }, description);
        schema["properties"] = new JsonObject(parameters.Select(p =>
            KeyValuePair.Create(Name(p), (JsonNode?)Node(p.ParameterType, p.GetCustomAttribute<DescriptionAttribute>()?.Description))));
        string[] required = [.. parameters.Where(p => !p.HasDefaultValue).Select(Name)];
        if (required.Length > 0)
            schema["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]);
        return schema;
    }

    private static string Name(ParameterInfo p) => JsonNamingPolicy.CamelCase.ConvertName(p.Name!);

    private static JsonObject Node(Type type, string? description)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t.IsArray)
            return Described(new JsonObject { ["type"] = "array" }, description, ("items", Node(t.GetElementType()!, null)));
        if (t.IsEnum)
            return Described(new JsonObject { ["type"] = "string" }, description, ("enum", new JsonArray([.. Enum.GetNames(t).Select(n => (JsonNode)n)])));
        return Simple.TryGetValue(t, out string? simple) ? Described(new JsonObject { ["type"] = simple }, description) : Of(t, description);
    }

    private static JsonObject Described(JsonObject schema, string? description, params (string Key, JsonNode Value)[] more)
    {
        if (description is not null)
            schema["description"] = description;
        foreach (var (key, value) in more)
            schema[key] = value;
        return schema;
    }
}
