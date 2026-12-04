// SPDX-License-Identifier: MIT
// 0.2.27 (Pawz's request): "Blast mining": what a player's bomb or explosive arrow breaks gives its materials, as the
// player's pickaxe does. The pure part: whose blasts, which of the game's programs, reading one blast's dig from the
// game's terraforming call, what it removed and how many items that is. The Kiln glue is Server/BlastMining.
//
// How the game digs (read with Kiln's tools/impact from the server's own programs, build 26430253; lab-checked): a
// bomb's projectile spawns Explosion_Player_Tool_TNT_T* (program 80a2448f, root = the player), which spawns
// Terraform_Explosion_TNT_T* with breakImpactHierarchy = true, so the terraform entity is its own root; an explosive
// arrow's Explosion_Player_Arrow_Explosive (program bddf8631) spawns Terraform_Explosion_Arrow_Explosive the same way.
// The terraform entity runs a four-call program (getSelf, getTransform, applyOffset with zero offsets, then
// terraforming(root, transform, type, damage, material, range, ...)) with root left unconnected: the game's dig with no
// player, which removes the cells and gives nothing. The template has no other part (no effect, no sound of its own).
// A player's dig (the pickaxe passes the player as root) goes through the game's checks for a player's building
// cursor and action state, and the lab showed it refused for a blast's dig (Kiln's BuildEvent: RefusedByGame), so
// blast mining keeps the game's own no-root dig (it breaks exactly what it broke before: the same terraform template
// runs again a step later, once the cells are read, with the same player for the game's permission check) and adds
// what the pickaxe would give for it: per terrain material,
// the removed matter divided by that material's cells per item from the game's terraforming registry
// (terrainPerLootItemExchangeRate, read by Kiln.Content's voxel material catalog), the part of an item that is left
// over kept for the player's next blast.
using Kiln;

namespace KilnAutoLoot.Core;

/// <summary>One blast's dig, as the game's terraforming call had it, taken over for a player.</summary>
/// <param name="Player">The player whose bomb or arrow it was.</param>
/// <param name="At">The dig's centre (the call's transform).</param>
/// <param name="Range">The dig's radius in metres.</param>
/// <param name="Damage">Damage per hardness category (soft, slightly hard, moderately hard, hard, very hard).</param>
/// <param name="Template">The terraform template that dug (its reference: <see cref="BlastRules.Terraforms"/>).</param>
/// <param name="Rooted">The game's dig had the player as its impact root (an explosive arrow's keeps it; a bomb's
/// terraform is its own root).</param>
internal readonly record struct BlastShot(EntityId Player, WorldPosition At, float Range, BlastDamage Damage, uint Template, bool Rooted = false);

