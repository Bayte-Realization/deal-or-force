// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeOpinionReview
{
    internal sealed class Notoriety
    {
        private const KernelId Id = KernelId.OpinionNotoriety;
        private const string Export = "dof_opinion_notoriety_v1";

        [StructLayout(LayoutKind.Sequential)]
        private struct WitnessPolicy
        {
            internal float Base, Threshold, NearKm, RegionKm, Neighbour, Near, Region, Ally, Friend, Rival, Ideology;

            internal WitnessPolicy(Defines d)
            {
                Base = d.WitnessBaseConcern;
                Threshold = d.WitnessThreshold;
                NearKm = d.WitnessNearKm;
                RegionKm = d.WitnessRegionKm;
                Neighbour = d.WitnessNeighbour;
                Near = d.WitnessNear;
                Region = d.WitnessRegion;
                Ally = d.WitnessAllyOfActor;
                Friend = d.WitnessFriendOfActor;
                Rival = d.WitnessRivalOfActor;
                Ideology = d.WitnessIdeologyWeight;
            }
        }

        [Flags]
        private enum Ties : uint { None = 0, Border = 1, Ally = 2, Friend = 4, Rival = 8 }

        [StructLayout(LayoutKind.Sequential)]
        private struct Observation
        {
            internal int First, Second;
            internal Ties Flags;
            internal float Worst, Kilometres;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Decision
        {
            internal int Remember;
            internal float Scale, Politics, Identity, Alignment;
        }

        private readonly NativeOpinionReview _review = new();
        private readonly Observation[] _rows = new Observation[Statecraft.NotorietySlice];
        private readonly Decision[] _decisions = new Decision[Statecraft.NotorietySlice];
        private int[] _seen = Array.Empty<int>();
        private int _generation;
        private HashSet<int> _powers;

        private static bool Resolve(out nint address)
        {
            address = 0;
            return Available &&
                NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, Export, out address);
        }

        internal static bool Enabled => Resolve(out _);

        internal bool TryProject(Campaign world, InternationalOrganizations.DefenceView defence,
            ReadOnlySpan<Statecraft.Witness> due)
        {
            if (due.IsEmpty || due.Length > _rows.Length || !Resolve(out var address)) return false;
            long pack = KernelTelemetry.Begin();
            if (!Prepare(world) || !Pack(world, defence, due))
            {
                KernelTelemetry.RecordFallback(Id, KernelFallbackReason.InvalidArgs, pack, due.Length);
                return false;
            }
            var weights = new WitnessPolicy(world.Defines);
            KernelTelemetry.EndPack(Id, pack);
            long start = KernelTelemetry.Begin();
            if (!Invoke(address, weights, due.Length))
            {
                KernelTelemetry.RecordFallback(Id, KernelFallbackReason.NativeError, start, due.Length);
                return false;
            }
            KernelTelemetry.RecordSuccess(Id, start, due.Length);
            start = KernelTelemetry.Begin();
            bool images = SocialMemory.ImagesEnabled(world);
            for (int i = 0; i < due.Length; i++)
                OpinionSystem.ApplyNotoriety(world, due[i].Relation, _decisions[i], images);
            KernelTelemetry.EndApply(Id, start);
            return true;
        }

        // A government or mod can change between slices without replacing the
        // country object. Cache each country only until this batch commits.
        private bool Prepare(Campaign world)
        {
            bool realigning = world.ElapsedDays > 365;
            if (!_review.Begin(world, realigning ? GeopoliticalCycle.CurrentEraRegime(world) : null)) return false;
            _powers = realigning ? AllianceSystem.GreatPowers(world) : null;
            if (_seen.Length < _review._slots) _seen = new int[_review._countries.Length];
            if (_generation == int.MaxValue)
            {
                Array.Clear(_seen);
                _generation = 0;
            }
            _generation++;
            return true;
        }

        private bool Include(Nation nation)
        {
            int id = nation.Id;
            if ((uint)id >= (uint)_review._slots) return false;
            if (_seen[id] == _generation) return true;
            var ideology = PoliticsCore.IdeologyOf(nation);
            if (ideology is null || !_review.Put(nation, ideology, _powers?.Contains(id) == true)) return false;
            _seen[id] = _generation;
            return true;
        }

        private bool Pack(Campaign world, InternationalOrganizations.DefenceView defence,
            ReadOnlySpan<Statecraft.Witness> due)
        {
            for (int i = 0; i < due.Length; i++)
            {
                ref readonly var item = ref due[i];
                var observer = item.Observer;
                var actor = item.Actor;
                if (!Include(actor) || !Include(observer)) return false;
                ref var row = ref _rows[i];
                row = new Observation { First = actor.Id, Second = observer.Id, Worst = item.Notoriety };
                if (item.Notoriety < 8f) continue;
                row.Flags = Commitments(item, defence);
                if (CampaignDiplomacy.SharesLandBorder(world, observer.MapIndex, actor.MapIndex))
                    row.Flags |= Ties.Border;
                else
                    row.Kilometres = AllianceSystem.CapitalKm(observer, actor);
            }
            return true;
        }

        private static Ties Commitments(in Statecraft.Witness item, InternationalOrganizations.DefenceView defence)
        {
            var a = item.Actor;
            var b = item.Observer;
            if (item.Relation.Stance == DiplomaticStance.Allied || SharesDefence(a, b, defence))
                return Ties.Ally;
            return item.Relation.Stance switch
            {
                DiplomaticStance.Friendly => Ties.Friend,
                DiplomaticStance.Rival or DiplomaticStance.AtWar => Ties.Rival,
                _ => Ties.None
            };
        }

        private static bool SharesDefence(Nation actor, Nation observer, InternationalOrganizations.DefenceView defence) =>
            actor.AnswersTo(observer.Id) || observer.AnswersTo(actor.Id) || defence.Contains(observer.Id, actor.Id);

        private unsafe bool Invoke(nint address, WitnessPolicy weights, int count)
        {
            var call = (delegate* unmanaged[Cdecl]<Policy*, WitnessPolicy*, Country*, int, Observation*, int, Decision*, int>)address;
            var policy = _review._policy;
            fixed (Country* countries = _review._countries)
            fixed (Observation* rows = _rows)
            fixed (Decision* decisions = _decisions)
                return call(&policy, &weights, countries, _review._slots, rows, count, decisions) == 0;
        }
    }
}
