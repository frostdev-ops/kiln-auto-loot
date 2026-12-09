// SPDX-License-Identifier: MIT
// Active player Flame Altar build zones (kiln.build's Build.Bases, abandoned altars left out). Tick thread only.
// Pinned once per server step by LootServer while OnTick runs so PullHold, LootLoop and Smash share a single Build.Bases
// read; unpinned calls (walk-over Pre events, lab probes) read fresh bounds when asked.
using Kiln;

namespace KilnAutoLoot.Server;

#pragma warning disable KILN121
internal sealed class AltarZones(Func<bool>? available = null, Func<IReadOnlyList<PlayerBase>>? readBases = null)
{
    private readonly List<PlayerBase> _active = [];
    private bool _pinned;
    private bool _loaded;

    public StepScope PinStep()
    {
        _pinned = true;
        _loaded = false;
        return new StepScope(this);
    }

    public bool Contains(WorldPosition at)
    {
        if (!double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z)) return false;
        if (!(available is null ? Capabilities.Is("kiln.build") : available())) return false;
        if (!_pinned || !_loaded)
        {
            var ok = Load();
            if (_pinned) _loaded = true;
            if (!ok) return false;
        }
        var hit = false;
        for (var i = 0; i < _active.Count; i++)
        {
            if (_active[i].Contains(at))
            {
                hit = true;
                break;
            }
        }
        if (!_pinned) _active.Clear();
        return hit;
    }

    private bool Load()
    {
        _active.Clear();
        try
        {
            var bases = readBases is null ? Build.Bases : readBases();
            if (bases is null) return false;
            for (var i = 0; i < bases.Count; i++)
                if (bases[i] is { Abandoned: false } b) _active.Add(b);
            return true;
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or InvalidOperationException)
        {
            _active.Clear();
            return false;
        }
    }

    internal readonly struct StepScope(AltarZones zones) : IDisposable
    {
        public void Dispose()
        {
            zones._pinned = false;
            zones._loaded = false;
            zones._active.Clear();
        }
    }
}
#pragma warning restore KILN121
