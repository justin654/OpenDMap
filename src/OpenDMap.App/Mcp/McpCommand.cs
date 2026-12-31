using System.Text.Json.Nodes;

namespace OpenDMap.App;

/// <summary>
/// Runs OpenDMap as a Model Context Protocol (MCP) JSON-RPC 2.0 server over stdin/stdout:
/// <c>OpenDMap --mcp [--client &lt;folder&gt;] [--project &lt;file.odmap&gt;] [--headless] [--read-only] [--allow-exports]</c>.
/// Note: Intentionally does NOT call AttachConsole(-1) so redirected stdio pipes from MCP hosts stay intact on Windows.
/// </summary>
internal static class McpCommand
{
    public sealed record McpOptions(
        string? ClientFolder,
        string? ProjectPath,
        bool ForceHeadless,
        bool? ForceReadOnly,
        bool? ForceAllowExports,
        string? PipeName);

    public static int Run(string[] args)
    {
        if (!TryParseArgs(args, out var options, out string? error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            using var headless = new HeadlessMcpTarget(options!);
            var executor = new HybridMcpExecutor(headless, options!);
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            McpProtocol.ServeAsync(stdin, stdout, executor, cts.Token).GetAwaiter().GetResult();
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"OpenDMap MCP fatal error: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    public static bool TryParseArgs(string[] args, out McpOptions? options, out string? error)
    {
        string? client = null, project = null, pipe = null;
        bool headless = false;
        bool? readOnly = null, allowExports = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--client" when i + 1 < args.Length:
                    client = args[++i];
                    break;
                case "--project" when i + 1 < args.Length:
                    project = args[++i];
                    break;
                case "--pipe" when i + 1 < args.Length:
                    pipe = args[++i];
                    break;
                case "--headless":
                    headless = true;
                    break;
                case "--read-only":
                    readOnly = true;
                    break;
                case "--allow-exports":
                    allowExports = true;
                    break;
                default:
                    options = null;
                    error = $"Unknown or incomplete --mcp flag: {args[i]}";
                    return false;
            }
        }

        options = new(client, project, headless, readOnly, allowExports, pipe);
        error = null;
        return true;
    }

    /// <summary>
    /// Routes MCP tool calls to a running OpenDMap GUI window over the local Named Pipe whenever available (unless <c>--headless</c>
    /// was specified), falling back seamlessly to the in-process <see cref="HeadlessMcpTarget"/> when the GUI is closed.
    /// </summary>
    internal sealed class HybridMcpExecutor(HeadlessMcpTarget headless, McpOptions options) : IMcpExecutor
    {
        private readonly McpToolExecutor fallback = new(headless);
        private readonly string pipeName = options.PipeName ?? McpBridgeServer.DefaultPipeName;

        public IReadOnlyList<McpToolDefinition> Tools => McpToolCatalog.All;

        public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken stop)
        {
            if (!options.ForceHeadless)
            {
                var def = McpToolCatalog.Find(name);
                if (def is not null)
                {
                    if (options.ForceReadOnly == true && def.IsWriteTool)
                        return McpToolResult.Fail($"Tool '{name}' is blocked because --read-only was passed on the command line.");
                    if (await McpBridgeClient.TryCallLiveWindowAsync(pipeName, name, arguments, stop) is { } liveResult)
                        return liveResult;
                }
            }
            return await fallback.CallToolAsync(name, arguments, stop);
        }
    }
}
