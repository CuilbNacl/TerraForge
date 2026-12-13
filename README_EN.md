<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong>
</p>

# Arknights Merch Generator (Lite v1.5 · 600 DPI)

A **600 DPI print-grade custom merch generator** for *Arknights* fans and personal self-printing. 100% client-side local browser rendering — supports **instant online use (zero download)** and **offline portable ZIP**, featuring built-in merch templates, an E2 Pen Cutout Studio, real-time 3D acrylic preview, 6-layer print inspection, one-click layered PSD export, and **live ZH / EN bilingual UI**.

![Cover Preview](preview/00_cover.jpg)

---

## Online Access & Offline Download

- **Web Edition (GitHub Pages)**: 👉 **[Launch Online Now](https://cuilbnacl.github.io/arknights-merch-generator/)** (all images are processed 100% locally in your browser; nothing is uploaded).
- **Offline Portable Edition (Releases)**: Go to the **[Releases page](https://github.com/CuilbNacl/arknights-merch-generator/releases)**, download `明日方舟周边生成器-精简版v1.5.zip`, extract, and double-click `启动生成器.bat` to run offline.
- **Standalone Desktop Suite (Vector Editor + PSD/AI Template Studio + Built-in Generator)**: 👉 **[AKMT Vector Studio Desktop](https://github.com/CuilbNacl/akmt-vector-studio/releases)** (Windows WebView2 standalone edition — design custom `.akmt` templates from PSD/AI and send them straight to the generator).
  > **Tip**: Keep the popped-up console window open while using the offline portable edition; Chrome or Edge is recommended. Click **`EN / 中`** in the top bar anytime to switch languages.

---

## Key Features

- **4 Built-in Templates + External `.akmt` Template Import**: Includes **RAM Stick**, **Pass · E1**, **Pass · E2**, and **Pass · Elite** templates, plus `.akmt` external template package import (persisted locally; portable edition also auto-loads `.akmt` files dropped in `external-templates/`).
- **E2 Dedicated "Cutout Studio"**: Built-in Pen tool `(P)`, boolean path operations (Unite / Subtract / Intersect / Exclude), red-mask / subject / background live inspection, and template overlay preview — separate full E2 illustrations into "solid white-ink character + translucent background" without opening Photoshop.
- **Real-Time 3D Acrylic Preview**: Realistic 4mm acrylic thickness simulation with 360° orbit, lighting controls, and transparent-background 3D promo PNG export.
- **6-Layer Print Check & 600 DPI Export**: Toggle white ink, front/back print layers, and die-cut lines individually; export promo PNGs and **600 DPI layered print-ready PSDs** in one click.

---

## Changelog (v1.5 · 2026-12-13)

- **Live ZH / EN Bilingual UI**: Added one-click `EN / 中` toggle in the top bar for instant lossless Chinese/English switching (auto-saved in browser storage).
- **English Documentation**: Added `README_EN.md` with bilingual switcher and bilingual Release notes.

### v1.4 Highlights
- Upgraded `.akmt` external template support (auto-fit text, dual-size Alter subtitle, noise gradient, adaptive/stretch barcodes).
- Fixed empty transform box appearing when clicking blank artboard before uploading a portrait.
- Switched to relative asset paths + code splitting for GitHub Pages and added flat Arknights app icon.

---

## Visual Walkthrough

### 1. Multi-Template Switcher & Workspace Overview
![Templates Overview](preview/02_templates.jpg)

### 2. Pass · E1 & 3D Acrylic Preview
Upload a portrait to drag/scale directly on canvas; the back silhouette syncs automatically with customizable colors and 3D inspection:
![Pass E1 3D Preview](preview/03_pass1_3d.jpg)

### 3. Pass · E2 & Pen Cutout Studio
Trace the character subject with the Pen tool `(P)` in Cutout Studio to separate layers and apply to Pass · E2 in one click:
![Cutout Studio](preview/04_cutout.jpg)

Resulting 3D double-layer translucent acrylic effect:
![Pass E2 3D Preview](preview/05_pass2_3d.jpg)

### 4. 6-Layer Print Check & One-Click Export
![Print Check & Export](preview/06_export.jpg)

### 5. Final 600 DPI Print Comparison
![Final Showcase](preview/07_showcase.jpg)

---

## Copyright & Disclaimer

1. All *Arknights*-related lore, character artwork, faction emblems, class icons, and decorative elements belong to **Hypergryph**.
2. This tool and its guides are strictly for personal hobby, study, and **non-commercial self-printing**. **Commercial use, paid commissions, reselling, or repackaging for profit is strictly prohibited.**
3. When using third-party fanart, please obtain authorization from the original artists. Users assume full responsibility for any infringement.
4. If the official copyright holder requests removal, please open an Issue or contact the author directly for immediate takedown.

## AI Assistance Disclosure

1. Portions of the source code and documentation were prepared with AI assistance and verified through hands-on testing by the author.
2. All showcased character illustrations, class icons, and faction emblems are official artwork and **do not contain AI-generated illustrations**.
