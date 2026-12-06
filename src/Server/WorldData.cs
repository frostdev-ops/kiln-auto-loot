// SPDX-License-Identifier: MIT
// Stack size and the backpack cheat, through Kiln.Content.
// Both are this mod's kiln.content layer: Content.Revert() takes them off (the stack guard, which kiln.content turns
// on while any max stack is raised, keeps bigger stacks from being cut until the process ends). Applied live: a new
// value takes effect at once for new stacking; stacks already bigger are left as they are.
// The raised stack sizes go to kiln.content as one document (Content.Apply): one call, one write batch. 0.2.30 wrote
// ContentEntry.MaxStack once per item, and each write paid kiln.content's whole write path (a flush of its store, then a
// look over the whole store before the next entry was read; for a mod built for the Gate, as 0.2.31 is, a live registry
// turn over every edit made so far): about 10 ms each on a player's PC, so 2339 items held the world's load for ~22 s.
using System.Diagnostics;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal static class WorldData
{
    private static readonly WorldContentLayer Layer =
        new(new KilnWorldContent(), text => KilnLog.Info(text), text => KilnLog.Warn(text));

    /// <summary>The stack size this mod's content layer applies now (0 = none: the game's own sizes, also while
    /// kiln.content is not there or has not applied it yet). Tick thread.</summary>
    public static int AppliedStackSize => Layer.AppliedStackSize;

    /// <summary>Tick thread, server side. Idempotent: LootServer calls it at ServerStartedEvent and after every change
    /// of the server settings.</summary>
    public static void Apply(ServerSettings s) => Layer.Apply(s);

    /// <summary>At ServerStoppingEvent.</summary>
    public static void Reset() => Layer.Reset();
}

/// <summary>What <see cref="WorldContentLayer"/> needs of kiln.content: <see cref="KilnWorldContent"/> in the game, a fake
/// in the offline tests. There is no write per item: the stack sizes go in one <see cref="Apply"/>.</summary>
internal interface IWorldContent
{
    bool Available { get; }
    bool Ready { get; }
    bool StackGuard { get; }

    /// <summary>Runs <paramref name="handler"/>, as this mod, after every content application (world load, pack reload,
    /// this mod loaded again), and at the next step when content is ready already.</summary>
    void OnReady(Action handler);

    /// <summary>Takes this mod's layer off: back to the game's values (and other mods').</summary>
    void Revert();

    /// <summary>Every item, in the registry's order.</summary>
    IEnumerable<StackItem> Items();

    /// <summary>Applies a kiln.content document as this mod's layer, in one call.</summary>
    ContentApplied Apply(string json, string source);

    /// <summary>The backpack cheat's recipes; how many were changed.</summary>
    int ApplyBackpack();
}

