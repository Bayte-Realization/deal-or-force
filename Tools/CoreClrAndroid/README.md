# CoreCLR inside the Android build

Godot 4.8 starts .NET on Android through `libmonosgen-2.0.so` (Mono). This folder puts CoreCLR there instead, without
rebuilding the engine or the game: it takes a finished APK and swaps the runtime.

| File | What it does |
|---|---|
| `shim.c` | Becomes `libmonosgen-2.0.so`. Unpacks the assemblies once from `assets/coreclr.pack`, reads the settings, starts `libcoreclr.so`. The five `mono_*` functions Godot also asks for are stubs it never reaches. |
| `build.py` | Source APK in, test APK out. Own package name and label, so it installs beside the game and never sees its saves. `--runtime mono` only renames, for an honest pair. |
| `days.py`, `frames.py` | Read-only measurements of a running test app: date strips, CPU time per thread, memory, frame times. |
| `probe/` | The game's simulation, save and mod code as a plain program (`env`, `mod <dll>`, `create`, `load`), published for `android-arm64` with either runtime and run from `adb shell` by `Tools/RuntimeBench/host.c`. It answers "does this work on Mono, on CoreCLR, on both" in a minute. No Java there, so nothing that needs Android's crypto (a save's checksum) runs in it. |
| `host.c` | Calls the shim the way Godot does, from `adb shell`, so it can be checked without installing anything. |

```powershell
python Tools/CoreClrAndroid/build.py ..\deal-or-force-android\build\android\DealOrForce-release.apk tmp_logs\clr\dof-coreclr.apk
```

`--arg=<argument>` (repeatable) starts the test app with a command-line argument, written into `assets/_cl_`: a release
build ignores arguments sent with the launch intent. `--arg=++ --arg=--memory-watch=30` makes the game write a memory
census every 30 seconds (`DOF_MEM|` lines in logcat; `docs/PHONE_MEMORY_2026_12_RU.md`).

`--assembly <DealOrForceAndroid.dll>` puts a game assembly built apart in place of the one in the APK, so a C#-only
change needs no export: `dotnet build DealOrForceAndroid.csproj -c ExportRelease -r android-arm64
-p:GodotTargetPlatform=android`, then this, about two minutes in all. It also corrects the file's size and MD5 in
`assets/assets.sparsepck`, by which the engine reads every packed file.

`--version-code <N>` gives the test app that versionCode. Android puts an older code over a newer one only after
wiping the app's files, so a twin that must give way to the build it replaced takes that build's code
(`adb shell dumpsys package <package> | grep versionCode`); pull the old build first with `adb pull` of its
`pm path`, and `adb install -r` puts it back afterwards with its saves intact.

`--kernels <path-to-libdof_kernels.so>` checks the ARM64 library from the native build before packaging.
For example, pass `tmp_logs/native_kernels/android/arm64-v8a/libdof_kernels.so` from the core project.
The packer validates ELF load segments for 16 KiB pages and checks the exact bytes if the export already
contains a library. A conflicting or duplicated entry fails the build. Without the option, the original
export remains authoritative. Run `python -B -m unittest Tools.CoreClrAndroid.test_build` from the project root.

`--r2r <crossgen2.exe>` compiles the game's own assemblies ahead of time. crossgen2 must be of the runtime's version
(10.0.x, NuGet package `microsoft.netcore.app.crossgen2.win-x64`, 12 MB); it takes about 15 seconds.

Needs: the NDK and build tools of the Android SDK, and the NuGet package `microsoft.netcore.app.runtime.android-arm64`
(`dotnet publish -r android-arm64 -p:UseMonoRuntime=false` brings it).

Settings are `KEY=VALUE` lines in the pack (`SETTINGS` in `build.py`). A file
`/sdcard/Android/data/<package>/files/coreclr.env` overrides them, so a setting can be tried without another install.
`adb logcat -s dofclr` shows what the shim did and how long it took.

Results: `docs/CORECLR_ANDROID_2026_11_29_RU.md`.
