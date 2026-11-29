"""Turns a finished Mono APK of the game into a CoreCLR APK under another package name.

    python Tools/CoreClrAndroid/build.py <source.apk> <out.apk> [--runtime coreclr|mono] [--package <same length name>]
                                         [--label <13 characters>] [--r2r]

The engine, the game assembly and every asset stay byte for byte the same. Only the runtime changes: libmonosgen-2.0.so
becomes shim.c, libcoreclr.so and libclrjit.so come from the .NET runtime pack, and the assemblies go into one
assets/coreclr.pack. `--runtime mono` only renames the package, which gives an honest pair to compare with.
"""
import argparse
import os
import struct
import subprocess
import sys
import zipfile
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
HOME = os.path.expanduser("~")
SDK = os.environ.get("ANDROID_HOME") or os.path.join(os.environ["LOCALAPPDATA"], "Android", "Sdk")
NUGET = os.environ.get("NUGET_PACKAGES") or os.path.join(HOME, ".nuget", "packages")
OLD_PACKAGE = "com.bayterealization.dealorforce"
OLD_LABEL = "Deal or Force"
PUBLISH = "assets/.godot/mono/publish/arm64/"
LIB = "lib/arm64-v8a/"

SETTINGS = """DOTNET_EnableWriteXorExecute=0
DOTNET_TieredPGO=0
DOTNET_TC_CallCountingDelayMs=0
"""


def newest(folder):
    return os.path.join(folder, sorted(os.listdir(folder), key=lambda s: [int(x) if x.isdigit() else 0 for x in s.replace("-", ".").split(".")])[-1])


def tool(name):
    return os.path.join(newest(os.path.join(SDK, "build-tools")), name)


def run(*args, **kw):
    done = subprocess.run(args, capture_output=True, text=True, encoding="utf8", errors="replace", **kw)
    if done.returncode:
        sys.exit(f"{os.path.basename(args[0])} failed: {done.stdout[-2000:]}{done.stderr[-2000:]}")
    return done.stdout


def same_length(data, old, new):
    """Binary XML and resource tables keep strings in a pool; a name of the same length needs no other change."""
    if len(old) != len(new):
        sys.exit(f"'{new}' must be {len(old)} characters, like '{old}'")
    return data.replace(old.encode(), new.encode()).replace(old.encode("utf-16-le"), new.encode("utf-16-le"))


def build_shim(work):
    clang = os.path.join(newest(os.path.join(SDK, "ndk")), "toolchains", "llvm", "prebuilt", "windows-x86_64", "bin", "clang.exe")
    out = os.path.join(work, "libmonosgen-2.0.so")
    run(clang, "--target=aarch64-linux-android24", "-O2", "-Wall", "-Wextra", "-Werror", "-fvisibility=hidden", "-shared", "-fPIC",
        "-Wl,-soname,libmonosgen-2.0.so", "-Wl,-z,max-page-size=16384", "-Wl,-s", os.path.join(HERE, "shim.c"), "-llog", "-lz", "-o", out)
    return out


def ready_to_run(work, files, names, crossgen):
    """Compiles the game's own assemblies ahead of time. crossgen2 must be of the runtime's version, 10.0.x."""
    source, out = os.path.join(work, "il"), os.path.join(work, "r2r")
    os.makedirs(source, exist_ok=True)
    os.makedirs(out, exist_ok=True)
    for name, data in files.items():
        if name.endswith(".dll"):
            open(os.path.join(source, name), "wb").write(data)
    for name in names:
        target = os.path.join(out, name)
        run(crossgen, os.path.join(source, name), "-o", target, "-r", os.path.join(source, "*.dll"), "--targetos", "linux",
            "--targetarch", "arm64", "-O")
        files[name] = open(target, "rb").read()


