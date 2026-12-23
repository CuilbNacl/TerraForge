# Arknights Merch Native

使用 Avalonia 原生桌面窗口、SkiaSharp 与 HarfBuzzSharp，在 Windows、macOS 和 Linux 上共用渲染、图层和导出代码。应用没有 WebView2、Electron 或 Chromium 运行依赖。

## 构建与运行

要求 .NET SDK 8.0.405 或更高版本，当前目标框架为 `net8.0`。安装 .NET 10 SDK 后可从 `Directory.Build.props` 一处切换到 `net10.0`，并将 `global.json` 的 SDK 基线更新到已安装的 10.0 版本，再重新运行两版构建与测试。

```powershell
Set-Location 'D:\Agent SharedProjects\arknights-merch-native'
dotnet restore Arknights.Merch.Native.sln
dotnet build Arknights.Merch.Native.sln --no-restore
dotnet test Arknights.Merch.Native.sln --no-build

dotnet restore Arknights.Merch.Native.sln -p:MerchEdition=Lite
dotnet build Arknights.Merch.Native.sln -p:MerchEdition=Lite --no-restore
dotnet test Arknights.Merch.Native.sln -p:MerchEdition=Lite --no-build
dotnet run --project src/Merch.Desktop.Avalonia --no-build
```

Full 是默认版，列出 12 套模板。Lite 列出 `ram`、`pass1`、`pass2`、`elite` 四套模板。两版从 `assets/catalog.json` 计算字体闭包，只有 Full 携带 `skinpass` 专用的 `SourceHanSerifSC-Bold.otf`。两版使用独立的 `bin/Full`、`bin/Lite` 和中间输出目录。

桌面版接受 `--portable-root <绝对或相对路径>`。程序探测 `user-data` 和 `external-templates` 的写权限，失败时在系统用户数据目录下创建对应目录。macOS 应用包默认使用包外的父目录，Linux AppImage 优先使用 `APPIMAGE` 指向的文件所在目录。

## CLI

```powershell
dotnet run --project src/Merch.Cli --no-build -- catalog
dotnet run --project src/Merch.Cli --no-build -- font inspect assets/fonts/AcuminVariableConcept.otf
dotnet run --project src/Merch.Cli --no-build -- font compare assets/fonts/AcuminVariableConcept.otf AMIYA 100
dotnet run --project src/Merch.Cli --no-build -- render --template as25 --name AMIYA --out-png ami.png --out-psd ami.psd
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

Full 提供 12 套内置模板，Lite 提供 RAM、精一、精二和精英干员四套。CLI 的 `catalog` 会列出当前版本的模板 ID。原生渲染验证与视觉对照范围见 [HANDOFF.md](HANDOFF.md)。
