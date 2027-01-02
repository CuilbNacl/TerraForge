# Windows x64 发行检查

## 确定版型

公开 Lite 使用 `TerraForgeLite`，仅包含 `ram`、`pass1`、`pass2`、`elite` 四套内置模板和 `BebasNeue-Bold.otf`、`MiSansVF.ttf` 两款字体。以本目录的清单和脚本为准。

从干净的解决方案根目录运行。先完成 [常规回归与工作台检查](DEVELOPMENT.md)。安装包额外需要 Inno Setup 6 和 `Languages/ChineseSimplified.isl`。签名、上传和创建标签是单独的操作。

## 版本与文件

1. 同步 [项目版本](../Directory.Build.props)、[发行元数据](../build/release.json) 和 [中英文标题](../src/Merch.Core/I18n.cs)。检查版本、`versionTag`、目标框架和版型，更新 [变更记录](../CHANGELOG.md) 和本版用户说明。安装标识与程序集名决定升级行为，保留既有映射。
2. 按 [资源规则](../build/Assets.targets) 核对模板和字体。`verify-release.ps1` 不传目录时只检查源配置，传 `-BuildDirectory` 核对编译资源，传 `-Payload` 检查已写入 `assets/edition.json` 的发行目录。
3. 以下命令会生成实际安装包和便携包。仅在需要打包时运行。使用独立的干净工作目录，脚本拒绝覆盖已有同名成品。`-SkipMirror` 保留用户正在使用的便携目录。

~~~powershell
$edition = 'Lite'
& ./scripts/verify-release.ps1 -Edition $edition
& ./scripts/build-installer.ps1 -Edition $edition
& ./scripts/publish-portable.ps1 -Edition $edition -Runtime win-x64 -SkipMirror
~~~

## 交付验收

- 仅从本次输出目录选取本版两个文件。不要递归上传 `release_package/`。排除 `.akmt`、`.tfproj`、`user-data`、`external-templates` 中的用户内容、调试符号、构建缓存及本机路径日志。
- 安装包核对版本、产品名和编译输入。便携 ZIP 解压到空目录，检查 `assets/edition.json`、模板、字体和可执行文件。启动时用独立 `--portable-root`，确认标题和数据目录并正常退出。实际安装、升级及卸载在隔离环境另验。
- 使用下列命令对当前目录下的指定文件计算摘要。若从分批存档目录核验，把 `$dir` 指向相应批次。每个版型独立出清单，核对下载件和本地原件。

~~~powershell
$dir = './release_package'
$tag = (Get-Content -Raw ./build/release.json | ConvertFrom-Json).versionTag
foreach ($kind in 'Setup','Portable') {
    $ext = if ($kind -eq 'Setup') { 'exe' } else { 'zip' }
    $file = "TerraForge-$edition-$tag-$kind-win-x64.$ext"
    $hash = Get-FileHash -LiteralPath (Join-Path $dir $file) -Algorithm SHA256 -ErrorAction Stop
    '{0}  {1}' -f $hash.Hash, $file
}
~~~

本次 v2.1.0 的本地交付基线为 `ui23d-20270102`。更早的同名文件不含全部修复。打包之前先确认产品输入是否变动，单纯整理测试与文档无需覆盖相同版本的成品。
