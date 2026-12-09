// SPDX-License-Identifier: MIT
// Actual voxel-ray answers, kept for the bounded /autoloot near trace, never a distance-based visibility override.
using Kiln;

namespace KilnAutoLoot.Server;

internal enum SightSample { Primary, CorpseBody, CorpseUpper }

internal readonly record struct SightHit(WorldPosition Position, double Distance, uint Material, ushort Voxel);
/// <summary>One line-of-sight answer. <paramref name="Door"/> (0.2.22, where Kiln sees doors): the name of the door that
/// decided it, a closed one (Hidden, no <paramref name="Obstruction"/>) or one Kiln could not judge (Unknown).</summary>
internal readonly record struct SightAnswer(Sight State, SightHit? Obstruction = null, string? Reason = null, string? Door = null);

internal readonly record struct SightTrace(WorldPosition From, WorldPosition To, SightAnswer Primary, SightAnswer? Body = null, SightAnswer? Upper = null)
{
    public const double EyeHeight = 1.5;
    // Not collider bounds: two small heights in the origin column, never an endpoint moved sideways past a wall.
    public const double BodyHeight = 0.35;
    public const double UpperHeight = 0.65;

    /// <summary>The closed door that hid the target in this check (the last sample that answered with one), or null.</summary>
    public string? Door => Upper is { State: Sight.Hidden, Door: { } u } ? u
        : Body is { State: Sight.Hidden, Door: { } b } ? b
        : Primary is { State: Sight.Hidden, Door: { } p } ? p : null;

    public void Note(EntityId target, bool cached = false)
    {
        Sample(target, SightSample.Primary, Primary, cached);
        if (Body is { } body) Sample(target, SightSample.CorpseBody, body, cached);
        if (Upper is { } upper) Sample(target, SightSample.CorpseUpper, upper, cached);
    }

    public void Sample(EntityId target, SightSample sample, SightAnswer answer, bool cached = false) => ProbeTrace.Note(target,
        $"sight: {Name(sample)} from {Point(From, EyeHeight)} to {Point(To, Height(sample))}: {Describe(answer)}{(cached ? " (cached/retained)" : "")}");

    private static string Name(SightSample sample) => sample switch
    {
        SightSample.CorpseBody => "corpse body low",
        SightSample.CorpseUpper => "corpse body upper",
        _ => "primary",
    };

    private static double Height(SightSample sample) => sample switch
    {
        SightSample.CorpseBody => BodyHeight,
        SightSample.CorpseUpper => UpperHeight,
        _ => EyeHeight,
    };

    private static string Point(WorldPosition p, double height) => FormattableString.Invariant($"({p.X:R}, {p.Y + height:R}, {p.Z:R})");

    private static string Describe(SightAnswer answer) => answer.Obstruction is { } h
        ? FormattableString.Invariant($"blocked by voxel at ({h.Position.X:R}, {h.Position.Y:R}, {h.Position.Z:R}), distance {h.Distance:R} m, material {h.Material}, voxel 0x{h.Voxel:X4}")
        : answer.State == Sight.Visible ? "clear"
        : answer.State == Sight.Hidden && answer.Door is { } door ? $"blocked by a closed door ({Clean(door)})"
        : answer.State == Sight.Hidden ? "hidden without a voxel obstruction result; no body retry"
        : answer.Door is { } unsure ? $"{answer.State}: {Clean(answer.Reason)} at a door ({Clean(unsure)}), not visible"
        : $"{answer.State}: {Clean(answer.Reason)} (not a hidden answer)";

    private static string Clean(string? reason)
    {
        var text = (reason ?? "no reason").Replace('\r', ' ').Replace('\n', ' ');
        return text[..Math.Min(text.Length, 120)];
    }
}

internal readonly record struct PendingCorpseSight(long Until, SightTrace Trace, SightSample Next, int Rays);
