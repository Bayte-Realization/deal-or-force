"""Turns a finished Mono APK of the game, or a Google Play bundle, into a CoreCLR one.

    python Tools/CoreClrAndroid/build.py <source.apk> <out.apk> [--runtime coreclr|mono] [--package <same length name>]
                                         [--label <13 characters>] [--r2r crossgen2.exe]
    python Tools/CoreClrAndroid/build.py <source.aab> <out.aab> [--r2r crossgen2.exe]

Use --external-signing with a fresh -unsigned.apk or -unsigned.aab output to stage a store build.
The caller signs the result and verifies the store identity before distribution.
By default the APK is signed for debugging. A test twin takes another package name.
By default jarsigner reads GODOT_ANDROID_KEYSTORE_RELEASE_PATH, _USER and _PASSWORD for a bundle.

The engine, the game assembly and every asset stay byte for byte the same. Only the runtime changes: libmonosgen-2.0.so
becomes shim.c, libcoreclr.so and libclrjit.so come from the .NET runtime pack, and the assemblies go into one
assets/coreclr.pack. `--runtime mono` only renames the package, which gives an honest pair to compare with.
"""
import argparse
import hashlib
import os
import struct
import subprocess
import sys
import tempfile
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
KERNEL = LIB + "libdof_kernels.so"


def arm64_kernels(path):
    """Reject host/emulator binaries and libraries incompatible with 16 KiB pages."""
    with open(path, "rb") as stream:
        image = stream.read()
    if (len(image) < 64 or image[:7] != b"\x7fELF\x02\x01\x01" or
            struct.unpack_from("<HH", image, 16) != (3, 183)):
        raise ValueError(f"{path} is not an ARM64 ELF shared library")
    offset, = struct.unpack_from("<Q", image, 32)
    size, count = struct.unpack_from("<HH", image, 54)
    if size != 56 or offset < 64 or offset + size * count > len(image):
        raise ValueError(f"invalid ELF program headers in {path}")
    found = False
    for pos in range(offset, offset + size * count, size):
        kind, _, start, address, _, length, _, align = struct.unpack_from("<IIQQQQQQ", image, pos)
        if kind != 1:  # PT_LOAD
            continue
        if align < 16384 or align & (align - 1) or (start - address) % align or start + length > len(image):
            raise ValueError(f"invalid or unaligned ARM64 load segment in {path}")
        found = True
    if not found:
        raise ValueError(f"missing ELF load segments in {path}")
    return image


def include_kernels(source, out, image, bundle=False):
    """Use a staged library in a plain APK, or verify the one already supplied by Gradle."""
    if image is None:
        return
    name = ("base/" if bundle else "") + KERNEL
    existing = [i for i in source.infolist() if i.filename == name]
    if len(existing) > 1 or (existing and source.read(existing[0]) != image):
        raise ValueError(f"duplicate or mismatched {name} in the Android export")
    out.writestr(zipfile.ZipInfo(name), image, zipfile.ZIP_DEFLATED if bundle else zipfile.ZIP_STORED)
    print(f"{name} sha256={hashlib.sha256(image).hexdigest()}")

# The young generation: CoreCLR sizes it from the L3 cache, which Android does not report, so it
# starts at a few megabytes. On the S22 that was 5.8 collections a second with the game paused
# and 2.8 a second at speed 8, each one stopping every managed thread (performance.log of
# 30 Nov 2026). 32 MB is what the values are: the runtime reads these numbers as hexadecimal.
SETTINGS = """DOTNET_EnableWriteXorExecute=0
DOTNET_TieredPGO=0
DOTNET_TC_CallCountingDelayMs=0
DOTNET_GCgen0size=2000000
DOTNET_GCgen0MaxBudget=2000000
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


def with_arguments(data, extra):
    """assets/_cl_ is the command line Godot starts with: a count, then strings, each behind its length.
    A release build ignores arguments sent with the launch intent, so this file is the only way to pass one."""
    count = struct.unpack_from("<I", data, 0)[0] if len(data) >= 4 else 0
    out = bytearray(struct.pack("<I", count + len(extra))) + data[4:]
    for argument in extra:
        raw = argument.encode()
        out += struct.pack("<I", len(raw)) + raw
    return bytes(out)


def with_version_code(manifest, code):
    """The packed manifest with another versionCode.

    Android refuses to put an older code over a newer one without wiping the app's files, so a test
    twin that must give way to the build it replaced is given that build's code. The attribute is
    found by its resource id (0x0101021b) in the manifest's resource map, not by its position."""
    data = bytearray(manifest)
    at, name = 8, None
    while at + 8 <= len(data):
        kind, _, size = struct.unpack_from("<HHI", data, at)
        if kind == 0x0180:  # the resource map: one id per string of the pool, in order
            ids = struct.unpack_from(f"<{(size - 8) // 4}I", data, at + 8)
            name = ids.index(0x0101021B) if 0x0101021B in ids else None
        elif kind == 0x0102 and name is not None:  # an element and its attributes, twenty bytes each
            start, each, count = struct.unpack_from("<HHH", data, at + 24)
            for i in range(count):
                attribute = at + 16 + start + i * each
                if struct.unpack_from("<I", data, attribute + 4)[0] == name and data[attribute + 15] == 0x10:
                    struct.pack_into("<I", data, attribute + 16, code)
                    return bytes(data)
        if size < 8:
            break
        at += size
    raise SystemExit("no versionCode in the manifest")


