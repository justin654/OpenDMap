using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>
/// Verifies Conquer 3D NPC &amp; Monster (.c3 + npc.json + 3DSimpleObj.ini + armor.ini + monster.json) library discovery,
/// 3D thumbnail &amp; map rendering, 8-way facing rotation, .odmap persistence, MySQL cq_npc/cq_generator SQL export,
/// zero .DMap file pollution, and MCP placement.
/// </summary>
public sealed class NpcAndMonsterTests
{
    private static byte[] MakeActorC3(float width = 28f, float height = 56f)
    {
        var phy = new ByteWriter();
        WriteSizedString(phy, "v_body");
        phy.U32(0);
        phy.U32(4); // 4 opaque verts
        phy.U32(0);

        // Standing 3D character quad rising to Z = -height
        (float X, float Y, float Z, float U, float V)[] verts =
        [
            (-width * 0.5f, 0f, -height, 0f, 0f),
            (width * 0.5f, 0f, -height, 1f, 0f),
            (width * 0.5f, 0f, 0f, 1f, 1f),
            (-width * 0.5f, 0f, 0f, 0f, 1f),
        ];
        foreach (var (x, y, z, u, v) in verts)
        {
            phy.F32(x); phy.F32(y); phy.F32(z);
            phy.F32(u); phy.F32(v);
            phy.U32(0xFFFFFFFF);
            phy.U32(0); phy.U32(0);
            phy.F32(1f); phy.F32(0f);
        }

        phy.U32(2);
        phy.U32(0);
        foreach (ushort idx in (ReadOnlySpan<ushort>)[0, 1, 2, 0, 2, 3])
            phy.U16(idx);
        WriteSizedString(phy, "c3/texture/npc.tga");
        for (int i = 0; i < 6; i++)
            phy.F32(0f);
        WriteMatrix(phy, Matrix4x4.Identity);
        phy.U32(1); phy.U32(0); phy.U32(0); phy.U32(0);
        byte[] phyBytes = phy.ToArray();

        var c3 = new ByteWriter();
        c3.Bytes("MAXFILE C3 00001"u8);
        c3.Bytes("PHY4"u8);
        c3.U32((uint)phyBytes.Length);
        c3.Bytes(phyBytes);
        return c3.ToArray();
    }

    private static byte[] MakeStandbyMotionC3(float bobZ = -10f)
    {
        var moti = new ByteWriter();
        moti.U32(1); // 1 bone
        moti.U32(2); // 2 frames
        moti.Bytes("KKEY"u8);
        moti.U32(2);
        moti.U32(0);
        WriteMatrix(moti, Matrix4x4.Identity);
        moti.U32(1);
        WriteMatrix(moti, Matrix4x4.CreateTranslation(0f, 0f, bobZ));
        moti.U32(0);
        byte[] motiBytes = moti.ToArray();

        var c3 = new ByteWriter();
        c3.Bytes("MAXFILE C3 00001"u8);
        c3.Bytes("MOTI"u8);
        c3.U32((uint)motiBytes.Length);
        c3.Bytes(motiBytes);
        return c3.ToArray();
    }

    private static void WriteSizedString(ByteWriter w, string text)
    {
        byte[] raw = Encoding.ASCII.GetBytes(text);
        w.U32((uint)raw.Length);
        w.Bytes(raw);
    }

    private static void WriteMatrix(ByteWriter w, Matrix4x4 m)
    {
        foreach (float v in (ReadOnlySpan<float>)
            [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44])
            w.F32(v);
    }

