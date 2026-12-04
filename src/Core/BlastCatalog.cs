// SPDX-License-Identifier: MIT
using Kiln;

namespace KilnAutoLoot.Core;

/// <summary>The current world's blast templates and their programs, resolved from game data by name, not build ids.</summary>
internal sealed class BlastCatalog
{
    public static readonly string[] DigNames =
    [
        "Terraform_Explosion_TNT_T1", "Terraform_Explosion_TNT_T3", "Terraform_Explosion_TNT_T4",
        "Terraform_Explosion_CritterCrawler_T5", "Terraform_Explosion_Arrow_Explosive",
    ];

    public static readonly string[] ExplosionNames =
    [
        "Explosion_Player_Tool_TNT_T1", "Explosion_Player_Tool_TNT_T3", "Explosion_Player_Tool_TNT_T4",
        "Explosion_Player_Tool_CritterCrawler_T5", "Explosion_Player_Arrow_Explosive",
    ];

    public required IReadOnlyDictionary<uint, (Guid Template, string Name)> Terraforms { get; init; }
    public required IReadOnlyList<(Guid Program, string What)> Programs { get; init; }
    public required IReadOnlyList<(Guid Program, string What)> Spawners { get; init; }

    /// <summary>All required data must resolve before any blast can be observed. The delegate also makes this pure in tests.</summary>
    public static BlastCatalog? Resolve(Func<string, (Guid Template, Guid Program)?> lookup)
    {
        var terraforms = new Dictionary<uint, (Guid, string)>();
        var programs = new Dictionary<Guid, string>();
        var spawners = new Dictionary<Guid, string>();
        foreach (var name in DigNames.Concat(ExplosionNames))
        {
            if (lookup(name) is not { } t || t.Template == Guid.Empty || t.Program == Guid.Empty) return null;
            if (name.StartsWith("Terraform_", StringComparison.Ordinal))
            {
                var reference = BitConverter.ToUInt32(t.Template.ToByteArray(), 0);
                if (reference == 0 || !terraforms.TryAdd(reference, (t.Template, name))) return null;
                programs.TryAdd(t.Program, name);
            }
            else spawners.TryAdd(t.Program, name);
        }
        return new BlastCatalog
        {
            Terraforms = terraforms,
            Programs = programs.Select(p => (p.Key, p.Value)).ToArray(),
            Spawners = spawners.Select(p => (p.Key, p.Value)).ToArray(),
        };
    }
}