def swap_assembly(source, path, swapped):
    """A C#-only change needs no export: build the game assembly and put it in place of the one in the APK."""
    return swap_file(source, PUBLISH + os.path.basename(path), path, swapped)


def swap_file(source, name, path, out):
    """One packed file (name: its path in the APK) replaced by a file on disk. The engine reads every packed file
    by the size written in assets/assets.sparsepck (path, offset, size, MD5), so the size and the sum there are
    corrected too; with the old size it reads a cut file. Only a file the pack already has can be swapped."""
    data = open(path, "rb").read()
    old = source.getinfo(name).file_size
    out[name] = data
    index_name = "assets/assets.sparsepck"
    if index_name in source.namelist():
        index = bytearray(out.get(index_name) or source.read(index_name))
        at = index.find(name[len("assets/"):].encode() + b"\0")
        if at < 0:
            at = index.find(name[len("assets/"):].encode())
        if at < 0:
            sys.exit(f"{index_name} does not list {name}")
        # An entry: the path's padded length, the path, the offset (8 bytes), the size (8), the MD5 (16), flags (4).
        fields = at + struct.unpack_from("<I", index, at - 4)[0]
        if struct.unpack_from("<Q", index, fields + 8)[0] != old:
            sys.exit(f"{index_name}: the entry of {name} does not hold its size {old} where expected")
        struct.pack_into("<Q", index, fields + 8, len(data))
        index[fields + 16:fields + 32] = hashlib.md5(data).digest()
        out[index_name] = bytes(index)
    print(f"{name[len('assets/'):]}: {old} -> {len(data)} bytes")
    return out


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


def collect(name, data, publish, files):
    """True when the file is the Mono side's: an assembly of the game, which goes into the pack instead."""
    if name.startswith(publish):
        # Godot only checks that this folder exists; the runtime reads the pack.
        short = name[len(publish):]
        if "/" not in short and short.endswith(".dll"):  # FSharp.Core translations stay behind
            files[short] = data
            return True
    return False


def coreclr_pack(files, work, r2r):
    """assets/coreclr.pack and the runtime's native libraries, from the game's own assemblies."""
    pack = newest(os.path.join(NUGET, "microsoft.netcore.app.runtime.android-arm64"))
    native = os.path.join(pack, "runtimes", "android-arm64", "native")
    managed = os.path.join(pack, "runtimes", "android-arm64", "lib", "net10.0")
    replaced = 0
    for short in list(files):
        runtime_file = os.path.join(managed, short)
        if os.path.exists(runtime_file):
            files[short] = open(runtime_file, "rb").read()
            replaced += 1
    for extra in sorted(os.listdir(managed)):
        if extra.endswith(".dll"):
            files.setdefault(extra, open(os.path.join(managed, extra), "rb").read())
    if r2r:
        own = [n for n in files if not os.path.exists(os.path.join(managed, n))]
        ready_to_run(os.path.abspath(work), files, own, os.path.abspath(r2r))
    files["coreclr.env"] = SETTINGS.encode()
    blob = bytearray(b"DOFC" + struct.pack("<I", len(files)))
    for short, data in sorted(files.items()):
        packed = zlib.compress(data, 9)
        blob += struct.pack("<I", len(short)) + short.encode() + struct.pack("<II", len(data), len(packed)) + packed
    libraries = {"libmonosgen-2.0.so": open(build_shim(work), "rb").read()}
    for lib in ("libcoreclr.so", "libclrjit.so"):
        libraries[lib] = open(os.path.join(native, lib), "rb").read()
    print(f"{len(files)} files in the pack ({len(blob) >> 20} MB), {replaced} from the CoreCLR runtime pack {os.path.basename(pack)}")
    return bytes(blob), libraries


