// SPDX-License-Identifier: MIT
// The automatic salvage rules on settled world gear (SalvageIntake.Settled): mark it. In 0.2.21 a rule only ever marks
// (AutoSalvage is off): the player salvages marked gear in the Salvage tab, the only way gear is destroyed. With automatic
// salvage on (a later release, once Kiln can prove an item's history) a rule may also queue the salvage of gear picked
// up loose from the ground (SalvageOrigin.Ground) where Kiln has its checked take (CheckedTakes); gear out of a chest or
// corpse is marked at most, whatever the rule's action. A rule that salvages marks the item first, so whatever stops its
// take leaves it marked. Salvage's readiness is asked again
// for every piece right before anything happens to it: the server may have switched salvage off, or the calibration
// found a mismatch, while the piece settled. The Kiln calls (marks, the salvage queue,
// readiness) come in as delegates, so tests/Offline drives this with fakes. Tick thread.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Server;

/// <summary>What the automatic rules do with one piece of settled world gear.</summary>
internal enum RuleStep
{
    /// <summary>Salvage does not run now (off on the server, a calibration mismatch, no item data): nothing happens.</summary>
    NotReady,
    /// <summary>The item may not be salvaged (kept, worn, a quest item, a gem...): skipped.</summary>
    Blocked,
    NoRule,
    Mark,
    /// <summary>Marked, never salvaged on the action bar: the mark shows once the player moves it into the backpack.</summary>
    MarkOnBar,
    Salvage,
}

internal static class SalvageRuling
{
    /// <summary>The rules' step for <paramref name="item"/> as it is now; salvage's readiness is asked first, as it may
    /// have changed since the item arrived. Salvage only while automatic salvage runs (<paramref name="autoSalvage"/>:
    /// AutoSalvage.On and Kiln's checked take, <see cref="SalvageAutoRules.Off"/>) and only for gear from the ground
    /// (<paramref name="origin"/>): anything else is marked, also when the rule's action is Salvage.</summary>
    public static RuleStep Decide(SalvageReady ready, SalvageItem item, IReadOnlyList<SalvageRule> rules, SalvageKind kind,
        SalvageAction action, SalvageOrigin origin, bool autoSalvage)
    {
        if (ready != SalvageReady.Ready) return RuleStep.NotReady;
        // the action bar (Elsewhere): new weapons land there when a bar slot is free
        var onBar = item.Block == SalvageBlock.Elsewhere;
        if (item.Block != SalvageBlock.None && !onBar) return RuleStep.Blocked;
        if (SalvageRules.FirstMatch(rules, kind, item.Rarity, item.Level) is null) return RuleStep.NoRule;
        if (onBar) return RuleStep.MarkOnBar;
        return action == SalvageAction.Salvage && origin == SalvageOrigin.Ground && autoSalvage ? RuleStep.Salvage : RuleStep.Mark;
    }
}

/// <param name="ready">Salvage's readiness now (SalvageServer.Ready).</param>
/// <param name="kindOf">The kind a rule names for an item.</param>
/// <param name="mark">Marks the player's item (SalvageMark.Marked unless kept).</param>
/// <param name="salvage">Queues the salvage of the player's item (SalvageJobs.Enqueue, a rule's request).</param>
/// <param name="autoOff">Why automatic salvage does not run now (<see cref="Off"/>, read live); null: it runs.</param>
internal sealed class SalvageAutoRules(SalvageIntake intake, Func<SalvageReady> ready, Func<EntityId, PersonalSettings> settingsOf,
    Func<uint, SalvageKind> kindOf, Action<EntityId, SalvageItem> mark, Action<EntityId, SalvageItem> salvage, Func<string?> autoOff,
    Action<string> log)
{
    /// <summary>Why a rule may not salvage by itself now: automatic salvage is off (<paramref name="on"/>: AutoSalvage.On,
    /// off in 0.2.21), or Kiln has no checked take here (<paramref name="checkedTakes"/>); null: it may.</summary>
    internal static string? Off(bool on, bool checkedTakes) =>
        !on ? "automatic salvage is off until Kiln can prove an item's history: marked, salvage it yourself"
        : !checkedTakes ? $"Kiln has no checked take here (needs {CheckedTakes.KilnVersion} or newer): marked, never salvaged by a rule"
        : null;

    /// <summary>kiln.log's line at a world's start: what the rules do here.</summary>
    internal static string Line(bool on) => on
        ? "salvage rules: mark, and salvage ground loot at once where a rule says so"
        : "salvage rules: mark only (automatic salvage is off until Kiln can prove an item's history); players salvage " +
          "marked gear themselves";

    /// <summary>The settled world gear goes through the player's rules.</summary>
    public void Settle()
    {
        foreach (var (player, item, how, origin) in intake.Settled()) Apply(player, item, how, origin);
    }

    public void Apply(EntityId player, SalvageItem item, string how, SalvageOrigin origin)
    {
        var s = settingsOf(player);
        var kind = kindOf(item.Item);
        var now = ready();
        var off = autoOff();
        var step = SalvageRuling.Decide(now, item, SalvageRules.Parse(s.SalvageRules), kind, s.SalvageRuleAction, origin, off is null);
        if (step == RuleStep.NotReady)
        {
            log($"salvage: rules leave {item.Name} for player {player} ({how}): salvage is {now} now");
            return;
        }
        if (!intake.Rule(item.Key)) return;   // once per item
        switch (step)
        {
            case RuleStep.Blocked:
                // grenades and other "weapons" without upgrades: nothing to say
                if (item.Block != SalvageBlock.NoPerks) log($"salvage: rules skip {item.Name} for player {player} ({how}): {item.Block}");
                break;
            case RuleStep.NoRule:
                log($"salvage: no rule takes {item.Name} for player {player} ({how}; {kind}, rarity {item.Rarity}, level {item.Level})");
                break;
            case RuleStep.Salvage:
                // marked first: a take that does not run (a gem in it by then, gone through a chest) leaves it marked
                mark(player, item);
                log($"salvage: rule salvages {item.Name} (level {item.Level}, rarity {item.Rarity}) for player {player} ({how})");
                salvage(player, item);
                break;
            default:
                mark(player, item);
                log($"salvage: rule marks {item.Name} (level {item.Level}, rarity {item.Rarity}) for player {player} ({how})" +
                    (step == RuleStep.MarkOnBar ? "; it is on the action bar, salvage it once it is in the backpack"
                        : s.SalvageRuleAction != SalvageAction.Salvage ? ""
                        : off is not null ? $"; {off}"
                        : origin == SalvageOrigin.Container ? "; out of a chest or corpse: marked, never salvaged by a rule"
                        : ""));
                break;
        }
    }
}
