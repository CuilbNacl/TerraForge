# TerraForge Lite · 原生客户端

使用 Avalonia 原生桌面窗口、SkiaSharp 与 HarfBuzzSharp，在 Windows、macOS 和 Linux 上共用渲染、图层和导出代码。应用没有 WebView2、Electron 或 Chromium 运行依赖。

## v2.1.0

本版支持工程恢复、抠图草稿与四种主题，更新了下拉滚动、画布缩放、钢笔手柄和高倍率像素预览。详见 [本版说明](RELEASE_NOTES_v2.1.0.md) 和 [历史变更](CHANGELOG.md)。

- [开发与验证](docs/DEVELOPMENT.md) 包含依赖、构建、回归和工作台专项命令。
- [架构索引](docs/ARCHITECTURE.md) 按故障现象定位代码。
- [验证范围](docs/KNOWN_ISSUES.md) 列出需要实机复核的场景。
- [发行检查](docs/RELEASE.md) 说明版型、资源和成品核对方法。

## 构建与运行

项目目标框架为 `net10.0`。建议安装 `global.json` 指定的 .NET SDK 10.0.405。Windows 发布脚本需要 PowerShell 7.2 或更高版本，安装包另需 Inno Setup 6 和简体中文语言文件。

在公开仓的 `native/` 目录执行以下命令。这里默认构建 Lite，可用模板 ID 为 `ram`、`pass1`、`pass2` 和 `elite`，仅随附 `BebasNeue-Bold.otf` 和 `MiSansVF.ttf`。

```powershell
dotnet restore Arknights.Merch.Native.sln
dotnet build Arknights.Merch.Native.sln --no-restore
dotnet test Arknights.Merch.Native.sln --no-build
dotnet run --project src/Merch.Desktop.Avalonia --no-build
```

### Windows 发布前检查

在项目目录运行 `pwsh -File ./scripts/verify-release.ps1 -Edition lite` 可核对版本、标题、字体与模板。可用 `-BuildDirectory` 检查普通构建的桌面输出，用 `-Payload` 检查含 `assets/edition.json` 的干净发布目录。检查不会生成安装包或 ZIP。

确认版本号后，同步更新 `Directory.Build.props`、`build/release.json` 和 `src/Merch.Core/I18n.cs`。发布脚本拒绝覆盖已有的同名成品。便携脚本默认跳过镜像，保留 `-SkipMirror` 参数。仅在明确指定 `-Mirror` 时才会替换镜像目录中的程序和资源。

桌面版接受 `--portable-root <绝对或相对路径>`。程序探测 `user-data` 和 `external-templates` 的写权限，失败时在系统用户数据目录下创建对应目录。macOS 应用包默认使用包外的父目录，Linux AppImage 优先使用 `APPIMAGE` 指向的文件所在目录。

## CLI

```powershell
dotnet run --project src/Merch.Cli --no-build -- catalog
dotnet run --project src/Merch.Cli --no-build -- font inspect assets/fonts/BebasNeue-Bold.otf
dotnet run --project src/Merch.Cli --no-build -- font compare assets/fonts/BebasNeue-Bold.otf AMIYA 100
dotnet run --project src/Merch.Cli --no-build -- render --template ram --name AMIYA --out-png ami.png --out-psd ami.psd
dotnet run --project src/Merch.Cli --no-build -- psd inspect ami.psd
```

## 项目职责

| 项目 | 职责 |
| --- | --- |
| `Merch.Core` | 模板清单、快照、直通 RGBA 图层、Code 39 与便携路径 |
| `Merch.Rendering` | HarfBuzz 字形定位、Skia 绘制、内置模板与 PNG 导出 |
| `Merch.Psd` | 纯 BCL 的 600 PPI 分层 PSD 写入和结构读取 |
| `Merch.Viewport3D` | 亚克力场景输入和渲染器接口 |
| `Merch.Cli` | 清单、字体诊断、渲染、PSD 检查 |
| `Merch.Desktop.Avalonia` | 2D 实时预览与原生保存对话框 |
| `Merch.Tests` | 便携路径、版型、条码、字体轴、PSD 和渲染测试 |
