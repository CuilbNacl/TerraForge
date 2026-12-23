namespace Merch.Core;

public static class I18n
{
    public static string T(bool english, string zh, string en) => english ? en : zh;

    public static string AppTitle(bool english, string edition)
    {
        bool isLite = string.Equals(edition, "Lite", StringComparison.OrdinalIgnoreCase);
        if (english)
            return isLite ? "TerraForge Lite v2.0.1" : "TerraForge v2.0.1";
        return isLite ? "TerraForge Lite · 泰拉造物工坊 v2.0.1" : "TerraForge · 泰拉造物工坊 v2.0.1";
    }

    public static string PortraitSection(bool en) => T(en, "立绘与抠图", "Portrait & Cutout");
    public static string TemplateLabel(bool en) => T(en, "模板", "Template");
    public static string EnglishName(bool en) => T(en, "英文主名", "English Name");
    public static string ChineseName(bool en) => T(en, "中文名", "Chinese Name");
    public static string AlterSubName(bool en) => T(en, "异格副名", "Alter Sub-name");
    public static string BadgeNo(bool en) => T(en, "编号", "Badge No.");
    public static string CodeText(bool en) => T(en, "代码文字", "Code Text");
    public static string ClassLabel(bool en) => T(en, "职业", "Class");
    public static string FactionLabel(bool en) => T(en, "阵营", "Faction");
    public static string SignatureLabel(bool en) => T(en, "签名", "Signature");
    public static string ColorTop(bool en) => T(en, "主题上色", "Color Top");
    public static string ColorBottom(bool en) => T(en, "主题下色", "Color Bottom");
    public static string SolidColor(bool en) => T(en, "纯色模式", "Solid Color");
    public static string BarcodeSync(bool en) => T(en, "条码同步英文名", "Sync Barcode");
    public static string BarcodeCustom(bool en) => T(en, "自定义条码", "Custom Barcode");
    public static string AlphaLevels(bool en) => T(en, "Alpha 去阴影色阶", "Alpha De-shadow");
    public static string ScaleLabel(bool en) => T(en, "缩放", "Scale");
    public static string OffsetX(bool en) => T(en, "X 偏移", "Offset X");
    public static string OffsetY(bool en) => T(en, "Y 偏移", "Offset Y");
    public static string ImportPortrait(bool en) => T(en, "导入立绘 / PSD", "Import Portrait / PSD");
    public static string ImportBg(bool en) => T(en, "导入背景图", "Import Background");
    public static string ClearPortrait(bool en) => T(en, "清除立绘", "Clear Portrait");
    public static string ImportAkmt(bool en) => T(en, "导入 .akmt 模板", "Import .akmt");
    public static string RemoveAkmt(bool en) => T(en, "删除外部模板", "Remove External");
    public static string OpenCutout(bool en) => T(en, "钢笔抠图工作台", "Pen Cutout Studio");
    public static string Open3D(bool en) => T(en, "3D 亚克力预览", "3D Acrylic Preview");
    public static string ExportPng(bool en) => T(en, "导出宣传 PNG", "Export Promo PNG");
    public static string ExportPsd(bool en) => T(en, "导出分层 PSD", "Export Layered PSD");
    public static string FrontView(bool en) => T(en, "正面预览", "Front");
    public static string BackView(bool en) => T(en, "背面预览", "Back");
    public static string DropHint(bool en) => T(en, "支持拖入 PNG / JPG / PSD 立绘或 .akmt 模板包", "Drop PNG / JPG / PSD portrait or .akmt package");
}
