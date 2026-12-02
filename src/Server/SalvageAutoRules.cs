// SPDX-License-Identifier: MIT
// The automatic salvage rules on settled world gear (SalvageIntake.Settled): mark it, or mark it and queue its salvage.
// Only gear picked up loose from the ground (SalvageOrigin.Ground), and only where Kiln has its checked take (CheckedTakes:
// the take itself refuses an item with a gem in it), is ever salvaged by a rule; gear out of a chest or corpse, or any
// gear where Kiln has no checked take, is marked at most, whatever the rule's action, and the player salvages it by hand.
// A rule that salvages marks the item first, so whatever stops its take (a gem socketed meanwhile, the item gone through
// a chest, salvage switched off) leaves it marked. Salvage's readiness is asked again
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
    /// have changed since the item arrived. Salvage only for gear from the ground (<paramref name="origin"/>) and with
    /// Kiln's checked take (<paramref name="checkedTakes"/>): gear out of a chest or corpse, or any gear without a checked
    /// take, is marked, also when the rule's action is Salvage.</summary>
    public static RuleStep Decide(SalvageReady ready, SalvageItem item, IReadOnlyList<SalvageRule> rules, SalvageKind kind,
        SalvageAction action, SalvageOrigin origin, bool checkedTakes)
    {
        if (ready != SalvageReady.Ready) return RuleStep.NotReady;
        // the action bar (Elsewhere): new weapons land there when a bar slot is free
        var onBar = item.Block == SalvageBlock.Elsewhere;
        if (item.Block != SalvageBlock.None && !onBar) return RuleStep.Blocked;
        if (SalvageRules.FirstMatch(rules, kind, item.Rarity, item.Level) is null) return RuleStep.NoRule;
        if (onBar) return RuleStep.MarkOnBar;
        return action == SalvageAction.Salvage && origin == SalvageOrigin.Ground && checkedTakes ? RuleStep.Salvage : RuleStep.Mark;
    }
}

/// <param name="ready">Salvage's readiness now (SalvageServer.Ready).</param>
/// <param name="kindOf">The kind a rule names for an item.</param>
/// <param name="mark">Marks the player's item (SalvageMark.Marked unless kept).</param>
/// <param name="salvage">Queues the salvage of the player's item (SalvageJobs.Enqueue, a rule's request).</param>
/// <param name="checkedTakes">Kiln's checked take runs here now (CheckedTakes.Available, read live).</param>
internal sealed class SalvageAutoRules(SalvageIntake intake, Func<SalvageReady> ready, Func<EntityId, PersonalSettings> settingsOf,
    Func<uint, SalvageKind> kindOf, Action<EntityId, SalvageItem> mark, Action<EntityId, SalvageItem> salvage, Func<bool> checkedTakes,
    Action<string> log)
{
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
        var atomic = checkedTakes();
        var step = SalvageRuling.Decide(now, item, SalvageRules.Parse(s.SalvageRules), kind, s.SalvageRuleAction, origin, atomic);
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
                        : origin == SalvageOrigin.Container ? "; out of a chest or corpse: marked, never salvaged by a rule"
                        : !atomic ? $"; Kiln has no checked take here (needs {CheckedTakes.KilnVersion} or newer): marked, never salvaged by a rule"
                        : ""));
                break;
        }
    }
}
