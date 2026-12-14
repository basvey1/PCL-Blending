// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO.Compression;
using fNbt;
using PCL;
using PCLLF.Wpf.Glass;
using SchematicKit;
using Controller = PCLCS.ResourcePageController<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using ResourceView = PCLCS.ResourcePageView<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;

namespace PCLLF.Native.Facade.Tests;

internal static class SchematicPreviewChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string root = Directory.CreateDirectory(Path.Combine(environment.Data, "schematic-preview")).FullName;
        string litematic = Save(root, "model.litematic", Litematic());
        string jarPath = WriteClientJar(root);
        using var lite = SchematicService.LoadAsync(litematic, jarPath).GetAwaiter().GetResult();
        Native.Check(lite.Metadata.Name == "Facade test" && lite.Metadata.TotalBlocks == 2 &&
            lite.Data.Error is null && lite.Data.Blocks.Count == 2 && lite.Data.Blocks.Min(block => block.X) == -1 &&
            lite.Data.Blocks.Min(block => block.Y) == 0,
            "A Litematica negative region or mixed metadata numeric types were lost.");
        SchematicBlockCount stone = lite.BlockCounts.Single();
        Native.Check(stone.Name == "Fixture stone" && stone.Count == 2 && stone.Icon.IsFrozen &&
            lite.Textures!.GetLegacyFaces("stone").All(face => face == "block/stone"),
            "The schematic preview failed to use the selected client JAR's texture and localization.");
        Color top = ColorOf(stone.Icon, 24, 12);
        Color left = ColorOf(stone.Icon, 12, 24);
        Color right = ColorOf(stone.Icon, 36, 24);
        Native.Check(ColorOf(stone.Icon, 0, 0).A == 0 && top.R == 255 && left.A == 255 && right.A == 255 &&
            top.R > left.R && left.R > right.R, "The statistics thumbnail lost its transparent corners or three shaded faces.");

        string schem = Save(root, "model.schem", Sponge());
        using var sponge = SchematicService.LoadAsync(schem, null).GetAwaiter().GetResult();
        Native.Check(sponge.Data.Error is null && sponge.Metadata.Version == 3 && sponge.Data.Blocks.Count == 1 &&
            sponge.Data.Blocks[0].Name == "minecraft:stone" && sponge.Data.Blocks[0].X == 1,
            "Sponge v3 palette ids and VarInt data did not produce the expected block.");

        string structure = Save(root, "model.nbt", Structure());
        using var vanilla = SchematicService.LoadAsync(structure, null).GetAwaiter().GetResult();
        Native.Check(vanilla.Data.Error is null && vanilla.Data.Blocks.Count == 1 && vanilla.Textures is not null,
            "A vanilla structure did not load its block and fallback atlas.");
        Native.Check(Directory.EnumerateFiles(root).Count() == 4, "Preview created a sidecar beside the original files.");

        CheckViewer(lite);
        CheckRotatedFaces(jarPath);
        CheckPartialBlocks(jarPath);
        CheckNativeEntry(environment, structure, lite);
        CheckLargeViewer(root, jarPath, sparse: false);
        CheckLargeViewer(root, jarPath, sparse: true);
        CheckWaterSurface(root, jarPath);
        CheckLargeSparseVolume(root, jarPath);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try {
            using var unused = SchematicService.LoadAsync(structure, null, canceled.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("A canceled preview admitted new work.");
        } catch (OperationCanceledException) { }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS schematic preview: formats, model assets, camera controls, rounded frost, and two-column block counts.");
    }

    private static string WriteClientJar(string root)
    {
        string path = Path.Combine(root, "fixture.jar");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteTexture(archive, "assets/minecraft/textures/block/stone.png", Colors.White, Colors.Red);
        WriteTexture(archive, "assets/minecraft/textures/block/grate.png", Colors.White, Colors.Transparent);
        WriteJson(archive, "assets/minecraft/blockstates/detail.json", """
            {"multipart":[
                {"when":{"north":"up|side"},"apply":{"model":"block/ramp"}},
                {"when":{"east":"!none|false"},"apply":{"model":"block/quarter","y":90,"uvlock":true}}
            ]}
            """);
        WriteJson(archive, "assets/minecraft/models/block/ramp.json", """
            {"textures":{"line":{"sprite":"block/stone","force_translucent":true}},
            "elements":[{"from":[0,9,0],"to":[16,9,16],
                "rotation":{"origin":[8,9,8],"angle":45,"axis":"x","rescale":true},
                "faces":{"up":{"texture":"#line"}}}]}
            """);
        WriteJson(archive, "assets/minecraft/models/block/quarter.json", """
            {"elements":[{"from":[0,0,0],"to":[8,8,8],"faces":{"up":{"texture":"block/stone"}}}]}
            """);
        WriteJson(archive, "assets/minecraft/models/block/diagonal.json", """
            {"elements":[{"from":[0,0,8],"to":[16,16,8],
                "rotation":{"origin":[8,8,8],"axis":"y","angle":45,"rescale":true},
                "faces":{"north":{"texture":"block/stone"}}}]}
            """);
        WriteJson(archive, "assets/minecraft/models/block/chain_link.json", """
            {"elements":[{"from":[1,2,3],"to":[5,6,7],
                "rotation":{"origin":[8,8,8],"x":180,"y":-90,"z":-180},
                "faces":{"north":{"texture":"block/stone"}}}]}
            """);
        WriteJson(archive, "assets/minecraft/blockstates/pillar.json", """
            {"variants":{
                "axis=x":{"model":"block/pillar","x":90,"y":90},
                "axis=z":{"model":"block/pillar","x":90},
                "axis=y":[{"model":"block/pillar"},{"model":"block/pillar","y":180}]
            }}
            """);
        WriteJson(archive, "assets/minecraft/models/block/pillar.json", """
            {"elements":[{"from":[0,0,0],"to":[16,16,16],"faces":{
                "up":{"texture":"block/stone","cullface":"up"},
                "down":{"texture":"block/stone","cullface":"down"},
                "north":{"texture":"block/stone","cullface":"north"},
                "south":{"texture":"block/stone","cullface":"south"},
                "east":{"texture":"block/stone","cullface":"east"},
                "west":{"texture":"block/stone","cullface":"west"}
            }}]}
            """);
        WriteJson(archive, "assets/minecraft/lang/en_us.json", """{"block.minecraft.stone":"Fixture stone"}""");
        return path;
    }

    private static void WriteTexture(ZipArchive archive, string path, Color color, Color? right = null)
    {
        byte[] pixels = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++) {
            Color pixel = i % 16 >= 8 && right is { } marker ? marker : color;
            pixels[i * 4] = pixel.B;
            pixels[i * 4 + 1] = pixel.G;
            pixels[i * 4 + 2] = pixel.R;
            pixels[i * 4 + 3] = pixel.A;
        }
        var texture = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        var image = new PngBitmapEncoder();
        image.Frames.Add(BitmapFrame.Create(texture));
        using var png = new MemoryStream();
        image.Save(png);
        png.Position = 0;
        using var stream = archive.CreateEntry(path).Open();
        png.CopyTo(stream);
    }

    private static void WriteJson(ZipArchive archive, string path, string json)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open());
        writer.Write(json);
    }

    private static void CheckNativeEntry(FixtureEnvironment environment, string structure, SchematicSession session)
    {
        using var scope = new FileTaskScope(environment);
        string game = Path.Combine(scope.Root, "game");
        scope.SelectMinecraft(game);
        string version = Directory.CreateDirectory(Path.Combine(game, "versions", "fixture")).FullName;
        File.WriteAllText(Path.Combine(version, "fixture.json"), """{"id":"fixture","type":"release","libraries":[]}""");
        var instance = new ModMinecraft.McInstance(version);
        FileTaskScope.CacheInstance(instance);
        string folder = Path.Combine(instance.PathIndie, "schematics");
        Native.Check(Native.Full(folder).StartsWith(Native.Full(game) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "The schematic fixture escaped its game directory.");
        Directory.CreateDirectory(folder);
        File.Copy(structure, Path.Combine(folder, "preview.nbt"));
        var main = FileTaskShell.Install();
        try {
            using var page = new GlassLocalResourcesPage(main, InstanceResourceKind.Schematics);
            page.Open(loadData: false);
            var controller = (Controller)Native.Get(page, "_controller")!;
            controller.Owner = instance;
            var view = (ResourceView)Native.Get(controller, "View")!;
            var entries = InstanceResourceStore.Scan(folder, folder, InstanceResourceKind.Schematics, default);
            controller.ShowResources(folder, folder, entries);
            var row = view.PanList.Children.OfType<GlassLocalResourceRow>().Single();
            ResourceSortChecks.CheckCompactLayout(page, view, view.PanList);
            Native.Call(typeof(GlassLocalResourceRow), "ShowActions", row);
            var tools = (StackPanel)Native.Get(row, "_tools")!;
            var button = tools.Children.OfType<Button>().Single(item => Equals(item.ToolTip, "3D 预览"));
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Native.Check(page.Content is GlassSchematicPreview && page.ActiveScroll is null, "The instance row did not mount a native preview in the content area.");
            CheckBlockList((GlassSchematicPreview)page.Content, session);
            Native.Check(page.CloseSchematicPreview() && page.Content is Grid && ReferenceEquals(page.ActiveScroll, page.Scroll) &&
                view.PanList.Children.Contains(row), "Closing the preview discarded the originating resource list.");
            CheckLayerBackdrop(instance, entries.Single());
            CheckModAssets(instance, folder);
            main.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics);
            Native.Check(main.PageCurrent.Page == FormMain.PageType.Other && main.PageCurrentSub == FormMain.PageSubType.OtherSchematics,
                "The More sidebar route did not admit the direct schematic manager.");
        } finally { FileTaskShell.CloseUnshownHosts(); }
    }

    private static void CheckModAssets(ModMinecraft.McInstance instance, string folder)
    {
        string mods = Directory.CreateDirectory(Path.Combine(instance.PathIndie, "mods")).FullName;
        using (var shapes = ZipFile.Open(Path.Combine(mods, "shapes.jar"), ZipArchiveMode.Create)) {
            WriteJson(shapes, "assets/shapes/models/block/frame.json", """
                {"textures":{"surface":"shapes:block/frame"},"elements":[{"from":[0,0,0],"to":[8,16,16],
                    "faces":{"north":{"texture":"#surface"},"south":{"texture":"#surface"}}}]}
                """);
            WriteTexture(shapes, "assets/shapes/textures/block/frame.png", Colors.Blue);
        }
        using (var machines = ZipFile.Open(Path.Combine(mods, "machines.jar"), ZipArchiveMode.Create)) {
            WriteJson(machines, "assets/machines/blockstates/frame.json", """{"variants":{"axis=y":{"model":"machines:block/frame"}}}""");
            WriteJson(machines, "assets/machines/models/block/frame.json", """
                {"parent":"shapes:block/frame","textures":{"surface":"machines:block/frame"}}
                """);
            WriteJson(machines, "assets/machines/models/block/runtime.json", """
                {"loader":"machines:dynamic","textures":{"particle":"shapes:block/frame"}}
                """);
            WriteJson(machines, "assets/machines/lang/en_us.json", """{"block.machines.frame":"Equipment frame"}""");
            WriteTexture(machines, "assets/machines/textures/block/frame.png", Colors.Red);
            WriteTexture(machines, "assets/machines/textures/block/plate.png", Colors.Green);
        }
        using (var disabled = ZipFile.Open(Path.Combine(mods, "example.jar.disabled"), ZipArchiveMode.Create))
            WriteTexture(disabled, "assets/machines/textures/block/hidden.png", Colors.Magenta);

        string[] blockNames = ["machines:frame", "shapes:frame", "machines:runtime", "machines:plate", "machines:hidden"];
        Save(folder, "mod-blocks.nbt", new NbtCompound("") {
            new NbtList("size", [new NbtInt(blockNames.Length), new NbtInt(1), new NbtInt(1)]),
            new NbtList("palette", blockNames.Select(name => new NbtCompound {
                new NbtString("Name", name), new NbtCompound("Properties") { new NbtString("axis", "y") }
            })),
            new NbtList("blocks", blockNames.Select((_, index) => new NbtCompound {
                new NbtInt("state", index), new NbtList("pos", [new NbtInt(index), new NbtInt(0), new NbtInt(0)])
            }))
        });
        var entry = InstanceResourceStore.Scan(folder, folder, InstanceResourceKind.Schematics, default).Single(file => file.Name == "mod-blocks.nbt");
        using var preview = LauncherSchematicApplication.PreviewAsync(instance, entry, default).GetAwaiter().GetResult();
        var atlas = preview.Textures!;
        var frame = atlas.Models.Get("machines:frame", "axis=y");
        Native.Check(frame is { IsFullCube: false } && frame.Quads.Count == 2 &&
            frame.Quads.All(face => face.Texture == "machines:block/frame"), "The instance did not load a mod blockstate and a cross-JAR model parent.");
        Native.Check(ColorOf(atlas.GetBlockIcon("machines:frame")) == Colors.Red &&
            ColorOf(atlas.GetBlockIcon("shapes:frame")) == Colors.Blue &&
            preview.BlockCounts.Any(block => block.Name == "Equipment frame"), "Mod texture names or localized names were resolved in the wrong namespace.");
        Native.Check(atlas.Models.Get("machines:runtime", "axis=y") is null &&
            ColorOf(atlas.GetBlockIcon("machines:runtime")) == Colors.Blue &&
            ColorOf(atlas.GetBlockIcon("machines:plate")) == Colors.Green &&
            ColorOf(atlas.GetBlockIcon("machines:hidden")) != Colors.Magenta, "Runtime or texture-only fallbacks failed, or a disabled mod was indexed.");
        var shaped = preview.BlockCounts.Single(block => block.BlockId == "machines:frame").Icon;
        int colored = 0;
        for (int y = 0; y < shaped.PixelHeight; y++)
        for (int x = 0; x < shaped.PixelWidth; x++)
            if (ColorOf(shaped, x, y).A != 0) colored++;
        Native.Check(colored is > 100 and < 1000, "A narrow model face was painted as a full cube in the statistics.");
    }

    private static Color ColorOf(BitmapSource image, int x = 16, int y = 16)
    {
        byte[] pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void CheckBlockList(GlassSchematicPreview preview, SchematicSession session)
    {
        SchematicBlockCount[] blocks = [
            session.BlockCounts[0],
            new("minecraft:stone", "Second fixture block", 1, session.Textures!),
            new("minecraft:stone", "Third fixture block", 1, session.Textures!)
        ];
        using var statistics = new SchematicSession(session.Data, session.Metadata, null, session.Info, blocks);
        Native.Call(typeof(GlassSchematicPreview), "AddBlockCounts", preview, statistics);
        ArrangePreview(840);
        var body = (Grid)Native.Get(preview, "_body")!;
        var side = (GlassSurface)body.Children[1];
        var commands = (StackPanel)Native.Get(preview, "_commands")!;
        var toggle = commands.Children.OfType<Button>().Single(button => Equals(button.Content, "方块统计"));
        Native.Check(side.Visibility == Visibility.Visible && toggle.Visibility == Visibility.Collapsed,
            "The statistics panel did not use the side column at wide sizes.");
        var dock = (DockPanel)side.Child;
        var list = dock.Children.OfType<ListBox>().Single();
        var size = new Size(185, 130);
        list.Measure(size);
        list.Arrange(new Rect(size));
        list.UpdateLayout();
        var image = FindImage(list);
        Native.Check(ReferenceEquals(image?.Source, session.BlockCounts[0].Icon), "The statistics row did not render its atlas icon.");

        foreach (bool enabled in new[] { true, false }) {
            preview.IsEnabled = enabled; // The details modal disables the preview behind it.
            list.UpdateLayout();
            var snapshot = new RenderTargetBitmap(185, 130, 96, 96, PixelFormats.Pbgra32);
            snapshot.Render(list);
            var pixel = new byte[4];
            snapshot.CopyPixels(new Int32Rect(90, 110, 1, 1), pixel, 4, 0);
            Native.Check(list.IsEnabled == enabled && pixel[3] == 0, "The statistics list painted a background over its glass surface.");
        }
        preview.IsEnabled = true;
        ArrangePreview(560);
        Native.Check(side.Visibility == Visibility.Collapsed && body.ColumnDefinitions[1].Width.Value == 0 &&
            toggle.Visibility == Visibility.Visible, "Narrow preview still reserved space for its side statistics.");
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var overlays = (Grid)Native.Get(preview, "_overlays")!;
        var flyout = overlays.Children.OfType<GlassSurface>().Single();
        var compact = ((DockPanel)flyout.Child).Children.OfType<ListBox>().Single();
        var pair = compact.Items[0];
        var last = compact.Items[1];
        Native.Check(flyout.Visibility == Visibility.Visible && compact.Items.Count == 2 &&
            compact.ItemTemplate.LoadContent() is Grid { ColumnDefinitions.Count: 2 } &&
            ReferenceEquals(Native.Property(pair.GetType(), "Second").GetValue(pair), blocks[1]) &&
            Native.Property(last.GetType(), "Second").GetValue(last) is null,
            "The compact statistics did not show two columns with the final unpaired block.");

        var stage = (Grid)Native.Get(preview, "_stage")!;
        Native.Check(stage.Clip is RectangleGeometry corners && corners.RadiusX > 0 &&
            !corners.FillContains(new Point(1, 1)) && corners.FillContains(new Point(stage.ActualWidth / 2, stage.ActualHeight / 2)),
            "The preview did not clip the scene to its rounded corners.");
        ArrangePreview(840);
        Native.Check(side.Visibility == Visibility.Visible && flyout.Visibility == Visibility.Collapsed,
            "Resizing a compact preview left the statistics overlay open.");

        void ArrangePreview(double width)
        {
            var viewport = new Size(width, 620);
            preview.Measure(viewport);
            preview.Arrange(new Rect(viewport));
            preview.UpdateLayout();
        }
    }

    private static Image? FindImage(DependencyObject item)
    {
        if (item is Image image) return image;
        for (int child = 0; child < VisualTreeHelper.GetChildrenCount(item); child++)
            if (FindImage(VisualTreeHelper.GetChild(item, child)) is { } found) return found;
        return null;
    }

    private static void CheckRotatedFaces(string jarPath)
    {
        using var atlas = TextureAtlas.Build(["pillar", "stone"], jarPath);
        foreach (string axis in new[] { "z", "x" }) {
            var model = atlas.Models.Get("pillar", "axis=" + axis)!;
            var cap = model.Quads[0];
            Native.Check(axis == "z" ? cap.Cull == "north" && Math.Abs(cap.P0.Z) < 1e-8 :
                cap.Cull == "east" && Math.Abs(cap.P0.X - 1) < 1e-8,
                "The pillar end and its cull direction must rotate together, X before Y.");
        }
        Native.Check(atlas.Models.Get("pillar", "axis=y") is { IsFullCube: true, UseFastPath: true },
            "Weighted alternatives were superimposed on a single cube.");

        var data = new SchematicData();
        for (int x = 0; x < 6; x++) {
            data.Blocks.Add(new(x, 0, 0, "stone"));
            data.Blocks.Add(new(x, 0, 1, "pillar", x % 2 == 0 ? "axis=x" : "axis=z"));
        }
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try {
            var viewer = new SchematicViewer3D(atlas, animate: false);
            Task ready = viewer.InitializeAsync(data);
            VisualAssetChecks.Pump(() => ready.IsCompleted, "build rotated pillars against a wall");
            ready.GetAwaiter().GetResult();
            var mesh = (MeshGeometry3D)Native.Get(viewer, "_fullMesh")!;
            var faces = mesh.Positions.Chunk(4).ToArray();
            Native.Check(faces.Length == 40 && faces.Count(face => face.All(p => Math.Abs(p.Z - 2) < 1e-8)) == 6 &&
                !faces.Any(face => face.All(p => Math.Abs(p.Z - 1) < 1e-8)),
                "The wall must hide only internal faces and leave all six pillar fronts visible.");
        } finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckPartialBlocks(string jarPath)
    {
        using var atlas = TextureAtlas.Build(["stone", "grate", "detail", "diagonal", "chain_link", "oak_stairs",
            "glass_pane", "oak_wall_sign", "oak_trapdoor", "stone_wall", "oak_door"], jarPath);
        var models = atlas.Models;
        Native.Check(models.Get("detail", "north=none,east=false") is null &&
            models.Get("detail", "north=side,east=none")?.Quads.Count == 1,
            "Multipart alternatives/negation selected the wrong pieces.");
        var pieces = models.Get("detail", "north=up,east=side")!.Quads;
        var ramp = pieces[0];
        Native.Check(pieces.Count == 2 && ramp.Texture == "block/stone" &&
            Math.Abs(ramp.P0.Y - 17d / 16) < 1e-6 && Math.Abs(ramp.P1.Y - 1d / 16) < 1e-6 &&
            Math.Abs(ramp.P0.Z) < 1e-6 && Math.Abs(ramp.P1.Z - 1) < 1e-6,
            "An ascending rail must span one full block and resolve object-valued sprites.");
        var quarter = pieces[1];
        Native.Check((quarter.Uv[0] - new Point(16, 0)).Length < 1e-6 &&
            (quarter.Uv[1] - new Point(8, 0)).Length < 1e-6, "The rotated partial face lost its locked UV crop.");
        var diagonal = models.Get("diagonal", null)!.Quads.Single();
        Native.Check(Math.Abs(diagonal.P0.X) < 1e-6 && Math.Abs(diagonal.P0.Z - 1) < 1e-6,
            "A crossed plant plane shrank or was mirrored.");
        var link = models.Get("chain_link", null)!.Quads.Single();
        Native.Check((link.P0 - new Point3D(13d / 16, 6d / 16, 1d / 16)).Length < 1e-6,
            "Multi-axis element rotation lost the hanging sign chain.");

        var data = new SchematicData();
        data.Blocks.AddRange([
            new(0, 0, 0, "stone"), new(0, 0, 1, "grate"),
            new(2, 0, 0, "oak_stairs", "facing=north,half=top,shape=outer_left"),
            new(4, 0, 0, "glass_pane", "north=false,south=false,east=true,west=false"),
            new(6, 0, 0, "oak_wall_sign", "facing=north"),
            new(8, 0, 0, "oak_trapdoor", "open=true,facing=east"),
            new(10, 0, 0, "stone_wall", "up=false,west=low,east=tall"),
            new(12, 0, 0, "oak_door", "facing=east,open=true,hinge=right"),
            new(14, 0, 0, "waxed_copper_chest", "facing=north,type=left"),
            new(16, 0, 0, "player_wall_head", "facing=east"),
            new(18, 0, 0, "red_wall_banner", "facing=south"),
            new(20, 0, 0, "decorated_pot"),
            new(22, 0, 0, "iron_chain", "axis=z")
        ]);
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try {
            var viewer = new SchematicViewer3D(atlas, animate: false);
            Task ready = viewer.InitializeAsync(data);
            VisualAssetChecks.Pump(() => ready.IsCompleted, "build partial blocks");
            ready.GetAwaiter().GetResult();
            var mesh = (MeshGeometry3D)Native.Get(viewer, "_fullMesh")!;
            var points = mesh.Positions;
            Native.Check(points.Chunk(4).Any(face => face.All(p => p.X <= 1 && p.Z == 1)),
                "A cutout texture hid the stone surface behind it.");
            Point3D[] At(int x) => points.Where(p => p.X >= x && p.X <= x + 1).ToArray();
            Native.Check(At(2).Any(p => p.Y == 0) && At(2).Where(p => p.Y == 0).All(p => p.X <= 2.5 && p.Z <= .5) &&
                At(4).Min(p => p.X) > 4.4 && At(4).Max(p => p.X) == 5 &&
                At(6).Min(p => p.Z) > .9 && At(8).Max(p => p.X) < 8.2 &&
                At(10).Where(p => p.X < 10.5).Max(p => p.Y) == .875 && At(10).Max(p => p.Y) == 1 &&
                At(12).Min(p => p.Z) > .8, "A fallback stair, pane, sign, trapdoor, wall or door ignored its state.");
            Native.Check(At(14).Max(p => p.X) == 15 && At(14).Max(p => p.Y) == .875 &&
                At(16).Max(p => p.X) == 16.5 && At(18).Max(p => p.Z) == .0625 &&
                At(20).Where(p => p.Y == 1).Min(p => p.X) > 20.25 &&
                At(22).Max(p => p.Z) == 1 && At(22).Max(p => p.Y) < .6,
                "An entity or horizontal chain became a solid cube or faced away from its support.");
        } finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckViewer(SchematicSession session)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try {
            var viewer = new SchematicViewer3D(session.Textures!, animate: false);
            Task ready = viewer.InitializeAsync(session.Data);
            VisualAssetChecks.Pump(() => ready.IsCompleted, "build the schematic mesh");
            ready.GetAwaiter().GetResult();
            var viewport = (Viewport3D)((Panel)viewer.Content).Children[0];
            var scene = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
            var rotatingModel = (Model3DGroup)scene.Children[^1];
            CheckOrbit(viewer, viewport, rotatingModel);
            var model = (GeometryModel3D)rotatingModel.Children[0];
            var original = (MeshGeometry3D)model.Geometry;
            Native.Check(original.IsFrozen && viewer.MinLayer == 0 && viewer.MaxLayer == 1, "The native viewport lost its mesh or layer bounds.");
            viewer.VisibleTopLayer = 0;
            VisualAssetChecks.Pump(() => !ReferenceEquals(model.Geometry, original), "rebuild one visible schematic layer");
            Native.Check(((MeshGeometry3D)model.Geometry).Positions.Count < original.Positions.Count, "Layer slicing did not update the viewport.");
        } finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckLargeViewer(string root, string jarPath, bool sparse)
    {
        string path = sparse ? Save(root, "sparse.schem", LargeSponge()) : Save(root, "solid.litematic", LargeLitematic());
        var load = Stopwatch.StartNew();
        using var session = SchematicService.LoadAsync(path, jarPath).GetAwaiter().GetResult();
        load.Stop();
        int expectedBlocks = sparse ? 1_000_001 : 1_000_000;
        Native.Check(session.Data.Error is null && session.Data.Blocks.Count == expectedBlocks &&
            session.BlockCounts.Sum(count => count.Count) == expectedBlocks && session.Textures is not null,
            "Million-block file did not produce its full statistics and texture atlas.");
        if (!sparse) Native.Check(session.Data.Blocks[21].Name == "minecraft:granite" &&
            session.BlockCounts.Single(count => count.BlockId == "minecraft:granite").Count == 1,
            "The packed palette value that crosses a 64-bit boundary was corrupted.");

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        Window? window = null;
        try {
            var viewer = new SchematicViewer3D(session.Textures!, animate: true);
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var build = Stopwatch.StartNew();
            Task ready = viewer.InitializeAsync(session.Data);
            VisualAssetChecks.Pump(() => ready.IsCompleted, "build a million-block schematic", timeout: 20_000);
            ready.GetAwaiter().GetResult();
            build.Stop();
            allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            if (sparse) {
                window = new Window {
                    Content = viewer, Width = 700, Height = 370, Left = -30000, Top = -30000,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false
                };
                window.Show();
                window.UpdateLayout();
                session.ReleaseBlockPositions();
                var frame = ((Grid)viewer.Content).Children.OfType<Image>().Single();
                double settledScale = Math.Min(VisualTreeHelper.GetDpi(viewer).DpiScaleX,
                    Math.Min(1400 / viewer.ActualWidth, 1000 / viewer.ActualHeight));
                int settledWidth = (int)(viewer.ActualWidth * settledScale);
                BitmapSource WaitForFrame(BitmapSource? old)
                {
                    VisualAssetChecks.Pump(() => !(bool)Native.Get(viewer, "_renderingFrame")! &&
                        frame.Source is BitmapSource bitmap && bitmap.PixelWidth == settledWidth &&
                        !ReferenceEquals(bitmap, old), "complete the visible voxel frame", timeout: 20_000);
                    return (BitmapSource)frame.Source;
                }
                var far = WaitForFrame(null);
                // Exercise the moving camera before the settled frame can replace its first update.
                var yaw = (AxisAngleRotation3D)Native.Get(viewer, "_yaw")!;
                for (int tick = 0; tick < 3; tick++) {
                    var prior = frame.Source;
                    yaw.Angle += 3;
                    Native.Call(typeof(SchematicViewer3D), "UpdateCamera", viewer);
                    VisualAssetChecks.Pump(() => frame.Source != prior, "present a rotation frame");
                    Native.Check(((BitmapSource)frame.Source).PixelWidth >= Math.Round(settledWidth * .70),
                        "Camera motion stretched a thumbnail across the viewport.");
                }
                for (int i = 0; i < 10; i++)
                    viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent });
                var near = WaitForFrame(far);
                viewer.VisibleTopLayer = viewer.MinLayer - 1;
                var empty = WaitForFrame(near);
                var cleared = new int[empty.PixelWidth * empty.PixelHeight];
                empty.CopyPixels(cleared, empty.PixelWidth * 4, 0);
                Native.Check(cleared.All(pixel => pixel == 0), "A sliced-away block was visible in the viewport.");
                viewer.VisibleTopLayer = null;
                viewer.ResetView();
                var restored = WaitForFrame(empty);
                var farPixels = new int[far.PixelWidth * far.PixelHeight];
                var after = new int[farPixels.Length];
                far.CopyPixels(farPixels, far.PixelWidth * 4, 0);
                restored.CopyPixels(after, restored.PixelWidth * 4, 0);
                Native.Check(farPixels.Count(pixel => pixel != 0) > 1000 && farPixels.SequenceEqual(after),
                    "Resetting the camera or restoring all layers lost visible blocks.");
                Console.WriteLine($"PASS complete viewport, {expectedBlocks:N0} blocks, index {build.ElapsedMilliseconds} ms");
                return;
            }
            var viewport = (Viewport3D)((Panel)viewer.Content).Children[0];
            var rootModel = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
            var scene = (Model3DGroup)rootModel.Children[^1];
            var model = (GeometryModel3D)scene.Children[0];
            var original = (MeshGeometry3D)model.Geometry;
            int quads = original.TriangleIndices.Count / 6;
            Native.Check(viewer.IsLargePreview && original.IsFrozen && quads > 0 && quads <= 65_536 &&
                quads == 60_000 && original.Bounds.X == -50,
                "The mesh lost the exact solid surface or omitted the detached sparse blocks.");
            Native.Check(!viewport.IsHitTestVisible && !((DispatcherTimer)Native.Get(viewer, "_spinTimer")!).IsEnabled &&
                !(bool)Native.Get(viewer, "_introRunning")!, "The large model enabled picking or idle animation.");
            session.ReleaseBlockPositions();
            Native.Check(session.Data.Blocks.Capacity == 0 && session.BlockCounts.Sum(count => count.Count) == expectedBlocks,
                "The preview still retained its raw block positions or lost the statistics.");
            CheckOrbit(viewer, viewport, scene);
            window = new Window {
                Content = viewer, Width = 700, Height = 370, Left = -30000, Top = -30000,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            var rendered = new RenderTargetBitmap(700, 370, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(viewer);
            const int sampleSize = 80;
            var pixels = new byte[sampleSize * sampleSize * 4];
            rendered.CopyPixels(new Int32Rect(310, 145, sampleSize, sampleSize), pixels, sampleSize * 4, 0);
            Native.Check(Enumerable.Range(0, sampleSize * sampleSize).Any(i => pixels[i * 4 + 3] != 0),
                "The large mesh generated geometry but did not draw in the WPF viewport.");
            var dragSurface = (Panel)viewer.Content;
            var centerHit = window.InputHitTest(dragSurface.TranslatePoint(new Point(dragSurface.ActualWidth / 2, dragSurface.ActualHeight / 2), window));
            var cornerHit = window.InputHitTest(dragSurface.TranslatePoint(new Point(2, 2), window));
            Native.Check(ReferenceEquals(centerHit, dragSurface) && ReferenceEquals(cornerHit, dragSurface),
                $"Input surface missed the model or empty space ({centerHit?.GetType().Name}, {cornerHit?.GetType().Name}).");
            var camera = (PerspectiveCamera)viewport.Camera;
            double distance = camera.Position.Z;
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent });
            Native.Check(camera.Position.Z < distance && ReferenceEquals(model.Geometry, original),
                "Zoom did not move the camera while keeping the large mesh.");

            var slice = Stopwatch.StartNew();
            viewer.VisibleTopLayer = viewer.MinLayer + 75;
            viewer.VisibleTopLayer = viewer.MinLayer + 24;
            VisualAssetChecks.Pump(() => !ReferenceEquals(model.Geometry, original), "slice a million-block schematic");
            slice.Stop();
            var layer = (MeshGeometry3D)model.Geometry;
            Native.Check(layer.IsFrozen && layer.Positions.Count > 0 && layer.Bounds.Y + layer.Bounds.SizeY == viewer.MinLayer + 25,
                "The sliced mesh did not cover the latest requested layer or crossed its height.");
            viewer.VisibleTopLayer = null;
            Native.Check(ReferenceEquals(model.Geometry, original), "Restoring all layers rebuilt the full mesh.");
            Console.WriteLine($"PASS {(sparse ? "sparse" : "solid")} {expectedBlocks:N0} blocks, {quads:N0} quads, " +
                $"file {load.ElapsedMilliseconds} ms, mesh {build.ElapsedMilliseconds} ms / {allocated / 1048576d:F1} MiB allocated, layer {slice.ElapsedMilliseconds} ms.");
        } finally {
            window?.Close();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

    }

    private static void CheckWaterSurface(string root, string jarPath)
    {
        const int side = 384;
        var ids = new byte[side * side];
        Array.Fill(ids, (byte)1);
        for (int z = 180; z < 204; z++) Array.Clear(ids, z * side + 180, 24);
        string path = Save(root, "water.schem", new NbtCompound("") {
            new NbtInt("Version", 3), new NbtShort("Width", side), new NbtShort("Height", 1), new NbtShort("Length", side),
            new NbtCompound("Blocks") {
                new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:water", 1) },
                new NbtByteArray("Data", ids)
            }
        });
        using var session = SchematicService.LoadAsync(path, jarPath).GetAwaiter().GetResult();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try {
            var viewer = new SchematicViewer3D(session.Textures!, false);
            var ready = viewer.InitializeAsync(session.Data);
            VisualAssetChecks.Pump(() => ready.IsCompleted, "index a large water sheet");
            ready.GetAwaiter().GetResult();
            session.ReleaseBlockPositions();
            var scene = Native.Get(viewer, "_voxelScene")!;
            var trace = scene.GetType().GetMethod("Trace", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            foreach (double eyeHeight in new[] { 2d, 700d }) {
                for (int z = 0; z < side; z += 5)
                for (int x = 0; x < side; x += 5) {
                    int pixel = (int)trace.Invoke(scene, [new Point3D(x + .5, eyeHeight, z + .5),
                        new Vector3D(0, -1, 0), 1, .01d, .01d])!;
                    bool hole = x is >= 180 and < 204 && z is >= 180 and < 204;
                    Native.Check(hole ? pixel == 0 : (uint)pixel >> 24 is > 0 and < 255,
                        "A real water block disappeared or the renderer filled the opening.");
                }
            }
            Console.WriteLine("PASS water coverage at near and far distances, including the empty opening.");
        } finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckLargeSparseVolume(string root, string jarPath)
    {
        const int width = 320, height = 128, length = 800, bits = 9;
        const int volume = width * height * length;
        var words = new long[(volume * bits + 63) / 64];
        SetState(0, 1);
        SetState(7, 256);
        SetState(volume - 1, 1);
        var palette = new NbtList("BlockStatePalette", NbtTagType.Compound);
        for (int i = 0; i <= 256; i++)
            palette.Add(new NbtCompound { new NbtString("Name", i == 1 ? "minecraft:stone" : i == 256 ? "minecraft:granite" : "minecraft:air") });
        string path = Save(root, "sparse-volume.litematic", new NbtCompound("") {
            new NbtInt("Version", 6),
            new NbtCompound("Regions") {
                new NbtCompound("Sparse") {
                    new NbtCompound("Position") { new NbtInt("x", -200), new NbtInt("y", -15), new NbtInt("z", -200) },
                    new NbtCompound("Size") { new NbtInt("x", width), new NbtInt("y", height), new NbtInt("z", length) },
                    palette, new NbtLongArray("BlockStates", words)
                }
            }
        });
        using var session = SchematicService.LoadAsync(path, jarPath).GetAwaiter().GetResult();
        Native.Check(session.Data.Error is null && session.Textures is not null &&
            session.Data.Blocks.SequenceEqual([
                new SchematicBlock(-200, -15, -200, "minecraft:stone"),
                new SchematicBlock(-193, -15, -200, "minecraft:granite"),
                new SchematicBlock(119, 112, 599, "minecraft:stone")
            ]) && session.BlockCounts.Sum(count => count.Count) == 3,
            "The large sparse Litematic lost a block after an air run, crossed palette word, or rejected its empty volume.");
        Console.WriteLine($"PASS sparse Litematic decoding: {volume:N0} source slots and {words.Length * 8 / 1048576d:F1} MiB packed states.");

        void SetState(int index, int state)
        {
            int bitIndex = index * bits;
            int word = bitIndex >> 6;
            int shift = bitIndex & 63;
            words[word] |= (long)state << shift;
            if (shift + bits > 64) words[word + 1] |= (long)state >> (64 - shift);
        }
    }

    private static void CheckLayerBackdrop(ModMinecraft.McInstance instance, InstanceResourceEntry entry)
    {
        using var preview = new GlassSchematicPreview(instance, entry, () => { });
        if (!GlassMaterial.AllowsTransparency(preview)) return;
        var window = new Window { Content = preview, Width = 850, Height = 640, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var sceneOverlays = (List<(Grid Host, Border Tint, GlassSceneFrost Frost)>)Native.Get(preview, "_sceneOverlays")!;
            VisualAssetChecks.Pump(() => sceneOverlays.Count == 3 && sceneOverlays.All(overlay => overlay.Frost.IsVisible),
                "attach the live backdrop to the hint, commands and layer bar");
            var frost = sceneOverlays[^1].Frost;
            var scene = (Grid)Native.Get(preview, "_scene")!;
            Native.Check(sceneOverlays.All(overlay => ReferenceEquals(((VisualBrush)Native.Get(overlay.Frost, "_body")!).Visual, scene)),
                "The preview controls sampled a surface outside the model scene.");
            var sample = new Border { Background = Brushes.Red };
            scene.Children.Add(sample);
            Color red = ReadBackdrop();
            sample.Background = Brushes.Blue;
            Color blue = ReadBackdrop();
            Native.Check(red.R > red.B + 100 && blue.B > blue.R + 100, "The layer bar did not track changes in its backdrop.");
            scene.Children.Remove(sample);
            window.Width = 560;
            window.UpdateLayout();
            var commands = (StackPanel)Native.Get(preview, "_commands")!;
            var toggle = commands.Children.OfType<Button>().Single(command => Equals(command.Content, "方块统计"));
            Native.Check(toggle.IsVisible, "The statistics control did not appear in compact mode.");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var motion = (PCLLF.Wpf.Motion.SpringMotion)Native.Get(preview, "_statisticsMotion")!;
            Native.Check(motion.Target == 1 && (!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation || motion.IsRunning),
                "The statistics flyout skipped its entrance.");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            VisualAssetChecks.Pump(() => motion.Target == 0 && !motion.IsRunning, "reverse and close the statistics flyout");

            Color ReadBackdrop()
            {
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(frost.ActualWidth), (int)Math.Ceiling(frost.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                bitmap.Render(frost);
                return ColorOf(bitmap, bitmap.PixelWidth / 2, bitmap.PixelHeight / 2);
            }
        } finally
        {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckOrbit(SchematicViewer3D viewer, Viewport3D viewport, Model3DGroup model)
    {
        var size = new Size(700, 370);
        viewer.Measure(size);
        viewer.Arrange(new Rect(size));
        var camera = (PerspectiveCamera)viewport.Camera;
        var yaw = (AxisAngleRotation3D)Native.Get(viewer, "_yaw")!;
        var pitch = (AxisAngleRotation3D)Native.Get(viewer, "_pitch")!;
        yaw.Angle = 66;
        Native.Call(typeof(SchematicViewer3D), "UpdateCamera", viewer);
        double initialDistance = camera.Position.Z;

        // Reproduce a vertical drag after the model has already been turned sideways.
        pitch.Angle = -62;
        Native.Call(typeof(SchematicViewer3D), "UpdateCamera", viewer);
        Vector3D up = model.Transform.Transform(new Vector3D(0, 1, 0));
        Native.Check(Math.Abs(up.X) < 0.000001, "Vertical dragging rolled the model after horizontal rotation.");
        Native.Check(Math.Abs(camera.Position.Z - initialDistance) < 0.000001, "Vertical dragging changed the zoom distance.");
        var pan = (TranslateTransform3D)Native.Get(viewer, "_panTransform")!;
        Point3D modelCenter = model.Transform.Inverse.Transform(new Point3D());
        Native.Call(typeof(SchematicViewer3D), "PanByPixels", viewer, new Vector(52, 24));
        Point3D moved = model.Transform.Transform(modelCenter);
        Native.Check(moved.X > 0 && moved.Y < 0 && Math.Abs(moved.Z) < 0.000001 && yaw.Angle == 66 && pitch.Angle == -62,
            "Pointer panning did not follow the screen axes independently of rotation.");
        Point3D target = model.Transform.Inverse.Transform(new Point3D());
        yaw.Angle += 42;
        pitch.Angle += 15;
        Native.Check((model.Transform.Transform(target) - new Point3D()).Length < .000001 &&
            (target - modelCenter).Length > .000001, "Orbiting after a pan did not use the newly centered point.");
        viewer.ResetView();
        Native.Check(pan.OffsetX == 0 && pan.OffsetY == 0 && pan.OffsetZ == 0 && yaw.Angle == -35 && pitch.Angle == 18,
            "Resetting the view did not restore the default camera.");
    }

    private static string Save(string directory, string name, NbtCompound data)
    {
        string path = Path.Combine(directory, name);
        new NbtFile(data).SaveToFile(path, NbtCompression.GZip);
        return path;
    }

    private static NbtCompound Litematic() => new("") {
        new NbtInt("Version", 6),
        new NbtCompound("Metadata") { new NbtString("Name", "Facade test"), new NbtLong("TotalBlocks", 2), new NbtInt("RegionCount", 1) },
        new NbtCompound("Regions") {
            new NbtCompound("Test") {
                new NbtCompound("Position") { new NbtInt("x", -1), new NbtInt("y", 1), new NbtInt("z", 0) },
                new NbtCompound("Size") { new NbtInt("x", 1), new NbtInt("y", -2), new NbtInt("z", 1) },
                new NbtList("BlockStatePalette", [Stone()]), new NbtLongArray("BlockStates", [0L])
            }
        }
    };

    private static NbtCompound Sponge() => new("") {
        new NbtCompound("Schematic") {
            new NbtInt("Version", 3), new NbtShort("Width", 2), new NbtShort("Height", 1), new NbtShort("Length", 1),
            new NbtCompound("Blocks") {
                new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 130) },
                new NbtByteArray("Data", [0, 130, 1])
            }
        }
    };

    private static NbtCompound LargeLitematic()
    {
        var states = new long[100 * 100 * 100 * 3 / 64];
        states[1] = 2; // palette index 4 at bit 63
        return new NbtCompound("") {
            new NbtInt("Version", 6),
            new NbtCompound("Regions") {
                new NbtCompound("Solid") {
                    new NbtCompound("Position") { new NbtInt("x", -50), new NbtInt("y", -20), new NbtInt("z", -30) },
                    new NbtCompound("Size") { new NbtInt("x", 100), new NbtInt("y", 100), new NbtInt("z", 100) },
                    new NbtList("BlockStatePalette", [Stone(), State("air"), State("dirt"), State("andesite"), State("granite")]),
                    new NbtLongArray("BlockStates", states)
                }
            }
        };

        static NbtCompound State(string name) => new() { new NbtString("Name", "minecraft:" + name) };
    }

    private static NbtCompound LargeSponge()
    {
        const short width = 233, height = 100, length = 100;
        var blocks = new byte[width * height * length];
        for (int y = 0; y < height; y++)
        for (int z = 0; z < length; z++)
        for (int x = (y + z) % 2; x < 200; x += 2)
            blocks[(y * length + z) * width + x] = 1;
        for (int i = 0; i < 10; i += 2) blocks[i] = 0;
        Array.Fill(blocks, (byte)1, blocks.Length - 9, 4);
        blocks[^2] = blocks[^1] = 1;
        return new NbtCompound("") {
            new NbtInt("Version", 3), new NbtShort("Width", width), new NbtShort("Height", height), new NbtShort("Length", length),
            new NbtCompound("Blocks") {
                new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1) },
                new NbtByteArray("Data", blocks)
            }
        };
    }

    private static NbtCompound Structure() => new("") {
        new NbtList("size", [new NbtInt(1), new NbtInt(1), new NbtInt(1)]),
        new NbtList("palette", [Stone()]),
        new NbtList("blocks", [new NbtCompound { new NbtInt("state", 0),
            new NbtList("pos", [new NbtInt(0), new NbtInt(0), new NbtInt(0)]) }])
    };

    private static NbtCompound Stone() => new() { new NbtString("Name", "minecraft:stone") };
}
