using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// Configures OpenDMap's built-in Model Context Protocol (MCP) server, live window Named Pipe bridge, edit/export safety permissions,
/// and one-click client configuration snippets for Claude Desktop, Claude Code, Cursor, Antigravity, and VS Code.
/// </summary>
public sealed class McpDialog : Dialog
{
    private readonly Settings settings;
    private readonly McpBridgeServer bridge;
    private readonly string exePath;
    private readonly string? clientFolder;

    private readonly Border statusDot = new() { Width = 9, Height = 9, CornerRadius = new(5), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock statusText = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock subStatusText = new() { Classes = { "dim" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox enableBox = new()
    {
        Name = "McpEnableBox",
        Content = "Enable live MCP bridge while OpenDMap is open",
    };
    private readonly CheckBox allowEditsBox = new()
    {
        Name = "McpAllowEditsBox",
        Content = "Allow map edits (uncheck for Read-Only inspection & visual review)",
    };
    private readonly CheckBox allowExportsBox = new()
    {
        Name = "McpAllowExportsBox",
        Content = "Allow saving & exporting files to disk (.odmap, server .DMap, .sql, minimap .dds)",
    };
    private readonly TextBox configBox = new()
    {
        Name = "McpConfigBox",
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
        FontSize = 11.5,
        Height = 146,
    };

    internal McpDialog(Settings settings, McpBridgeServer bridge, string? openClientFolder)
        : base("MCP server & AI bridge", "Close")
    {
        this.settings = settings;
        this.bridge = bridge;
        clientFolder = openClientFolder;
        exePath = ResolveExecutablePath();

        Width = 680;
        Height = 560;
        MinWidth = 560;
        MinHeight = 480;

        enableBox.IsChecked = settings.McpEnabled;
        allowEditsBox.IsChecked = settings.McpAllowEdits;
        allowExportsBox.IsChecked = settings.McpAllowExports;

        var statusBanner = new Border
        {
            Background = Colours.Well,
            BorderBrush = Colours.Edge,
            BorderThickness = new(1),
            CornerRadius = new(5),
            Padding = new(12, 10),
            Margin = new(0, 0, 0, 12),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { statusDot, statusText } },
                    subStatusText,
                },
            },
        };

        var safetyNote = Text(
            "Direct Conquer client installs (Install…) are never exposed over MCP—you always review changes on the map and install manually.",
            dim: true);
        safetyNote.FontSize = 11.5;

        var permissionsGroup = new StackPanel
        {
            Spacing = 8,
            Margin = new(0, 0, 0, 14),
            Children =
            {
                Heading("Live bridge & permissions", first: true),
                enableBox,
                allowEditsBox,
                allowExportsBox,
                safetyNote,
            },
        };

        var copyJsonBtn = ButtonFor("Copy MCP JSON", CopyJsonAsync);
        var copyCliBtn = ButtonFor("Copy Claude CLI command", CopyClaudeCliAsync);
        var installClaudeBtn = ButtonFor("Add to Claude Desktop", InstallClaudeDesktop);
        foreach (var b in (Button[])[copyJsonBtn, copyCliBtn, installClaudeBtn])
            b.Classes.Add("tool");

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new(0, 8, 0, 0),
            Children = { copyJsonBtn, copyCliBtn, installClaudeBtn },
        };

        var configGroup = new DockPanel
        {
            Children =
            {
                DockTop(Heading("Client configuration (Cursor, Claude, Antigravity, VS Code)")),
                DockTop(WithMargin(Text("Point any MCP-compatible AI agent to this executable with --mcp:", dim: true), 0, 0, 0, 6)),
                DockBottom(buttonRow),
                configBox,
            },
        };

        DockPanel.SetDock(statusBanner, Dock.Top);
        DockPanel.SetDock(permissionsGroup, Dock.Top);
        Page = new DockPanel { Children = { statusBanner, permissionsGroup, configGroup } };

        enableBox.IsCheckedChanged += (_, _) =>
        {
            settings.McpEnabled = enableBox.IsChecked == true;
            settings.Save();
            bridge.SyncWithSettings();
            RefreshStatus();
        };
        allowEditsBox.IsCheckedChanged += (_, _) =>
        {
            settings.McpAllowEdits = allowEditsBox.IsChecked == true;
            settings.Save();
            RefreshConfigText();
            RefreshStatus();
        };
        allowExportsBox.IsCheckedChanged += (_, _) =>
        {
            settings.McpAllowExports = allowExportsBox.IsChecked == true;
            settings.Save();
            RefreshConfigText();
            RefreshStatus();
        };

        bridge.StateChanged += RefreshStatus;
        Closed += (_, _) => bridge.StateChanged -= RefreshStatus;

