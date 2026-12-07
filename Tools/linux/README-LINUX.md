# Deal or Force on Linux

This folder is the whole game for 64-bit Linux (x86_64). There is no launcher on Linux: the
Windows launcher is a WPF program and WPF exists only on Windows. You start the game directly.

## Start

```sh
cd "Deal or Force"
chmod +x "Deal or Force.x86_64"   # only if your unpacker lost the executable bit
./"Deal or Force.x86_64"
```

Keep the folder together: `Deal or Force.pck`, `game/`, `mods/` and
`data_DealOrForce_linuxbsd_x86_64/` (the game's .NET code and runtime) must stay beside the
binary. Unpack it into your home folder, not onto a Windows drive mounted under `/mnt`.

## Graphics

The game starts on Vulkan. If Vulkan is missing or draws nothing, it switches to OpenGL by
itself and restarts. To choose OpenGL yourself:

```sh
./"Deal or Force.x86_64" --rendering-method gl_compatibility --rendering-driver opengl3
```

The "Graphics renderer" choice in Settings does the same and is kept for later starts.

## Where your files go

- Saves, settings, logs, screenshots, reports and mods: `~/Documents/Bayte Realization/Deal or Force/`
  (your desktop's own Documents folder, whatever it is called in your language). On a system
  without a Documents folder (a server image, WSL): `~/.local/share/Bayte Realization/Deal or Force/`.
- The engine's own files (the renderer choice, the engine log `logs/godot.log`):
  `~/.local/share/godot/app_userdata/Deal or Force/`.

## Text in Chinese and Hindi

The game uses the system's fonts for these scripts. On Ubuntu or Debian:

```sh
sudo apt install fonts-noto-cjk fonts-noto-core
```

(`fonts-wqy-zenhei` also works for Chinese.)

## Native kernels

`data_DealOrForce_linuxbsd_x86_64/libdof_kernels.so`, when it is there, speeds up parts of the
simulation. Without it the game runs the same rules in C#, a little slower; the log says
`[dof-kernels] available=False`.

## Something wrong?

Settings > `Report a problem` writes a zip into the `reports` folder above. Send it with a word
about what happened.
