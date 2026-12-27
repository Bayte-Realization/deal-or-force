using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation.Controls
{
    public enum BatchActionKind
    {
        Construction,
        Recruitment,
        Budget
    }

    public sealed class RecruitmentUndoItem
    {
        public int OrderId { get; set; }
        public int StateMapIndex { get; set; }
        public int CreatedDay { get; set; }
        public bool WasStockpilesSeeded { get; set; }
        public Dictionary<string, float> StockpileRefunds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public float StabilityDelta { get; set; }
        public float RadicalismDelta { get; set; }
        public float LivingDelta { get; set; }
    }

    public sealed class PolicyRateUndoItem
    {
        public string LineId { get; set; } = "";
        public float PreviousRate { get; set; }
        public bool WasImplicit { get; set; }
    }

    public sealed class BatchUndoRecord
    {
        public long Serial { get; set; }
        public int IssuerId { get; init; }
        public BatchActionKind Kind { get; init; }
        public int RegionCount { get; init; }
        public int ItemCount { get; init; }
        public float TotalCost { get; init; }
        public string LabelKey { get; init; } = "";
        [JsonIgnore]
        public string SummaryText => Kind == BatchActionKind.Budget
            ? Loc.Format("batch.budget.adjusted", ItemCount)
            : Loc.Format("{0} × {1}", ItemCount, Loc.Get(LabelKey));
        public List<int> ConstructionIds { get; init; } = new();
        public List<RecruitmentUndoItem> RecruitmentItems { get; init; } = new();
        public List<PolicyRateUndoItem> PolicyRates { get; init; } = new();
    }

    // Only the simulation creates receipts. They accompany network snapshots so that a
    // player reconnecting before an undo can apply the same order as the other seats.
    internal sealed class BatchJournal
    {
        public long Serial { get; set; }
        public Dictionary<int, BatchUndoRecord> ByIssuer { get; init; } = new();
    }

    public static class BatchActionUndo
    {
        public static event Action<Campaign> Changed;

        public static BatchUndoRecord Peek(Campaign campaign, int playerId)
        {
            if (campaign is null || !campaign.Batches.ByIssuer.TryGetValue(playerId, out var rec)) return null;
            return HasUndoableEntries(campaign, rec) ? rec : null;
        }

        public static bool CanUndo(Campaign campaign, int playerId) => Peek(campaign, playerId) is not null;

        private static bool HasUndoableEntries(Campaign campaign, BatchUndoRecord rec) => rec.Kind switch
        {
            BatchActionKind.Construction => rec.ConstructionIds.Any(id =>
                UndoBatchActionCommand.UnstartedSite(campaign, rec.IssuerId, id) is not null),
            BatchActionKind.Recruitment => rec.RecruitmentItems.Any(item =>
                UndoBatchActionCommand.UnstartedOrder(campaign, rec.IssuerId, item.OrderId) is not null),
            BatchActionKind.Budget => rec.PolicyRates.Count > 0,
            _ => false
        };

        internal static void Record(Campaign campaign, BatchUndoRecord receipt)
        {
            receipt.Serial = ++campaign.Batches.Serial;
            campaign.Batches.ByIssuer[receipt.IssuerId] = receipt;
            Changed?.Invoke(campaign);
        }

        internal static void Forget(Campaign campaign, int issuer)
        {
            if (campaign.Batches.ByIssuer.Remove(issuer)) Changed?.Invoke(campaign);
        }

        // A later order expires only the issuer's receipt, never another human seat's.
        public static void OnCommandApplied(Campaign campaign, ICampaignCommand command)
        {
            if (command is null or BatchOrderCommand or UndoBatchActionCommand) return;
            if (campaign?.Batches.ByIssuer.Count > 0) Forget(campaign, command.IssuerId);
        }

        public static UndoBatchActionCommand CreateUndoCommand(Campaign campaign, int playerId)
        {
            var rec = Peek(campaign, playerId);
            return rec is null ? null : new() { IssuerId = playerId, Kind = rec.Kind, Serial = rec.Serial };
        }

        public static void Clear(Campaign campaign)
        {
            if (campaign?.Player is not { } player || Peek(campaign, player.Id) is not { } rec) return;
            Submit(campaign, new UndoBatchActionCommand
            {
                IssuerId = player.Id, Kind = rec.Kind, Serial = rec.Serial, Dismiss = true
            });
        }

        public static bool TryUndo(Campaign campaign, int playerId, out UndoBatchActionCommand executed)
        {
            executed = CreateUndoCommand(campaign, playerId);
            if (executed is null) return false;
            Submit(campaign, executed);
            return executed.AwaitingHost || executed.UndoneCount > 0;
        }

        private static void Submit(Campaign campaign, ICampaignCommand command)
        {
            campaign.Commands.Enqueue(command);
            campaign.Commands.ApplyAll(campaign);
        }

        private static int[] Scope(IReadOnlyList<ScenarioState> regions) =>
            regions?.Where(s => s is not null).Select(s => s.MapIndex).Distinct().ToArray();

        public static EverywhereBuildPlan ExecuteEverywhereConstruction(Campaign campaign, Nation nation,
            IReadOnlyList<ScenarioState> regions, BuildingKind kind, int multiplierPerRegion)
        {
            if (campaign is null || nation is null)
                return QuickAmountRules.PlanEverywhereConstruction(campaign, nation, regions, kind, multiplierPerRegion);
            var order = new BatchOrderCommand
            {
                IssuerId = nation.Id, Kind = BatchActionKind.Construction, Regions = Scope(regions),
                Building = kind, Count = multiplierPerRegion
            };
            Submit(campaign, order);
            return order.Build;
        }

        public static EverywhereRecruitPlan ExecuteEverywhereRecruitment(Campaign campaign, Nation nation,
            IReadOnlyList<ScenarioState> regions, string templateId, MobilisationMode mode,
            int quarterOrCount, bool isQuarter, bool allowDeficit = false)
        {
            if (campaign is null || nation is null)
                return QuickAmountRules.PlanEverywhereRecruitment(campaign, nation, regions, templateId, mode, quarterOrCount, isQuarter, allowDeficit);
            var order = new BatchOrderCommand
            {
                IssuerId = nation.Id, Kind = BatchActionKind.Recruitment, Regions = Scope(regions),
                TemplateId = templateId, Mode = mode, Count = quarterOrCount, IsQuarter = isQuarter, AllowDeficit = allowDeficit
            };
            Submit(campaign, order);
            return order.Recruits;
        }

        public static ZeroBudgetPlan ExecuteZeroBudget(Campaign campaign, Nation nation, bool adjustTaxes)
        {
            if (campaign is null || nation is null) return QuickAmountRules.PlanBalanceToZero(campaign, nation, adjustTaxes);
            var order = new BatchOrderCommand { IssuerId = nation.Id, Kind = BatchActionKind.Budget, AdjustTaxes = adjustTaxes };
            Submit(campaign, order);
            return order.Budget;
        }
    }
}

namespace DealOrForce.Simulation
{
    public sealed partial class Campaign
    {
        internal Controls.BatchJournal Batches = new();
    }
}