/// <summary>keen::ds::impact::DamageTerraformingSetup: five sint32, 20 bytes.</summary>
internal readonly record struct BlastDamage(int Soft, int SlightlyHard, int ModeratelyHard, int Hard, int VeryHard)
{
    public const int Size = 20;

    /// <summary>The game's bytes (little endian, in field order).</summary>
    public static BlastDamage Read(ReadOnlySpan<byte> b) => b.Length < Size
        ? default
        : new(I(b, 0), I(b, 4), I(b, 8), I(b, 12), I(b, 16));

    /// <summary>Some category takes damage (a dig that can break something).</summary>
    public bool Any => Soft > 0 || SlightlyHard > 0 || ModeratelyHard > 0 || Hard > 0 || VeryHard > 0;

    public override string ToString() => $"{Soft}/{SlightlyHard}/{ModeratelyHard}/{Hard}/{VeryHard}";

    private static int I(ReadOnlySpan<byte> b, int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
}

internal static class BlastRules
{
    /// <summary>The game's blast terraform programs blast mining watches (server build 26430253). Several templates share
    /// them (barrels, meteors and enemies' blasts too); only a dig that a player's bomb or explosive arrow made is ever
    /// taken over (<see cref="Terraforms"/>), so every other blast stays the game's.</summary>
    public static readonly IReadOnlyList<(Guid Program, string What)> Programs =
    [
        (new Guid("577a3e7e-5431-4e4d-8127-b001ce24ed9e"), "bombs (Terraform_Explosion_TNT_T1)"),
        (new Guid("ac32ceae-429f-4c01-b325-80360c29a3bd"), "bombs (Terraform_Explosion_TNT_T3)"),
        (new Guid("1c75f803-6b0e-4bc8-9a07-6b85fb8df3a8"), "bombs (Terraform_Explosion_TNT_T4)"),
        (new Guid("b13abb4f-f665-4d89-bb02-e10684380723"), "critter crawler bombs (Terraform_Explosion_CritterCrawler_T5)"),
        (new Guid("ea4abbf1-6174-4e23-9bd4-0ec1a2820e45"), "explosive arrows (Terraform_Explosion_Arrow_Explosive)"),
    ];

    /// <summary>The explosion programs that spawn those terraform entities (the explosion's root is the player who threw
    /// or shot it; the terraform it spawns is its own root). Watched at their spawnEntity calls to learn whose dig is
    /// coming.</summary>
    public static readonly IReadOnlyList<(Guid Program, string What)> Spawners =
    [
        (new Guid("80a2448f-945c-45f6-8fce-9b09ed61620c"), "bomb explosions (Explosion_Player_Tool_TNT_T1/T3/T4, _CritterCrawler_T5)"),
        (new Guid("bddf8631-6be9-462e-b1d1-f35e03cc18ad"), "explosive arrow explosions (Explosion_Player_Arrow_Explosive)"),
    ];

    /// <summary>The terraform templates of the player's bombs and explosive arrows, by the template reference the
    /// spawnEntity call carries (the GUID's first 32 bits). Blast mining runs the same template again for the dig it
    /// took over.</summary>
    public static readonly IReadOnlyDictionary<uint, (Guid Template, string Name)> Terraforms = new Dictionary<uint, (Guid, string)>
    {
        [0x1ddb5ab5] = (new Guid("1ddb5ab5-d732-4fe3-94dd-30ffbd51c14c"), "Terraform_Explosion_TNT_T1"),
        [0x4581dbe8] = (new Guid("4581dbe8-c841-4666-a6b8-6d9164be1b5f"), "Terraform_Explosion_TNT_T3"),
        [0x6fe67239] = (new Guid("6fe67239-0513-4c0a-b53e-ce4a992e4b9a"), "Terraform_Explosion_TNT_T4"),
        [0xd78415fc] = (new Guid("d78415fc-5aeb-47d3-948c-620eac671c82"), "Terraform_Explosion_CritterCrawler_T5"),
        [0xc5f251a8] = (new Guid("c5f251a8-0e0e-459c-8572-f81c0c9bb40d"), "Terraform_Explosion_Arrow_Explosive"),
    };

    /// <summary>The ImpactHierarchy (parentImpactId, rootImpactId, weaponPideId, permissionCheckId: four uint32) a bomb's
    /// dig runs again with. The game's terraform, spawned by a player's bomb explosion, has no parent, itself as root (the
    /// engine fills a zero root with the entity) and the player as permissionCheckId, with the player's faction
    /// (<see cref="PlayerFaction"/>; both lab-read from the entity), so the game checks the dig against that player's
    /// rights; the dig run again carries the same. An explosive arrow's terraform has the player as parent, root and
    /// permission check: Kiln's RunImpact with the player as root gives exactly that.</summary>
    public static byte[] Hierarchy(uint player)
    {
        var h = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(12), player);
        return h;
    }

    /// <summary>The players' faction (FactionType.Player), as the game's blast terraform has it.</summary>
    public const byte PlayerFaction = 7;

    /// <summary>A template's name for the counter log ("0x..." for one not in <see cref="Terraforms"/>).</summary>
    public static string NameOf(uint template) => Terraforms.TryGetValue(template, out var t) ? t.Name : $"0x{template:x8}";

    /// <summary>The terraforming native's arguments (args[] order: Kiln's tools/impact natives --show terraforming).</summary>
    public const int ArgRoot = 0, ArgTransform = 1, ArgType = 2, ArgDamage = 3, ArgRange = 5, MinArgs = 6;

    /// <summary>The spawnEntity native's template and transform arguments.</summary>
    public const int SpawnArgTemplate = 5, SpawnArgTransform = 6, SpawnMinArgs = 7;

    /// <summary>The impact types of those arguments (FNV-1a of the impact type name; tools/impact/data/types.json).</summary>
    public const uint TransformType = 0x9493a8c5, TerraformingTypeType = 0x4835c9e9, DamageType = 0xc4b5300b,
        FloatType = 0xe89f7410, TemplateType = 0x2a44d9ef;

    /// <summary>keen::TerraformingType.Remove: the only kind of dig taken over (an Add would take materials).</summary>
    public const byte Remove = 0;

    /// <summary>keen::WorldTransform: position (3 x sint64, 32.32 fixed point), orientation, scale.</summary>
    public const int TransformSize = 56;

    /// <summary>The largest blast radius taken over, in metres (the game's bombs and arrows dig 2 to 3.5 m).</summary>
    public const float MaxRange = 16f;

    /// <summary>How close (fixed point, 1/16 m) a terraform's point must be to the spawn its explosion asked for.</summary>
    public const long SpawnTolerance = 1L << 28;

    /// <summary>How long (ms) an explosion's spawn waits for its terraform's dig.</summary>
    public const long SpawnMaxAgeMs = 3000;

    /// <summary>The highest terrain material id (1..127 terrain, 128..255 building blocks).</summary>
    public const byte LastTerrain = 127;

    /// <summary>Whether a player's blasts give materials: their own switch and the server's.</summary>
    public static bool Mines(PersonalSettings s, ServerLimits limits) => s.BlastMining && limits.AllowBlastMining;

    /// <summary>The position of a keen::WorldTransform (its first 24 bytes: x, y, z in 32.32 fixed point).</summary>
    public static WorldPosition PositionOf(ReadOnlySpan<byte> transform)
    {
        if (transform.Length < 24) return default;
        static long L(ReadOnlySpan<byte> b) => System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(b);
        return PositionOf(L(transform), L(transform[8..]), L(transform[16..]));
    }

    /// <summary>A position from the engine's 32.32 fixed point (metres = raw / 2^32).</summary>
    public static WorldPosition PositionOf(long x, long y, long z) =>
        new(x / 4294967296.0, y / 4294967296.0, z / 4294967296.0);

    /// <summary>A coordinate in the engine's 32.32 fixed point (raw = metres * 2^32).</summary>
    public static long FixedOf(double metres) => (long)Math.Round(metres * 4294967296.0);

    /// <summary>Why a dig is left to the game (null: it is taken over): not a removal, a radius that is not a number
    /// in (0, <see cref="MaxRange"/>], no damage, or a point that is not a number.</summary>
    public static string? Refusal(byte type, float range, BlastDamage damage, WorldPosition at)
    {
        if (type != Remove) return $"type {type} is not a removal";
        if (!float.IsFinite(range) || range <= 0 || range > MaxRange) return $"radius {range} is outside 0..{MaxRange} m";
        if (!damage.Any) return "it damages nothing";
        if (!double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z)) return "its point is not a number";
        return null;
    }

    /// <summary>The matter each terrain material lost between two reads of one box (fill units: 255 = one full cell):
    /// a cell that changed material lost all its fill, one that kept it lost what its fill went down by. Building
    /// blocks (ids 128..255) and air are not counted.</summary>
    public static SortedDictionary<byte, long> Removed(ReadOnlySpan<Voxel> before, ReadOnlySpan<Voxel> after)
    {
        var lost = new SortedDictionary<byte, long>();
        var n = Math.Min(before.Length, after.Length);
        for (var i = 0; i < n; i++)
        {
            var b = before[i];
            if (b.Fill == 0 || b.Material == 0 || b.Material > LastTerrain) continue;
            var a = after[i];
            var gone = a.Material != b.Material ? b.Fill : Math.Max(0, b.Fill - a.Fill);
            if (gone == 0) continue;
            lost[b.Material] = (lost.TryGetValue(b.Material, out var v) ? v : 0) + gone;
        }
        return lost;
    }

    /// <summary>Whole items for <paramref name="fill"/> more matter at <paramref name="cellsPerItem"/> cells per item (the
    /// game's rate), counting what <paramref name="carry"/> held back from earlier blasts; the rest stays in it.</summary>
    public static int Items(ref long carry, long fill, int cellsPerItem)
    {
        if (cellsPerItem <= 0 || fill <= 0) return 0;
        carry += fill;
        var per = cellsPerItem * 255L;
        var n = carry / per;
        carry -= n * per;
        return (int)Math.Min(n, int.MaxValue);
    }

    /// <summary>Whether two cell boxes share a cell.</summary>
    public static bool Overlap(CellBox a, CellBox b) =>
        a.X < b.X + b.SizeX && b.X < a.X + a.SizeX &&
        a.Y < b.Y + b.SizeY && b.Y < a.Y + a.SizeY &&
        a.Z < b.Z + b.SizeZ && b.Z < a.Z + a.SizeZ;
}

