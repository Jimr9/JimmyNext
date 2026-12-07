#!/usr/bin/env bash
# Build jimmy-engine-host.exe the way Nexus builds its published Windows release
# (.nexus-src/.github/workflows/release.yml -> scripts/build-windows-cross.sh): on Linux (WSL
# Ubuntu here), with Ubuntu's MinGW-w64 cross toolchain (gcc/gfortran 13, win32 thread model),
# Rust 1.93.1, and FFTW 3.3.10 built static with SIMD -- so the gfortran, OpenMP, C++ and thread
# runtimes and FFTW are all linked INTO the exe, with no runtime DLLs beside it, exactly as in
# Nexus.exe. (2026-12-07, operator: "build it just like Nexus is doing it so we remain the same
# as Nexus".) The native MSYS2 UCRT64 build linked libgfortran-5.dll / libstdc++-6.dll /
# libfftw3f-3.dll as DLLs beside a static libgomp, which Nexus's release never does.
#
# Run from Windows:  wsl -d Ubuntu -- bash /mnt/c/claude/JimmyNext/scripts/build-engine-cross.sh
# One-time setup (as root in WSL):
#   apt-get install gcc-mingw-w64-x86-64 g++-mingw-w64-x86-64 gfortran-mingw-w64-x86-64 \
#     binutils-mingw-w64-x86-64 libboost-dev cmake ninja-build build-essential nasm curl rsync
#   and rustup with toolchain 1.93.1 + target x86_64-pc-windows-gnu (as the user).
# The exe lands in EngineHost/target/x86_64-pc-windows-gnu/release/, where Jimmy.csproj takes it.
set -euo pipefail

WIN_REPO=/mnt/c/claude/JimmyNext
WORK="$HOME/jn-engine"                      # a Linux-side copy: building on /mnt/c is very slow
TARGET=x86_64-pc-windows-gnu
FFTW_VER=3.3.10
FFTW_SHA256=56c932549852cddcfafdab3820b0200c7742675be92179e59e6215b340e26467   # as Nexus pins it
export FFTW_MINGW_PREFIX="$HOME/jn-fftw-mingw"
source "$HOME/.cargo/env"

die() { echo "ERROR: $*" >&2; exit 1; }

# 1 -- sources (EngineHost with its prepared .nexus-src, and the icon build.rs embeds)
[ -d "$WIN_REPO/EngineHost/.nexus-src" ] || die "run scripts/prepare-nexus.ps1 first"
mkdir -p "$WORK"
rsync -a --delete --exclude '/EngineHost/target/' --exclude '/EngineHost/.nexus-src/target/' \
  --exclude '/EngineHost/.nexus-src/libtempo/build*/' --exclude '/EngineHost/.nexus-src/node_modules/' \
  --exclude '/EngineHost/.nexus-src/web/node_modules/' \
  "$WIN_REPO/EngineHost" "$WORK/"
cp "$WIN_REPO/jimmy.ico" "$WORK/jimmy.ico"

# 2 -- FFTW3f, static, SIMD codelets, FFTW's own aligned malloc: Nexus's exact configure line
fftw_cfg=(--host=x86_64-w64-mingw32 --enable-float --enable-static --disable-shared
  --enable-sse2 --enable-avx --enable-avx2 --with-our-malloc)
stamp="$FFTW_MINGW_PREFIX/.nexus-fftw"
if [ -f "$FFTW_MINGW_PREFIX/lib/libfftw3f.a" ] && [ "$(cat "$stamp" 2>/dev/null)" = "$FFTW_VER ${fftw_cfg[*]}" ]; then
  echo "FFTW $FFTW_VER: cached"
else
  rm -rf "$FFTW_MINGW_PREFIX"; tmp="$(mktemp -d)"
  ( cd "$tmp"
    curl -fsSL -o fftw.tgz "https://www.fftw.org/fftw-${FFTW_VER}.tar.gz"
    echo "$FFTW_SHA256  fftw.tgz" | sha256sum -c - >/dev/null || die "FFTW checksum mismatch"
    tar xf fftw.tgz && cd "fftw-${FFTW_VER}"
    ./configure "${fftw_cfg[@]}" --prefix="$FFTW_MINGW_PREFIX" >/dev/null
    make -j"$(nproc)" >/dev/null && make install >/dev/null )
  rm -rf "$tmp"
  [ -f "$FFTW_MINGW_PREFIX/lib/libfftw3f.a" ] || die "FFTW build failed"
  echo "$FFTW_VER ${fftw_cfg[*]}" > "$stamp"
  echo "FFTW $FFTW_VER: built"
fi

# 3 -- the same path remapping Nexus's script sets (no home path baked into the exe)
NX="$WORK/EngineHost/.nexus-src"
export RUSTFLAGS="--remap-path-prefix=$HOME=~"
export CFLAGS="-ffile-prefix-map=$HOME=~"
export CXXFLAGS="-ffile-prefix-map=$HOME=~"
export CMAKE_Fortran_COMPILER_LAUNCHER="$NX/scripts/fortran-remap-home.sh"
chmod +x "$NX/scripts/fortran-remap-home.sh" 2>/dev/null || true
# build.rs embeds the icon with plain `windres`; give it the cross one.
mkdir -p "$HOME/.local/jn-bin"; ln -sf "$(command -v x86_64-w64-mingw32-windres)" "$HOME/.local/jn-bin/windres"
export PATH="$HOME/.local/jn-bin:$PATH"

# 4 -- the engine
cd "$WORK/EngineHost"
cargo +1.93.1 build --release --target "$TARGET"
EXE="$WORK/EngineHost/target/$TARGET/release/jimmy-engine-host.exe"
[ -f "$EXE" ] || die "no exe"

# 5 -- it must import no MinGW runtime DLL, as Nexus.exe imports none
bad=$(x86_64-w64-mingw32-objdump -p "$EXE" | grep -i "DLL Name" | grep -i -E "gfortran|stdc\+\+|fftw|quadmath|gcc_s|winpthread|gomp" || true)
[ -z "$bad" ] || die "the exe still imports runtime DLLs: $bad"

OUT="$WIN_REPO/EngineHost/target/$TARGET/release"
mkdir -p "$OUT"
cp "$EXE" "$OUT/jimmy-engine-host.exe"
echo "OK: $OUT/jimmy-engine-host.exe (static runtimes, no MinGW DLLs)"
