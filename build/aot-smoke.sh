#!/usr/bin/env bash
# Runs the Native AOT build that build/package.sh published (FS-809), because the test suites run on the JIT and can't
# catch a failure that only AOT has: code it couldn't compile, or a native library it doesn't find.
#
#   build/aot-smoke.sh <rid>      e.g. build/aot-smoke.sh osx-arm64, after build/package.sh osx-arm64 <version>
#
# The command reads, fills and exports a form (PDFium, HarfBuzz font subsetting) and answers as an MCP server; the app
# opens a form on screen (Avalonia, Skia) and must still be running, with no unexpected error logged, seconds later.
set -euo pipefail

rid="${1:?rid, e.g. osx-arm64}"
root="$(cd "$(dirname "$0")/.." && pwd)"
publish="$root/artifacts/publish/$rid"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

ext=""
if [[ $rid == win-* ]]; then ext=".exe"; fi
cli="$publish/chainpen$ext"
app="$publish/Chainpen.App$ext"

fail() { echo "AOT smoke test failed: $*" >&2; exit 1; }

# Each must be a native executable, not a launcher for a .dll the JIT runs.
for file in "$cli" "$app"; do
  [[ -f $file ]] || fail "$file is missing"
done
if ls "$publish"/Chainpen.*.dll "$publish"/chainpen.dll >/dev/null 2>&1; then
  fail "managed Chainpen assemblies were published: this isn't a Native AOT build"
fi
# AOT can't load satellite assemblies: one left beside the executable is a translation that shows in English
# (Directory.Build.targets compiles them in).
if ls "$publish"/*/*.resources.dll >/dev/null 2>&1; then
  fail "translations were left as satellite assemblies instead of compiled in: $(ls "$publish"/*/*.resources.dll)"
fi

# Reading scanned pages on macOS (FS-953) needs the Vision library beside the app, for both Mac architectures.
if [[ $rid == osx-* ]]; then
  vision="$publish/libchainpen-vision.dylib"
  [[ -f $vision ]] || fail "libchainpen-vision.dylib is missing, so scanned pages can't be read"
  lipo -info "$vision" | grep -q "x86_64 arm64\|arm64 x86_64" || fail "libchainpen-vision.dylib isn't universal: $(lipo -info "$vision")"
fi

# On Linux, a bundled Tesseract (FS-953) must find everything it needs beside it or on any Linux the app runs on.
if [[ $rid == linux-* && -f "$publish/libtesseract.so.5" ]]; then
  [[ -f "$publish/tessdata/eng.traineddata" ]] || fail "Tesseract is bundled without its English model"
  missing="$(ldd "$publish/libtesseract.so.5" | grep "not found" || true)"
  [[ -z $missing ]] || fail "the bundled Tesseract can't find: $missing"
  ldd "$publish/libtesseract.so.5" | grep -q "$publish/libleptonica.so.6" || fail "the bundled Tesseract doesn't use the bundled Leptonica"
fi

echo "· chainpen info"
"$cli" info "$root/samples/form-fields.pdf" | grep -q "fields" || fail "info didn't describe the form"

echo "· chainpen fill, then read the filled copy back"
filled="$work/filled.pdf"
printf '{"Heard": ["Friend", "Search"]}' > "$work/values.json"
"$cli" fill "$root/samples/form-fields.pdf" --out "$filled" --unlocked \
  --set "Name=Zoë Müller" --set State=VIC --values "$work/values.json"
fields="$("$cli" fields "$filled")"
grep -q "Zo.* M.*ller" <<< "$fields" || fail "the filled name didn't come back: $fields"
grep -q "VIC" <<< "$fields" || fail "the chosen state didn't come back"
grep -q "Friend" <<< "$fields" || fail "the multi-select answers didn't come back"

echo "· chainpen mcp"
reply="$(printf '%s\n' \
  '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}' \
  '{"jsonrpc":"2.0","id":2,"method":"tools/list"}' | "$cli" mcp)"
grep -q '"tools"' <<< "$reply" || fail "the MCP server didn't list its tools: $reply"

echo "· the app opens a form and stays up"
# Its settings go to a fresh folder (macOS and Linux), so a local run leaves the person's own Chainpen alone, and the
# update check looks in an empty folder rather than at GitHub.
log="$work/trace.txt"
mkdir -p "$work/home" "$work/updates"
launch=("$app" "$root/samples/form-fields.pdf")
if [[ $rid == linux-* && -z ${DISPLAY:-} ]]; then launch=(xvfb-run -a "${launch[@]}"); fi
HOME="$work/home" XDG_CONFIG_HOME="$work/home/.config" CHAINPEN_TRACE_FILE="$log" CHAINPEN_UPDATE_FOLDER="$work/updates" \
  "${launch[@]}" &
pid=$!
sleep 8
if ! kill -0 "$pid" 2>/dev/null; then
  status=0
  wait "$pid" || status=$?
  [[ -f $log ]] && cat "$log" >&2
  fail "the app exited (status $status) instead of staying open"
fi
kill "$pid" 2>/dev/null || true
wait "$pid" 2>/dev/null || true
if [[ -f $log ]] && grep -q "Unexpected error" "$log"; then
  cat "$log" >&2
  fail "the app logged an unexpected error"
fi

echo "AOT smoke test passed for $rid"
