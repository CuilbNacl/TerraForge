<p align="center">
  <strong>简体中文</strong> | <a href="README_EN.md">English</a>
</p>

<p align="center">
  <img src="native/assets/shared/app-icon.png" alt="TerraForge Lite Icon" width="96" />
</p>

# TerraForge Lite · 泰拉造物工坊 精简版（原 明日方舟周边生成器）

一款面向《明日方舟》同人 / 自印玩家的 **600 DPI 印刷级原生桌面周边生成工具（精简版）**。v2.0 使用 **C# / .NET 10 + Avalonia + SkiaSharp + HarfBuzzSharp + OpenGL / Direct3D 11** 完全原生重写，**零浏览器、零 WebView2、零 Electron**，支持真 GPU 加速 3D 亚克力倒角与折射预览、20000×20000 超高清立绘流畅拖拽、工厂级 `.ai` 贝塞尔刀线与 600 DPI 分层印刷 PSD 导出。

![封面预览](preview/00_cover.jpg)

---

## 下载与版本说明

前往 **[最新发布页](https://github.com/CuilbNacl/TerraForge/releases/latest)** 下载 **TerraForge Lite（精简版）**（旧版本见 [Releases](https://github.com/CuilbNacl/TerraForge/releases)）。下表为安装包和便携包的文件名格式：

| 平台 | 文件 | 说明 |
| --- | --- | --- |
| **Windows x64（安装版）** | `TerraForge-Lite-v*-Setup-win-x64.exe` | **推荐**。自定义安装路径（默认非系统盘）、所有依赖与用户数据均在安装目录内、零 C 盘残留，卸载支持保留数据或彻底清理 |
| **Windows x64（便携版）** | `TerraForge-Lite-v*-Portable-win-x64.zip` | 解压即用，免安装 |
| **Linux / macOS（筹备中）** | `AppImage` / `tar.gz` / `DMG` | 仓库已内置跨平台脚本与 GitHub Actions 工作流，后续按需发布（macOS 将为未公证实验版） |

- **旧版在线网页版（v1.x）**：👉 **[点击在线体验（浏览器本地运算）](https://cuilbnacl.github.io/TerraForge/)**（保留 `docs/` 供免下载快速试用，新功能仅在 v2.0 原生版维护）。

---

## v2.0 核心特性（精简版）

- **真正原生架构（零浏览器套壳）**：`.NET 10` + `Avalonia` + `SkiaSharp` + `HarfBuzzSharp`，启动快、内存占用低，并支持从源代码编译 Windows / Linux / macOS 三平台 Lite 版本。
- **4 套内置模板 + 外部 `.akmt` 模板导入**：内置 `内存条`、`通行证·精一`、`通行证·精二`、`通行证·精英干员` 4 套常用模板（仅内置 2 套无商业版权风险字体：`BebasNeue-Bold`（SIL OFL 1.1，支持英文与标准俄文）+ `MiSansVF`（小米免费商用字体），已彻底移除全部商业字体）。
- **PS 级画布交互与 20K 立绘流畅变换**：空格/中键抓手平移、Alt+滚轮缩放、标尺参考线与吸附、8 控制点自由变换框（旋转、水平/垂直翻转、按住 Shift 解除等比），底层流式 PNG 降采样确保 20000×20000 超高清立绘不卡顿。
- **GPU 加速 3D 亚克力预览**：
  - 正反双面独立/同步旋转、默认 30% 柔光棚拍（2-Pass 17-tap 真高斯模糊阴影 + 无渐变污染的文字/细线层投影）；
  - 真实工厂 `.ai` 贝塞尔刀线（圆角与通行证右下角 45° 斜切准确还原）、**仅正面微倒角 + 侧面全反射（TIR）折射**；
  - 亮色自适应 / 暗色固定等高线背景、纯色/透明/自定义背景，支持一键导出透明底 3D 宣传图。
- **PS 风格调色盘与动态渐变色板**：明度色块 + 色相条 + HEX + Windows 默认开启的全屏吸色管；主题配色支持对角双色圆角矩形渐变色板自动记忆与管理。
- **全能导出与印刷核对**：宣传拼版、逐层开关印刷检查、600 DPI 8-bit/16-bit 分层 PSD 读取与导出、钢笔抠图工作台、全部滑块支持直接输入数字精确微调。

---

## 仓库结构与本地构建（Lite）

- `native/`：**TerraForge Lite v2.0** 原生桌面版源码、脚本、`assets/`（精简版 4 模板 / 2 字体）与单元测试。
- `docs/`：保留 v1.x 在线网页版静态站点（GitHub Pages）。
- `native/ci/release-v2.yml`：三平台 Lite 自动构建、单元测试与 Release 工作流模板（移至 `.github/workflows/release-v2.yml` 即可启用）。

```powershell
# Windows 本地测试与打包（需要 .NET 10 SDK 与 Inno Setup 6）
cd native
dotnet restore Arknights.Merch.Native.sln -p:MerchEdition=Lite
dotnet test Arknights.Merch.Native.sln -c Release --no-restore -p:MerchEdition=Lite
./scripts/build-installer.ps1 -Edition lite
./scripts/publish-portable.ps1 -Edition lite -Runtime win-x64
```

```bash
# Linux / macOS Lite 打包脚本（在对应平台或 GitHub Actions 中运行）
cd native
./scripts/build-linux.sh lite linux-x64
./scripts/build-macos.sh lite osx-arm64
```

---

## 版权与免责声明

1. 本工具所涉及的《明日方舟》相关设定、干员立绘、阵营标识、职业图标及装饰元素等素材均源自**鹰角网络（Hypergryph）**官方，相关知识产权与版权归鹰角网络及其原版权方所有。
2. 本工具及配套教程仅供个人兴趣交流、学习与**非盈利性质的自用自印**，**严禁用于任何形式的商业用途、盈利性售卖、代印接单或二次打包倒卖**。
3. 使用本工具生成的作品若涉及第三方画师 / 同人素材，请自行取得原作者授权；因违规商用或侵权行为产生的一切责任均由使用者自行承担。
4. 若官方或相关版权方认为本仓库内容存在侵权问题，请通过 Issue 或站内私信联系，本人将第一时间配合下架并删除相关内容。

## AI 辅助声明

1. 本工具的程序代码以及配套教程的整理与制作包含 AI 工具的辅助参与，并经作者本人实测与审核确认后发布。
2. 展示及使用的角色立绘、职业与阵营图标等美术素材均来自官方原图，**不包含 AI 生成的二创立绘**。
