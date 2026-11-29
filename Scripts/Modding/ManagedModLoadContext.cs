using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;

namespace DealOrForce.Modding;

/// <summary>
/// Load context for one compiled mod, collectible so <see cref="ModLoader.StopCode"/> can drop it
/// between campaigns. The game assembly and the Godot assembly are handed back from the host,
/// which is what keeps <see cref="IGlobalityMod"/> the same type the mod was compiled against.
/// Shipping a private copy of the game dll inside the mod makes the interface a different type
/// and the mod then loads as if it implemented nothing.
///
/// Other dependencies, including <c>FSharp.Core</c>, resolve privately: first from the assembly's
/// deps file, then from a sibling dll in the same folder. A mod may ship those siblings.
/// On Android only the siblings: the runtime has no deps-file resolver there.
/// This does not sandbox the code. A compiled mod is trusted.
/// </summary>
public sealed class ManagedModLoadContext : AssemblyLoadContext
{
    /// <summary>
    /// The name every mod is compiled against: the desktop game's assembly. A host that is called
    /// something else (the Android shell is DealOrForceAndroid) answers for this name too, so one
    /// compiled mod runs on the PC and on the phone.
    /// </summary>
    public const string ContractName = "DealOrForce";

    private static int _contractShared;
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _directory;

    public ManagedModLoadContext(string assemblyPath) : base(isCollectible: true)
    {
        _directory = Path.GetDirectoryName(Path.GetFullPath(assemblyPath));
        // Both Android runtime packs (Mono and CoreCLR, 10.0.15) ship this class as a stub whose
        // constructor throws. Before this was caught no compiled mod could load on a phone at all.
        try { _resolver = new AssemblyDependencyResolver(assemblyPath); }
        catch (PlatformNotSupportedException) { }
        ShareHostUnderContractName();
    }

    /// <summary>Share the host contract. Load everything else from the package, not from a second copy of the game.</summary>
    protected override Assembly Load(AssemblyName name)
    {
        foreach (var shared in ModPlatform.SharedAssemblies())
            if (AssemblyName.ReferenceMatchesDefinition(name, shared.GetName())) return shared;
        // The game by its desktop name, asked of a host with another one. It may not be returned from
        // here (a context must hand back the name it was asked for), so the handler below answers.
        // A copy of the game lying beside the mod is never loaded: it would be a second game.
        if (string.Equals(name.Name, ContractName, StringComparison.OrdinalIgnoreCase)) return null;
        var path = _resolver?.ResolveAssemblyToPath(name);
        // Class-library mods may not have a deps.json; support explicitly shipped sibling DLLs.
        var sibling = Path.Combine(_directory, name.Name + ".dll");
        if (path is null && File.Exists(sibling)) path = sibling;
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    /// <summary>Native dependencies stay inside the resolver's graph. A missing one fails the load; it is not searched on PATH.</summary>
    protected override IntPtr LoadUnmanagedDll(string name)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(name);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }

    /// <summary>
    /// The last place the runtime asks before it gives up on an assembly, and the only one that takes
    /// an assembly of another name. Installed once, and only where the host is not called
    /// <see cref="ContractName"/>.
    /// </summary>
    private static void ShareHostUnderContractName()
    {
        var host = typeof(IGlobalityMod).Assembly;
        if (string.Equals(host.GetName().Name, ContractName, StringComparison.Ordinal)) return;
        if (Interlocked.Exchange(ref _contractShared, 1) != 0) return;
        AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
            string.Equals(new AssemblyName(request.Name).Name, ContractName, StringComparison.Ordinal) ? host : null;
    }
}
