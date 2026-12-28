// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Resident whole-stage Rust production engine wrapper backed by <c>dof_kernels</c>
/// (<c>dof_production_upload_catalog_v1</c> + <c>dof_production_eval_chunk_v1</c>).
/// Uploads the compiled <see cref="ProductionChains"/> recipe graph once per catalog version
/// and evaluates an entire parallel worker chunk of nations + states in a single FFI call,
/// preserving bit-identical IEEE-754 non-FMA parity with <see cref="ProductionChains"/> and
/// <see cref="ProductionMethods.ApplyRegionMethodDeltas"/>.
/// </summary>
public static partial class NativeProductionStage
{
    internal const int MaxNativeSlotCount = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct CompiledRecipeDesc
    {
        public ushort Good;
        public ushort Pad0;
        public uint OutStart;
        public uint OutEnd;
        public uint DemStart;
        public uint DemEnd;
        public uint NeedStart;
        public uint NeedEnd;
        public uint ShortfallStart;
        public uint ShortfallEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CompiledTermDesc
    {
        public float Weight;
        public uint FacStart;
        public ushort FacLen;
        public byte IsIntermediate;
        public byte Pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CompiledGoodFloor
    {
        public ushort Good;
        public ushort Pad0;
        public float Floor;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProductionMethodOp
    {
        public ushort Building;
        public ushort Good;
        public byte Kind;
        public byte Pad0;
        public byte Pad1;
        public byte Pad2;
        public float A;
        public float B;
        public float C;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProductionNationDesc
    {
        public uint StateStart;
        public uint StateEnd;
        public uint MethodOpStart;
        public uint MethodOpEnd;
        public int AllocConverted;
        public int AllocRawCiv;
        public int AllocConvMil;
        public int HasLines;
        public int HasMethodFactors;
        public float IncomeFactor;
        public float Projects;
        public float Divisions;
        public float DivisionsAtWar;
        public float Hulls;
        public float Gdp;
        public float ProdCapacity;
        public float ArmsProductivity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProductionStateDesc
    {
        public uint BldStart;
        public uint BldEnd;
        public uint DepStart;
        public uint DepEnd;
        public float PopM;
        public float Urban;
        public float Sol;
        public float OutFactor;
    }

    internal struct NationChunkInput
    {
        public Nation Nation;
        public MarketQuote?[] QuoteRow;
        public ProductionAllocation Allocation;
        public int StateStart;
        public int StateEnd;
        public float OutputFactor;
        public float Projects;
        public float Divisions;
        public float Hulls;
        public bool AtWar;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_production_upload_catalog_v1(
        uint version,
        uint slotCount,
        uint buildingKinds,
        uint commodityKinds,
        uint bldAgriculture,
        uint bldCivilian,
        uint bldInfrastructure,
        uint bldExtraction,
        uint bldArms,
        ushort* usedRaw,
        uint usedRawLen,
        ushort* usedStaffed,
        uint usedStaffedLen,
        ushort* usedDeposits,
        uint usedDepositsLen,
        CompiledRecipeDesc* regionalRecipes,
        uint regionalLen,
        CompiledRecipeDesc* nationalRecipes,
        uint nationalLen,
        CompiledTermDesc* terms,
        uint termsLen,
        ushort* termFactors,
        uint termFactorsLen,
        CompiledGoodFloor* needs,
        uint needsLen,
        CompiledGoodFloor* shortfalls,
        uint shortfallsLen);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_production_eval_chunk_v1(
        uint expectedCatalogVersion,
        uint goodStride,
        uint bldStride,
        ProductionNationDesc* nations,
        uint nationCount,
        ProductionStateDesc* states,
        uint stateCount,
        ushort* bldKind,
        int* bldRawCount,
        float* bldEffUnits,
        uint bldLen,
        ushort* depGood,
        float* depVal,
        uint depLen,
        float* methodFactors,
        uint methodFactorsLen,
        ProductionMethodOp* methodOps,
        uint methodOpsLen,
        float* lineCivFrac,
        float* lineMilFrac,
        uint lineFracLen,
        byte* quotePresent,
        float* quotePrice,
        float* quoteSat,
        float* quoteSupplyResp,
        uint quoteLen,
        float* outStateGross,
        float* outStateBurn,
        float* outNationProd,
        float* outNationDemand);

    private static readonly object UploadGate = new();
    private static int _uploadedVersion = -1;

    internal sealed class ChunkScratch
    {
        public ProductionNationDesc[] Nations = Array.Empty<ProductionNationDesc>();
        public ProductionStateDesc[] States = Array.Empty<ProductionStateDesc>();
        public ushort[] BldKind = Array.Empty<ushort>();
        public int[] BldRawCount = Array.Empty<int>();
        public float[] BldEffUnits = Array.Empty<float>();
        public ushort[] DepGood = Array.Empty<ushort>();
        public float[] DepVal = Array.Empty<float>();
        public float[] MethodFactors = Array.Empty<float>();
        public ProductionMethodOp[] MethodOps = Array.Empty<ProductionMethodOp>();
        public float[] LineCivFrac = Array.Empty<float>();
        public float[] LineMilFrac = Array.Empty<float>();
        public byte[] QuotePresent = Array.Empty<byte>();
        public float[] QuotePrice = Array.Empty<float>();
        public float[] QuoteSat = Array.Empty<float>();
        public float[] QuoteSupplyResp = Array.Empty<float>();
        public float[] OutStateGross = Array.Empty<float>();
        public float[] OutStateBurn = Array.Empty<float>();
        public float[] OutNationProd = Array.Empty<float>();
        public float[] OutNationDemand = Array.Empty<float>();

        public void EnsureSizes(int nationCount, int stateCount, int ng)
        {
            if (Nations.Length < nationCount) Nations = new ProductionNationDesc[Math.Max(nationCount + 8, 32)];
            if (States.Length < stateCount)
            {
                var cap = Math.Max(stateCount + 32, 128);
                States = new ProductionStateDesc[cap];
                OutStateGross = new float[cap];
                OutStateBurn = new float[cap];
            }
            if (QuotePresent.Length < ng)
            {
                var cap = Math.Max(ng + Math.Min(512, Array.MaxLength - ng), 512);
                QuotePresent = new byte[cap];
                QuotePrice = new float[cap];
                QuoteSat = new float[cap];
                QuoteSupplyResp = new float[cap];
                OutNationProd = new float[cap];
                OutNationDemand = new float[cap];
            }
        }

        public void EnsureLines(int count)
        {
            if (LineCivFrac.Length >= count) return;
            LineCivFrac = new float[QuotePresent.Length];
            LineMilFrac = new float[QuotePresent.Length];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureBldCapacity(int needed)
        {
            if (BldKind.Length >= needed) return;
            var cap = Math.Max(needed, BldKind.Length == 0 ? 512 : BldKind.Length * 2);
            Array.Resize(ref BldKind, cap);
            Array.Resize(ref BldRawCount, cap);
            Array.Resize(ref BldEffUnits, cap);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureDepCapacity(int needed)
        {
            if (DepGood.Length >= needed) return;
            var cap = Math.Max(needed, DepGood.Length == 0 ? 512 : DepGood.Length * 2);
            Array.Resize(ref DepGood, cap);
            Array.Resize(ref DepVal, cap);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureMethodOpCapacity(int needed)
        {
            if (MethodOps.Length >= needed) return;
            var cap = Math.Max(needed, MethodOps.Length == 0 ? 64 : MethodOps.Length * 2);
            Array.Resize(ref MethodOps, cap);
        }

        /// <summary>A worker owns its buffers. The call borrows campaign objects only
        /// until native evaluation and writeback are both complete.</summary>
        internal bool TryEvaluateChunk(Campaign campaign, ReadOnlySpan<NationChunkInput> nations,
            ReadOnlySpan<ScenarioState> states, int stride)
        {
            if (nations.IsEmpty) return true;
            // The legacy ABI takes integer level counts for method-specific extra
            // inputs and bonus outputs. Keep fractional method bills in managed code.
            foreach (ref readonly var input in nations)
            {
                if (input.Nation.ActiveProductionMethods is not { Count: > 0 } ||
                    ProductionMethods.ActiveFor(input.Nation, BuildingKind.CivilianIndustry) is not { IsDefault: false }) continue;
                for (int i = input.StateStart; i < input.StateEnd; i++)
                    if (states[i].CivilianLevelSize > 0f)
                        return Fail(KernelFallbackReason.ThresholdSkipped, states.Length);
            }
            if (!NativeKernelsLoader.EnableProductionStageDefault)
                return Fail(KernelFallbackReason.FlagDisabled, states.Length);
            if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage))
                return Fail(KernelFallbackReason.NoCapability, states.Length);
            if (stride <= 0 || stride > ushort.MaxValue)
                return Fail(KernelFallbackReason.InvalidArgs, states.Length);

            var catalog = ProductionChains.GetCompiledSnapshot(ProductionChains.Secondary(campaign));
            if (!Supported(catalog, nations.Length, stride))
                return Fail(KernelFallbackReason.InvalidArgs, states.Length);
            if (!EnsureCatalogUploaded(catalog))
                return Fail(KernelFallbackReason.NativeError, states.Length);

            var timer = KernelTelemetry.Begin();
            EnsureSizes(nations.Length, states.Length, nations.Length * stride);
            var batch = new Batch(this, campaign, catalog, stride);
            batch.Pack(nations, states);
            KernelTelemetry.EndPack(KernelId.ProductionStage, timer);

            if (!batch.Evaluate(nations.Length, states.Length)) return false;
            timer = KernelTelemetry.Begin();
            Apply(nations, states, stride);
            KernelTelemetry.EndApply(KernelId.ProductionStage, timer);
            return true;
        }

        private static bool Supported(ProductionChains.CompiledCatalogSnapshot catalog, int count, int stride)
        {
            if (!catalog.IsNativeCompatible) return false;
            if (catalog.RegionalRecipes.Length == 0 && catalog.NationalRecipes.Length == 0) return false;
            return count <= Array.MaxLength / Math.Max(stride, catalog.BuildingKinds);
        }

        private static bool Fail(KernelFallbackReason reason, int stateCount)
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, reason, elements: stateCount);
            return false;
        }

        private void Apply(ReadOnlySpan<NationChunkInput> nations, ReadOnlySpan<ScenarioState> states, int stride)
        {
            for (int i = 0; i < states.Length; i++)
            {
                states[i].RegionalOutputValue = OutStateGross[i];
                states[i].RegionalIntermediateBurn = OutStateBurn[i];
            }
            for (int i = 0; i < nations.Length; i++)
            {
                var row = nations[i].QuoteRow;
                int start = i * stride;
                int limit = Math.Min(stride, row.Length);
                for (int g = 0; g < limit; g++)
                {
                    if (row[g] is not { } quote) continue;
                    quote.Production = OutNationProd[start + g];
                    quote.Demand = OutNationDemand[start + g];
                }
            }
        }
    }

    private static unsafe bool EnsureCatalogUploaded(ProductionChains.CompiledCatalogSnapshot snap)
    {
        if (Volatile.Read(ref _uploadedVersion) == snap.Version)
            return true;

        lock (UploadGate)
        {
            if (Volatile.Read(ref _uploadedVersion) == snap.Version)
                return true;

            fixed (ushort* pRaw = snap.UsedRaw)
            fixed (ushort* pStaffed = snap.UsedStaffed)
            fixed (ushort* pDep = snap.UsedDeposits)
            fixed (CompiledRecipeDesc* pReg = snap.RegionalRecipes)
            fixed (CompiledRecipeDesc* pNat = snap.NationalRecipes)
            fixed (CompiledTermDesc* pTerms = snap.Terms)
            fixed (ushort* pFactors = snap.TermFactors)
            fixed (CompiledGoodFloor* pNeeds = snap.Needs)
            fixed (CompiledGoodFloor* pShortfalls = snap.Shortfalls)
            {
                var rc = dof_production_upload_catalog_v1(
                    (uint)snap.Version,
                    (uint)snap.SlotCount,
                    (uint)snap.BuildingKinds,
                    (uint)snap.CommodityKinds,
                    (uint)BuildingKind.Agriculture,
                    (uint)BuildingKind.CivilianIndustry,
                    (uint)BuildingKind.Infrastructure,
                    (uint)BuildingKind.ExtractionIndustry,
                    (uint)BuildingKind.ArmsIndustry,
                    pRaw, (uint)snap.UsedRaw.Length,
                    pStaffed, (uint)snap.UsedStaffed.Length,
                    pDep, (uint)snap.UsedDeposits.Length,
                    pReg, (uint)snap.RegionalRecipes.Length,
                    pNat, (uint)snap.NationalRecipes.Length,
                    pTerms, (uint)snap.Terms.Length,
                    pFactors, (uint)snap.TermFactors.Length,
                    pNeeds, (uint)snap.Needs.Length,
                    pShortfalls, (uint)snap.Shortfalls.Length);
                if (rc != 0)
                    return false;

                Volatile.Write(ref _uploadedVersion, snap.Version);
                return true;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BaseEnergyLoad(BuildingKind kind) => kind switch
    {
        BuildingKind.CivilianIndustry => 0.814f,
        BuildingKind.Smelter => 1.60f,
        BuildingKind.ChemicalPlant => 0.80f,
        BuildingKind.ElectronicsPlant => 0.60f,
        BuildingKind.Refinery => 0.45f,
        BuildingKind.ArmsIndustry => 0.50f,
        BuildingKind.ExtractionIndustry => 0.35f,
        BuildingKind.Agriculture => 0.20f,
        _ => 0.30f
    };

    // One stack-local cursor for the flat inputs. Counts start afresh even
    // when the worker just evaluated a much larger or differently modded world.
    private ref struct Batch
    {
        private readonly ChunkScratch _work;
        private readonly Campaign _campaign;
        private readonly ProductionChains.CompiledCatalogSnapshot _catalog;
        private readonly int _stride;
        private readonly Defines _defines;
        private readonly Defines _fillDefines;
        private int _nationCount, _buildings, _deposits, _operations;
        private bool _hasLines, _hasMethods;

        internal Batch(ChunkScratch scratch, Campaign campaign,
            ProductionChains.CompiledCatalogSnapshot catalog, int stride)
        {
            _work = scratch;
            _campaign = campaign;
            _catalog = catalog;
            _stride = stride;
            _defines = campaign.Defines;
            // Keep FillRegion's per-thread scaling rules (see #1537).
            _fillDefines = ProductionChains.Defines;
        }

        internal void Pack(ReadOnlySpan<NationChunkInput> nations, ReadOnlySpan<ScenarioState> states)
        {
            _nationCount = nations.Length;
            for (int i = 0; i < nations.Length; i++)
                ReadNation(i, in nations[i], states);
        }

        private void ReadNation(int index, in NationChunkInput input, ReadOnlySpan<ScenarioState> states)
        {
            var nation = input.Nation;
            int offset = index * _stride;
            ReadQuotes(in input, offset);
            bool lines = nation.ProductionLines.Count != 0;
            if (lines) ReadLines(input.Allocation, offset);
            bool methods = nation.ActiveProductionMethods is { Count: > 0 };
            int first = _operations;
            if (methods)
            {
                ReadFactors(nation, index);
                ReadMethods(in input, offset);
            }

            var income = nation.IncomeFactor;
            _work.Nations[index] = new ProductionNationDesc
            {
                StateStart = (uint)input.StateStart,
                StateEnd = (uint)input.StateEnd,
                MethodOpStart = (uint)first,
                MethodOpEnd = (uint)_operations,
                AllocConverted = input.Allocation.Converted,
                AllocRawCiv = input.Allocation.RawCivilian,
                AllocConvMil = input.Allocation.ConvertedMilitary,
                HasLines = lines ? 1 : 0,
                HasMethodFactors = methods ? 1 : 0,
                IncomeFactor = float.IsFinite(income) && income > 0f ? income : 1f,
                Projects = input.Projects,
                Divisions = input.Divisions,
                DivisionsAtWar = input.AtWar ? input.Divisions : 0f,
                Hulls = input.Hulls,
                Gdp = nation.Gdp,
                ProdCapacity = ProductionCapacity.Of(nation),
                ArmsProductivity = M.Clamp(nation.Productivity, .55f, 1.55f)
            };
            for (int i = input.StateStart; i < input.StateEnd; i++)
                ReadState(i, states[i], nation, input.OutputFactor);
        }

        private readonly void ReadQuotes(in NationChunkInput input, int offset)
        {
            var row = input.QuoteRow;
            var needs = _catalog.GoodNeedsSupplyResponse;
            var work = _work;
            for (int g = 0; g < _stride; g++)
            {
                int slot = offset + g;
                if (g >= row.Length || row[g] is not { } quote)
                {
                    work.QuotePresent[slot] = 0;
                    continue;
                }
                work.QuotePresent[slot] = 1;
                work.QuotePrice[slot] = quote.Price;
                work.QuoteSat[slot] = quote.Satisfaction;
                work.QuoteSupplyResp[slot] = g < needs.Length && needs[g]
                    ? ProductionChains.SupplyResponse(input.Nation, quote, _defines) : 1f;
            }
        }

        private void ReadLines(ProductionAllocation allocation, int offset)
        {
            if (!_hasLines)
            {
                _work.EnsureLines(_nationCount * _stride);
                _hasLines = true;
            }
            foreach (var g in _catalog.RegionalGoods)
            {
                if (g >= _stride) continue;
                _work.LineCivFrac[offset + g] = allocation.Fraction((Commodity)g, ProductionPool.Civilian);
                _work.LineMilFrac[offset + g] = allocation.Fraction((Commodity)g, ProductionPool.Military);
            }
        }

        private void ReadFactors(Nation nation, int index)
        {
            int width = _catalog.BuildingKinds;
            int offset = index * width;
            if (!_hasMethods)
            {
                int required = _nationCount * width;
                if (_work.MethodFactors.Length < required)
                    _work.MethodFactors = new float[Math.Max(required, 256)];
                _hasMethods = true;
            }
            foreach (var kind in _catalog.UsedStaffed)
                _work.MethodFactors[offset + kind] =
                    ProductionMethods.EffectiveOutputFactor(nation, (BuildingKind)kind);
            _work.MethodFactors[offset + (int)BuildingKind.ExtractionIndustry] =
                ProductionMethods.EffectiveOutputFactor(nation, BuildingKind.ExtractionIndustry);
        }

        private readonly bool Present(int offset, int good) =>
            (uint)good < (uint)_stride && _work.QuotePresent[offset + good] != 0;

        private void ReadMethods(in NationChunkInput input, int offset)
        {
            foreach (var entry in input.Nation.ActiveProductionMethods)
            {
                var method = ProductionMethods.Find(entry.Value);
                if (method is null || method.IsDefault) continue;
                int building = (int)method.Building;
                if ((uint)building >= (uint)_catalog.BuildingKinds || building > ushort.MaxValue) continue;
                ReadInputs(method, offset);
                if (method.BonusOutputs.Length != 0) ReadBonuses(method, in input, offset);
            }
        }

        private void ReadInputs(ProductionMethodDefinition method, int offset)
        {
            var building = (ushort)method.Building;
            if (method.EnergyMultiplier != 1f && Present(offset, (int)Commodity.Energy))
                Add(new ProductionMethodOp
                {
                    Building = building, Good = (ushort)Commodity.Energy, Kind = 0,
                    A = BaseEnergyLoad(method.Building), B = method.EnergyMultiplier - 1f
                });
            foreach (var (good, amount) in method.ExtraInputs)
                if (Present(offset, (int)good))
                    Add(new ProductionMethodOp { Building = building, Good = (ushort)good, Kind = 1, A = amount });
        }

        private void ReadBonuses(ProductionMethodDefinition method, in NationChunkInput input, int offset)
        {
            float supply = 1f;
            foreach (var (good, floor) in method.Needs)
            {
                float met = Present(offset, (int)good) ? M.Clamp01(_work.QuoteSat[offset + (int)good]) : 1f;
                supply *= floor + (1f - floor) * met;
            }
            var needs = _catalog.GoodNeedsSupplyResponse;
            foreach (var (good, amount) in method.BonusOutputs)
            {
                int g = (int)good;
                if (!Present(offset, g)) continue;
                float response = g < needs.Length && needs[g]
                    ? _work.QuoteSupplyResp[offset + g]
                    : ProductionChains.SupplyResponse(input.Nation, input.QuoteRow[g]!, _defines);
                Add(new ProductionMethodOp
                {
                    Building = (ushort)method.Building, Good = (ushort)g, Kind = 2,
                    A = amount, B = supply, C = response
                });
            }
        }

        private void Add(ProductionMethodOp operation)
        {
            _work.EnsureMethodOpCapacity(_operations + 1);
            _work.MethodOps[_operations++] = operation;
        }

        private void ReadState(int index, ScenarioState state, Nation nation, float factor)
        {
            int buildings = _buildings, deposits = _deposits;
            var scale = new EconomyValueAdded.BuildingScale(state, _fillDefines);
            var work = _work;
            work.EnsureBldCapacity(_buildings + state.Buildings.Count);
            foreach (var (kind, count) in state.Buildings)
            {
                if (count <= 0 || (uint)kind >= (uint)_catalog.BuildingKinds) continue;
                work.BldKind[_buildings] = (ushort)kind;
                work.BldRawCount[_buildings] = count;
                work.BldEffUnits[_buildings++] = scale.EffectiveUnits(kind, count);
            }
            work.EnsureDepCapacity(_deposits + state.ResourceDeposits.Count);
            foreach (var (good, value) in state.ResourceDeposits)
            {
                if (value == 0f || (uint)good >= (uint)_catalog.CommodityKinds) continue;
                work.DepGood[_deposits] = (ushort)good;
                work.DepVal[_deposits++] = value;
            }
            work.States[index] = new ProductionStateDesc
            {
                BldStart = (uint)buildings, BldEnd = (uint)_buildings,
                DepStart = (uint)deposits, DepEnd = (uint)_deposits,
                PopM = state.Population / 1_000_000f,
                Urban = state.Urbanization, Sol = state.StandardOfLiving,
                OutFactor = factor * WarDamage.OutputFactor(_campaign, nation, state) *
                    HeldRegions.WorkedAt(_campaign, nation, state)
            };
        }

        internal readonly unsafe bool Evaluate(int nationCount, int stateCount)
        {
            var scratch = _work;
            var snap = _catalog;
            var goodStride = _stride;
            var bldStride = snap.BuildingKinds;
            var ng = nationCount * goodStride;
            var linesUsed = _hasLines ? ng : 0;
            var factorsUsed = _hasMethods ? nationCount * bldStride : 0;
            var bldUsed = _buildings;
            var depUsed = _deposits;
            var mopUsed = _operations;
            var tFfi = KernelTelemetry.Begin();
            int rc;
            fixed (ProductionNationDesc* pNations = scratch.Nations)
            fixed (ProductionStateDesc* pStates = scratch.States)
            fixed (ushort* pBldKind = scratch.BldKind)
            fixed (int* pBldRaw = scratch.BldRawCount)
            fixed (float* pBldEff = scratch.BldEffUnits)
            fixed (ushort* pDepGood = scratch.DepGood)
            fixed (float* pDepVal = scratch.DepVal)
            fixed (float* pMethodF = scratch.MethodFactors)
            fixed (ProductionMethodOp* pMethodOps = scratch.MethodOps)
            fixed (float* pLineCiv = scratch.LineCivFrac)
            fixed (float* pLineMil = scratch.LineMilFrac)
            fixed (byte* pQPresent = scratch.QuotePresent)
            fixed (float* pQPrice = scratch.QuotePrice)
            fixed (float* pQSat = scratch.QuoteSat)
            fixed (float* pQSr = scratch.QuoteSupplyResp)
            fixed (float* pOutGross = scratch.OutStateGross)
            fixed (float* pOutBurn = scratch.OutStateBurn)
            fixed (float* pOutProd = scratch.OutNationProd)
            fixed (float* pOutDem = scratch.OutNationDemand)
            {
                rc = dof_production_eval_chunk_v1(
                    (uint)snap.Version,
                    (uint)goodStride,
                    (uint)bldStride,
                    pNations, (uint)nationCount,
                    pStates, (uint)stateCount,
                    pBldKind, pBldRaw, pBldEff, (uint)bldUsed,
                    pDepGood, pDepVal, (uint)depUsed,
                    pMethodF, (uint)factorsUsed,
                    pMethodOps, (uint)mopUsed,
                    pLineCiv, pLineMil, (uint)linesUsed,
                    pQPresent, pQPrice, pQSat, pQSr, (uint)ng,
                    pOutGross, pOutBurn, pOutProd, pOutDem);
            }

            if (rc != 0)
            {
                if (rc == -10) Volatile.Write(ref _uploadedVersion, -1);
                KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.NativeError, tFfi, stateCount);
                return false;
            }
            KernelTelemetry.RecordSuccess(KernelId.ProductionStage, tFfi, stateCount);
            return true;
        }
    }
}
