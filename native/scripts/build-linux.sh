#!/usr/bin/env bash
set -euo pipefail

EDITION="${1:-lite}"
RUNTIME="${2:-linux-x64}"
SKIP_APPIMAGE="${SKIP_APPIMAGE:-0}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DESKTOP_PROJ="$REPO_ROOT/src/Merch.Desktop.Avalonia/Merch.Desktop.Avalonia.csproj"
RELEASE_DIR="$REPO_ROOT/release_package"
ICON_PNG="$REPO_ROOT/assets/shared/app-icon.png"

VERSION="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["version"])' "$REPO_ROOT/build/release.json")"
VERSION_TAG="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["versionTag"])' "$REPO_ROOT/build/release.json")"

case "$RUNTIME" in
  linux-x64) APPIMAGE_ARCH="x86_64" ;;
  linux-arm64) APPIMAGE_ARCH="aarch64" ;;
  *) echo "Unsupported Linux runtime: $RUNTIME" >&2; exit 1 ;;
esac

mkdir -p "$RELEASE_DIR"

build_edition() {
  local ed="$1"
  local msbuild_ed="Full"
  local asm_name="TerraForge"
  local display_name="TerraForge"
  local display_zh="泰拉造物工坊"
  local expected_fonts=7
  local expect_serif=1
  local label="Full"

  if [[ "$ed" == "lite" ]]; then
    msbuild_ed="Lite"
    asm_name="TerraForgeLite"
    display_name="TerraForge Lite"
    display_zh="泰拉造物工坊 精简版"
    expected_fonts=6
    expect_serif=0
    label="Lite"
  fi

  local stage_root
  stage_root="$(mktemp -d "${TMPDIR:-/tmp}/terraforge-linux-${ed}-XXXXXX")"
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
  "packaging": "linux-self-contained-dir"
}
EOF

  # Create portable tar.gz archive (contains clean top-level folder)
  local folder_name="TerraForge-${label}-${VERSION_TAG}-${RUNTIME}"
  local tar_stage="$stage_root/$folder_name"
  cp -a "$payload_dir" "$tar_stage"
  mkdir -p "$tar_stage/user-data" "$tar_stage/external-templates"
  local tar_out="$RELEASE_DIR/${folder_name}.tar.gz"
  tar -C "$stage_root" -czf "$tar_out" "$folder_name"
  echo "Created tar.gz: $tar_out ($(du -h "$tar_out" | cut -f1))"

  # Optionally build AppImage (requires appimagetool on PATH)
  if [[ "$SKIP_APPIMAGE" != "1" ]] && command -v appimagetool >/dev/null 2>&1; then
    local appdir="$stage_root/${asm_name}.AppDir"
    mkdir -p "$appdir/usr/bin"
    cp -a "$payload_dir/." "$appdir/usr/bin/"
    cp "$ICON_PNG" "$appdir/${asm_name}.png"
    ln -sf "${asm_name}.png" "$appdir/.DirIcon"

    cat > "$appdir/AppRun" <<EOF
#!/usr/bin/env bash
HERE="\$(dirname "\$(readlink -f "\$0")")"
exec "\$HERE/usr/bin/${asm_name}" "\$@"
EOF
    chmod +x "$appdir/AppRun"

    cat > "$appdir/${asm_name}.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=${display_name}
Comment=Arknights 600 DPI Merch Generator
Exec=${asm_name}
Icon=${asm_name}
Categories=Graphics;Utility;
Terminal=false
EOF

    local appimage_out="$RELEASE_DIR/TerraForge-${label}-${VERSION_TAG}-${RUNTIME}.AppImage"
    ARCH="$APPIMAGE_ARCH" APPIMAGE_EXTRACT_AND_RUN=1 appimagetool "$appdir" "$appimage_out"
    chmod +x "$appimage_out"
    echo "Created AppImage: $appimage_out ($(du -h "$appimage_out" | cut -f1))"
  else
    echo "Skipping AppImage (SKIP_APPIMAGE=$SKIP_APPIMAGE or appimagetool not found)."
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

echo "=== Linux build complete ==="