    private static void WriteNpcAndMonsterAssets(TinyClient client)
    {
        client.Write("c3/mesh/9990010.c3", MakeActorC3(28f, 60f));
        client.Write("c3/npc/999001100.c3", MakeStandbyMotionC3(-12f));
        client.Write("c3/texture/9990211.tga", TinyClient.Tga(32, 32, 0xFFE8A030));

        client.Write("c3/monster/201/100.c3", MakeActorC3(22f, 36f));
        client.Write("c3/texture/201000000.tga", TinyClient.Tga(32, 32, 0xFF40D870));

        client.Write("ini/3DObj.ini",
            "9990010=c3/mesh/9990010.c3\r\n201000000=c3/monster/201/100.c3\r\n"u8.ToArray());
        client.Write("ini/3DTexture.ini",
            "9990211=c3/texture/9990211.tga\r\n201000000=c3/texture/201000000.tga\r\n"u8.ToArray());
        client.Write("ini/3DMotion.ini",
            "999001100=c3/npc/999001100.c3\r\n201000100=c3/monster/201/100.c3\r\n"u8.ToArray());
        client.Write("ini/3DSimpleObj.ini",
            "[ObjIDType211]\r\nPartAmount=1\r\nPart0=9990010\r\nTexture0=9990211\r\n"u8.ToArray());
        client.Write("ini/npc.json",
            """[{"type":1,"name":"Storekeeper","simple_object":211,"standby_motion":999001100}]"""u8.ToArray());
        client.Write("ini/armor.ini",
            "[201000000]\r\nPart=1\r\nMesh0=201000000\r\nTexture0=201000000\r\n"u8.ToArray());
        client.Write("ini/monster.json",
            """[{"type":1,"name":"Pheasant","zoomPercent":80,"level":1}]"""u8.ToArray());
    }

    [Fact]
    public async Task Npc_and_monster_3d_library_renders_thumbnails_rotates_facing_keeps_dmap_clean_and_exports_sql()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        WriteNpcAndMonsterAssets(tiny);
        using var client = tiny.Open();

        // 1. Library gathers both 3D NPCs and Monsters (+200 classic Pheasant correlation)
        var lib = await Task.Run(() => Library.Gather(client, null, ct), ct);
        var storekeeper = Assert.Single(lib.Find("Storekeeper", LibraryKind.Npc));
        var pheasant = Assert.Single(lib.Find("Pheasant", LibraryKind.Monster));

        // 2. Thumbnails render actual 3D .c3 character/monster meshes
        using var thumbs = new Thumbnails(client);
        var npcThumb = await thumbs.Get(storekeeper, ct, 96);
        var monThumb = await thumbs.Get(pheasant, ct, 96);
        Assert.NotNull(npcThumb);
        Assert.NotNull(monThumb);
        Assert.Contains(npcThumb!.Pixels.Chunk(4), px => px[3] > 0 && px[2] > 150);
        Assert.Contains(monThumb!.Pixels.Chunk(4), px => px[3] > 0 && px[1] > 150);

        // 3. Place NPC & Monster via PlaceTool -> Rotate 90° (Ctrl+R) updates 8-way facing -> zero .DMap pollution!
        var dmap = client.ReadMap("map/map/plain.7z")!;
        int origObjCount = dmap.Objects.Length;
        var editor = new MapEditor(MapState.From(dmap));
        var placeTool = new PlaceTool(editor) { Thing = storekeeper.Example };
        var (px, py) = editor.State.Places.CellMiddle(6, 6);
        placeTool.Down(new(px, py, false, false, false, false));
        placeTool.Up(new(px, py, false, false, false, false));

        Assert.Single(editor.State.Spawns);
        Assert.Equal("Storekeeper", editor.State.Spawns[0].Name);
        Assert.Equal(1, editor.State.Spawns[0].DirectionOrRest);

        // Rotate90 advances 8-way facing clockwise by 2 (90 degrees: 1 -> 3)
        var rotated = TransformEdits.Rotate90(editor.State, editor.Selection, client, clockwise: true, ct);
        Assert.Equal(1, rotated.TransformedCount);
        Assert.Empty(rotated.Files); // zero .dds sprite baking required!
        editor.Apply("Rotate 90°", _ => rotated.State);
        Assert.Equal(3, editor.State.Spawns[0].DirectionOrRest);

        // Client .DMap file output stays 100% clean (NPCs are server spawns, never written into DMapFile.Objects!)
        var exportedDMap = editor.State.ToFile();
        Assert.Equal(origObjCount, exportedDMap.Objects.Length);