/// <summary>Blast terraforms waiting for their dig, by spawn point: the explosions of players with blast mining (the
/// terraform is its own root, so its spawn point is what ties it to the player), and the digs blast mining runs again
/// itself. Any thread (a lock; the game's Impact programs run on one thread when the ECS bridge is on). A full table
/// drops its oldest entry; an entry older than <see cref="BlastRules.SpawnMaxAgeMs"/> no longer matches.</summary>
internal sealed class BlastSpawns
{
    private readonly (long X, long Y, long Z, uint Player, uint Template, long Ms)[] _slots;
    private int _next;
    private volatile int _count;
    private readonly object _lock = new();

    public BlastSpawns(int capacity = 32) => _slots = new (long, long, long, uint, uint, long)[capacity];

    /// <summary>Some entry may still match (a cheap check before reading a call).</summary>
    public bool Any => _count > 0;

    /// <summary><paramref name="player"/>'s terraform <paramref name="template"/> was spawned at (x, y, z) (fixed point).</summary>
    public void Add(long x, long y, long z, uint player, uint template, long nowMs)
    {
        if (player == 0) return;
        lock (_lock)
        {
            if (_slots[_next].Player == 0) _count++;
            _slots[_next] = (x, y, z, player, template, nowMs);
            _next = (_next + 1) % _slots.Length;
        }
    }

    /// <summary>The oldest recent entry at (x, y, z) within <see cref="BlastRules.SpawnTolerance"/>, taken out; Player 0
    /// when there is none.</summary>
    public (uint Player, uint Template) Take(long x, long y, long z, long nowMs)
    {
        lock (_lock)
        {
            var best = -1;
            for (var i = 0; i < _slots.Length; i++)
            {
                var s = _slots[i];
                if (s.Player == 0 || nowMs - s.Ms > BlastRules.SpawnMaxAgeMs || nowMs < s.Ms) continue;
                if (Math.Abs(s.X - x) > BlastRules.SpawnTolerance || Math.Abs(s.Y - y) > BlastRules.SpawnTolerance ||
                    Math.Abs(s.Z - z) > BlastRules.SpawnTolerance) continue;
                if (best < 0 || s.Ms < _slots[best].Ms) best = i;
            }
            if (best < 0) return (0, 0);
            var hit = _slots[best];
            _slots[best] = default;
            _count--;
            return (hit.Player, hit.Template);
        }
    }

    /// <summary>Forgets every entry (a world's stop).</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_slots);
            _count = 0;
        }
    }
}
