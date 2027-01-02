# TerraForge 原生客户端架构

从 [开发与验证](DEVELOPMENT.md) 获取可运行的程序。排查问题时，先确定当前版型、模板 ID、预览模块、文档修订号和操作所用的素材来源。

## 一次编辑如何到达输出

1. [Program.cs](../src/Merch.Desktop.Avalonia/Program.cs) 解析便携数据目录，使用程序旁的 `assets/` 创建主窗口。[Edition.cs](../src/Merch.Core/Edition.cs) 根据编译宏和目录清单筛选模板。界面显示语言与版型分别控制。
2. 主窗口把参数和素材整理成 `DocumentSnapshot`。编辑会改变文档修订号。预览完成时检查版本，避免较晚结束的旧任务覆盖新结果。[SessionSafety.cs](../src/Merch.Core/SessionSafety.cs) 维护缓存复用条件。
3. [RenderService.cs](../src/Merch.Rendering/RenderService.cs) 分派内置模板和外部模板。`RenderPreview` 允许限制预览尺寸。印刷输出使用完整渲染结果，并校验素材来源。遇到“预览正确，导出错误”时，先查模板 ID、修订、源素材标记和结果是否满足导出精度。
4. [LayerCompositor.cs](../src/Merch.Rendering/LayerCompositor.cs) 处理图层合成。[PsdWriter.cs](../src/Merch.Psd/PsdWriter.cs) 写入分层 PSD。[PairedExportWriter.cs](../src/Merch.Core/PairedExportWriter.cs) 处理成对文件的写入与回滚。保留原图保护、重名确认和失败后的备份。

## 故障定位

| 现象 | 首先查看 | 关键约束 |
|---|---|---|
| 工程重开丢素材、恢复副本异常 | [工程窗口](../src/Merch.Desktop.Avalonia/MainWindow.Projects.cs)、[归档](../src/Merch.Core/ProjectArchive.cs)、[媒体校验](../src/Merch.Rendering/ProjectMediaValidator.cs) | `.tfproj` 包含素材与未应用的草稿。外部模板单独安装。校验通过后才替换文档，冲突时保留未保存状态。参数 JSON 只用于设置。 |
| 抠图曲线、手柄或撤销异常 | [画布](../src/Merch.Desktop.Avalonia/CutoutCanvasControl.cs)、[编辑命中](../src/Merch.Desktop.Avalonia/CanvasEditing.cs)、[草稿](../src/Merch.Desktop.Avalonia/StudioProject.cs) | 以文档坐标存储锚点。点击创建角点，拖动创建手柄。末端手柄优先于辅助线，未落点时不画跟随线。 |
| 高倍率边缘发糊 | [局部预览](../src/Merch.Desktop.Avalonia/CutoutDetail.cs)、[光栅化](../src/Merch.Rendering/CutoutRaster.cs) | 先确认 HD。屏幕像素跨度为视口倍率 × 屏幕缩放 × 构图尺寸与原图尺寸之比，两轴取小值。达到 4 时局部图像采用最近邻，缩小恢复平滑。导出保持线性采样。 |
| 下拉滚轮穿透或缩放漂移 | [滚轮](../src/Merch.Desktop.Avalonia/WheelMotion.cs)、[主画布](../src/Merch.Desktop.Avalonia/MainWindow.cs) | 弹窗可能拥有独立可视树。列表到边界时拦住剩余滚动。每次缩放直接应用因子与增量的幂，主画布 1.10、抠图 1.18，保留指针下的坐标。 |
| 模板、文字或资源缺失 | [资源规则](../build/Assets.targets)、[清单](../assets/catalog.json)、[外部模板](../src/Merch.Rendering/Templates/Akmt/AkmtRenderer.cs) | 先用 CLI 的 `catalog` 核对模板和字体。比较内置和外部模板前保持构图、素材和目标尺寸一致。 |
| 3D 与 2D 不同 | [3D 工作区](../src/Merch.Desktop.Avalonia/Acrylic3DView.cs)、[OpenGL 控件](../src/Merch.Desktop.Avalonia/AcrylicGlControl.cs)、[纹理](../src/Merch.Rendering/AcrylicTexturePrep.cs) | `Merch.Viewport3D` 提供场景接口。核对镜头、刀线与正背面，独立 GPU 表面需要单独取帧。 |

## 界面与动效边界

主题与作品颜色分开管理。对照 [UiMotion.cs](../src/Merch.Desktop.Avalonia/UiMotion.cs) 和 [模块切换](../src/Merch.Desktop.Avalonia/MainWindow.Motion.cs)，菜单入场 220 ms、工业标签底线 230 ms、工具区 250 ms。工具区可过渡，画布与 OpenGL 表面保持实际输入坐标。普通滚动约 150 ms，3D 镜头距离沿用 0.90 因子与 115 ms 过渡。支持减少动态效果，失焦、卸载和后续操作需能中断动画。
