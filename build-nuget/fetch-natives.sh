#!/usr/bin/env bash
#
# Downloads the per-platform native binaries (libserum, libzedmd) from their GitHub releases
# and stages them under native/nuget/runtimes/<rid>/native/ so the LibDmd.Core.Native.<rid>
# packages can pick them up.
#
# Env overrides: SERUM_VERSION, ZEDMD_VERSION, RIDS
#
# Requires: bash 4+, curl, tar, and for the zip archives Windows' own tar.exe, unzip, bsdtar or python3.
# Runs on Linux/macOS and on Windows via Git Bash.
#
set -euo pipefail

SERUM_VERSION="${SERUM_VERSION:-2.8.2}"
ZEDMD_VERSION="${ZEDMD_VERSION:-0.11.0}"
RIDS="${RIDS:-win-x64 osx-x64 osx-arm64 linux-x64}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
STAGE="$ROOT/native/nuget/runtimes"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

# rid -> upstream archive suffix
serum_asset() { case "$1" in
  win-x64)   echo "win-x64.zip" ;;
  osx-x64)   echo "macos-x64.tar.gz" ;;
  osx-arm64) echo "macos-arm64.tar.gz" ;;
  linux-x64) echo "linux-x64.tar.gz" ;;
  *) echo "" ;; esac; }
zedmd_asset() { case "$1" in
  win-x64)   echo "win-x64-Release.zip" ;;
  osx-x64)   echo "macos-x64.tar.gz" ;;
  osx-arm64) echo "macos-arm64.tar.gz" ;;
  linux-x64) echo "linux-x64.tar.gz" ;;
  *) echo "" ;; esac; }

# The tools are looked for before anything is downloaded. A runner image can lose one from one week to
# the next (the Git Bash of windows-latest came without unzip from image 20261207 on), and the '|| true'
# on tar below would turn a missing tar into an empty folder.
for tool in curl tar find; do
  command -v "$tool" >/dev/null 2>&1 || { echo "fetch-natives.sh needs $tool, which isn't on the PATH." >&2; exit 1; }
done

# What unpacks a zip, if one of the requested archives is one: a tool of the system where there is one,
# not one that an image happens to carry. On Windows that is its own tar.exe, a bsdtar, which reads zip;
# the tar of Git Bash is GNU tar and doesn't.
ZIP_EXTRACTOR=""
WINDOWS_TAR="${SYSTEMROOT:-${WINDIR:-}}/System32/tar.exe"
for rid in $RIDS; do
  case "$(serum_asset "$rid") $(zedmd_asset "$rid")" in *.zip*) ;; *) continue ;; esac
  if [ -n "${SYSTEMROOT:-${WINDIR:-}}" ] && [ -x "$WINDOWS_TAR" ]; then ZIP_EXTRACTOR=windows-tar
  elif command -v unzip >/dev/null 2>&1; then ZIP_EXTRACTOR=unzip
  elif command -v bsdtar >/dev/null 2>&1; then ZIP_EXTRACTOR=bsdtar
  elif command -v python3 >/dev/null 2>&1; then ZIP_EXTRACTOR=python3
  else
    echo "fetch-natives.sh can't extract the zip archives of $rid here: it needs Windows' own tar.exe, unzip, bsdtar or python3." >&2
    exit 1
  fi
  echo "zip archives are extracted with $ZIP_EXTRACTOR"
  break
done

# a path as a Windows program takes it, without relying on Git Bash converting the argument
windows_path() { cygpath -m "$1" 2>/dev/null || echo "$1"; }

unzip_archive() { # archive destdir
  case "$ZIP_EXTRACTOR" in
    windows-tar) "$WINDOWS_TAR" -xf "$(windows_path "$1")" -C "$(windows_path "$2")" ;;
    unzip)       unzip -o -q "$1" -d "$2" ;;
    bsdtar)      bsdtar -xf "$1" -C "$2" ;;
    python3)     python3 -m zipfile -e "$1" "$2" ;;
    *) echo "no zip extractor was chosen for $1" >&2; exit 1 ;;
  esac
}

extract() { # archive destdir
  mkdir -p "$2"
  case "$1" in
    *.zip)    unzip_archive "$1" "$2" ;;
    # '|| true': Git Bash on Windows can't create the tarball's symlinks; the real (versioned)
    # files still extract, which is all copy_libs needs. On Linux/macOS CI this is lossless.
    *.tar.gz) tar -xzf "$1" -C "$2" 2>/dev/null || true ;;
    *) echo "unknown archive: $1" >&2; exit 1 ;;
  esac
}

