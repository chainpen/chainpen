#!/usr/bin/env bash
# Builds Tesseract and Leptonica for the Linux packages (FS-953), as fixed versions with only what Chainpen uses: the
# app hands Tesseract greyscale pixels, so no image formats, archives, curl, OpenMP or training tools. Output, ready
# for build/package.sh to copy beside the app:
#
#   artifacts/tesseract/<rid>/libtesseract.so.5, libleptonica.so.6 (found through RPATH $ORIGIN)
#   artifacts/tesseract/<rid>/tessdata/eng.traineddata (the fast English model, 4 MB)
#
#   build/build-tesseract.sh linux-x64      on a Linux machine of that architecture, with cmake and a C++ compiler
#
# Set BUILD_JOBS to compile fewer files at once on a machine short of memory (each takes up to about 1 GB).
#
# Built on the same runner as the app, so it needs no newer system libraries than the app does. Keeping it patched is
# ours: watch Tesseract and Leptonica releases as we watch PDFium's.
set -euo pipefail

rid="${1:?rid, e.g. linux-x64}"
[[ $rid == linux-* ]] || { echo "Tesseract is only bundled on Linux." >&2; exit 1; }

# Pinned versions and the SHA-256 of each download, so a changed download fails the build. When a version changes,
# empty its checksum: the next run prints the new one and stops, to be checked and pinned here.
leptonica_version="1.85.0"
leptonica_sha256="3745ae3bf271a6801a2292eead83ac926e3a9bc1bf622e9cd4dd0f3786e17205"
tesseract_version="5.5.1"
tesseract_sha256="a7a3f2a7420cb6a6a94d80c24163e183cf1d2f1bed2df3bbc397c81808a57237"
tessdata_commit="4.1.0"
tessdata_sha256="7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2"

root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/artifacts/tesseract/$rid"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

fetch() { # url sha256 file
  if command -v curl >/dev/null; then curl -fsSL "$1" -o "$work/$3"; else wget -q "$1" -O "$work/$3"; fi
  local actual
  actual="$(sha256sum "$work/$3" | cut -d' ' -f1)"
  if [[ -z $2 ]]; then
    echo "No checksum pinned for $3: it's $actual. Pin it in $0 and run again." >&2
    exit 1
  fi
  [[ $actual == "$2" ]] || { echo "$3 isn't the pinned download: $actual, expected $2" >&2; exit 1; }
}

fetch "https://github.com/DanBloomberg/leptonica/releases/download/$leptonica_version/leptonica-$leptonica_version.tar.gz" "$leptonica_sha256" leptonica.tar.gz
fetch "https://github.com/tesseract-ocr/tesseract/archive/refs/tags/$tesseract_version.tar.gz" "$tesseract_sha256" tesseract.tar.gz
fetch "https://github.com/tesseract-ocr/tessdata_fast/raw/$tessdata_commit/eng.traineddata" "$tessdata_sha256" eng.traineddata

prefix="$work/prefix"
jobs="${BUILD_JOBS:-$(nproc)}"
tar -xzf "$work/leptonica.tar.gz" -C "$work"
cmake -S "$work/leptonica-$leptonica_version" -B "$work/leptonica-build" -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="$prefix" -DBUILD_SHARED_LIBS=ON -DBUILD_PROG=OFF -DSW_BUILD=OFF \
  -DENABLE_ZLIB=OFF -DENABLE_PNG=OFF -DENABLE_GIF=OFF -DENABLE_JPEG=OFF -DENABLE_TIFF=OFF -DENABLE_WEBP=OFF -DENABLE_OPENJPEG=OFF \
  -DCMAKE_INSTALL_RPATH='$ORIGIN'
cmake --build "$work/leptonica-build" --parallel "$jobs"
cmake --install "$work/leptonica-build"

tar -xzf "$work/tesseract.tar.gz" -C "$work"
cmake -S "$work/tesseract-$tesseract_version" -B "$work/tesseract-build" -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="$prefix" -DCMAKE_PREFIX_PATH="$prefix" -DBUILD_SHARED_LIBS=ON \
  -DBUILD_TRAINING_TOOLS=OFF -DDISABLE_ARCHIVE=ON -DDISABLE_CURL=ON -DGRAPHICS_DISABLED=ON -DOPENMP_BUILD=OFF \
  -DSW_BUILD=OFF -DCMAKE_INSTALL_RPATH='$ORIGIN'
cmake --build "$work/tesseract-build" --parallel "$jobs"
cmake --install "$work/tesseract-build"

rm -rf "$out"
mkdir -p "$out/tessdata"
# The real files under their sonames, which is what each library asks the loader for.
lib="$(find "$prefix" -name 'libtesseract.so.5*' -type f | head -1)"
lept="$(find "$prefix" -name 'libleptonica.so.6*' -type f | head -1)"
cp "$lib" "$out/libtesseract.so.5"
cp "$lept" "$out/libleptonica.so.6"
strip --strip-unneeded "$out"/*.so.*
cp "$work/eng.traineddata" "$out/tessdata/"
# Their licences travel with the app, beside the others in Licenses (THIRD-PARTY-NOTICES.md).
mkdir -p "$out/Licenses"
cp "$work/tesseract-$tesseract_version/LICENSE" "$out/Licenses/Tesseract.txt"
cp "$work/leptonica-$leptonica_version/leptonica-license.txt" "$out/Licenses/Leptonica.txt"
ldd "$out/libtesseract.so.5"
echo "Built Tesseract $tesseract_version and Leptonica $leptonica_version into $out"