        // MySQL cq_npc export encodes exact lookface = type * 10 + facing (1 * 10 + 3 = 13)
        string sql = ServerExporter.ToSql(editor.State.Spawns, 1002, "plain");
        Assert.Contains("INSERT INTO `cq_npc`", sql);
        Assert.Contains("'Storekeeper', 2, 13, 1002, 6, 6", sql);

        // 4. Headless MCP search_library + place_objects + render_preview renders 3D NPCs & Monsters cleanly
        var settings = new Settings { McpAllowEdits = true, McpAllowExports = false };
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var exec = new McpToolExecutor(target);

        await exec.CallToolAsync("open_map", new JsonObject { ["mapNameOrId"] = "plain" }, ct);
        var placeRes = await exec.CallToolAsync("place_objects", new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["kind"] = "Npc", ["name"] = "Storekeeper", ["label"] = "Twin Warehouseman", ["x"] = 8, ["y"] = 8, ["facing"] = 2 },
                new JsonObject { ["kind"] = "Monster", ["name"] = "Pheasant", ["x"] = 10, ["y"] = 8, ["width"] = 4, ["height"] = 4 }),
        }, ct);
        Assert.False(placeRes.IsError, placeRes.Content.FirstOrDefault()?.Text);

        var preview = await exec.CallToolAsync("render_preview", new JsonObject
        {
            ["centerX"] = 8,
            ["centerY"] = 8,
            ["zoom"] = 1.25,
            ["width"] = 480,
            ["height"] = 360,
            ["hideMarkers"] = true,
        }, ct);
        Assert.False(preview.IsError);
        using var bmp = SKBitmap.Decode(Convert.FromBase64String(preview.Content[1].Data!));
        Assert.Equal((480, 360), (bmp.Width, bmp.Height));
    }

    [Fact]
    public async Task Dbc_binary_tables_effect_npcs_npcx_equipment_and_out_of_range_bone0_render_cleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);

        // Build a mesh where Bone0 is out-of-range (99) while Bone1 (0) is valid, exercising SkinAndRotate bounds safety
        var phy = new ByteWriter();
        WriteSizedString(phy, "v_statue");
        phy.U32(0);
        phy.U32(4);
        phy.U32(0);
        (float X, float Y, float Z, float U, float V)[] verts =
        [
            (-16f, 0f, -52f, 0f, 0f),
            (16f, 0f, -52f, 1f, 0f),
            (16f, 0f, 0f, 1f, 1f),
            (-16f, 0f, 0f, 0f, 1f),
        ];
        foreach (var (x, y, z, u, v) in verts)
        {
            phy.F32(x); phy.F32(y); phy.F32(z);
            phy.F32(u); phy.F32(v);
            phy.U32(0xFFFFFFFF);
            phy.U32(99); phy.U32(0); // Bone0 out of range, Bone1 valid!
            phy.F32(0.5f); phy.F32(0.5f);
        }
        phy.U32(2);
        phy.U32(0);
        foreach (ushort idx in (ReadOnlySpan<ushort>)[0, 1, 2, 0, 2, 3])
            phy.U16(idx);
        WriteSizedString(phy, "");
        for (int i = 0; i < 6; i++)
            phy.F32(0f);
        WriteMatrix(phy, Matrix4x4.Identity);
        // Append extra trailing non-standard bytes to ensure C3File.TryMesh keeps the valid geometry
        phy.U32(2);
        phy.U32(9999);
        byte[] phyBytes = phy.ToArray();

        var c3 = new ByteWriter();
        c3.Bytes("MAXFILE C3 00001"u8);
        c3.Bytes("PHY4"u8);
        c3.U32((uint)phyBytes.Length);
        c3.Bytes(phyBytes);
        tiny.Write("c3/npc/784/1.c3", c3.ToArray());
        tiny.Write("c3/effect/portal.c3", MakeActorC3(30f, 48f));
        tiny.Write("c3/0004/body.c3", MakeActorC3(24f, 58f));
        tiny.Write("c3/0004/helm.c3", MakeActorC3(14f, 16f));
        tiny.Write("c3/0004/stand.c3", MakeStandbyMotionC3(-4f));
        tiny.Write("c3/texture/snow.tga", TinyClient.Tga(32, 32, 0xFF60C8FF));
        tiny.Write("c3/texture/portal.tga", TinyClient.Tga(32, 32, 0xFFD050FF));
        tiny.Write("c3/texture/gold.tga", TinyClient.Tga(32, 32, 0xFFFFC840));

        // 1. Write RSDB 8-byte (3DObj.dbc & 3DTexture.dbc) and RSDB 12-byte 64-bit ID (3DMotion.dbc)
        tiny.Write("ini/3DObj.dbc", MakeRsdb32([
            (9997840u, "c3/npc/784/1.c3"),
            (77001u, "c3/effect/portal.c3"),
            (4131260u, "c3/0004/body.c3"),
            (4111260u, "c3/0004/helm.c3"),
        ]));
        tiny.Write("ini/3DTexture.dbc", MakeRsdb32([
            (9997840u, "c3/texture/snow.dds"), // .dds in table -> auto-falls back to .tga on disk!
            (77001u, "c3/texture/portal.tga"),
            (4153300u, "c3/texture/gold.tga"),
        ]));
        tiny.Write("ini/3DMotion.dbc", MakeRsdb64([
            (4000000100UL, "c3/0004/stand.c3"),
        ]));

        // 2. Write SIMO (3DSimpleObj.dbc) for SimpleObjID 784
        var simo = new ByteWriter();
        simo.Bytes("SIMO"u8);
        simo.U32(1);
        simo.U32(784);
        simo.U32(1);
        simo.U32(9997840);
        simo.U32(9997840);
        tiny.Write("ini/3DSimpleObj.dbc", simo.ToArray());

        // 3. Write MESH (armor.dbc & armet.dbc) for NpcX [5000] WarriorGod (Look=500, Armet=111300)
        tiny.Write("ini/armor.dbc", MakeMeshDbc([(500_000_000u, 4131260u, 4153300u)]));
        tiny.Write("ini/armet.dbc", MakeMeshDbc([(500_111_300u, 4111260u, 4153300u)]));

        // 4. Write 3DEffect.ini + npc.ini (with DBC NPC, Effect-driven 9970 NPC, invisible 9970 trigger dummy, and missing-C3 dummy) + NpcX.ini
        tiny.Write("ini/3DEffect.ini",
            "[carrdoor]\r\nAmount=1\r\nEffectId0=77001\r\nTextureId0=77001\r\nASB0=5\r\nADB0=6\r\n"u8.ToArray());
        tiny.Write("ini/npc.ini", Encoding.ASCII.GetBytes(
            "[NpcType151]\r\nName=ChristmasTree\r\nSimpleObjID=784\r\nEffect=none\r\n" +
            "[NpcType760]\r\nName=TeleportAura\r\nSimpleObjID=9970\r\nEffect=carrdoor\r\n" +
            "[NpcType825]\r\nName=InvisibleTrigger\r\nSimpleObjID=9970\r\nEffect=none\r\n" +
            "[NpcType999]\r\nName=MissingAssetNpc\r\nSimpleObjID=4040\r\nEffect=none\r\n"));
        tiny.Write("ini/NpcX.ini",
            "[5000]\r\nName=WarriorGod\r\nScale=120\r\nLook=500\r\nArmet=111300\r\nArmor=0\r\nEffect=none\r\n"u8.ToArray());

        using var client = tiny.Open();
        var lib = await Task.Run(() => Library.Gather(client, null, ct), ct);
        var npcs = lib.Find("", LibraryKind.Npc);

        // InvisibleTrigger and MissingAssetNpc are filtered out of visual browser; Look=500 statue body is NOT mislisted as a Monster
        Assert.Equal(3, npcs.Count);
        Assert.Empty(lib.Find("", LibraryKind.Monster));

        using var thumbs = new Thumbnails(client);
        foreach (var item in npcs)
        {
            var thumb = await thumbs.Get(item, ct, 96);
            Assert.NotNull(thumb);
            Assert.Contains(thumb!.Pixels.Chunk(4), px => px[3] > 32);
        }
    }

    [Fact]
    public async Task Shap_smot_ribbon_effects_ptcl_empty_frames_and_v7878_npc_folder_convention_render_previews()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);

        // 1. Build a SHAP + static SMOT weapon-slash ribbon effect (.c3)
        var shap = new ByteWriter();
        WriteSizedString(shap, "Line01");
        shap.U32(1); // 1 blade line
        shap.U32(2); // 2 points
        shap.F32(0f); shap.F32(8f); shap.F32(0f);
        shap.F32(0f); shap.F32(56f); shap.F32(0f);
        WriteSizedString(shap, "c3/effect/flash.tga");
        shap.U32(7); // 7 trail segments
        byte[] shapBytes = shap.ToArray();

        var smot = new ByteWriter();
        smot.U32(4);
        for (int f = 0; f < 4; f++)
            WriteMatrix(smot, Matrix4x4.Identity);
        byte[] smotBytes = smot.ToArray();

        var ribbonC3 = new ByteWriter();
        ribbonC3.Bytes("MAXFILE C3 00001"u8);
        ribbonC3.Bytes("SHAP"u8);
        ribbonC3.U32((uint)shapBytes.Length);
        ribbonC3.Bytes(shapBytes);
        ribbonC3.Bytes("SMOT"u8);
        ribbonC3.U32((uint)smotBytes.Length);
        ribbonC3.Bytes(smotBytes);
        tiny.Write("c3/effect/flash/410010.c3", ribbonC3.ToArray());
        tiny.Write("c3/effect/flash.tga", TinyClient.Tga(32, 32, 0xFF40E0FF));

        // 2. Build a PTCL particle effect where frame 0 has count == 0 (no 64-byte matrix) and frame 1 has count == 1 (+ 64-byte matrix)
        var ptcl = new ByteWriter();
        WriteSizedString(ptcl, "PCloud01");
        WriteSizedString(ptcl, "c3/effect/spark.tga");
        ptcl.U32(1); // texRows
        ptcl.U32(5); // maxParticles
        ptcl.U32(2); // 2 frames
        ptcl.U32(0); // frame 0: 0 particles, NO matrix!
        ptcl.U32(1); // frame 1: 1 particle + 64-byte matrix
        ptcl.F32(0f); ptcl.F32(0f); ptcl.F32(-16f); // pos
        ptcl.U32(0); // age
        ptcl.F32(24f); // size
        WriteMatrix(ptcl, Matrix4x4.Identity);
        byte[] ptclBytes = ptcl.ToArray();

        var ptclC3 = new ByteWriter();
        ptclC3.Bytes("MAXFILE C3 00001"u8);
        ptclC3.Bytes("PTCL"u8);
        ptclC3.U32((uint)ptclBytes.Length);
        ptclC3.Bytes(ptclBytes);
        tiny.Write("c3/effect/heal/1.c3", ptclC3.ToArray());
        tiny.Write("c3/effect/spark.tga", TinyClient.Tga(32, 32, 0xFF60FF90));

        tiny.Write("ini/3DEffectObj.ini",
            "4101=c3/effect/flash/410010.c3\r\n5101=c3/effect/heal/1.c3\r\n"u8.ToArray());
        tiny.Write("ini/3DEffect.ini", Encoding.ASCII.GetBytes(
            "[Flash4104]\r\nAmount=1\r\nEffectId0=4101\r\nTextureId0=-1\r\nASB0=5\r\nADB0=6\r\n" +
            "[HealBurst]\r\nAmount=1\r\nEffectId0=5101\r\nTextureId0=-1\r\nASB0=5\r\nADB0=6\r\n"));

        // 3. v7878 c3/npc/{SimpleObjID:D3}/1.c3 + 1.dds/.tga + 100.c3 folder convention (without 3DObj entry)
        tiny.Write("c3/npc/001/1.c3", MakeActorC3(26f, 58f));
        tiny.Write("c3/npc/001/1.tga", TinyClient.Tga(32, 32, 0xFFFF9040));
        tiny.Write("c3/npc/001/100.c3", MakeStandbyMotionC3(-6f));
        tiny.Write("ini/npc.ini", "[NpcType1]\r\nName=Storekeeper\r\nSimpleObjID=1\r\nEffect=none\r\n"u8.ToArray());

        using var client = tiny.Open();
        var lib = await Task.Run(() => Library.Gather(client, null, ct), ct);
        var flash = Assert.Single(lib.Find("Flash4104", LibraryKind.Effect));
        var heal = Assert.Single(lib.Find("HealBurst", LibraryKind.Effect));
        var storekeeper = Assert.Single(lib.Find("Storekeeper", LibraryKind.Npc));

        using var thumbs = new Thumbnails(client);
        Assert.NotNull(await thumbs.GetEffectPreview(flash, ct, 96));
        Assert.NotNull(await thumbs.GetEffectPreview(heal, ct, 96));
        Assert.NotNull(await thumbs.Get(storekeeper, ct, 96));
    }

    [Fact]
    public async Task Conquer_7000_c3_wdb_bdmg_and_ptc3_effects_and_npcs_render_previews()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);

        // Build a PTC3 v3 particle emitter (.c3)
        var ptc3 = new ByteWriter();
        WriteSizedString(ptc3, "3___PCloud001");
        WriteSizedString(ptc3, "c3/effect/snow.tga");
        ptc3.U32(1); // texRows
        for (int i = 0; i < 50; i++)
            ptc3.U8(0); // 50-byte PTC3 emitter header
        ptc3.U32(4); // maxParticles
        ptc3.U32(2); // 2 frames
        ptc3.U32(0); // frame 0: empty
        ptc3.U32(1); // frame 1: 1 particle + ushort id + pos + age + size + 64-byte matrix
        ptc3.U16(0); // slot id
        ptc3.F32(0f); ptc3.F32(0f); ptc3.F32(-12f);
        ptc3.F32(0f);
        ptc3.F32(28f);
        WriteMatrix(ptc3, Matrix4x4.Identity);
        byte[] ptc3Bytes = ptc3.ToArray();

        var c3 = new ByteWriter();
        c3.Bytes("MAXFILE C3 00001"u8);
        c3.Bytes("PTC3"u8);
        c3.U32((uint)ptc3Bytes.Length);
        c3.Bytes(ptc3Bytes);
        tiny.Write("c3/effect/snow/1.c3", c3.ToArray());
        tiny.Write("c3/effect/snow.tga", TinyClient.Tga(32, 32, 0xFF80E8FF));

        tiny.Write("c3/npc/001/1.c3", MakeActorC3(24f, 56f));
        tiny.Write("c3/npc/001/1.tga", TinyClient.Tga(32, 32, 0xFFFFB040));

        // Build a synthetic ini/c3.wdb (BDMG) containing RSDB(3DObj), RSDB(3DEffectObj), RSDC(3DTexture), EFFE(3DEffect), and SIMO(3DSimpleObj)
        byte[] rsdbObj = MakeRsdb32([(9990010u, "c3/npc/001/1.c3")]);
        byte[] rsdbEff = MakeRsdb32([(88001u, "c3/effect/snow/1.c3")]);
        byte[] rsdcTex = MakeRsdb64([(88001UL, "c3/effect/snow.dds"), (9990010UL, "c3/npc/001/1.dds")]);
        rsdcTex[3] = (byte)'C'; // "RSDC"

        var effe = new ByteWriter();
        effe.Bytes("EFFE"u8);
        effe.U32(1);
        byte[] namePad = new byte[32];
        Encoding.ASCII.GetBytes("snow-blowout").CopyTo(namePad, 0);
        effe.Bytes(namePad);
        effe.U16(1); // partCount = 1
        effe.U32(0); // delay
        effe.U32(1); // loopTime
        effe.U32(33); // frameInterval
        effe.U32(0); // loopInterval
        effe.F32(0f); effe.F32(0f); effe.F32(0f); // offset
        effe.U32(0x00010100);
        effe.U32(88001u); // shapeId
        effe.U32(88001u); // texId
        effe.F32(1f); // scale
        effe.U8(5); effe.U8(6); effe.U16(0);

        var simo = new ByteWriter();
        simo.Bytes("SIMO"u8);
        simo.U32(1);
        simo.U32(1);
        simo.U32(1);
        simo.U32(9990010u);
        simo.U32(9990010u);

        var payload = new ByteWriter();
        payload.Bytes(rsdbObj);
        payload.Bytes(rsdbEff);
        payload.Bytes(rsdcTex);
        payload.Bytes(effe.ToArray());
        payload.Bytes(simo.ToArray());
        byte[] body = payload.ToArray();

        var wdb = new ByteWriter();
        wdb.Bytes("BDMG"u8);
        wdb.U32((uint)(16 + body.Length));
        wdb.U32((uint)(16 + body.Length));
        wdb.U32(5);
        wdb.Bytes(body);
        tiny.Write("ini/c3.wdb", wdb.ToArray());
        tiny.Write("ini/npc.ini", "[NpcType1]\r\nName=Storekeeper\r\nSimpleObjID=1\r\nEffect=none\r\n"u8.ToArray());

        using var client = tiny.Open();
        var lib = await Task.Run(() => Library.Gather(client, null, ct), ct);
        var snow = Assert.Single(lib.Find("snow-blowout", LibraryKind.Effect));
        var storekeeper = Assert.Single(lib.Find("Storekeeper", LibraryKind.Npc));

        using var thumbs = new Thumbnails(client);
        Assert.NotNull(await thumbs.GetEffectPreview(snow, ct, 96));
        Assert.NotNull(await thumbs.Get(storekeeper, ct, 96));
    }

    private static byte[] MakeRsdb32((uint Id, string Path)[] entries)
    {
        var table = new ByteWriter();
        var strings = new ByteWriter();
        uint strBase = (uint)(8 + entries.Length * 8), written = 0;
        table.Bytes("RSDB"u8);
        table.U32((uint)entries.Length);
        foreach (var (id, path) in entries)
        {
            byte[] raw = Encoding.ASCII.GetBytes(path);
            table.U32(id);
            table.U32(strBase + written);
            strings.Bytes(raw);
            strings.U8(0);
            written += (uint)raw.Length + 1;
        }
        table.Bytes(strings.ToArray());
        return table.ToArray();
    }

    private static byte[] MakeRsdb64((ulong Id, string Path)[] entries)
    {
        var table = new ByteWriter();
        var strings = new ByteWriter();
        uint strBase = (uint)(8 + entries.Length * 12), written = 0;
        table.Bytes("RSDB"u8);
        table.U32((uint)entries.Length);
        foreach (var (id, path) in entries)
        {
            byte[] raw = Encoding.ASCII.GetBytes(path);
            table.U32((uint)(id & 0xFFFFFFFFUL));
            table.U32((uint)(id >> 32));
            table.U32(strBase + written);
            strings.Bytes(raw);
            strings.U8(0);
            written += (uint)raw.Length + 1;
        }
        table.Bytes(strings.ToArray());
        return table.ToArray();
    }

    private static byte[] MakeMeshDbc((uint Id, uint Mesh, uint Tex)[] entries)
    {
        var w = new ByteWriter();
        w.Bytes("MESH"u8);
        w.U32((uint)entries.Length);
        foreach (var (id, mesh, tex) in entries)
        {
            w.U32(id);
            w.U32(1);
            w.U32(mesh);
            w.U32(tex);
            w.U32(0);
            w.U8(0);
            w.U8(5);
            w.U8(6);
            w.U8(0);
        }
        return w.ToArray();
    }
}