def entries_to_copy(source, kernels, prefix=""):
    """Keep regular resources and discard signatures invalidated by repacking."""
    for info in source.infolist():
        name = info.filename
        if kernels is not None and name == prefix + KERNEL:
            continue
        if name.startswith("META-INF/") and name.upper().endswith((".SF", ".RSA", ".DSA", ".EC", "MANIFEST.MF")):
            continue
        yield info


def copy_resource(out, info, data):
    entry = zipfile.ZipInfo(info.filename, date_time=info.date_time)
    entry.compress_type = info.compress_type
    out.writestr(entry, data)


def is_mono_library(name, prefix=""):
    """The shim replaces libmonosgen. The other Mono components are unused."""
    return name.startswith(prefix + LIB + "libmono")


def install_coreclr(a, out, files, prefix=""):
    blob, libraries = coreclr_pack(files, a.work, a.r2r)
    out.writestr(zipfile.ZipInfo(prefix + "assets/coreclr.pack"), blob, zipfile.ZIP_STORED)
    compression = zipfile.ZIP_DEFLATED if prefix else zipfile.ZIP_STORED
    for name, data in libraries.items():
        out.writestr(zipfile.ZipInfo(prefix + LIB + name), bytes(data), compression)


def bundle(a):
    """A Google Play bundle. The pack goes into the base module: the shim looks for it in base.apk, which is where
    Google Play puts it whatever splits a phone gets. The bundle's own rules must leave 'pack' uncompressed."""
    publish = "assetPackInstallTime/" + PUBLISH
    files = {}
    with zipfile.ZipFile(a.source) as source, zipfile.ZipFile(a.out, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as out:
        rules = source.read("BundleConfig.pb")
        if b"[pP][aA][cC][kK]" not in rules:
            sys.exit("the bundle would compress coreclr.pack: add 'pack' to noCompress in android/build/build.gradle")
        if not any(n.startswith(publish) for n in source.namelist()):
            sys.exit(f"no managed game under {publish} in {a.source}")
        include_kernels(source, out, a.kernels, bundle=True)
        for info in entries_to_copy(source, a.kernels, "base/"):
            name = info.filename
            data = source.read(name)
            if is_mono_library(name, "base/") or collect(name, data, publish, files):
                continue
            copy_resource(out, info, data)
        install_coreclr(a, out, files, "base/")
    if not a.external_signing:
        sign_bundle(a.out)


def sign_bundle(output):
    store = os.environ.get("GODOT_ANDROID_KEYSTORE_RELEASE_PATH")
    if not store:
        sys.exit("no key to sign the bundle with: set GODOT_ANDROID_KEYSTORE_RELEASE_PATH, _USER and _PASSWORD")
    java = os.environ.get("DOF_JAVA_HOME") or os.environ.get("JAVA_HOME") or "C:/Program Files/Microsoft/jdk-17.0.13.11-hotspot"
    run(os.path.join(java, "bin", "jarsigner.exe"), "-sigalg", "SHA256withRSA", "-digestalg", "SHA-256", "-keystore", store,
        "-storepass:env", "GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD", output, os.environ["GODOT_ANDROID_KEYSTORE_RELEASE_USER"])


def main():
    p = argparse.ArgumentParser()
    p.add_argument("source")
    p.add_argument("out")
    p.add_argument("--runtime", default="coreclr", choices=["coreclr", "mono"])
    p.add_argument("--package", default="com.bayterealization.dealcoreclr")
    # The game is called by its own name whatever runs it; a measuring twin says so with its own label.
    p.add_argument("--label", default=OLD_LABEL)
    p.add_argument("--r2r", metavar="crossgen2.exe", help="compile the game's assemblies ahead of time with this crossgen2 10.0.x")
    p.add_argument("--work", default=os.path.join(HERE, "..", "..", "tmp_logs", "clr"))
    p.add_argument("--arg", action="append", default=[], metavar="ARGUMENT",
                   help="start the game with this argument, e.g. --arg=++ --arg=--memory-watch=30 (repeat for more)")
    p.add_argument("--assembly", metavar="DealOrForceAndroid.dll",
                   help="put this game assembly in place of the one in the APK (built with -c ExportRelease -r android-arm64 "
                        "-p:GodotTargetPlatform=android from the same sources layout)")
    p.add_argument("--file", action="append", default=[], metavar="PACKED=LOCAL",
                   help="put a file from disk in place of one the APK packs loose, by its path under assets/, e.g. "
                        "--file game/shaders/globe_map.gdshader=game\\shaders\\globe_map.gdshader (repeat for more)")
    p.add_argument("--external-signing", action="store_true",
                   help="prepare a fresh -unsigned.apk or -unsigned.aab for signing outside this tool")
    p.add_argument("--version-code", type=int, metavar="N",
                   help="give the test app this versionCode, so the build it replaces (of that code) can be put back over it")
    p.add_argument("--kernels", metavar="libdof_kernels.so",
                   help="embed this ARM64 kernel build, or check the library staged by Gradle matches exactly")
    a = p.parse_args()
    if a.kernels:
        a.kernels = arm64_kernels(a.kernels)
    if os.path.normcase(os.path.realpath(a.source)) == os.path.normcase(os.path.realpath(a.out)):
        p.error("the source export and the output must be separate files")
    is_bundle = a.source.lower().endswith(".aab")
    if a.external_signing:
        suffix = "-unsigned.aab" if is_bundle else "-unsigned.apk"
        if not a.out.lower().endswith(suffix) or os.path.lexists(a.out):
            p.error(f"external signing needs a new output file ending in {suffix}")
    os.makedirs(a.work, exist_ok=True)
    if is_bundle:
        bundle(a)
    else:
        apk(a)
    print(f"{a.out}: {os.path.getsize(a.out) >> 20} MB")


def apk(a):
    with tempfile.TemporaryDirectory(dir=a.work) as scratch:
        raw = os.path.join(scratch, "unaligned.apk")
        with zipfile.ZipFile(a.source) as source:
            repack_apk(a, source, raw)
        run(tool("zipalign.exe"), "-f", "-P", "16", "4", raw, a.out)
    if not a.external_signing:
        sign_debug_apk(a.out)
    print(run(tool("aapt2.exe"), "dump", "badging", a.out).splitlines()[0][:120])


def apk_asset(a, name, data, files):
    if name == "AndroidManifest.xml":
        manifest = same_length(data, OLD_PACKAGE, a.package)
        return with_version_code(manifest, a.version_code) if a.version_code else manifest
    if name == "resources.arsc":
        return same_length(data, OLD_LABEL, a.label)
    if name == "assets/_cl_" and a.arg:
        data = with_arguments(data, a.arg)
        a.arg = []
    elif a.runtime == "coreclr":
        if is_mono_library(name) or collect(name, data, PUBLISH, files):
            return None
    return data


def repack_apk(a, source, raw):
    files = {}
    swapped = {}
    if a.assembly:
        swap_assembly(source, a.assembly, swapped)
    for pair in a.file:
        packed, _, local = pair.partition("=")
        swap_file(source, "assets/" + packed.replace("\\", "/").lstrip("/"), local, swapped)
    with zipfile.ZipFile(raw, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as out:
        include_kernels(source, out, a.kernels)
        for info in entries_to_copy(source, a.kernels):
            name = info.filename
            data = swapped.pop(name, None) or source.read(name)
            prepared = apk_asset(a, name, data, files)
            if prepared is not None:
                copy_resource(out, info, prepared)
        if a.arg:  # the export wrote no command line of its own
            out.writestr(zipfile.ZipInfo("assets/_cl_"), with_arguments(b"", a.arg), zipfile.ZIP_STORED)
        if a.runtime == "coreclr":
            install_coreclr(a, out, files)


def sign_debug_apk(output):
    store = os.path.join(os.environ["APPDATA"], "Godot", "keystores", "debug.keystore")
    if not os.path.exists(store):
        store = os.path.join(HOME, ".android", "debug.keystore")
    run(tool("apksigner.bat"), "sign", "--ks", store, "--ks-pass", "pass:android", "--key-pass", "pass:android",
        "--ks-key-alias", "androiddebugkey", "--v1-signing-enabled", "false", output, shell=True)


if __name__ == "__main__":
    main()