        RefreshConfigText();
        RefreshStatus();
    }

    public string BuildMcpJson()
    {
        var args = new JsonArray("--mcp");
        if (!string.IsNullOrWhiteSpace(clientFolder))
        {
            args.Add("--client");
            args.Add(clientFolder);
        }
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["opendmap"] = new JsonObject
                {
                    ["command"] = exePath,
                    ["args"] = args,
                },
            },
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public string BuildClaudeCliCommand()
    {
        string clientArg = !string.IsNullOrWhiteSpace(clientFolder) ? $" --client \"{clientFolder}\"" : "";
        return $"claude mcp add opendmap -- \"{exePath}\" --mcp{clientArg}";
    }

    internal static string MergeClaudeDesktopConfig(string? existingJson, string exePath, string? clientFolder)
    {
        JsonObject root;
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            root = new JsonObject();
        }
        else
        {
            var docOpts = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            root = JsonNode.Parse(existingJson, documentOptions: docOpts) as JsonObject
                ?? throw new InvalidDataException("claude_desktop_config.json root must be a JSON object.");
        }

        if (root["mcpServers"] is not JsonObject servers)
            root["mcpServers"] = servers = new JsonObject();

        var args = new JsonArray("--mcp");
        if (!string.IsNullOrWhiteSpace(clientFolder))
        {
            args.Add("--client");
            args.Add(clientFolder);
        }

        servers["opendmap"] = new JsonObject
        {
            ["command"] = exePath,
            ["args"] = args,
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private void RefreshConfigText() => configBox.Text = BuildMcpJson();

    private void RefreshStatus()
    {
        bool active = bridge.IsListening;
        statusDot.Background = active ? new SolidColorBrush(Color.Parse("#34D399")) : new SolidColorBrush(Color.Parse("#71717A"));
        string modeLabel = !settings.McpAllowEdits ? "Read-Only"
            : settings.McpAllowExports ? "Edits + Disk Exports"
            : "Live Map Edits (Undoable)";
        statusText.Text = active
            ? $"Live MCP bridge active · {modeLabel}"
            : "Live window bridge off (headless --mcp CLI remains available)";

        string last = bridge.LastAction is { } la ? $" · Last tool: {la}" : "";
        subStatusText.Text = active
            ? $"Pipe: {bridge.PipeName} · {bridge.RequestsHandled} {(bridge.RequestsHandled == 1 ? "request" : "requests")} handled{last}"
            : "Tick 'Enable live MCP bridge' above so AI agents can edit and preview the map currently open in this window with Ctrl+Z Undo.";
    }

    private async Task CopyJsonAsync()
    {
        if (await TrySetClipboardAsync(BuildMcpJson()))
            ShowMessage("Copied MCP JSON configuration to clipboard.", wrong: false);
    }

    private async Task CopyClaudeCliAsync()
    {
        if (await TrySetClipboardAsync(BuildClaudeCliCommand()))
            ShowMessage("Copied 'claude mcp add' command to clipboard.", wrong: false);
    }

    private void InstallClaudeDesktop()
    {
        try
        {
            string configPath = GetClaudeDesktopConfigPath();
            string? existing = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            string merged = MergeClaudeDesktopConfig(existing, exePath, clientFolder);
            UserFiles.SaveAtomic(configPath, Encoding.UTF8.GetBytes(merged));
            ShowMessage($"Updated {configPath}. Restart Claude Desktop to connect.", wrong: false);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            ShowMessage("claude_desktop_config.json contains malformed JSON; copy the snippet manually so existing servers aren't overwritten.", wrong: true);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            ShowMessage(UserFiles.Why(e), wrong: true);
        }
    }

    private async Task<bool> TrySetClipboardAsync(string text)
    {
        if (Clipboard is null)
            return false;
        try
        {
            await Clipboard.SetTextAsync(text);
            return true;
        }
        catch
        {
            ShowMessage("Clipboard is busy in another application; try copying again.", wrong: true);
            return false;
        }
    }

    private static string GetClaudeDesktopConfigPath()
    {
        if (OperatingSystem.IsMacOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "Claude", "claude_desktop_config.json");
        if (OperatingSystem.IsLinux())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Claude", "claude_desktop_config.json");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Claude", "claude_desktop_config.json");
    }

    private static string ResolveExecutablePath()
    {
        if (Environment.ProcessPath is { Length: > 0 } proc
            && !Path.GetFileNameWithoutExtension(proc).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return proc;
        string candidate = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "OpenDMap.exe" : "OpenDMap");
        return File.Exists(candidate) ? candidate : (Environment.ProcessPath ?? candidate);
    }

    private static T DockTop<T>(T control) where T : Control
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    private static T DockBottom<T>(T control) where T : Control
    {
        DockPanel.SetDock(control, Dock.Bottom);
        return control;
    }

    private static T WithMargin<T>(T control, double l, double t, double r, double b) where T : Control
    {
        control.Margin = new(l, t, r, b);
        return control;
    }
}
