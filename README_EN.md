<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong>
</p>

<p align="center">
  <img src="native/assets/shared/app-icon.png" alt="TerraForge Lite Icon" width="96" />
</p>

# TerraForge Lite (formerly Arknights Merch Generator Lite)

A **600 DPI print-grade native desktop custom merch generator (Lite Edition)** for *Arknights* fans and personal self-printing. Rebuilt from scratch in **C# / .NET 10 + Avalonia + SkiaSharp + HarfBuzzSharp + OpenGL / Direct3D 11** — **zero browser, zero WebView2, zero Electron** — featuring real GPU 3D acrylic bevel & refraction preview, smooth 20000×20000 portrait editing, exact factory `.ai` Bezier die-lines, and 600 DPI layered PSD export.

![Cover Preview](preview/00_cover.jpg)

---

## Downloads (Lite Edition)

Grab packages from the **[latest release](https://github.com/CuilbNacl/TerraForge/releases/latest)** (previous versions are available under [Releases](https://github.com/CuilbNacl/TerraForge/releases)). The table below shows the package naming patterns:

| Platform | Package | Notes |
| --- | --- | --- |
| **Windows x64 (Installer)** | `TerraForge-Lite-v*-Setup-win-x64.exe` | **Recommended**. Custom install path (non-system drive default), zero C: drive leftovers, clean uninstall (keep or wipe user data) |
| **Windows x64 (Portable)** | `TerraForge-Lite-v*-Portable-win-x64.zip` | Extract and run, no installation required |
| **Linux / macOS (Planned)** | `AppImage` / `tar.gz` / `DMG` | Cross-platform scripts & GitHub Actions workflow included; macOS packages will be unsigned/ad-hoc initially |

- **Legacy Online Web Edition (v1.x)**: 👉 **[Launch in Browser](https://cuilbnacl.github.io/TerraForge/)** (`docs/` remains online for quick browser use; new development happens on v2.0 native).

---

## Key Features in v2.0 (Lite)

- **True Native Architecture**: `.NET 10` + `Avalonia` + `SkiaSharp` + `HarfBuzzSharp` with shared rendering/export engine across Windows, Linux, and macOS.
- **4 Core Templates + External `.akmt` Import**: Includes **RAM Stick**, **Pass · E1**, **Pass · E2**, and **Pass · Elite** (only 2 bundled fonts: `BebasNeue-Bold` under SIL OFL 1.1 with English + standard Russian Cyrillic support, and Xiaomi's free-for-commercial-use `MiSansVF` — all commercial fonts removed), plus `.akmt` external template package import.
- **Photoshop-Grade Canvas & 20K Portraits**: Spacebar/middle-mouse pan, Alt+wheel zoom, rulers/guides/snapping, 8-handle free transform (rotate, H/V flip, Shift unlock aspect), backed by streaming PNG downsampling for smooth 20000×20000 images.
- **GPU-Accelerated 3D Acrylic Preview**: Dual independent/synced rotation, soft studio shadows (2-pass 17-tap Gaussian blur backdrop + clean floating text/line ghosts), exact `.ai` Bezier die-lines (rounded corners + PASS 45° chamfer), **front-only micro-bevel + side-wall TIR refraction**, adaptive/fixed contour backgrounds, and transparent 3D PNG export.
- **PS-Style Color Picker & Dynamic Gradient Swatches**: SB square + Hue strip + HEX + Windows global eyedropper (default ON), plus persistent diagonal gradient swatches.
- **Print-Ready Export**: Promo sheets, per-layer print inspection, 600 DPI 8-bit/16-bit layered PSD import/export, Pen Cutout Studio, and inline numeric input for every slider.

---

## Repository Layout & Local Build (Lite)

- `native/`: **TerraForge Lite v2.0** native source, scripts, `assets/` (4 Lite templates / 2 fonts), and unit tests.
- `docs/`: Legacy v1.x static web app (GitHub Pages).
- `native/ci/release-v2.yml`: Three-platform Lite build, test, and Release workflow template (move to `.github/workflows/release-v2.yml` to enable).

```powershell
# Windows local test & package (.NET 10 SDK + Inno Setup 6)
cd native
dotnet restore Arknights.Merch.Native.sln -p:MerchEdition=Lite
dotnet test Arknights.Merch.Native.sln -c Release --no-restore -p:MerchEdition=Lite
./scripts/build-installer.ps1 -Edition lite
./scripts/publish-portable.ps1 -Edition lite -Runtime win-x64
```

```bash
# Linux / macOS Lite packaging scripts (run natively or via GitHub Actions)
cd native
./scripts/build-linux.sh lite linux-x64
./scripts/build-macos.sh lite osx-arm64
```

---

## Copyright & Disclaimer

1. All *Arknights*-related lore, character artwork, faction emblems, class icons, and decorative elements belong to **Hypergryph**.
2. This tool and its guides are strictly for personal hobby, study, and **non-commercial self-printing**. **Commercial use, paid commissions, reselling, or repackaging for profit is strictly prohibited.**
3. When using third-party fanart, please obtain authorization from the original artists. Users assume full responsibility for any infringement.
4. If the official copyright holder requests removal, please open an Issue or contact the author directly for immediate takedown.

## AI Assistance Disclosure

1. Portions of the source code and documentation were prepared with AI assistance and verified through hands-on testing by the author.
2. All showcased character illustrations, class icons, and faction emblems are official artwork and **do not contain AI-generated illustrations**.
