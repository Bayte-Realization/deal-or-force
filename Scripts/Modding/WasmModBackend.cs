using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;

namespace DealOrForce.Modding;

/// <summary>
/// Host ABI v1. The guest sees numeric values and bounded UTF-8 byte ranges.
/// Only campaign state and checked simulation orders outlive a callback.
/// </summary>
internal sealed class WasmModBackend
{
    internal const int AbiVersion = 1;
    private const int MaxHostCalls = 256;
    private const int MaxOrders = 16;
    private const int MaxLogLines = 8;
    private const int MaxLogBytes = 1024;
    private const int MaxTagBytes = 64;
    private const int MaxIdBytes = 256;
    private const int MaxTextBytes = 4096;
    private readonly WasmInstance _instance;
    private readonly Action<string> _log;
    private readonly Action<string> _error;
    private readonly bool _dayArgument;
    private Campaign _activeCampaign;
    private int _lastDay = -1;
    private int _logsThisHook;
    private int _logsThisCampaign;
    private int _hostCalls;
    private bool _canWriteState;
    private bool _canOrder;
    private string _lastHook = "dof_api_version";
    private int _lastHookDay = -1;
    private int _requestedOrders;
    private int _queuedOrders;
    private WasmOrderKind _queuedKinds;
    private WasmTrapKind? _lastTrap;
    private readonly Dictionary<string, string> _writes = new(StringComparer.Ordinal);
    private readonly List<(WasmOrderKind Kind, Func<Campaign, bool> Submit)> _orders = new();

    public string ModId { get; }
    public int IntervalDays { get; }
    public bool Disabled { get; private set; }
    public long LastFuelUsed => _instance.LastFuelUsed;
    public long TotalFuelUsed => _instance.TotalFuelUsed;
    internal WasmDiagnostics Diagnostics => new(ModId, _lastHook, _lastHookDay,
        LastFuelUsed, _instance.Limits.MaxFuelPerCall, _instance.MemoryPageCount, _instance.MemoryMaxPages,
        _requestedOrders, _queuedOrders, _queuedKinds, !Disabled ? WasmStopReason.None :
            _lastTrap.HasValue ? WasmStopReason.Trap : WasmStopReason.Host, _lastTrap, "");

    public WasmModBackend(string id, byte[] bytes, WasmLimitsConfig limits, int intervalDays,
        Action<string> log, Action<string> error)
    {
        ModId = id;
        IntervalDays = Math.Clamp(intervalDays, 1, 365);
        _log = log;
        _error = error;
        var module = WasmModule.Decode(bytes, limits);
        // Version and entry points are checked before calling any campaign hook.
        if (module.StartFunctionIndex.HasValue)
            throw new InvalidDataException("Use dof_on_load instead of a WASM start section.");
        _instance = new WasmInstance(module, limits, BuildHostImports());
        if (!_instance.TryGetExportedFunction("dof_api_version", out var versionIndex, out var version) ||
            versionIndex < module.ImportedFunctionCount || version.Parameters.Length != 0 ||
            version.Results is not [WasmValType.I32])
            throw new InvalidDataException("Required WASM export: dof_api_version() -> i32.");
        var actual = _instance.Invoke("dof_api_version");
        if (actual is not [{ Type: WasmValType.I32 }] || actual[0].AsI32() != AbiVersion)
            throw new InvalidDataException("Unsupported WASM API. This host implements dof v1.");

        var hooks = 0;
        foreach (var name in new[] { "dof_on_load", "dof_on_campaign_init", "dof_on_campaign_loaded", "dof_on_day" })
        {
            if (!module.ExportsByName.ContainsKey(name)) continue;
            if (!_instance.TryGetExportedFunction(name, out var index, out var signature) ||
                index < module.ImportedFunctionCount || signature.Results.Length != 0 ||
                signature.Parameters.Length != 0 && (name != "dof_on_day" || signature.Parameters is not [WasmValType.I32]))
                throw new InvalidDataException($"Unsupported dof v1 hook signature for {name}.");
            if (name == "dof_on_day") _dayArgument = signature.Parameters.Length == 1;
            hooks++;
        }
        if (hooks == 0) throw new InvalidDataException("The WASM module does not export a dof v1 hook.");
    }

    public void Start(Campaign campaign, bool fromSave)
    {
        _lastDay = campaign.ElapsedDays;
        Invoke(campaign, "dof_on_load");
        Invoke(campaign, fromSave ? "dof_on_campaign_loaded" : "dof_on_campaign_init", write: !fromSave);
    }

