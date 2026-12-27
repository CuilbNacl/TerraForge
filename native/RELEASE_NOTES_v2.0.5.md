## v2.0.5 · Windows x64

- 扩展外部模板（`.akmt`）v2 通用渲染能力，完全向后兼容既有 `.akmt` 模板包：
  - 支持 `maskGradient` PNG 蒙版多区域动态渐变着色、`background` 独立背景图层、背面镜像立绘渐变剪影（`mirrored` + `tintGradient`）、`inlineName` 主/副名同行自适应排版、文字前缀与默认值（`prefix` / `defaultText`）以及可拖动缩放的背面徽标图层（`backBadgeTransform`）。
  - 支持外部模板开启 `splitFrontLayers` 输出 5 层 600 DPI 印刷 PSD（`背面白墨`、`背面`、`人物层`、`文字层-彩`、`文字层-白`），并接入缩放预览与 60 FPS GPU 正面拖动夹心层。
  - 支持外部模板声明 3D 刀线轮廓（`contour`）与宣传拼版磨砂底/背面背景透图（`baseAlpha` / `backBackgroundPassThrough`），主界面按模板声明自动开放对应参数控件。

下载 Windows x64 安装包，或解压便携 ZIP 后运行其中的 EXE。两种包均自带 .NET 运行时。升级前建议备份现有便携目录中的 `user-data` 与 `external-templates`。

精简版包含内存条、通行证·精一、通行证·精二及通行证·精英干员。随包仅包含 Bebas Neue 和 MiSans。
