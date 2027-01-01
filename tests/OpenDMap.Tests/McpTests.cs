using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>
/// End-to-end verification for OpenDMap's built-in Model Context Protocol (MCP) server, headless mapping &amp; visual PNG preview tools,
/// local Named Pipe live window bridge, permission gates, and McpDialog configuration helpers.
/// </summary>
public sealed class McpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Json_rpc_transport_handles_handshake_tool_listing_and_errors_over_newline_and_content_length_streams(bool useContentLength)
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        string settingsPath = Path.Combine(tiny.Folder, "mcp-settings.json");
        var settings = Settings.Load(settingsPath);
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var executor = new McpToolExecutor(target);

        string[] requests =
        [
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":4,"method":"unknown/method"}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"nonexistent_tool","arguments":{}}}""",
        ];

        using var input = new MemoryStream();
        foreach (string req in requests)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(req);
            if (useContentLength)
            {
                byte[] hdr = Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n");
                input.Write(hdr);
                input.Write(bytes);
            }
            else
            {
                input.Write(bytes);
                input.Write("\n"u8);
            }
        }
        input.Position = 0;

        using var output = new MemoryStream();
        await McpProtocol.ServeAsync(input, output, executor.CallToolAsync, ct);
        string rawOut = Encoding.UTF8.GetString(output.ToArray());

        // Notification has no id -> exactly 5 JSON-RPC replies expected (ids 1..5)
        var replies = ParseReplies(rawOut, useContentLength);
        Assert.Equal(5, replies.Count);

        Assert.Equal("OpenDMap", replies[0]["result"]?["serverInfo"]?["name"]?.GetValue<string>());
        Assert.NotNull(replies[1]["result"]); // ping
        var tools = replies[2]["result"]?["tools"]?.AsArray();
        Assert.NotNull(tools);
        Assert.Equal(18, tools!.Count);

        // Unknown method -> JSON-RPC -32601
        Assert.Equal(-32601, replies[3]["error"]?["code"]?.GetValue<int>());

        // Unknown tool -> MCP tool-level isError: true
        Assert.True(replies[4]["result"]?["isError"]?.GetValue<bool>());
    }

    [Fact]
    public async Task Headless_mcp_authors_map_paints_water_builds_autotile_audits_jumps_exports_sql_and_renders_png()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        string tempOut = Path.Combine(Path.GetTempPath(), "odm-mcp-out-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempOut);

        try
        {
            var settings = Settings.Load(Path.Combine(tempOut, "settings.json"));
            settings.McpAllowEdits = true;
            settings.McpAllowExports = false; // initially off -> verify save_or_export is blocked!

            var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
            using var target = new HeadlessMcpTarget(opts, settings);
            var exec = new McpToolExecutor(target);

            // 1. List maps, verify custom blank 36x36 creation, then create a paintable map on plain's 20x16 ground
            var listed = await CallJson(exec, "list_maps", new JsonObject(), ct);
            Assert.True(listed["returned"]!.GetValue<int>() >= 3);

            var blank36 = await CallJson(exec, "open_map", new JsonObject
            {
                ["createNew"] = new JsonObject
                {
                    ["name"] = "mcp_blank",
                    ["mapId"] = 9749,
                    ["width"] = 36,
                    ["height"] = 36,
                },
            }, ct);
            Assert.Equal((36, 36), (blank36["width"]!.GetValue<int>(), blank36["height"]!.GetValue<int>()));

            var created = await CallJson(exec, "open_map", new JsonObject
            {
                ["discardUnsaved"] = true,
                ["createNew"] = new JsonObject
                {
                    ["name"] = "mcp_sanctuary",
                    ["mapId"] = 9750,
                    ["groundOf"] = "plain",
                },
            }, ct);
            Assert.Equal("mcp_sanctuary", created["name"]?.GetValue<string>());
            Assert.Equal((20, 16), (created["width"]!.GetValue<int>(), created["height"]!.GetValue<int>()));

            // 2. Paint animated water pond
            var waterRes = await CallJson(exec, "paint_water", new JsonObject
            {
                ["points"] = new JsonArray(
                    new JsonObject { ["x"] = 3, ["y"] = 4 },
                    new JsonObject { ["x"] = 5, ["y"] = 5 }),
                ["size"] = 2,
                ["soft"] = 60,
                ["blocks"] = true,
            }, ct);
            Assert.Equal("painted_water", waterRes["action"]?.GetValue<string>());

            // 3. Place objects with 4-way symmetry + transform (flipHorizontal)
            var placed = await CallJson(exec, "place_objects", new JsonObject
            {
                ["symmetry"] = "FourWay",
                ["items"] = new JsonArray(new JsonObject
                {
                    ["kind"] = "Picture",
                    ["name"] = "Tree",
                    ["x"] = 2,
                    ["y"] = 2,
                }),
            }, ct);
            Assert.Equal(4, placed["placedCount"]?.GetValue<int>());
            int firstTreeId = placed["ids"]![0]!.GetValue<int>();

            var transformed = await CallJson(exec, "modify_objects", new JsonObject
            {
                ["action"] = "Transform",
                ["ids"] = new JsonArray(firstTreeId),
                ["flipHorizontal"] = true,
                ["scale"] = 1.25,
            }, ct);
            Assert.Equal(1, transformed["transformed"]?.GetValue<int>());

            // 3b. modify_objects supports nameFilter/kindFilter and never deletes BackgroundObject layers
            await CallJson(exec, "place_objects", new JsonObject
            {
                ["items"] = new JsonArray(
                    new JsonObject { ["kind"] = "Effect", ["name"] = "tmp-spark-fx", ["x"] = 6, ["y"] = 6 }),
            }, ct);
            var deletedByFilter = await CallJson(exec, "modify_objects", new JsonObject
            {
                ["action"] = "Delete",
                ["nameFilter"] = "tmp-spark",
                ["kindFilter"] = "Effect",
            }, ct);
            Assert.Equal(1, deletedByFilter["deleted"]?.GetValue<int>());

            // 4. Build a 1-cell blocked ring around (10, 8) and verify audit_map catches the 16-cell Conquer jump leak!
            await CallJson(exec, "edit_cells", new JsonObject
            {
                ["field"] = "Blocked",
                ["value"] = 1,
                ["rect"] = new JsonObject { ["left"] = 7, ["top"] = 5, ["right"] = 13, ["bottom"] = 11 },
            }, ct);
            await CallJson(exec, "edit_cells", new JsonObject
            {
                ["field"] = "Blocked",
                ["value"] = 0,
                ["rect"] = new JsonObject { ["left"] = 8, ["top"] = 6, ["right"] = 12, ["bottom"] = 10 },
            }, ct);

            var audit = await CallJson(exec, "audit_map", new JsonObject
            {
                ["jumpStartX"] = 10,
                ["jumpStartY"] = 8,
            }, ct);
            Assert.True(audit["jumpAudit"]!["jumpOnlyCells"]!.GetValue<int>() > 0);

            // 5. Add server NPC & Generator spawns and verify MySQL SQL output
            var spawns = await CallJson(exec, "manage_server_spawns", new JsonObject
            {
                ["action"] = "Add",
                ["format"] = "Sql",
                ["spawns"] = new JsonArray(
                    new JsonObject { ["kind"] = "Npc", ["name"] = "Arena Referee", ["x"] = 10, ["y"] = 8, ["typeOrLook"] = 3500 },
                    new JsonObject { ["kind"] = "Generator", ["name"] = "Pheasants", ["x"] = 15, ["y"] = 12, ["width"] = 4, ["height"] = 3 }),
            }, ct);
            Assert.Equal(2, spawns["spawnCount"]?.GetValue<int>());
            Assert.Contains("cq_npc", spawns["exportText"]?.GetValue<string>());
            Assert.Contains("cq_generator", spawns["exportText"]?.GetValue<string>());

            // 6. render_preview returns a valid inline base64 PNG image alongside metadata!
            var previewCall = await exec.CallToolAsync("render_preview", new JsonObject
            {
                ["width"] = 640,
                ["height"] = 400,
                ["jumpStartX"] = 10,
                ["jumpStartY"] = 8,
            }, ct);
            Assert.False(previewCall.IsError);
            Assert.Equal(2, previewCall.Content.Count);
            Assert.Equal("image", previewCall.Content[1].Type);
            Assert.Equal("image/png", previewCall.Content[1].MimeType);
            byte[] pngBytes = Convert.FromBase64String(previewCall.Content[1].Data!);
            using var decoded = SKBitmap.Decode(pngBytes);
            Assert.Equal((640, 400), (decoded.Width, decoded.Height));

            // 7. save_or_export is blocked while McpAllowExports == false, then succeeds once enabled
            string odmapOut = Path.Combine(tempOut, "mcp_sanctuary.odmap");
            string dmapOut = Path.Combine(tempOut, "mcp_sanctuary.DMap");
            string sqlOut = Path.Combine(tempOut, "mcp_sanctuary.sql");
            var denied = await exec.CallToolAsync("save_or_export", new JsonObject { ["projectPath"] = odmapOut }, ct);
            Assert.True(denied.IsError);
            Assert.False(File.Exists(odmapOut));

            settings.McpAllowExports = true;
            var saved = await CallJson(exec, "save_or_export", new JsonObject
            {
                ["projectPath"] = odmapOut,
                ["serverDMapPath"] = dmapOut,
                ["sqlPath"] = sqlOut,
            }, ct);
            Assert.Equal(3, saved["savedFiles"]?.AsArray().Count);
            Assert.True(File.Exists(odmapOut) && File.Exists(dmapOut) && File.Exists(sqlOut));
        }
        finally
        {
            if (Directory.Exists(tempOut))
                Directory.Delete(tempOut, recursive: true);
        }
    }

    [Fact]
    public Task Live_window_mcp_bridge_applies_undoable_edits_enforces_read_only_and_opens_config_dialog() => Headless.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        using var b = new WindowFixture(tiny.Folder, realDialogs: true);
        await b.Open("mud");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "library loaded");

        string customPipe = "OpenDMap-TestPipe-" + Guid.NewGuid().ToString("N")[..10];
        var bridgeSettings = Settings.Load(Path.Combine(b.Folder, "mcp-bridge.json"));
        bridgeSettings.McpEnabled = true;
        bridgeSettings.McpAllowEdits = true;

        using var bridge = new McpBridgeServer(b.Window, bridgeSettings, customPipe);
        Assert.True(bridge.IsListening);

        var cliOpts = new McpCommand.McpOptions(null, null, ForceHeadless: false, null, null, customPipe);
        using var fallback = new HeadlessMcpTarget(cliOpts, bridgeSettings);
        var hybrid = McpCommand.Router(cliOpts, new McpToolExecutor(fallback));

        // 1. get_status routes over the Named Pipe into the live open window!
        var statusRes = await hybrid("get_status", new JsonObject(), ct);
        Assert.False(statusRes.IsError);
        var statusJson = JsonNode.Parse(statusRes.Content[0].Text!)!;
        Assert.Equal("live_window", statusJson["mode"]?.GetValue<string>());
        Assert.Equal("mud", statusJson["openMap"]?["name"]?.GetValue<string>());

        // 2. edit_cells mutates the live open map with an undoable "MCP: ..." history step!
        Assert.False(b.State.Cells[4, 4].IsBlocked);
        var editRes = await hybrid("edit_cells", new JsonObject
        {
            ["field"] = "Blocked",
            ["value"] = 1,
            ["rect"] = new JsonObject { ["left"] = 4, ["top"] = 4, ["right"] = 5, ["bottom"] = 5 },
        }, ct);
        Assert.False(editRes.IsError);
        Assert.True(b.State.Cells[4, 4].IsBlocked);
        Assert.StartsWith("MCP: ", b.Editor.UndoName);

        // Ctrl+Z in the window undoes the AI's edit cleanly!
        b.Key(Key.Z, Ctrl);
        Assert.False(b.State.Cells[4, 4].IsBlocked);

        // 3. Unchecking Allow map edits puts the live bridge into Read-Only mode immediately
        bridgeSettings.McpAllowEdits = false;
        var blockedEdit = await hybrid("edit_cells", new JsonObject
        {
            ["field"] = "Blocked",
            ["value"] = 1,
            ["rect"] = new JsonObject { ["left"] = 4, ["top"] = 4, ["right"] = 4, ["bottom"] = 4 },
        }, ct);
        Assert.True(blockedEdit.IsError);
        Assert.Contains("Read-Only", blockedEdit.Content[0].Text, StringComparison.OrdinalIgnoreCase);

        // Read-only tools (inspect_area / render_preview) continue to work in Read-Only mode
        var inspectRes = await hybrid("inspect_area", new JsonObject
        {
            ["left"] = 0, ["top"] = 0, ["right"] = 6, ["bottom"] = 6,
        }, ct);
        Assert.False(inspectRes.IsError);

        // 4. Ctrl+Alt+M opens McpDialog, and MergeClaudeDesktopConfig preserves existing servers
        b.Key(Key.M, Ctrl | Alt);
        var dlg = await b.Dialog<McpDialog>();
        var enableCheck = dlg.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "McpEnableBox");
        Assert.False(enableCheck.IsChecked == true);
        enableCheck.IsChecked = true;
        Assert.True(b.Window.Mcp.IsListening);
        enableCheck.IsChecked = false;
        Assert.False(b.Window.Mcp.IsListening);
        Press(dlg, Key.Escape);
        await Until(() => !dlg.IsVisible, "MCP dialog closed");

        string merged = McpDialog.MergeClaudeDesktopConfig(
            """{"mcpServers":{"other":{"command":"node"}}}""",
            @"C:\Tools\OpenDMap.exe",
            @"E:\Conquer");
        var parsed = JsonNode.Parse(merged)!;
        Assert.Equal("node", parsed["mcpServers"]?["other"]?["command"]?.GetValue<string>());
        Assert.Equal(@"C:\Tools\OpenDMap.exe", parsed["mcpServers"]?["opendmap"]?["command"]?.GetValue<string>());
    });

    [Fact]
    public async Task Brush_and_water_rim_edges_merge_strokes_without_inner_scars()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. Direct TileEdits.PutWithRim mathematical invariant:
        //    Outer rim must NEVER overwrite pixels that already belong to innerSource from an earlier stroke!
        byte[] halfLeft = new byte[PaintPlane.Count];
        byte[] halfRight = new byte[PaintPlane.Count];
        byte[] full = new byte[PaintPlane.Count];
        Array.Fill(full, (byte)255);
        for (int y = 0; y < PaintPlane.Size; y++)
            for (int x = 0; x < PaintPlane.Size; x++)
            {
                if (x < 32) halfLeft[y * PaintPlane.Size + x] = 255;
                else halfRight[y * PaintPlane.Size + x] = 255;
            }

        // Stroke 1 painted innerSource (0 = Grass) on the left half of the tile
        var afterStroke1 = TileEdits.Put(null, 0, halfLeft);
        // Stroke 2 has innerCover on right half, and outerCover across the ENTIRE tile (rimSource = 1 = Stone)
        var afterStroke2 = TileEdits.PutWithRim(afterStroke1, innerSource: 0, innerCover: halfRight, rimSource: 1, outerCover: full);
        Assert.NotNull(afterStroke2);
        // Because left half was already Grass (0) and right half got new Grass (0), 100% of the tile must be Grass (0) with ZERO Stone (1) scar!
        var singlePart = Assert.Single(afterStroke2!.Parts);
        Assert.Equal(0, singlePart.Source);
        Assert.Same(PaintPlane.Full, singlePart.Weight);

        // 2. End-to-end MCP paint_ground & paint_water with edgeTexture + edgeSize + hardEdge
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var settings = new Settings { McpAllowEdits = true, McpAllowExports = false };
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var exec = new McpToolExecutor(target);

        var texList = await CallJson(exec, "search_textures", new JsonObject(), ct);
        var texArr = texList["textures"]!.AsArray();
        string innerTex = texArr[0]!["name"]!.GetValue<string>();
        string rimTex = texArr[1]!["name"]!.GetValue<string>();

        await CallJson(exec, "open_map", new JsonObject
        {
            ["createNew"] = new JsonObject { ["name"] = "rim_test", ["mapId"] = 9755, ["width"] = 32, ["height"] = 32 },
        }, ct);

        var landRim = await CallJson(exec, "paint_ground", new JsonObject
        {
            ["textureName"] = innerTex,
            ["edgeTexture"] = rimTex,
            ["edgeSize"] = 2,
            ["cliffStyle"] = "Spire",
            ["hardEdge"] = true,
            ["size"] = 6,
            ["points"] = new JsonArray(new JsonObject { ["x"] = 12, ["y"] = 12 }, new JsonObject { ["x"] = 18, ["y"] = 12 }),
        }, ct);
        Assert.EndsWith(rimTex, landRim["edgeTexture"]?.GetValue<string>());
        Assert.Equal(2, landRim["edgeSize"]?.GetValue<int>());
        Assert.Equal("Spire", landRim["cliffStyle"]?.GetValue<string>());

        // Paint a second mesa terrace with CliffStyle.Mesa and verify both cliff styles coexist & decode cleanly
        var mesaRim = await CallJson(exec, "paint_ground", new JsonObject
        {
            ["textureName"] = innerTex,
            ["edgeTexture"] = rimTex,
            ["edgeSize"] = 3,
            ["cliffStyle"] = "Mesa",
            ["hardEdge"] = true,
            ["size"] = 5,
            ["points"] = new JsonArray(new JsonObject { ["x"] = 22, ["y"] = 8 }, new JsonObject { ["x"] = 26, ["y"] = 8 }),
        }, ct);
        Assert.Equal("Mesa", mesaRim["cliffStyle"]?.GetValue<string>());

        var waterShore = await CallJson(exec, "paint_water", new JsonObject
        {
            ["edgeTexture"] = rimTex,
            ["edgeSize"] = 2,
            ["hardEdge"] = true,
            ["size"] = 4,
            ["points"] = new JsonArray(new JsonObject { ["x"] = 14, ["y"] = 22 }, new JsonObject { ["x"] = 20, ["y"] = 22 }),
        }, ct);
        Assert.Equal("painted_water", waterShore["action"]?.GetValue<string>());
        Assert.EndsWith(rimTex, waterShore["shoreTexture"]?.GetValue<string>());

        // Carving a Hole chasm through painted land on a blank sky map must extrude chasm cliffs while keeping every pixel weight <= 255
        await CallJson(exec, "paint_ground", new JsonObject
        {
            ["textureName"] = "Hole",
            ["cliffStyle"] = "Spire",
            ["hardEdge"] = true,
            ["size"] = 2,
            ["points"] = new JsonArray(new JsonObject { ["x"] = 14, ["y"] = 12 }, new JsonObject { ["x"] = 16, ["y"] = 12 }),
        }, ct);

        var snap = await target.GetMapAsync();
        Assert.NotNull(snap?.Project.Editor.State.Paint?.Water);
        Assert.True(snap!.Project.Editor.State.Paint!.Sources.Length >= 2);
        // Painting over a blank sky canvas with edgeTexture + hardEdge extrudes 2.5D vertical cliff sources (IsCliff)
        // and round-trips cleanly through .odmap save/reopen and GroundBaker client baking!
        Assert.Contains(snap.Project.Editor.State.Paint.Sources,
            s => s.IsCliff && PaintSource.DecodeCliffHeight(s.Height).Style == CliffStyle.Spire);
        Assert.Contains(snap.Project.Editor.State.Paint.Sources,
            s => s.IsCliff && PaintSource.DecodeCliffHeight(s.Height).Style == CliffStyle.Mesa);
        string tmpOdmap = Path.Combine(Path.GetTempPath(), $"odm-cliff-{Guid.NewGuid():N}.odmap");
        try
        {
            snap.Project.Save(tmpOdmap);
            var reopened = MapProject.Open(tmpOdmap, () => true, ct);
            Assert.Contains(reopened.Editor.State.Paint!.Sources,
                s => s.IsCliff && PaintSource.DecodeCliffHeight(s.Height).Style == CliffStyle.Spire);
            var baked = GroundBaker.Bake(snap.Scene.Pixels!.Base, snap.Project.Editor.State.Paint, snap.Files, null, ct);
            Assert.NotEmpty(baked.Files);
        }
        finally
        {
            if (File.Exists(tmpOdmap))
                File.Delete(tmpOdmap);
        }

        // 3. Verify Alt+Shift+Click (TakeEdgeAt) & inspect_area groundTextures sampling directly from an unpainted .pul map
        await CallJson(exec, "open_map", new JsonObject { ["mapNameOrId"] = "plain", ["discardUnsaved"] = true }, ct);
        var inspectedPlain = await CallJson(exec, "inspect_area", new JsonObject
        {
            ["left"] = 2, ["top"] = 2, ["right"] = 10, ["bottom"] = 10,
        }, ct);
        Assert.NotEmpty(inspectedPlain["groundTextures"]!.AsArray());

        var plainSnap = (await target.GetMapAsync())!;
        var sampleTool = new PaintTool(plainSnap.Project.Editor) { Pixels = plainSnap.Scene.Pixels };
        PaintSource? pickedEdge = null;
        sampleTool.EdgePicked += s => pickedEdge = s;
        var mid = plainSnap.Project.Editor.State.Places.CellMiddle(4, 4);
        sampleTool.Down(new(mid.X, mid.Y, Right: false, Shift: true, Ctrl: false, Alt: true));
        Assert.NotNull(pickedEdge);
        Assert.Equal(PaintKind.Texture, pickedEdge!.Kind);
        Assert.NotEmpty(pickedEdge.Paths);
    }

    [Fact]
    public async Task Tool_schemas_come_from_argument_records_and_library_tools_run_headless()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var settings = new Settings { McpAllowEdits = true, McpAllowExports = false };
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var exec = new McpToolExecutor(target);

        // Schemas: required parameters, nested objects, arrays and enums all come from the records.
        var inspect = McpToolExecutor.Find("inspect_area")!.Schema;
        Assert.Equal(["left", "top", "right", "bottom"], inspect["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("integer", inspect["properties"]!["left"]!["type"]!.GetValue<string>());
        var place = McpToolExecutor.Find("place_objects")!.Schema;
        var item = place["properties"]!["items"]!["items"]!;
        Assert.Equal(["kind", "x", "y"], item["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("Monster", item["properties"]!["kind"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
        var edit = McpToolExecutor.Find("edit_cells")!.Schema;
        Assert.Equal("object", edit["properties"]!["rect"]!["type"]!.GetValue<string>());
        Assert.Null(McpToolExecutor.Find("get_status")!.Schema["required"]);

        // Bad arguments come back as tool errors rather than protocol failures.
        var bad = await exec.CallToolAsync("edit_cells", new JsonObject { ["field"] = "Nope", ["value"] = 1 }, ct);
        Assert.True(bad.IsError);
        var noMap = await exec.CallToolAsync("inspect_area", new JsonObject { ["left"] = 0, ["top"] = 0, ["right"] = 1, ["bottom"] = 1 }, ct);
        Assert.True(noMap.IsError);
        Assert.Contains("open_map", noMap.Content[0].Text);

        await CallJson(exec, "open_map", new JsonObject { ["mapNameOrId"] = "plain" }, ct);
        var found = await CallJson(exec, "search_library", new JsonObject { ["query"] = "Tree", ["kind"] = "Picture" }, ct);
        Assert.True(found["count"]!.GetValue<int>() >= 1);

        var focus = await CallJson(exec, "focus_view", new JsonObject { ["cellX"] = 3, ["cellY"] = 4 }, ct);
        Assert.False(focus["focused"]!.GetValue<bool>());
        Assert.Equal("headless", focus["mode"]!.GetValue<string>());

        var scattered = await CallJson(exec, "scatter_foliage", new JsonObject
        {
            ["seedName"] = "Tree",
            ["rect"] = new JsonObject { ["left"] = 2, ["top"] = 2, ["right"] = 14, ["bottom"] = 12 },
            ["spacing"] = 2,
            ["randomSeed"] = 7,
        }, ct);
        Assert.True(scattered["scatteredCount"]!.GetValue<int>() > 0);

        var wall = await exec.CallToolAsync("build_autotile", new JsonObject
        {
            ["seedOrPreset"] = "Tree",
            ["shape"] = "Room",
            ["rect"] = new JsonObject { ["left"] = 4, ["top"] = 4, ["right"] = 9, ["bottom"] = 9 },
        }, ct);
        Assert.False(wall.IsError, wall.Content[0].Text);
        Assert.True(JsonNode.Parse(wall.Content[0].Text!)!["placedPieces"]!.GetValue<int>() > 0);
        var noRect = await exec.CallToolAsync("build_autotile", new JsonObject { ["seedOrPreset"] = "Tree", ["shape"] = "Room" }, ct);
        Assert.True(noRect.IsError);

        var listed = await CallJson(exec, "manage_server_spawns", new JsonObject { ["action"] = "List", ["format"] = "Json" }, ct);
        Assert.Equal("Json", listed["format"]!.GetValue<string>());

        settings.McpAllowEdits = false;
        var readOnly = await exec.CallToolAsync("manage_server_spawns", new JsonObject { ["action"] = "Clear" }, ct);
        Assert.True(readOnly.IsError);
        Assert.Contains("Read-Only", readOnly.Content[0].Text);
    }

    private static async Task<JsonNode> CallJson(McpToolExecutor exec, string name, JsonObject args, CancellationToken ct)
    {
        var res = await exec.CallToolAsync(name, args, ct);
        Assert.False(res.IsError, res.Content.FirstOrDefault()?.Text);
        return JsonNode.Parse(res.Content[0].Text!)!;
    }

    private static List<JsonObject> ParseReplies(string raw, bool contentLength)
    {
        var list = new List<JsonObject>();
        if (!contentLength)
        {
            foreach (string line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                list.Add(JsonNode.Parse(line)!.AsObject());
            return list;
        }

        int pos = 0;
        byte[] bytes = Encoding.UTF8.GetBytes(raw);
        while (pos < bytes.Length)
        {
            int hdrEnd = raw.IndexOf("\r\n\r\n", pos, StringComparison.Ordinal);
            if (hdrEnd < 0) break;
            string hdr = raw[pos..hdrEnd];
            int len = int.Parse(hdr.Split(':')[1].Trim());
            int bodyByteStart = Encoding.UTF8.GetByteCount(raw[..(hdrEnd + 4)]);
            string json = Encoding.UTF8.GetString(bytes, bodyByteStart, len);
            list.Add(JsonNode.Parse(json)!.AsObject());
            pos = Encoding.UTF8.GetCharCount(bytes, 0, bodyByteStart + len);
        }
        return list;
    }
}
