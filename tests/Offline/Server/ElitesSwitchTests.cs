// SPDX-License-Identifier: MIT
// 0.2.26 (HadToRegister): elites get their own switch. "Bosses" keeps bosses and mini bosses, "Elites" covers elite
// enemies (an armoured scavenger elite with everyday loot), so a player can keep boss loot for himself and still have
// elites emptied, or the other way round. A template flagged both boss and elite is a boss. Elites starts from the
// player's Bosses value wherever settings were written before it: the config files, profiles.json, and the settings an
// older game sends or an older server answers.
using System.Text.Json;
using System.Text.Json.Nodes;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class ElitesSwitchTests
{
    private static FakeEntity Corpse(LoopRig rig, Guid template, double x)
    {
        var e = rig.Game.Add(template, x, LoopRig.OfferInv);
        e.Offer = new Offer(true, false, 5);
        return e;
    }

    private static bool Opened(LoopRig rig, FakeEntity corpse) => rig.Game.Interacts.Any(i => i.Host == corpse.Id);

    // ---------------------------------------------------------------- the split in the loop

    [Theory]
    [InlineData(false, true)]    // HadToRegister's setup: boss loot by hand, elites emptied
    [InlineData(true, false)]    // the reverse
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Bosses_and_elites_are_emptied_by_their_own_switch(bool bosses, bool elites)
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.Bosses = bosses; s.Elites = elites; });
        var boss = Corpse(rig, LoopRig.BossCorpse, 3);
        var elite = Corpse(rig, LoopRig.EliteCorpse, 5);
        var plain = Corpse(rig, LoopRig.Corpse, 7);
        rig.ScanFor(2000);
        Assert.Equal(bosses, Opened(rig, boss));
        Assert.Equal(elites, Opened(rig, elite));
        Assert.True(Opened(rig, plain));   // an ordinary corpse follows neither
    }

    [Fact]
    public void A_template_flagged_boss_and_elite_counts_as_a_boss()
    {
        Assert.Equal(DropSource.Boss, LootRules.CorpseKind(TemplateFlags.Boss | TemplateFlags.Elite));
        Assert.Equal(DropSource.Boss, LootRules.CorpseKind(TemplateFlags.Boss));
        Assert.Equal(DropSource.Elite, LootRules.CorpseKind(TemplateFlags.Elite | TemplateFlags.Drop));
        Assert.Equal(DropSource.Enemy, LootRules.CorpseKind(TemplateFlags.None));

        var bossesOff = new LoopRig(s => { s.OpenDelay = 0; s.Bosses = false; s.Elites = true; });
        var kept = Corpse(bossesOff, LoopRig.EliteBossCorpse, 3);
        bossesOff.ScanFor(2000);
        Assert.False(Opened(bossesOff, kept));

        var elitesOff = new LoopRig(s => { s.OpenDelay = 0; s.Bosses = true; s.Elites = false; });
        var taken = Corpse(elitesOff, LoopRig.EliteBossCorpse, 3);
        elitesOff.ScanFor(2000);
        Assert.True(Opened(elitesOff, taken));
    }

    [Fact]
    public void Corpses_off_leaves_bosses_and_elites_too()
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.Corpses = false; s.Bosses = s.Elites = true; });
        var boss = Corpse(rig, LoopRig.BossCorpse, 3);
        var elite = Corpse(rig, LoopRig.EliteCorpse, 5);
        rig.ScanFor(2000);
        Assert.False(Opened(rig, boss));
        Assert.False(Opened(rig, elite));
    }

    // ---------------------------------------------------------------- defaults

    [Fact]
    public void Elites_is_on_by_default_everywhere_bosses_is()
    {
        Assert.True(new PersonalSettings().Elites);
        Assert.True(new PersonalSettings().Bosses);
        Assert.True(new ServerSettings().Defaults.Elites);
        Assert.Contains("\"elites\":true", SettingsJson.Write(new PersonalSettings()));
        // the server's clamp leaves it as the player chose
        Assert.False(SettingsRules.Clamp(new PersonalSettings { Elites = false }, new ServerLimits()).Elites);
        Assert.True(SettingsRules.Clamp(new PersonalSettings { Bosses = false }, new ServerLimits()).Elites);
        // the built-in profiles treat elites as they treated them before: with bosses
        foreach (var id in BuiltInProfiles.Ids)
        {
            var s = BuiltInProfiles.Settings(id);
            Assert.True(s.Elites == s.Bosses, id);
        }
        Assert.True(BuiltInProfiles.Settings(BuiltInProfiles.Plunder).Elites);
        Assert.True(BuiltInProfiles.Settings(BuiltInProfiles.Treasure).Elites);
    }

    [Fact]
    public void The_window_shows_elites_right_under_bosses_with_texts()
    {
        var containers = SettingCatalog.Pages.Single(p => p.Key == "containers").Settings.Select(s => s.Key).ToList();
        Assert.Equal(containers.IndexOf("bosses") + 1, containers.IndexOf("elites"));
        Assert.Equal("Bosses and mini bosses", Texts.Label("bosses", false));
        Assert.Equal("Elite enemies", Texts.Label("elites", false));
        Assert.Equal("Bosse und Minibosse", Texts.Label("bosses", true));
        Assert.Equal("Elitegegner", Texts.Label("elites", true));
        Assert.Equal("containers", Texts.SectionOf("elites"));
        // "Loot corpses only" leaves both editable: they still decide for corpses
        Assert.DoesNotContain("elites", SettingCatalog.CorpsesOnlyDecides);
        Assert.False(SettingCatalog.RestsWhileCorpsesOnly("elites", new PersonalSettings { CorpsesOnly = true }));
    }

    // ---------------------------------------------------------------- settings written before 0.2.26

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_settings_object_starts_elites_from_bosses(bool bosses)
    {
        var o = JsonNode.Parse($$"""{"bosses": {{(bosses ? "true" : "false")}}, "radius": 9}""")!.AsObject();
        Assert.Equal([("elites", bosses)], SettingsMigration.Missing(o));
        SettingsMigration.Apply(o);
        var s = o.Deserialize<PersonalSettings>(SettingsRules.JsonOptions)!;
        Assert.Equal((bosses, bosses), (s.Bosses, s.Elites));
        // written with elites: kept as it is, also when it differs from bosses
        var mine = JsonNode.Parse("""{"bosses": false, "elites": true}""")!.AsObject();
        Assert.Empty(SettingsMigration.Missing(mine));
        Assert.Empty(SettingsMigration.Missing(JsonNode.Parse("""{"Bosses": false, "Elites": true}""")!.AsObject()));
    }

    [Fact]
    public void The_settings_files_carry_bosses_over_to_elites()
    {
        var client = """
            {
              // Bosses, mini bosses and elites count as corpses too.
              "bosses": false,
              "crops": true, "cropsInBase": true, "plants": true, "critters": true,
            }
            """;
        Assert.Equal([("elites", false)], SettingsMigration.FromFile(client, null));
        var server = """
            {
              "enabled": true,
              /* the defaults for players without the mod */
              "defaults": { "bosses": false, "cropsInBase": true, "critters": true }
            }
            """;
        Assert.Equal([("defaults.elites", false)], SettingsMigration.FromFile(server, "defaults"));
        Assert.Empty(SettingsMigration.FromFile("""{ "bosses": false, "elites": true }""", null));
    }

    [Fact]
    public void Old_profiles_keep_elites_with_their_bosses_choice()
    {
        var book = ProfileBook.FromJson("""
            {"format": "kiln-auto-loot-profiles", "version": 1, "active": "mine", "profiles": [
              {"id": "mine", "settings": {"bosses": false, "settingsVersion": 2}},
              {"id": "loot", "settings": {"bosses": true, "settingsVersion": 2}},
              {"id": "new", "settings": {"bosses": false, "elites": true, "settingsVersion": 2}}]}
            """)!;
        Assert.False(book.SettingsOf("mine")!.Elites);
        Assert.True(book.SettingsOf("loot")!.Elites);
        var fresh = book.SettingsOf("new")!;
        Assert.Equal((false, true), (fresh.Bosses, fresh.Elites));
    }

    // ---------------------------------------------------------------- across the network

    /// <summary>What a 0.2.25 game sends: every key of its settings, no elites.</summary>
    private static string OldGameJson(bool bosses)
    {
        var o = JsonNode.Parse(SettingsJson.Write(new PersonalSettings { Bosses = bosses, OpenDelay = 0 }))!.AsObject();
        Assert.True(o.Remove("elites"));
        return o.ToJsonString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_older_game_on_a_newer_server_keeps_elites_with_its_bosses_switch(bool bosses)
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.Loop.QueuePersonal(rig.Player, OldGameJson(bosses), []);
        Assert.Equal([(rig.Player, true)], rig.Loop.ApplyQueuedSettings());
        var s = rig.Loop.SettingsOf(rig.Player);
        Assert.Equal((bosses, bosses), (s.Bosses, s.Elites));
        // and loots as 0.2.25 did: the elite corpse goes with the bosses switch
        var elite = Corpse(rig, LoopRig.EliteCorpse, 3);
        rig.ScanFor(2000);
        Assert.Equal(bosses, Opened(rig, elite));
        Assert.Equal(bosses, SettingsJson.Read(rig.Loop.EffectiveJsonOf(rig.Player))!.Elites);
    }

    [Fact]
    public void A_newer_game_shows_what_an_older_server_applies_for_elites()
    {
        var link = new SettingsLink(new LootServer(new Data()));
        // a 0.2.25 server's answer: bosses off, no elites key
        link.SetInfo(new ServerInfoMsg(OldGameJson(bosses: false), "{}", 0, false, false, true, true, 0));
        var effective = link.Info!.Effective!;
        Assert.False(effective.Bosses);
        Assert.False(effective.Elites);   // what that server does with elites: it follows bosses
        // so the window says, under Elite enemies, that the server uses off for a player who has it on
        var mine = new PersonalSettings { Bosses = false, Elites = true };
        Assert.NotEqual(SettingValues.Get(mine, "elites"), SettingValues.Get(effective, "elites"));
    }

    [Fact]
    public void A_newer_game_and_server_carry_elites_apart_from_bosses()
    {
        foreach (var (bosses, elites) in new[] { (false, true), (true, false) })
        {
            var json = SettingsJson.Write(new PersonalSettings { Bosses = bosses, Elites = elites });
            Assert.Contains($"\"elites\":{(elites ? "true" : "false")}", json);
            var back = SettingsJson.Read(json)!;
            Assert.Equal((bosses, elites), (back.Bosses, back.Elites));

            var rig = new LoopRig();
            rig.Loop.QueuePersonal(rig.Player, json, []);
            Assert.Equal([(rig.Player, true)], rig.Loop.ApplyQueuedSettings());
            var s = rig.Loop.SettingsOf(rig.Player);
            Assert.Equal((bosses, elites), (s.Bosses, s.Elites));
        }
    }

    [Fact]
    public void An_older_server_ignores_the_elites_key()
    {
        // a 0.2.25 server reads a newer game's settings with the same reader: an unknown key is skipped, nothing fails
        var json = SettingsJson.Write(new PersonalSettings { Bosses = false, Elites = true, Radius = 12 });
        var old = System.Text.Json.JsonSerializer.Deserialize<OldPersonal>(json, SettingsRules.JsonOptions)!;
        Assert.Equal((false, 12f), (old.Bosses, old.Radius));
    }

    /// <summary>The two keys a 0.2.25 server reads here, without elites.</summary>
    private sealed class OldPersonal
    {
        public bool Bosses { get; set; } = true;
        public float Radius { get; set; } = 15f;
    }
}
