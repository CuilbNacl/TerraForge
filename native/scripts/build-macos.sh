#!/usr/bin/env bash
set -euo pipefail

EDITION="${1:-lite}"
RUNTIME="${2:-osx-arm64}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DESKTOP_PROJ="$REPO_ROOT/src/Merch.Desktop.Avalonia/Merch.Desktop.Avalonia.csproj"
RELEASE_DIR="$REPO_ROOT/release_package"
ICON_PNG="$REPO_ROOT/assets/shared/app-icon.png"

VERSION="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["version"])' "$REPO_ROOT/build/release.json")"
VERSION_TAG="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["versionTag"])' "$REPO_ROOT/build/release.json")"

mkdir -p "$RELEASE_DIR"

generate_icns() {
  local src_png="$1"
  local out_icns="$2"
  local work_dir
  work_dir="$(mktemp -d "${TMPDIR:-/tmp}/terraforge-icns-XXXXXX")"
  local iconset="$work_dir/app.iconset"
  mkdir -p "$iconset"
  for sz in 16 32 128 256 512; do
    sips -z "$sz" "$sz" "$src_png" --out "$iconset/icon_${sz}x${sz}.png" >/dev/null
    local dbl=$((sz * 2))
    sips -z "$dbl" "$dbl" "$src_png" --out "$iconset/icon_${sz}x${sz}@2x.png" >/dev/null
  done
  iconutil -c icns "$iconset" -o "$out_icns"
  rm -rf "$work_dir"
}

build_edition() {
  local ed="$1"
  local msbuild_ed="Full"
  local asm_name="TerraForge"
  local display_name="TerraForge"
  local display_zh="泰拉造物工坊"
  local bundle_id="io.github.cuilbnacl.terraforge"
  local expected_fonts=7
  local expect_serif=1
  local label="Full"

  if [[ "$ed" == "lite" ]]; then
    msbuild_ed="Lite"
    asm_name="TerraForgeLite"
    display_name="TerraForge Lite"
    display_zh="泰拉造物工坊 精简版"
    bundle_id="io.github.cuilbnacl.terraforge.lite"
    expected_fonts=2
    expect_serif=0
    label="Lite"
  fi

  local stage_root
  stage_root="$(mktemp -d "${TMPDIR:-/tmp}/terraforge-macos-${ed}-XXXXXX")"
  trap 'rm -rf "$stage_root"' RETURN

  local payload_dir="$stage_root/payload"
  mkdir -p "$payload_dir"

  echo "=== Publishing $msbuild_ed ($RUNTIME, $asm_name) ==="
  dotnet publish "$DESKTOP_PROJ" \
    -c Release \
    -r "$RUNTIME" \
    --self-contained true \
    -p:MerchEdition="$msbuild_ed" \
    -p:MerchAssemblyName="$asm_name" \
    -p:PublishSingleFile=false \
    -p:DebugType=none \
    -p:DebugSymbols=false \
    -o "$payload_dir"

  find "$payload_dir" -maxdepth 1 -name "*.pdb" -delete
  chmod +x "$payload_dir/$asm_name"

  # Verify critical files and font closure
  for req in "$asm_name" "$asm_name.dll" "$asm_name.deps.json" "$asm_name.runtimeconfig.json" "assets/catalog.json" "assets/fonts/MiSansVF.ttf"; do
    [[ -f "$payload_dir/$req" ]] || { echo "Missing required payload file: $req" >&2; exit 1; }
  done

  local font_count
  font_count="$(find "$payload_dir/assets/fonts" -maxdepth 1 -type f | wc -l | tr -d ' ')"
  local has_serif=0
  [[ -f "$payload_dir/assets/fonts/SourceHanSerifSC-Bold.otf" ]] && has_serif=1
  if [[ "$font_count" -ne "$expected_fonts" || "$has_serif" -ne "$expect_serif" ]]; then
    echo "Font closure mismatch for $ed: count=$font_count (expected $expected_fonts), serif=$has_serif (expected $expect_serif)" >&2
    exit 1
  fi

  # Write edition manifest
  cat > "$payload_dir/assets/edition.json" <<EOF
{
  "name": "$display_name",
  "nameZh": "$display_zh",
  "edition": "$ed",
  "version": "$VERSION",
  "runtime": "$RUNTIME",
  "packaging": "macos-app-bundle"
}
EOF

  # Assemble .app bundle
  local app_bundle="$stage_root/${display_name}.app"
  mkdir -p "$app_bundle/Contents/MacOS" "$app_bundle/Contents/Resources"
  cp -a "$payload_dir/." "$app_bundle/Contents/MacOS/"

  if command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1; then
    generate_icns "$ICON_PNG" "$app_bundle/Contents/Resources/app-icon.icns"
  fi

  cat > "$app_bundle/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>${display_name}</string>
  <key>CFBundleDisplayName</key>
  <string>${display_name}</string>
  <key>CFBundleIdentifier</key>
  <string>${bundle_id}</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>${asm_name}</string>
  <key>CFBundleIconFile</key>
  <string>app-icon</string>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

  # Ad-hoc sign so Apple Silicon Gatekeeper can execute after user strips quarantine
  if command -v codesign >/dev/null 2>&1; then
    codesign --force --deep --sign - "$app_bundle"
  fi

  if command -v hdiutil >/dev/null 2>&1; then
    local dmg_stage="$stage_root/dmg"
    mkdir -p "$dmg_stage"
    cp -a "$app_bundle" "$dmg_stage/"
    ln -s /Applications "$dmg_stage/Applications"
    local dmg_out="$RELEASE_DIR/TerraForge-${label}-${VERSION_TAG}-${RUNTIME}.dmg"
    rm -f "$dmg_out"
    hdiutil create -volname "$display_name" -srcfolder "$dmg_stage" -ov -format UDZO "$dmg_out"
    echo "Created DMG: $dmg_out ($(du -h "$dmg_out" | cut -f1))"
  else
    local zip_out="$RELEASE_DIR/TerraForge-${label}-${VERSION_TAG}-${RUNTIME}.zip"
    (cd "$stage_root" && zip -qry "$zip_out" "${display_name}.app")
    echo "Created ZIP (hdiutil unavailable): $zip_out"
  fi

  rm -rf "$stage_root"
  trap - RETURN
}

if [[ "$EDITION" == "all" ]]; then
  build_edition full
  build_edition lite
else
  build_edition "$EDITION"
fi

echo "=== macOS build complete ==="
