# 开发与验证

在解决方案所在目录运行以下 PowerShell 命令。`global.json` 指定 .NET SDK 10.0.405，目标框架为 `net10.0`。示例使用 Windows x64 和 PowerShell 7.2 以上版本。无需安装发行版。

## 从干净目录开始

1. 保留 `src/`、`assets/`、`build/`、`scripts/`、`tests/` 和根目录的解决方案、`Directory.Build.props`、`Directory.Packages.props`、`global.json`。有 `ci/` 时保留其模板。`build/Assets.targets` 会计算资源集合。无需带入旧编译目录、发行文件、用户数据或外部模板。
2. 通过 `dotnet --version` 和 `pwsh --version` 检查工具链。首次使用需要 NuGet 源或包含项目依赖的本地缓存。设置 `NUGET_PACKAGES` 时确认它指向本次使用的包目录。
3. 核对 [版型配置](../build/release.json) 后，使用下方对应版型。还原、构建、测试和运行保持一致。

~~~powershell
$edition = 'Lite'
$prop = "-p:MerchEdition=$edition"
dotnet restore Arknights.Merch.Native.sln $prop
dotnet build Arknights.Merch.Native.sln -c Release --no-restore $prop
dotnet test tests/Merch.Tests/Merch.Tests.csproj -c Release --no-build --no-restore $prop
dotnet run --project src/Merch.Cli -c Release --no-build $prop -- catalog
~~~

查看 CLI 输出中的版型、模板 ID 和字体后，再启动桌面程序。下面的命令使用独立数据目录，避免把工程和偏好写进编译目录。

~~~powershell
$profileDir = Join-Path $PWD ("obj/dev-profile/" + [guid]::NewGuid().ToString('N'))
dotnet run --project src/Merch.Desktop.Avalonia -c Release --no-build $prop -- --portable-root "$profileDir"
~~~

公开 Lite 的常规测试只使用本仓提供的素材和测试生成的输入，无需另行安装外部模板。

## 离线回归与界面专项

首次运行前用 `dotnet restore Arknights.Merch.Native.sln -r win-x64 -p:MerchEdition=Lite` 补齐目标运行库。已有对应离线缓存时可跳过。确认缓存完整后，在可用的 Windows 桌面会话中执行。`verify-local.ps1` 会构建整个解决方案，验证运行库和字体，再运行 xUnit。它使用自己的编译目录。同一版型不要同时运行两次。切换版本前保留旧结果，使用不同的运行编号。

~~~powershell
$edition = 'Lite'
$run = 'local-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff')
& ./scripts/verify-local.ps1 -Edition $edition -RunId $run
$results = "./obj/qa-evidence/$run/$edition"
$summary = Get-Content -Raw "$results/summary.json" | ConvertFrom-Json
& ./scripts/verify-release.ps1 -Edition $edition -BuildDirectory $summary.desktop
& ./scripts/verify-probe.ps1 -Source ./tests/UiProbes/Workbench.cs -DesktopRun $results -InputFile ./assets/shared/app-icon.png -RunId "$run-ui"
~~~

- 常规回归结果在 `$results/results.trx`，还原、编译与测试各有日志。零失败、零跳过后才写入 `summary.json`。`desktop.sha256` 对应这次的桌面文件。若后续构建改变了桌面文件，重新运行回归获取匹配的清单。
- [工作台专项](../tests/UiProbes/Workbench.cs) 由 [LocalProbe.csproj](../build/LocalProbe.csproj) 单独编译，使用 Win32 离屏窗口。输入为项目图标及 96、384 像素合成棋盘。输出在 `obj/qa-evidence/<运行编号>-ui/probe-<版型>/`。先看 `result.log` 出错行，再查同目录 PNG 和 `inputs.json`。离屏测试用反射连接桌面控件，重命名控件时同步维护定位代码。
- 通过条件包括四种主题的下拉滚动与边界隔离、两画布的倍率和锚点、3D 距离、钢笔退点与 Esc、草稿往返、两档采样、代理转 HD。像素测试先检查素材对比度，防止误采透明底。不要把测试生成的工程当成示例工程提交。
- 如遇 `Offline packages missing`，先确认上面还原使用的缓存位置。若报告用户文件冲突，保留原目录，在另一个干净目录验证。构建输出通常可以再生成，其中的 `user-data`、`external-templates` 和 `.tfproj` 需要单独保护。

## 变更检查

先用最小输入重现，再补测试。模板或文字异常从 CLI 清单查起，工程和导出问题按 [架构索引](ARCHITECTURE.md) 追踪。每次交付检查未跟踪源码和测试文件，执行 `git diff --check`。仅核对已跟踪差异会遗漏新增文件。发行操作见 [发行说明](RELEASE.md)。
