using System.Text.Json.Nodes;

namespace OpenDMap.App;

/// <summary>
/// Runs OpenDMap as a Model Context Protocol (MCP) JSON-RPC 2.0 server over stdin/stdout:
/// <c>OpenDMap --mcp [--client &lt;folder&gt;] [--project &lt;file.odmap&gt;] [--headless] [--read-only] [--allow-exports] [--pipe &lt;name&gt;]</c>.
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
        McpOptions options;
        try
        {
            options = Parse(args);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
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
            using var headless = new HeadlessMcpTarget(options);
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            McpProtocol.ServeAsync(stdin, stdout, Router(options, new McpToolExecutor(headless)), cts.Token).GetAwaiter().GetResult();
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"OpenDMap MCP fatal error: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    private static McpOptions Parse(string[] args)
    {
        var options = new McpOptions(null, null, ForceHeadless: false, null, null, null);
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Unknown or incomplete --mcp flag: {flag}");
            options = flag switch
            {
                "--client" => options with { ClientFolder = Value() },
                "--project" => options with { ProjectPath = Value() },
                "--pipe" => options with { PipeName = Value() },
                "--headless" => options with { ForceHeadless = true },
                "--read-only" => options with { ForceReadOnly = true },
                "--allow-exports" => options with { ForceAllowExports = true },
                _ => throw new ArgumentException($"Unknown or incomplete --mcp flag: {flag}"),
            };
        }
        return options;
    }

    /// <summary>
    /// Sends tool calls to a running OpenDMap window over the local named pipe whenever one listens (unless <c>--headless</c>),
    /// and otherwise runs them in-process on <paramref name="headless"/>.
    /// </summary>
    public static McpCall Router(McpOptions options, McpToolExecutor headless) => async (name, arguments, stop) =>
    {
        if (options.ForceHeadless || McpToolExecutor.Find(name) is not { } tool)
            return await headless.CallToolAsync(name, arguments, stop);
        if (options.ForceReadOnly == true && tool.Gate != Gate.Read)
            return McpToolResult.Fail($"Tool '{name}' is blocked because --read-only was passed on the command line.");
        return await McpPipeFrames.TryCallAsync(options.PipeName ?? McpBridgeServer.DefaultPipeName, name, arguments, stop)
            ?? await headless.CallToolAsync(name, arguments, stop);
    };
}