    public void OnDayAdvanced(Campaign campaign)
    {
        if (Disabled || campaign is null || campaign.ElapsedDays <= _lastDay) return;
        _lastDay = campaign.ElapsedDays;
        if (_lastDay % IntervalDays != 0) return;
        Invoke(campaign, "dof_on_day", write: true, order: true);
    }

    internal static bool Supports(Campaign campaign) =>
        campaign is not null && campaign.HumanSeats.Count <= 1 && campaign.Commands.SubmitInterceptor is null;

    private void Invoke(Campaign campaign, string hook, bool write = false, bool order = false)
    {
        if (Disabled || !_instance.Module.ExportsByName.ContainsKey(hook)) return;
        _activeCampaign = campaign;
        _lastHook = hook;
        _lastHookDay = campaign.ElapsedDays;
        _queuedOrders = 0;
        _queuedKinds = WasmOrderKind.None;
        _canWriteState = write;
        _canOrder = order;
        _hostCalls = _logsThisHook = 0;
        try
        {
            if (!Supports(campaign)) throw new InvalidDataException("WebAssembly mods currently run in single-player campaigns only.");
            _instance.ResetForHook();
            if (order && _dayArgument) _instance.Invoke(hook, WasmValue.FromI32(_lastDay));
            else _instance.Invoke(hook);
            Commit(campaign);
        }
        catch (Exception ex)
        {
            Disabled = true;
            _lastTrap = (ex as WasmTrapException)?.Kind;
            _error($"WASM disabled in {hook}: {_lastTrap?.ToString() ?? "Host"}");
        }
        finally
        {
            _activeCampaign = null;
            _canWriteState = _canOrder = false;
            _requestedOrders = _orders.Count;
            _writes.Clear();
            _orders.Clear();
        }
    }

    private string ReadState(string key) =>
        _writes.TryGetValue(key, out var pending) ? pending : _activeCampaign?.ModState.Get(ModId, key);

    private bool WriteState(string key, string value)
    {
        if (!_canWriteState || string.IsNullOrEmpty(key) || key.Length > ModCampaignState.MaxKeyLength ||
            value?.Length > ModCampaignState.MaxValueLength) return false;
        _writes[key] = value;
        return true;
    }

    private int Order(WasmOrderKind kind, Func<Campaign, bool> submit)
    {
        if (!_canOrder || _orders.Count >= MaxOrders) return 0;
        _orders.Add((kind, submit));
        return 1;
    }

    // Nothing is sent to the campaign until the guest returns normally. The
    // normal ModOperations checks still decide whether each request is accepted.
    private void Commit(Campaign campaign)
    {
        if (_writes.Count > 0)
        {
            var state = campaign.ModState;
            var count = state.Keys(ModId).Count;
            foreach (var (key, value) in _writes)
            {
                if (state.Get(ModId, key) is not null) count--;
                if (value is not null) count++;
            }
            if (count > ModCampaignState.MaxKeysPerMod)
                throw new InvalidDataException("The mod has reached its saved key limit.");
            foreach (var (key, value) in _writes)
                if (value is null) state.Set(ModId, key, null);
            foreach (var (key, value) in _writes)
                if (value is not null) state.Set(ModId, key, value);
        }
        foreach (var order in _orders)
        {
            if (!order.Submit(campaign)) continue;
            _queuedOrders++;
            _queuedKinds |= order.Kind;
        }
    }

