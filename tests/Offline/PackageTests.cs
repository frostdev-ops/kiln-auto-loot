// SPDX-License-Identifier: MIT
// 0.2.31 ships as a .kiln package built on Kiln 0.2.0-dev.32.24 (mod API 0.2.48): the SDK and TestKit come from that
// release's public feed, the manifest names the floor, nothing in the code reaches into the mod's own folder (a .kiln has
// none), and KilnPack's two files are what GitHub and Nexus get: kiln-auto-loot-<version>.kiln, and the release zip
// kiln-auto-loot-<version>.zip holding only it (the name the update check looks for in a GitHub release).
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KilnAutoLoot.Offline;

public sealed class PackageTests
{
    private const string Sdk = "0.2.0-dev.32.24";
    private const string Api = "0.2.48";
    private const string Feed = "https://frostdev.io/kiln/downloads/0.2.0-dev.32.24/sdk/feed/index.json";

    private static string Root
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(dir, "KilnAutoLoot.csproj"))) dir = Path.GetDirectoryName(dir)!;
            return dir;
        }
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts.Prepend(Root).ToArray()));

    [Fact]
    public void It_builds_on_Kiln_32_24_s_public_SDK_feed_and_needs_that_Kiln()
    {
        Assert.Contains(Feed, Read("nuget.config"));
        var project = Read("KilnAutoLoot.csproj");
        Assert.StartsWith($"<Project Sdk=\"Kiln.Sdk/{Sdk}\">", project);
        Assert.Contains($"<KilnDependency Include=\"kiln\" Version=\"&gt;={Sdk}\" />", project);
        Assert.Equal(1, project.Split("<KilnDependency Include=\"kiln\"").Length - 1);
        Assert.Contains($"<PackageReference Include=\"Kiln.TestKit\" Version=\"{Sdk}\" />", Read("tests", "Offline", "KilnAutoLoot.Offline.csproj"));
        foreach (var lab in new[] { "LabLoot", "LabSmash", "LabTest" })
            Assert.StartsWith($"<Project Sdk=\"Kiln.Sdk/{Sdk}\">", Read("tests", lab, lab + ".csproj"));
    }

    // the manifests of the very build these tests run (its KilnAutoLoot.dll is the one loaded here): bin/ may still hold older
    // builds' manifests (another configuration, the probe, a release before 0.2.31), which say nothing of this one
    private static List<string> BuiltManifests()
    {
        var loaded = File.ReadAllBytes(typeof(AutoLootMod).Assembly.Location);
        return Directory.EnumerateFiles(Path.Combine(Root, "bin"), "kiln.mod.json", SearchOption.AllDirectories)
            .Where(path => File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "KilnAutoLoot.dll")) &&
                           File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "KilnAutoLoot.dll")).AsSpan().SequenceEqual(loaded))
            .ToList();
    }

    [Fact]
    public void The_built_manifest_states_the_floor_and_the_release_zip_s_name()
    {
        var manifests = BuiltManifests();
        Assert.NotEmpty(manifests);   // this project's reference builds the mod
        foreach (var path in manifests) CheckManifest(File.ReadAllText(path), probe: path.Contains("probe", StringComparison.Ordinal));
    }

    // Kiln draws the windows of a mod made for mod API 0.2.35 or later (ModApiBuiltFor: kilnBuild.api, else the floor of
    // apiVersion) in the game look: 21 units per em at the game's UI scale, a frame instead of ImGui's title bar. Rebuilding
    // 0.2.30 on 32.24 (API 0.2.48) made the F8 window about twice its size without a line of the mod changing (0.2.31).
    // UiWindowOptions.ClassicLook keeps a window as it was. Every window, screen and panel the mod creates has to take its
    // options from SettingsWindow.WindowOptions(), which SettingsWindowOptionsTests checks, or be listed here as reviewed
    // (its file, and the start of its statement) once someone has looked at it in the new look.
    private static readonly Version NewLookFrom = new(0, 2, 35);
    private static readonly (string File, string StatementStart)[] ReviewedForTheNewLook = [];

    // Ui.AddMenuSection: a page in Kiln's menu, drawn in the look around it for a mod made for 0.2.35 or later (it has no ClassicLook)
    private static readonly Regex Creator = new(@"\bUi\.(Window|Screen)\(|\.AddPanel\(|\.AddConfigPage\(|\.AddMenuSection\(");

    // the window's own options (SettingsWindow.WindowOptions(), or WindowOptions() inside the class), not new UiWindowOptions()
    private static readonly Regex OwnOptions = new(@"(?<![\w.])WindowOptions\(\)|\bSettingsWindow\.WindowOptions\(\)");

    private static bool AsksForTheClassicLook(string statement) =>
        OwnOptions.IsMatch(statement) || statement.Contains("ClassicLook = true", StringComparison.Ordinal);

    private static Version BuiltForApi(string manifest)
    {
        using var doc = JsonDocument.Parse(manifest);
        var m = doc.RootElement;
        var api = m.TryGetProperty("kilnBuild", out var build) && build.TryGetProperty("api", out var built) ? built.GetString() : null;
        api ??= m.GetProperty("apiVersion").GetString();
        return Version.Parse(Regex.Match(api!, @"^\d+\.\d+\.\d+").Value);
    }

    private static List<(string File, string Statement)> Creations() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file =>
            {
                var text = File.ReadAllText(file);
                return Creator.Matches(text).Select(hit => (File: Path.GetRelativePath(Root, file).Replace('\\', '/'),
                    Statement: Regex.Replace(text[hit.Index..text.IndexOf(';', hit.Index)], @"\s+", " ")));
            })
            .ToList();

    [Fact]
    public void Every_window_asks_for_the_classic_look_or_is_reviewed_when_the_build_gets_the_new_look()
    {
        var creations = Creations();
        Assert.Contains(creations, c => c.File == "src/Client/SettingsWindow.cs");   // the scan finds the F8 window
        var manifests = BuiltManifests();
        Assert.NotEmpty(manifests);
        foreach (var path in manifests)
        {
            var api = BuiltForApi(File.ReadAllText(path));
            if (api < NewLookFrom) continue;   // below the line Kiln draws a mod's windows in the classic look anyway
            foreach (var (file, statement) in creations)
                Assert.True(AsksForTheClassicLook(statement) ||
                            ReviewedForTheNewLook.Any(r => r.File == file && statement.StartsWith(r.StatementStart, StringComparison.Ordinal)),
                    $"{file}: built for mod API {api}, this needs UiWindowOptions.ClassicLook (SettingsWindow.WindowOptions()) or a review here: {statement}");
        }
    }

    [Theory]
    [InlineData("Ui.Window(title, Draw, WindowOptions())", true)]
    [InlineData("Ui.Window(title, Draw, SettingsWindow.WindowOptions())", true)]
    [InlineData("Ui.Window(title, Draw, new UiWindowOptions { StartOpen = false, ClassicLook = true })", true)]
    [InlineData("Ui.Window(title, Draw, new UiWindowOptions())", false)]
    [InlineData("Ui.Screen(title, Draw, new UiScreenOptions())", false)]
    [InlineData("Ui.Window(title, Draw, new UiWindowOptions { ClassicLook = false })", false)]
    [InlineData("Ui.Window(title, Draw)", false)]
    public void The_guard_takes_only_the_window_s_own_options_or_ClassicLook_as_asking_for_the_classic_look(string statement, bool asks) =>
        Assert.Equal(asks, AsksForTheClassicLook(statement));

    [Fact]
    public void The_guard_reads_the_manifest_s_API_from_kilnBuild_first_and_apiVersion_otherwise()
    {
        Assert.Equal(new Version(0, 2, 48), BuiltForApi("""{"apiVersion":"0.2.32","kilnBuild":{"api":"0.2.48"}}"""));
        Assert.Equal(new Version(0, 2, 32), BuiltForApi("""{"apiVersion":"0.2.32"}"""));
        Assert.Equal(new Version(0, 2, 48), BuiltForApi("""{"apiVersion":"0.2.48-dev.1"}"""));
    }

    [Fact]
    public void The_code_never_reaches_into_the_mod_s_own_folder()
    {
        // A .kiln has no folder on disk: shipped files are read through Context.Files, state goes to Kiln's config folder
        // and Context.DataDirectory. Auto Loot reads none of its own files; these are the ways code finds a mod's folder.
        var folder = new Regex(@"Info\.Directory|\.Location\b|AppContext\.BaseDirectory|CurrentDirectory|GetExecutingAssembly|CodeBase");
        var hits = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => folder.IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(Root, x.f)}:{x.i + 1}: {x.line.Trim()}");
        Assert.Empty(hits);
    }

    [Fact]
    public void The_packed_kiln_holds_the_mod_and_the_release_zip_holds_only_the_kiln()
    {
        var version = AutoLootMod.Version;
        var package = Path.Combine(Root, "dist", $"kiln-auto-loot-{version}.kiln");
        var release = Path.Combine(Root, "dist", $"kiln-auto-loot-{version}.zip");
        Assert.SkipUnless(File.Exists(package) && File.Exists(release),
            "pack first: dotnet build -c Release -t:KilnPack -p:KilnPackageOutputPath=dist/");

        using (var zip = ZipFile.OpenRead(package))
        {
            var names = zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(new[]
            {
                "KilnAutoLoot.dll", "KilnAutoLoot.pdb", "LICENSE", "assets/assets.json", "assets/impact/smash_one.bin",
                "impact/smash_one.kimp", "kiln.gametypes.json", "kiln.mod.json", "kiln.programs.json", "mod-icon.png",
            }, names);
            string Text(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }
            byte[] Bytes(string name) { using var s = zip.GetEntry(name)!.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }

            var manifest = Text("kiln.mod.json");
            CheckManifest(manifest, probe: false);
            using (var doc = JsonDocument.Parse(manifest))
            {
                Assert.Equal(version, doc.RootElement.GetProperty("version").GetString());
                Assert.Equal("KilnAutoLoot.dll", doc.RootElement.GetProperty("entryAssembly").GetString());
            }
            Assert.Equal(File.ReadAllBytes(Path.Combine(Root, "mod-icon.png")), Bytes("mod-icon.png"));
            Assert.Equal(File.ReadAllBytes(Path.Combine(Root, "assets", "impact", "smash_one.bin")), Bytes("assets/impact/smash_one.bin"));
            Assert.Equal(Read("assets", "assets.json").ReplaceLineEndings("\n"), Text("assets/assets.json").ReplaceLineEndings("\n"));
            using (var assets = JsonDocument.Parse(Text("assets/assets.json")))
                foreach (var entry in assets.RootElement.GetProperty("entries").EnumerateArray())
                    Assert.Contains("assets/" + entry.GetProperty("file").GetString(), names);   // the smash program
            using (var programs = JsonDocument.Parse(Text("kiln.programs.json")))
                Assert.True(programs.RootElement.GetProperty("programs").TryGetProperty(KilnAutoLoot.Server.PullHold.ProgramKey, out _));
        }

        // GitHub's release asset and the Nexus file: one entry at the zip's root, the same bytes as the .kiln
        using (var zip = ZipFile.OpenRead(release))
        {
            var entry = Assert.Single(zip.Entries);
            Assert.Equal(Path.GetFileName(package), entry.FullName);
            using var s = entry.Open();
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(package)), SHA256.HashData(s));
        }
    }

    private static void CheckManifest(string json, bool probe)
    {
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement;
        Assert.Equal("kiln-auto-loot", m.GetProperty("id").GetString());
        Assert.Equal(Api, m.GetProperty("apiVersion").GetString());
        Assert.Equal($">={Sdk}", m.GetProperty("dependencies").GetProperty("kiln").GetString());
        Assert.StartsWith(Sdk + "+", m.GetProperty("kilnBuild").GetProperty("version").GetString());
        var updates = m.GetProperty("updates");
        Assert.Equal("github", updates.GetProperty("provider").GetString());
        Assert.Equal("frostdev-ops/kiln-auto-loot", updates.GetProperty("repository").GetString());
        // KilnPack names its release zip <id>-<version>.zip: the asset a GitHub release of this version carries
        var asset = updates.GetProperty("asset").GetString()!;
        Assert.Equal("kiln-auto-loot-{version}.zip", asset);
        if (!probe)
            Assert.Equal($"kiln-auto-loot-{AutoLootMod.Version}.zip", asset.Replace("{version}", m.GetProperty("version").GetString()));
    }
}
