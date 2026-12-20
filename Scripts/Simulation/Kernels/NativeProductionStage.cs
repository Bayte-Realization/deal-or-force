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

    private sealed class ChunkScratch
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

        public void EnsureSizes(int nationCount, int stateCount, int ng, int nb)
        {
            if (Nations.Length < nationCount) Nations = new ProductionNationDesc[Math.Max(nationCount, 32)];
            if (States.Length < stateCount)
            {
                var cap = Math.Max(stateCount, 128);
                States = new ProductionStateDesc[cap];
                OutStateGross = new float[cap];
                OutStateBurn = new float[cap];
            }
            if (QuotePresent.Length < ng)
            {
                var cap = Math.Max(ng, 512);
                QuotePresent = new byte[cap];
                QuotePrice = new float[cap];
                QuoteSat = new float[cap];
                QuoteSupplyResp = new float[cap];
                OutNationProd = new float[cap];
                OutNationDemand = new float[cap];
                LineCivFrac = new float[cap];
                LineMilFrac = new float[cap];
            }
            if (MethodFactors.Length < nb)
                MethodFactors = new float[Math.Max(nb, 256)];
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
    }

    [ThreadStatic] private static ChunkScratch? _scratch;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BaseFuelLoad(BuildingKind kind, Commodity good) => (kind, good) switch
    {
        (BuildingKind.PowerPlant, Commodity.Coal) => 2.129f,
        (BuildingKind.PowerPlant, Commodity.NaturalGas) => 0.836f,
        (BuildingKind.Smelter, Commodity.Coal) => 0.601f,
        (BuildingKind.CivilianIndustry, Commodity.Coal) => 1.302f,
        (BuildingKind.Refinery, Commodity.Oil) => 1.00f,
        _ => 0.25f
    };

    /// <summary>
    /// Evaluates a whole parallel chunk of nations + states via a single resident Rust FFI call.
    /// Returns <c>true</c> if handled natively (all state outputs and quote Production/Demand applied);
    /// returns <c>false</c> when disabled, unsupported, or on native error so caller falls back to C#.
    /// </summary>
    internal static unsafe bool TryEvaluateChunk(
        Campaign campaign,
        ReadOnlySpan<NationChunkInput> nationInputs,
        ReadOnlySpan<ScenarioState> flatStates,
        int goodStride)
    {
        var nationCount = nationInputs.Length;
        var stateCount = flatStates.Length;
        if (nationCount == 0) return true;

        if (!NativeKernelsLoader.EnableProductionStageDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.FlagDisabled, 0, stateCount);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage))
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.NoCapability, 0, stateCount);
            return false;
        }
        if (goodStride <= 0 || goodStride > ushort.MaxValue)
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.InvalidArgs, 0, stateCount);
            return false;
        }

        var snap = ProductionChains.GetCompiledSnapshot(ProductionChains.Secondary(campaign));
        if (!snap.IsNativeCompatible || snap.RegionalRecipes.Length == 0 && snap.NationalRecipes.Length == 0)
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.InvalidArgs, 0, stateCount);
            return false;
        }
        if (!EnsureCatalogUploaded(snap))
        {
            KernelTelemetry.RecordFallback(KernelId.ProductionStage, KernelFallbackReason.NativeError, 0, stateCount);
            return false;
        }

        var tPack = KernelTelemetry.Begin();
        var scratch = _scratch ??= new ChunkScratch();
        var buildingKinds = snap.BuildingKinds;
        var commodityKinds = snap.CommodityKinds;
        var bldStride = buildingKinds;
        var ng = nationCount * goodStride;
        var nb = nationCount * bldStride;
        scratch.EnsureSizes(nationCount, stateCount, ng, nb);

        var defines = campaign.Defines;
        // Mirror ProductionChains.FillRegion's [ThreadStatic] _defines rule exactly (see #1537).
        var fillDefines = ProductionChains.Defines;

        var goodNeedsSr = snap.GoodNeedsSupplyResponse;
        var usedStaffed = snap.UsedStaffed;
        var regGoods = snap.RegionalGoods;

        var bldUsed = 0;
        var depUsed = 0;
        var mopUsed = 0;

        for (var ni = 0; ni < nationCount; ni++)
        {
            ref readonly var inp = ref nationInputs[ni];
            var nation = inp.Nation;
            var quoteRow = inp.QuoteRow;
            var gOff = ni * goodStride;
            var bOff = ni * bldStride;

            // Pack quotes for this nation directly from cached dense quoteRow (zero dict probes).
            var rowLen = quoteRow.Length;
            for (var g = 0; g < goodStride; g++)
            {
                var q = g < rowLen ? quoteRow[g] : null;
                if (q is null)
                {
                    scratch.QuotePresent[gOff + g] = 0;
                    scratch.QuotePrice[gOff + g] = 0f;
                    scratch.QuoteSat[gOff + g] = 0f;
                    scratch.QuoteSupplyResp[gOff + g] = 1f;
                }
                else
                {
                    scratch.QuotePresent[gOff + g] = 1;
                    scratch.QuotePrice[gOff + g] = q.Price;
                    scratch.QuoteSat[gOff + g] = q.Satisfaction;
                    scratch.QuoteSupplyResp[gOff + g] =
                        (uint)g < (uint)goodNeedsSr.Length && goodNeedsSr[g]
                            ? ProductionChains.SupplyResponse(nation, q, defines)
                            : 1f;
                }
            }

            // Pack production lines once per nation (only when nation has active lines).
            var hasLines = nation.ProductionLines.Count > 0;
            if (hasLines)
            {
                var alloc = inp.Allocation;
                for (var ri = 0; ri < regGoods.Length; ri++)
                {
                    var g = regGoods[ri];
                    if (g < goodStride)
                    {
                        var commodity = (Commodity)g;
                        scratch.LineCivFrac[gOff + g] = alloc.Fraction(commodity, ProductionPool.Civilian);
                        scratch.LineMilFrac[gOff + g] = alloc.Fraction(commodity, ProductionPool.Military);
                    }
                }
            }

            // Pack active production methods once per nation (only when ActiveProductionMethods.Count > 0).
            var hasMethods = nation.ActiveProductionMethods is { Count: > 0 };
            var mopStart = mopUsed;
            if (hasMethods)
            {
                for (var ui = 0; ui < usedStaffed.Length; ui++)
                {
                    var k = usedStaffed[ui];
                    scratch.MethodFactors[bOff + k] = ProductionMethods.EffectiveOutputFactor(nation, (BuildingKind)k);
                }
                var extIdx = (int)BuildingKind.ExtractionIndustry;
                scratch.MethodFactors[bOff + extIdx] =
                    ProductionMethods.EffectiveOutputFactor(nation, BuildingKind.ExtractionIndustry);

                foreach (var entry in nation.ActiveProductionMethods)
                {
                    var method = ProductionMethods.Find(entry.Value);
                    if (method is null || method.IsDefault) continue;
                    var bldIdx = (int)method.Building;
                    if ((uint)bldIdx >= (uint)buildingKinds || bldIdx > ushort.MaxValue) continue;

                    if (method.EnergyMultiplier != 1f)
                    {
                        var eg = (int)Commodity.Energy;
                        if (eg < goodStride && scratch.QuotePresent[gOff + eg] != 0)
                        {
                            scratch.EnsureMethodOpCapacity(mopUsed + 1);
                            scratch.MethodOps[mopUsed++] = new ProductionMethodOp
                            {
                                Building = (ushort)bldIdx,
                                Good = (ushort)eg,
                                Kind = 0,
                                A = BaseEnergyLoad(method.Building),
                                B = method.EnergyMultiplier - 1f,
                                C = 0f
                            };
                        }
                    }

                    var extraInputs = method.ExtraInputs;
                    for (var i = 0; i < extraInputs.Length; i++)
                    {
                        var (good, perBuilding) = extraInputs[i];
                        var gi = (int)good;
                        if ((uint)gi < (uint)goodStride && scratch.QuotePresent[gOff + gi] != 0)
                        {
                            scratch.EnsureMethodOpCapacity(mopUsed + 1);
                            scratch.MethodOps[mopUsed++] = new ProductionMethodOp
                            {
                                Building = (ushort)bldIdx,
                                Good = (ushort)gi,
                                Kind = 1,
                                A = perBuilding,
                                B = 0f,
                                C = 0f
                            };
                        }
                    }

                    var scales = method.DemandScales;
                    for (var i = 0; i < scales.Length; i++)
                    {
                        var (good, scale) = scales[i];
                        var baseLoad = BaseFuelLoad(method.Building, good);
                        var gi = (int)good;
                        if (baseLoad > 0f && (uint)gi < (uint)goodStride && scratch.QuotePresent[gOff + gi] != 0)
                        {
                            scratch.EnsureMethodOpCapacity(mopUsed + 1);
                            scratch.MethodOps[mopUsed++] = new ProductionMethodOp
                            {
                                Building = (ushort)bldIdx,
                                Good = (ushort)gi,
                                Kind = 0,
                                A = baseLoad,
                                B = scale - 1f,
                                C = 0f
                            };
                        }
                    }

                    var bonuses = method.BonusOutputs;
                    if (bonuses.Length > 0)
                    {
                        var supply = 1f;
                        var mNeeds = method.Needs;
                        for (var i = 0; i < mNeeds.Length; i++)
                        {
                            var (ngGood, nf) = mNeeds[i];
                            var ngIdx = (int)ngGood;
                            var sat = (uint)ngIdx < (uint)goodStride && scratch.QuotePresent[gOff + ngIdx] != 0
                                ? M.Clamp01(scratch.QuoteSat[gOff + ngIdx])
                                : 1f;
                            supply *= nf + (1f - nf) * sat;
                        }
                        for (var i = 0; i < bonuses.Length; i++)
                        {
                            var (good, perBuilding) = bonuses[i];
                            var gi = (int)good;
                            if ((uint)gi < (uint)goodStride && scratch.QuotePresent[gOff + gi] != 0)
                            {
                                var sr = (uint)gi < (uint)goodNeedsSr.Length && goodNeedsSr[gi]
                                    ? scratch.QuoteSupplyResp[gOff + gi]
                                    : ProductionChains.SupplyResponse(nation, quoteRow[gi]!, defines);
                                scratch.EnsureMethodOpCapacity(mopUsed + 1);
                                scratch.MethodOps[mopUsed++] = new ProductionMethodOp
                                {
                                    Building = (ushort)bldIdx,
                                    Good = (ushort)gi,
                                    Kind = 2,
                                    A = perBuilding,
                                    B = supply,
                                    C = sr
                                };
                            }
                        }
                    }
                }
            }
            var mopEnd = mopUsed;

            var incomeFactor = float.IsFinite(nation.IncomeFactor) && nation.IncomeFactor > 0f
                ? nation.IncomeFactor
                : 1f;

            scratch.Nations[ni] = new ProductionNationDesc
            {
                StateStart = (uint)inp.StateStart,
                StateEnd = (uint)inp.StateEnd,
                MethodOpStart = (uint)mopStart,
                MethodOpEnd = (uint)mopEnd,
                AllocConverted = inp.Allocation.Converted,
                AllocRawCiv = inp.Allocation.RawCivilian,
                AllocConvMil = inp.Allocation.ConvertedMilitary,
                HasLines = hasLines ? 1 : 0,
                HasMethodFactors = hasMethods ? 1 : 0,
                IncomeFactor = incomeFactor,
                Projects = inp.Projects,
                Divisions = inp.Divisions,
                DivisionsAtWar = inp.AtWar ? inp.Divisions : 0f,
                Hulls = inp.Hulls,
                Gdp = nation.Gdp,
                ProdCapacity = ProductionCapacity.Of(nation),
                ArmsProductivity = M.Clamp(nation.Productivity, 0.55f, 1.55f)
            };

            // Pack sparse buildings (with 1-sqrt-per-state EffectiveBuildingUnits) & deposits for each state.
            var nationOutFactor = inp.OutputFactor;
            for (var si = inp.StateStart; si < inp.StateEnd; si++)
            {
                var state = flatStates[si];
                var bldStart = bldUsed;
                var scale = new EconomyValueAdded.BuildingScale(state, fillDefines);
                foreach (var (kind, count) in state.Buildings)
                {
                    if (count <= 0 || (uint)kind >= (uint)buildingKinds) continue;
                    scratch.EnsureBldCapacity(bldUsed + 1);
                    scratch.BldKind[bldUsed] = (ushort)kind;
                    scratch.BldRawCount[bldUsed] = count;
                    scratch.BldEffUnits[bldUsed] = scale.EffectiveUnits(kind, count);
                    bldUsed++;
                }

                var depStart = depUsed;
                foreach (var kv in state.ResourceDeposits)
                {
                    var val = kv.Value;
                    if (val == 0f) continue;
                    var g = (int)kv.Key;
                    if ((uint)g >= (uint)commodityKinds) continue;
                    scratch.EnsureDepCapacity(depUsed + 1);
                    scratch.DepGood[depUsed] = (ushort)g;
                    scratch.DepVal[depUsed] = val;
                    depUsed++;
                }

                scratch.States[si] = new ProductionStateDesc
                {
                    BldStart = (uint)bldStart,
                    BldEnd = (uint)bldUsed,
                    DepStart = (uint)depStart,
                    DepEnd = (uint)depUsed,
                    PopM = state.Population / 1_000_000f,
                    Urban = state.Urbanization,
                    Sol = state.StandardOfLiving,
                    OutFactor = nationOutFactor * WarDamage.OutputFactor(campaign, nation, state) *
                                HeldRegions.WorkedAt(campaign, nation, state)
                };
            }
        }
        KernelTelemetry.EndPack(KernelId.ProductionStage, tPack);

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
                pMethodF, (uint)nb,
                pMethodOps, (uint)mopUsed,
                pLineCiv, pLineMil, (uint)ng,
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

        var tApply = KernelTelemetry.Begin();
        for (var si = 0; si < stateCount; si++)
        {
            var state = flatStates[si];
            state.RegionalOutputValue = scratch.OutStateGross[si];
            state.RegionalIntermediateBurn = scratch.OutStateBurn[si];
        }
        for (var ni = 0; ni < nationCount; ni++)
        {
            var quoteRow = nationInputs[ni].QuoteRow;
            var gOff = ni * goodStride;
            var limit = Math.Min(goodStride, quoteRow.Length);
            for (var g = 0; g < limit; g++)
            {
                var q = quoteRow[g];
                if (q is null) continue;
                q.Production = scratch.OutNationProd[gOff + g];
                q.Demand = scratch.OutNationDemand[gOff + g];
            }
        }
        KernelTelemetry.EndApply(KernelId.ProductionStage, tApply);
        return true;
    }
}