    private Dictionary<(string Module, string Name), WasmHostFunction> BuildHostImports()
    {
        var map = new Dictionary<(string, string), WasmHostFunction>();
        void Add(string name, WasmValType[] p, WasmValType[] r, Func<WasmInstance, WasmValue[], WasmValue[]> handler)
        {
            map[("dof", name)] = new WasmHostFunction("dof", name, p, r, (instance, args) =>
            {
                if (++_hostCalls > MaxHostCalls)
                    throw new WasmTrapException(WasmTrapKind.FuelExhausted, "WASM host-call budget exhausted.");
                return handler(instance, args);
            });
        }
        const WasmValType i32 = WasmValType.I32, i64 = WasmValType.I64, f64 = WasmValType.F64;
        var none = Array.Empty<WasmValType>();
        static WasmValue[] OneI32(int v) => [WasmValue.FromI32(v)];
        static WasmValue[] OneI64(long v) => [WasmValue.FromI64(v)];
        static WasmValue[] OneF64(double v) => [WasmValue.FromF64Canonical(v)];
        static string Text(WasmInstance inst, WasmValue[] args, int offset, int max = MaxIdBytes) =>
            inst.ReadMemoryUtf8(args[offset].AsI32(), args[offset + 1].AsI32(), max);

        // --- A. Read-only campaign & nation queries ---
        Add("get_day", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.ElapsedDays ?? 0));
        Add("get_year", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.Date.Year ?? 0));
        Add("get_month", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.Date.Month ?? 0));
        Add("get_day_of_month", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.Date.Day ?? 0));
        Add("get_seed", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.Seed ?? 0));
        Add("get_world_tension", none, new[] { f64 }, (_, _) => OneF64(_activeCampaign is null ? 0.0 : WorldWar.Tension(_activeCampaign)));

        Add("get_nation_count", none, new[] { i32 }, (_, _) => OneI32(_activeCampaign?.ActiveNations.Count ?? 0));
        Add("get_player_tag", [i32, i32], [i32], (inst, args) =>
        {
            var tag = _activeCampaign?.Player?.Tag;
            return OneI32(string.IsNullOrEmpty(tag) ? 0 : inst.WriteMemoryUtf8(args[0].AsI32(), args[1].AsI32(), tag));
        });
        Add("get_nation_tag_by_index", new[] { i32, i32, i32 }, new[] { i32 }, (inst, a) =>
        {
            var active = _activeCampaign?.ActiveNations;
            var idx = a[0].AsI32();
            if (active is null || idx < 0 || idx >= active.Count) return OneI32(-1);
            return OneI32(inst.WriteMemoryUtf8(a[1].AsI32(), a[2].AsI32(), active[idx].Tag ?? ""));
        });

        Add("nation_exists", new[] { i32, i32 }, new[] { i32 }, (inst, a) =>
        {
            var tag = inst.ReadMemoryUtf8(a[0].AsI32(), a[1].AsI32(), MaxTagBytes);
            return OneI32(_activeCampaign?.NationByTag(tag) is not null ? 1 : 0);
        });

        Add("get_treasury", new[] { i32, i32 }, new[] { f64 }, (inst, a) =>
            OneF64(FindNation(inst, a[0], a[1])?.Treasury ?? 0.0));
        Add("get_gdp", new[] { i32, i32 }, new[] { f64 }, (inst, a) =>
            OneF64(FindNation(inst, a[0], a[1])?.Gdp ?? 0.0));
        Add("get_stability", new[] { i32, i32 }, new[] { f64 }, (inst, a) =>
            OneF64(FindNation(inst, a[0], a[1])?.Stability ?? 0.0));
        Add("get_population", new[] { i32, i32 }, new[] { i64 }, (inst, a) =>
            OneI64(FindNation(inst, a[0], a[1])?.Population ?? 0L));
        Add("get_war_support", new[] { i32, i32 }, new[] { f64 }, (inst, a) =>
            OneF64(FindNation(inst, a[0], a[1])?.WarSupport ?? 0.0));
        Add("get_public_debt", new[] { i32, i32 }, new[] { f64 }, (inst, a) =>
            OneF64(FindNation(inst, a[0], a[1])?.PublicDebt ?? 0.0));

        Add("get_relation", new[] { i32, i32, i32, i32 }, new[] { f64 }, (inst, a) =>
        {
            var na = FindNation(inst, a[0], a[1]);
            var nb = FindNation(inst, a[2], a[3]);
            if (na is null || nb is null || na.Id == nb.Id || _activeCampaign is null) return OneF64(0.0);
            return OneF64(CampaignDiplomacy.Peek(_activeCampaign, na.Id, nb.Id)?.Opinion ?? 0.0);
        });

        Add("feature_enabled", new[] { i32, i32 }, new[] { i32 }, (inst, a) =>
        {
            var id = inst.ReadMemoryUtf8(a[0].AsI32(), a[1].AsI32(), MaxIdBytes);
            return OneI32(_activeCampaign?.FeatureEnabled(id) == true ? 1 : 0);
        });

        Add("get_define", new[] { i32, i32, f64 }, new[] { f64 }, (inst, a) =>
        {
            var name = inst.ReadMemoryUtf8(a[0].AsI32(), a[1].AsI32(), MaxIdBytes);
            return OneF64(ModScalarAccess.GetDefine(_activeCampaign?.Defines, name, a[2].AsF64()));
        });

        Add("state_get_number", [i32, i32, f64], [f64], (inst, args) =>
        {
            var text = ReadState(Text(inst, args, 0, ModCampaignState.MaxKeyLength));
            return OneF64(double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value) ? value : args[2].AsF64());
        });
        Add("state_set_number", [i32, i32, f64], [i32], (inst, args) =>
        {
            var value = args[2].AsF64();
            return OneI32(double.IsFinite(value) && WriteState(Text(inst, args, 0, ModCampaignState.MaxKeyLength),
                value.ToString("R", CultureInfo.InvariantCulture)) ? 1 : 0);
        });
        Add("state_get_string", [i32, i32, i32, i32], [i32], (inst, args) =>
        {
            var value = ReadState(Text(inst, args, 0, ModCampaignState.MaxKeyLength));
            if (value is null) return OneI32(-1);
            return OneI32(inst.WriteMemoryUtf8(args[2].AsI32(), Math.Min(MaxTextBytes, args[3].AsI32()), value));
        });
        Add("state_set_string", [i32, i32, i32, i32], [i32], (inst, args) =>
        {
            var key = Text(inst, args, 0, ModCampaignState.MaxKeyLength);
            var value = args[3].AsI32() == -1 ? null : Text(inst, args, 2, MaxTextBytes);
            return OneI32(WriteState(key, value) ? 1 : 0);
        });

        Add("cmd_manage_debt", [i32, i32, i32, i32, f64], [i32], (inst, args) =>
        {
            var tag = Text(inst, args, 0, MaxTagBytes);
            var action = Text(inst, args, 2, MaxTagBytes);
            var amount = args[4].AsF64();
            return OneI32(Order(WasmOrderKind.Debt, c => ModOperations.QueueDebt(c, tag, action, amount)));
        });
        Add("cmd_enact_policy", [i32, i32, i32, i32, i32, i32, i32, i32], [i32], (inst, args) =>
        {
            var tag = Text(inst, args, 0, MaxTagBytes);
            var policy = Text(inst, args, 2);
            var target = Text(inst, args, 4, MaxTagBytes);
            return OneI32(Order(WasmOrderKind.Policy, c => ModOperations.QueuePolicy(c, tag, policy, target, args[6].AsI32(), args[7].AsI32() != 0)));
        });
        Add("cmd_course_shock", [i32, i32, f64, i32, i32], [i32], (inst, args) =>
        {
            var tag = Text(inst, args, 0, MaxTagBytes);
            var reason = Text(inst, args, 3);
            return OneI32(Order(WasmOrderKind.Course, c => ModOperations.QueueCourseShock(c, tag, args[2].AsF64(), reason)));
        });
        Add("cmd_study_doctrine", [i32, i32, i32, i32, i32, i32, i32], [i32], (inst, args) =>
        {
            var tag = Text(inst, args, 0, MaxTagBytes);
            var branch = Text(inst, args, 2);
            var node = Text(inst, args, 4);
            return OneI32(Order(WasmOrderKind.Doctrine, c => ModOperations.QueueStudyDoctrine(c, tag, branch, node, args[6].AsI32() != 0)));
        });
        Add("cmd_propose_diplomatic_act", [i32, i32, i32, i32, i32, i32], [i32], (inst, args) =>
        {
            var tag = Text(inst, args, 0, MaxTagBytes);
            var target = Text(inst, args, 2, MaxTagBytes);
            var action = Text(inst, args, 4);
            return OneI32(Order(WasmOrderKind.Diplomacy, c => ModOperations.QueueDiplomaticAct(c, tag, target, action)));
        });
        Add("log", [i32, i32], none, (inst, args) =>
        {
            if (_logsThisHook++ < MaxLogLines && _logsThisCampaign < 256)
            {
                _logsThisCampaign++;
                _log(Text(inst, args, 0, MaxLogBytes).Replace('\r', ' ').Replace('\n', ' '));
            }
            return Array.Empty<WasmValue>();
        });
        return map;
    }

    private Nation FindNation(WasmInstance inst, WasmValue ptr, WasmValue len) =>
        _activeCampaign?.NationByTag(inst.ReadMemoryUtf8(ptr.AsI32(), len.AsI32(), MaxTagBytes));
}