def main():
    p = argparse.ArgumentParser()
    p.add_argument("source")
    p.add_argument("out")
    p.add_argument("--runtime", default="coreclr", choices=["coreclr", "mono"])
    p.add_argument("--package", default="com.bayterealization.dealcoreclr")
    p.add_argument("--label", default="DoF CoreCLR  ")
    p.add_argument("--r2r", metavar="crossgen2.exe", help="compile the game's assemblies ahead of time with this crossgen2 10.0.x")
    p.add_argument("--work", default=os.path.join(HERE, "..", "..", "tmp_logs", "clr"))
    a = p.parse_args()
    os.makedirs(a.work, exist_ok=True)
    source = zipfile.ZipFile(a.source)
    raw = os.path.join(a.work, "unaligned.apk")

    pack = newest(os.path.join(NUGET, "microsoft.netcore.app.runtime.android-arm64"))
    native = os.path.join(pack, "runtimes", "android-arm64", "native")
    managed = os.path.join(pack, "runtimes", "android-arm64", "lib", "net10.0")
    files = {}
    with zipfile.ZipFile(raw, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as out:
        for info in source.infolist():
            name = info.filename
            if name.startswith("META-INF/") and name.upper().endswith((".SF", ".RSA", ".DSA", ".EC", "MANIFEST.MF")):
                continue
            data = source.read(name)
            if name == "AndroidManifest.xml":
                data = same_length(data, OLD_PACKAGE, a.package)
            elif name == "resources.arsc":
                data = same_length(data, OLD_LABEL, a.label)
            elif a.runtime == "coreclr":
                if name.startswith(LIB + "libmono"):
                    continue
                if name.startswith(PUBLISH):
                    # Godot only checks that this folder exists; the runtime reads the pack.
                    short = name[len(PUBLISH):]
                    if "/" not in short and short.endswith(".dll"):  # FSharp.Core translations stay behind
                        files[short] = data
                        continue
            entry = zipfile.ZipInfo(name, date_time=info.date_time)
            entry.compress_type = info.compress_type
            out.writestr(entry, data)
        if a.runtime == "coreclr":
            replaced = 0
            for short in list(files):
                runtime_file = os.path.join(managed, short)
                if os.path.exists(runtime_file):
                    files[short] = open(runtime_file, "rb").read()
                    replaced += 1
            for extra in sorted(os.listdir(managed)):
                if extra.endswith(".dll"):
                    files.setdefault(extra, open(os.path.join(managed, extra), "rb").read())
            if a.r2r:
                own = [n for n in files if not os.path.exists(os.path.join(managed, n))]
                ready_to_run(os.path.abspath(a.work), files, own, os.path.abspath(a.r2r))
            files["coreclr.env"] = SETTINGS.encode()
            blob = bytearray(b"DOFC" + struct.pack("<I", len(files)))
            for short, data in sorted(files.items()):
                packed = zlib.compress(data, 9)
                blob += struct.pack("<I", len(short)) + short.encode() + struct.pack("<II", len(data), len(packed)) + packed
            stored = lambda n, d: out.writestr(zipfile.ZipInfo(n), bytes(d), zipfile.ZIP_STORED)
            stored("assets/coreclr.pack", blob)
            stored(LIB + "libmonosgen-2.0.so", open(build_shim(a.work), "rb").read())
            for lib in ("libcoreclr.so", "libclrjit.so"):
                stored(LIB + lib, open(os.path.join(native, lib), "rb").read())
            print(f"{len(files)} files in the pack ({len(blob) >> 20} MB), {replaced} from the CoreCLR runtime pack {os.path.basename(pack)}")

    run(tool("zipalign.exe"), "-f", "-p", "4", raw, a.out)
    os.remove(raw)
    store = os.path.join(os.environ["APPDATA"], "Godot", "keystores", "debug.keystore")
    if not os.path.exists(store):
        store = os.path.join(HOME, ".android", "debug.keystore")
    run(tool("apksigner.bat"), "sign", "--ks", store, "--ks-pass", "pass:android", "--key-pass", "pass:android",
        "--ks-key-alias", "androiddebugkey", "--v1-signing-enabled", "false", a.out, shell=True)
    print(run(tool("aapt2.exe"), "dump", "badging", a.out).splitlines()[0][:120])
    print(f"{a.out}: {os.path.getsize(a.out) >> 20} MB")


main()
