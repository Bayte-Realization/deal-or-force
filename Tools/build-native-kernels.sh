#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
#
# Builds libdof_kernels.so, the Linux x86-64 build of native/dof_kernels, inside Linux
# (WSL's Ubuntu included). Windows has no Linux linker, so Tools/build.ps1 -Platform linux
# never builds it; it picks up what this script leaves in tmp_logs/native_kernels/linux-x64/.
#
#   Tools/build-native-kernels.sh                      # test, build, stage
#   Tools/build-native-kernels.sh --skip-test          # build and stage only
#   Tools/build-native-kernels.sh --install "<game>"   # also copy into an unpacked Linux build
#
# Needs cargo (rustup.rs) and a C toolchain (build-essential). Plain bash, no PowerShell.
# CARGO_TARGET_DIR may point the build somewhere faster than /mnt/d, which WSL reads slowly.
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
crate="$repo/native/dof_kernels"
target="x86_64-unknown-linux-gnu"
stage="$repo/tmp_logs/native_kernels/linux-x64"
skip_test=0
install_into=""

while [ $# -gt 0 ]; do
    case "$1" in
        --skip-test) skip_test=1 ;;
        --install) shift; install_into="${1:-}" ;;
        -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
    shift
done

if [ "$(uname -s)" != "Linux" ]; then
    echo "This script builds the Linux library and runs inside Linux (WSL's Ubuntu will do)." >&2
    exit 2
fi
if [ "$(uname -m)" != "x86_64" ]; then
    echo "This machine is $(uname -m); the Linux build of the game is x86_64." >&2
    exit 2
fi
if [ -x "$HOME/.cargo/bin/cargo" ]; then export PATH="$HOME/.cargo/bin:$PATH"; fi
if ! command -v cargo >/dev/null 2>&1; then
    echo "cargo not found. Install Rust (https://rustup.rs) and a C toolchain (sudo apt install build-essential)." >&2
    exit 2
fi
if ! command -v cc >/dev/null 2>&1; then
    echo "No C compiler/linker (cc). Install it: sudo apt install build-essential" >&2
    exit 2
fi

export CARGO_TARGET_DIR="${CARGO_TARGET_DIR:-$repo/tmp_logs/rust_target_linux}"
mkdir -p "$CARGO_TARGET_DIR" "$stage"
# The rule of the repository: scratch folders under the project carry an empty .gdignore.
[ -f "$repo/tmp_logs/.gdignore" ] || : > "$repo/tmp_logs/.gdignore"

# Baseline x86-64 (no target-cpu=native): the library goes to other people's machines and picks
# AVX2 at run time. The soname is the file name the loader asks for.
export RUSTFLAGS="${RUSTFLAGS:-} -C link-arg=-Wl,-soname,libdof_kernels.so"

if [ "$skip_test" -eq 0 ]; then
    echo "== cargo test --release ($target) =="
    cargo test --release --locked --manifest-path "$crate/Cargo.toml" --target "$target"
fi

echo "== cargo build --release --target $target =="
cargo build --release --locked --manifest-path "$crate/Cargo.toml" --target "$target"

built="$CARGO_TARGET_DIR/$target/release/libdof_kernels.so"
if [ ! -f "$built" ]; then
    echo "cargo reported success and left no $built" >&2
    exit 1
fi
cp -f "$built" "$stage/libdof_kernels.so"
# A fresh timestamp: the stage has just been confirmed against the current sources, and
# Tools/build.ps1 refuses a library older than them.
touch "$stage/libdof_kernels.so"
if command -v strip >/dev/null 2>&1; then strip --strip-unneeded "$stage/libdof_kernels.so"; fi

# What the loader checks first: the three entry points, and which glibc it will need.
if command -v nm >/dev/null 2>&1; then
    for symbol in dof_kernels_abi_version dof_kernels_simd_level dof_kernels_capabilities; do
        if ! nm -D --defined-only "$stage/libdof_kernels.so" | grep -q " $symbol\$"; then
            echo "libdof_kernels.so does not export $symbol" >&2
            exit 1
        fi
    done
fi
if command -v objdump >/dev/null 2>&1; then
    glibc="$(objdump -T "$stage/libdof_kernels.so" | grep -o 'GLIBC_[0-9.]*' | sort -t. -k2,2n -k3,3n -u | tail -1 || true)"
    echo "needs glibc: ${glibc:-unknown} (a system with an older glibc runs the game with the C# kernels instead)"
fi
echo "staged: $stage/libdof_kernels.so ($(stat -c %s "$stage/libdof_kernels.so") bytes)"

if [ -n "$install_into" ]; then
    data="$install_into/data_DealOrForce_linuxbsd_x86_64"
    if [ ! -d "$data" ]; then
        echo "$install_into is not an unpacked Linux build (no data_DealOrForce_linuxbsd_x86_64)" >&2
        exit 1
    fi
    cp -f "$stage/libdof_kernels.so" "$data/libdof_kernels.so"
    echo "installed: $data/libdof_kernels.so"
fi
