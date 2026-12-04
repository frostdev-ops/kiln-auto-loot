// SPDX-License-Identifier: MIT
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Offline;

public sealed class BlastCatalogTests
{
    private static Dictionary<string, (Guid Template, Guid Program)> Data() =>
        BlastCatalog.DigNames.Concat(BlastCatalog.ExplosionNames).Select((name, i) =>
            (name, value: (new Guid(i + 1, 0, 0, new byte[8]), new Guid(i < 5 ? i + 20 : 30, 0, 0, new byte[8]))))
            .ToDictionary(t => t.name, t => t.value);

    [Fact]
    public void Templates_and_programs_come_from_this_world_not_build_26430253()
    {
        var data = Data();
        var catalog = BlastCatalog.Resolve(n => data.GetValueOrDefault(n))!;
        Assert.Equal(5, catalog.Terraforms.Count);
        Assert.Equal(5, catalog.Programs.Count);
        Assert.Single(catalog.Spawners);   // shared programs watched only once
        foreach (var (reference, t) in catalog.Terraforms)
        {
            Assert.Equal(data[t.Name].Template, t.Template);
            Assert.Equal(reference, BitConverter.ToUInt32(t.Template.ToByteArray(), 0));
            Assert.Contains(catalog.Programs, p => p.Program == data[t.Name].Program);
        }
    }

    [Theory]
    [InlineData("Terraform_Explosion_TNT_T1")]
    [InlineData("Explosion_Player_Arrow_Explosive")]
    public void Missing_data_keeps_the_whole_feature_off(string missing)
    {
        var data = Data();
        data.Remove(missing);
        Assert.Null(BlastCatalog.Resolve(n => data.TryGetValue(n, out var t) ? t : null));
    }

    [Fact]
    public void Ambiguous_template_references_keep_the_feature_off()
    {
        var data = Data();
        data[BlastCatalog.DigNames[1]] = data[BlastCatalog.DigNames[0]];
        Assert.Null(BlastCatalog.Resolve(n => data[n]));
    }
}