/// <summary>What one <see cref="IWorldContent.Apply"/> did: the fields it set, its errors and warnings.</summary>
internal readonly record struct ContentApplied(int Applied, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>This mod's content layer for one server: the wished stack size and backpack cheat, applied when content is
/// ready and again after every content application and every change of the wish.</summary>
internal sealed class WorldContentLayer(IWorldContent content, Action<string> info, Action<string> warn)
{
    /// <summary>The source kiln.content gives the stack sizes' layer (kiln.log, conflicts).</summary>
    public const string StackSource = "kiln-auto-loot: stack size";

    private readonly record struct Wanted(int StackSize, bool BestBackpack);

    private Wanted? _wanted, _applied;
    private bool _hooked;

    /// <summary>See <see cref="WorldData.AppliedStackSize"/>.</summary>
    public int AppliedStackSize { get; private set; }

    /// <summary>See <see cref="WorldData.Apply"/>.</summary>
    public void Apply(ServerSettings s)
    {
        _wanted = new Wanted(Math.Clamp(s.MaxStack, 0, WorldDataRules.MaxStack), s.BackpackCheat);
        if (!content.Available)
        {
            warn("kiln-auto-loot: kiln.content is not available: stack size and backpack recipes stay the game's own");
            return;
        }
        if (!_hooked)
        {
            _hooked = true;
            // runs after every content application (world load, pack reload), and at the next step if content is
            // ready already; as this mod, so the layer is this mod's
            content.OnReady(() => { _applied = null; ApplyNow(); });
            return;
        }
        if (content.Ready) ApplyNow();
    }

    /// <summary>See <see cref="WorldData.Reset"/>.</summary>
    public void Reset()
    {
        _wanted = null;
        AppliedStackSize = 0;
        if (_applied is not null && content.Available) content.Revert();
        _applied = null;
    }

    private void ApplyNow()
    {
        if (_wanted is not { } w || _applied == w) return;
        var started = Stopwatch.GetTimestamp();
        content.Revert();                                         // this mod's layer only: back to the game's values
        AppliedStackSize = 0;
        _applied = w;
        string stacks;
        int recipes;
        try
        {
            var stacksStarted = Stopwatch.GetTimestamp();
            var (raised, wrote, note) = ApplyStacks(w.StackSize);
            stacks = wrote ? $"{raised} items raised in one write ({Ms(Stopwatch.GetElapsedTime(stacksStarted))} ms){note}" : "0 items raised";
            recipes = w.BestBackpack ? content.ApplyBackpack() : 0;
            AppliedStackSize = w.StackSize;
        }
        catch (Exception e)
        {
            warn($"kiln-auto-loot: stack size / backpack recipes not applied: {e.Message}");
            content.Revert();
            AppliedStackSize = 0;
            return;
        }
        info($"kiln-auto-loot: stack size {(w.StackSize == 0 ? "the game's own" : w.StackSize.ToString())}: " +
             $"{stacks}; best backpack {(w.BestBackpack ? $"on ({recipes} recipes)" : "off")}; " +
             $"stack guard {(content.StackGuard ? "on" : "off")}; applied in {Ms(Stopwatch.GetElapsedTime(started))} ms");
    }

    // every item whose game max is > 1 and below the wish gets the wish: one document, one Content.Apply. An error (a
    // value refused) throws, and ApplyNow takes the whole layer off again, as a refused write per item did.
    private (int Raised, bool Wrote, string? Note) ApplyStacks(int wish)
    {
        if (wish <= 0) return (0, false, null);
        var raises = WorldDataRules.StackRaises(content.Items(), wish);
        if (raises.Count == 0) return (0, false, null);
        var r = content.Apply(WorldDataRules.StackDocument(raises), StackSource);
        if (r.Errors.Count > 0)
            throw new InvalidOperationException($"kiln.content refused the stack sizes ({r.Errors.Count} error(s); first: {r.Errors[0]})");
        if (r.Applied == raises.Count) return (raises.Count, true, null);
        var why = r.Warnings.Count > 0 ? $": {r.Warnings[0]}" : "";
        return (r.Applied, true, $" (kiln.content set {r.Applied} of {raises.Count}{why})");
    }

    private static string Ms(TimeSpan t) => t.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary><see cref="IWorldContent"/> over Kiln.Content. Tick thread, from mod code.</summary>
#pragma warning disable KILN121 // WorldContentLayer asks Available first and calls nothing else while kiln.content is off
internal sealed class KilnWorldContent : IWorldContent
{
    public bool Available => Content.Available;
    public bool Ready => Content.Ready;
    public bool StackGuard => Content.StackGuard;

    public void OnReady(Action handler) => Content.OnReady(_ => handler());

    public void Revert() => Content.Revert();

    // reads only: the writes go in one Apply
    public IEnumerable<StackItem> Items()
    {
        foreach (var item in Content.Items)
            yield return new StackItem(item.Id, (int)item.Original(WorldDataRules.MaxStackField).Integer, item.MaxStack);
    }

    public ContentApplied Apply(string json, string source)
    {
        var r = Content.Apply(json, source);
        return new ContentApplied(r.Applied, r.Errors, r.Warnings);
    }

    // every Special_Backpack_* recipe gives Backpack_T3_NEW x1 for 1 of each ingredient
    public int ApplyBackpack()
    {
        var best = RecipeStack.Of(WorldDataRules.BestBackpack, 1);
        var count = 0;
        foreach (var recipe in Content.Recipes)
        {
            if (!WorldDataRules.IsBackpackRecipe(recipe.Name)) continue;
            List<RecipeStack> outputs = recipe.Outputs.Count == 0 ? [best] : recipe.Outputs.Select(_ => best).ToList();
            recipe.SetOutputs(outputs);
            recipe.SetInputs(recipe.Inputs.Select(i => i with { Count = WorldDataRules.BackpackInputCount(i.Count) }).ToList());
            count++;
        }
        return count;
    }
}
#pragma warning restore KILN121