# copy shared libraries (deref symlinks to real files), skipping static libs / exes / test data
copy_libs() { # srcdir destdir
  find "$1" -type f \( -name '*.dll' -o -name '*.so' -o -name '*.so.*' -o -name '*.dylib' \) \
    ! -path '*/test/*' -print0 | while IFS= read -r -d '' f; do
    cp -fL "$f" "$2/"
  done
}

for rid in $RIDS; do
  dest="$STAGE/$rid/native"
  rm -rf "$dest"; mkdir -p "$dest"
  sdir="$TMP/serum-$rid"; zdir="$TMP/zedmd-$rid"

  sasset="$(serum_asset "$rid")"
  zasset="$(zedmd_asset "$rid")"
  surl="https://github.com/PPUC/libserum/releases/download/v${SERUM_VERSION}/libserum-${SERUM_VERSION}-${sasset}"
  zurl="https://github.com/PPUC/libzedmd/releases/download/v${ZEDMD_VERSION}/libzedmd-${ZEDMD_VERSION}-${zasset}"
  # keep the real extension (.zip / .tar.gz) so extract() can detect the archive type
  sarch="$TMP/serum-${rid}-${sasset}"
  zarch="$TMP/zedmd-${rid}-${zasset}"

  echo "[$rid] downloading libserum  $surl"
  curl -fsSL "$surl" -o "$sarch"
  echo "[$rid] downloading libzedmd  $zurl"
  curl -fsSL "$zurl" -o "$zarch"

  extract "$sarch" "$sdir"
  extract "$zarch" "$zdir"
  copy_libs "$sdir" "$dest"
  copy_libs "$zdir" "$dest"

  # Ensure the primary libs carry the canonical name the NativeLibraryLoader resolver expects
  # (serum64.dll/zedmd64.dll on Windows; libserum/libzedmd.{dylib,so} elsewhere).
  case "$rid" in
    osx-*)
      [ -f "$dest/libserum.dylib" ] || cp -fL "$(ls "$dest"/libserum*.dylib | head -1)" "$dest/libserum.dylib"
      [ -f "$dest/libzedmd.dylib" ] || cp -fL "$(ls "$dest"/libzedmd*.dylib | head -1)" "$dest/libzedmd.dylib"
      ;;
    linux-*)
      [ -f "$dest/libserum.so" ] || cp -fL "$(ls "$dest"/libserum.so* | head -1)" "$dest/libserum.so"
      [ -f "$dest/libzedmd.so" ] || cp -fL "$(ls "$dest"/libzedmd.so* | head -1)" "$dest/libzedmd.so"
      # libzedmd needs libserialport and libsockpp by their sonames (libserialport.so.0,
      # libsockpp.so.1). The tarball has those as symlinks, which Git Bash can't extract.
      for lib in libserialport libsockpp; do
        versioned="$(ls "$dest/$lib".so.*.*.* 2>/dev/null | head -1)"
        if [ -n "$versioned" ]; then
          soname="${versioned%.*.*}"
          [ -f "$soname" ] || cp -fL "$versioned" "$soname"
        fi
      done
      # The serial port shim P/Invokes "libserialport".
      [ -f "$dest/libserialport.so" ] || cp -fL "$dest/libserialport.so.0" "$dest/libserialport.so"
      ;;
  esac

  # Vendored extra natives: libusb-1.0 (PIN2DMD / PinDMD2) and libftd2xx (PinDMD1) don't have a
  # single canonical upstream release like serum/zedmd, so they're sourced from a vendored drop.
  # Place the per-OS binaries under native/vendor/<rid>/ using the resolver's canonical names
  # (libusb-1.0.dll / libusb-1.0.0.dylib / libusb-1.0.so.0; ftd2xx.dll / libftd2xx.dylib /
  # libftd2xx.so) and they get packaged here. See native/vendor/README.md.
  vendor="$ROOT/native/vendor/$rid"
  if [ -d "$vendor" ]; then
    echo "[$rid] staging vendored natives from native/vendor/$rid"
    copy_libs "$vendor" "$dest"
  fi

  echo "[$rid] staged: $(cd "$dest" && ls | tr '\n' ' ')"

  # Sanity: libusb-1.0 is required by PIN2DMD / PinDMD2 and is vendored (not downloaded), so warn
  # loudly if it didn't get staged — otherwise the package ships fine but fails at the consumer's
  # first P/Invoke with DllNotFoundException. Non-fatal: serum/zedmd-only packages are still valid.
  ls "$dest"/libusb-1.0.* >/dev/null 2>&1 \
    || echo "[$rid] WARNING: libusb-1.0 not staged — PIN2DMD/PinDMD2 will fail at runtime. Drop it under native/vendor/$rid/ (see native/vendor/README.md)."
done

echo "Done. Native binaries staged under native/nuget/runtimes/ (libserum $SERUM_VERSION, libzedmd $ZEDMD_VERSION; plus any native/vendor/ drops)."
