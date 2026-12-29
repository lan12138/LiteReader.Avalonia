// -----------------------------------------------------------------------------
//  MD MD - 跨平台 Markdown 阅读器
//  文件：Models/ThemeDefinition.cs
//  说明：主题 = 配色（ThemePalette）+ 排版（Typography），整体可 JSON 序列化，
//        内置主题以常量形式内嵌（保证单文件 exe 自包含），
//        用户主题放在 <配置目录>/themes/*.json 中即可被自动发现。
//  作者：MD
//  创建：2026-09-21
//  修改：2026-09-21  初版
//  修改：2026-09-21  新增 sidebarHeaderBg / sidebarActiveBg：
//                   侧栏页签条与「当前项」底色不再用强调色实心块（与正文底色冲突），
//                   改为留空由主题底色派生，见 ThemeCatalog.DeriveShades。
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;

namespace MD.Models;

/// <summary>一套完整的主题定义。</summary>
public sealed class ThemeDefinition
{
    /// <summary>主题 Id（唯一标识，如 "github-light"）。</summary>
    public string Id { get; set; } = "custom";
    /// <summary>显示名。</summary>
    public string Name { get; set; } = "自定义";
    /// <summary>作者（可选）。</summary>
    public string? Author { get; set; }
    /// <summary>是否为深色主题。</summary>
    public bool IsDark { get; set; }

    /// <summary>配色表。</summary>
    public ThemePalette Colors { get; set; } = new();
    /// <summary>排版参数。</summary>
    public ThemeTypography Typography { get; set; } = new();

    /// <summary>是否为内置主题（内置主题不可删除）。</summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>深拷贝（配色与排版一并复制）。</summary>
    /// <returns>一份互不影响的主题副本。</returns>
    public ThemeDefinition Clone() => new()
    {
        Id = Id,
        Name = Name,
        Author = Author,
        IsDark = IsDark,
        IsBuiltIn = IsBuiltIn,
        Colors = Colors.Clone(),
        Typography = Typography.Clone(),
    };
}

/// <summary>配色表。所有值均为 #RRGGBB 或 #AARRGGBB。</summary>
public sealed class ThemePalette
{
    // ---- 界面 ----
    /// <summary>主窗口背景色。</summary>
    public string WindowBg { get; set; } = "#FFFFFFFF";
    /// <summary>工具栏背景色。</summary>
    public string ToolbarBg { get; set; } = "#FFF6F8FA";
    /// <summary>工具栏底边框色。</summary>
    public string ToolbarBorder { get; set; } = "#FFE1E4E8";
    /// <summary>工具栏文字色。</summary>
    public string ToolbarText { get; set; } = "#FF57606A";
    /// <summary>工具栏文字悬停色。</summary>
    public string ToolbarTextHover { get; set; } = "#FF0969DA";
    /// <summary>强调色（链接、选中态、活动元素）。</summary>
    public string Accent { get; set; } = "#FF0969DA";
    /// <summary>侧栏背景色。</summary>
    public string SidebarBg { get; set; } = "#FFF6F8FA";
    /// <summary>侧栏边框色。</summary>
    public string SidebarBorder { get; set; } = "#FFE1E4E8";
    /// <summary>侧栏文字色。</summary>
    public string SidebarText { get; set; } = "#FF57606A";
    /// <summary>侧栏活动项文字色。</summary>
    public string SidebarTextActive { get; set; } = "#FF0969DA";
    /// <summary>侧栏悬停背景色。</summary>
    public string SidebarHoverBg { get; set; } = "#FFE8EDF2";

    /// <summary>
    /// 侧栏顶部「页签条」底色。
    /// 留空（默认）表示由主题底色自动派生：亮色往窗口底色方向提亮，暗色轻微提亮。
    /// 之所以不写死，是为了让每套主题都得到「和自己底色同一色系、只差几个色号」的结果。
    /// </summary>
    public string SidebarHeaderBg { get; set; } = string.Empty;

    /// <summary>
    /// 侧栏「当前项」（选中的页签 / 当前章节）底色。留空表示自动派生。
    /// </summary>
    public string SidebarActiveBg { get; set; } = string.Empty;

    /// <summary>状态栏背景色。</summary>
    public string StatusBarBg { get; set; } = "#FFF6F8FA";
    /// <summary>状态栏文字色。</summary>
    public string StatusBarText { get; set; } = "#FF8B949E";
    /// <summary>模态遮罩色（含透明度）。</summary>
    public string Scrim { get; set; } = "#66000000";
    /// <summary>弹出面板背景色。</summary>
    public string PanelBg { get; set; } = "#FFFFFFFF";
    /// <summary>弹出面板边框色。</summary>
    public string PanelBorder { get; set; } = "#FFD0D7DE";
    /// <summary>输入控件背景色。</summary>
    public string ControlBg { get; set; } = "#FFF6F8FA";
    /// <summary>输入控件边框色。</summary>
    public string ControlBorder { get; set; } = "#FFD0D7DE";

    // ---- 正文 ----
    /// <summary>正文区背景色。</summary>
    public string EditorBg { get; set; } = "#FFFFFFFF";
    /// <summary>正文文字色。</summary>
    public string Text { get; set; } = "#FF24292F";
    /// <summary>次级文字色。</summary>
    public string TextSecondary { get; set; } = "#FF57606A";
    /// <summary>标题文字色。</summary>
    public string Heading { get; set; } = "#FF1F2328";
    /// <summary>标题下边框色（h1/h2 的分隔线）。</summary>
    public string HeadingBorder { get; set; } = "#FFEAEEF2";
    /// <summary>链接文字色。</summary>
    public string Link { get; set; } = "#FF0969DA";
    /// <summary>分割线颜色。</summary>
    public string Rule { get; set; } = "#FFD8DEE4";
    /// <summary>文本选中高亮色。</summary>
    public string Selection { get; set; } = "#FFB6DBFF";

    // ---- 行内代码 / 代码块 ----
    /// <summary>行内代码文字色。</summary>
    public string InlineCodeText { get; set; } = "#FFCF222E";
    /// <summary>代码块背景色。</summary>
    public string CodeBg { get; set; } = "#FFF6F8FA";
    /// <summary>代码块边框色。</summary>
    public string CodeBorder { get; set; } = "#FFE1E4E8";
    /// <summary>代码块默认文字色（无语法着色时）。</summary>
    public string CodeText { get; set; } = "#FF24292F";
    /// <summary>代码块头部（语言标签）文字色。</summary>
    public string CodeHeaderText { get; set; } = "#FF8B949E";

    // ---- 引用 ----
    /// <summary>引用块背景色。</summary>
    public string QuoteBg { get; set; } = "#00000000";
    /// <summary>引用块文字色。</summary>
    public string QuoteText { get; set; } = "#FF57606A";
    /// <summary>引用块左侧竖线颜色。</summary>
    public string QuoteBorder { get; set; } = "#FFD0D7DE";

    // ---- 表格 ----
    /// <summary>表格边框色。</summary>
    public string TableBorder { get; set; } = "#FFD0D7DE";
    /// <summary>表头行背景色。</summary>
    public string TableHeaderBg { get; set; } = "#FFF6F8FA";
    /// <summary>表头行文字色。</summary>
    public string TableHeaderText { get; set; } = "#FF1F2328";
    /// <summary>表格隔行条纹背景色（透明表示无条纹）。</summary>
    public string TableStripeBg { get; set; } = "#00000000";

    // ---- 语法着色 ----
    /// <summary>语法着色：关键字。</summary>
    public string SyntaxKeyword { get; set; } = "#FFCF222E";
    /// <summary>语法着色：类型名。</summary>
    public string SyntaxType { get; set; } = "#FF953800";
    /// <summary>语法着色：字符串。</summary>
    public string SyntaxString { get; set; } = "#FF0A3069";
    /// <summary>语法着色：数字。</summary>
    public string SyntaxNumber { get; set; } = "#FF0550AE";
    /// <summary>语法着色：注释。</summary>
    public string SyntaxComment { get; set; } = "#FF6E7781";
    /// <summary>语法着色：函数/方法名。</summary>
    public string SyntaxFunction { get; set; } = "#FF8250DF";
    /// <summary>语法着色：运算符。</summary>
    public string SyntaxOperator { get; set; } = "#FF0550AE";
    /// <summary>语法着色：标点。</summary>
    public string SyntaxPunctuation { get; set; } = "#FF57606A";
    /// <summary>语法着色：变量/标识符。</summary>
    public string SyntaxVariable { get; set; } = "#FF24292F";
    /// <summary>语法着色：内置函数/关键字。</summary>
    public string SyntaxBuiltin { get; set; } = "#FF0550AE";

    /// <summary>深拷贝（经 JSON 源生成上下文往返，裁剪发布下不依赖反射）。</summary>
    /// <returns>一份互不影响的配色副本。</returns>
    public ThemePalette Clone()
    {
        // 走源生成上下文：裁剪发布下反射序列化是关闭的
        var json = JsonSerializer.Serialize(this, AppJsonContext.Default.ThemePalette);
        return JsonSerializer.Deserialize(json, AppJsonContext.Default.ThemePalette) ?? new ThemePalette();
    }

    /// <summary>按语法记号种类取对应着色。</summary>
    /// <param name="kind">语法记号种类。</param>
    /// <returns>该种类的颜色值；未知种类回落到 <see cref="CodeText"/>。</returns>
    public string ColorFor(SyntaxTokenKind kind) => kind switch
    {
        SyntaxTokenKind.Keyword => SyntaxKeyword,
        SyntaxTokenKind.Type => SyntaxType,
        SyntaxTokenKind.String => SyntaxString,
        SyntaxTokenKind.Number => SyntaxNumber,
        SyntaxTokenKind.Comment => SyntaxComment,
        SyntaxTokenKind.Function => SyntaxFunction,
        SyntaxTokenKind.Operator => SyntaxOperator,
        SyntaxTokenKind.Punctuation => SyntaxPunctuation,
        SyntaxTokenKind.Variable => SyntaxVariable,
        SyntaxTokenKind.Builtin => SyntaxBuiltin,
        _ => CodeText,
    };
}

/// <summary>排版参数（与平台无关，字号单位 pt/dp 由渲染层换算）。</summary>
public sealed class ThemeTypography
{
    /// <summary>正文字号基准（pt）。</summary>
    public double BaseFontSize { get; set; } = 16.5;

    /// <summary>行高倍数。</summary>
    public double LineHeight { get; set; } = 1.75;

    /// <summary>正文最大宽度（pt），0 表示不限制。</summary>
    public double ContentMaxWidth { get; set; } = 780;

    /// <summary>阅读区内边距（pt）。</summary>
    public double ContentPadding { get; set; } = 28;

    /// <summary>正文无语体（系统字体族名，留空用平台默认）。</summary>
    public string? FontFamily { get; set; }

    /// <summary>等宽字体族名（留空用平台默认等宽）。</summary>
    public string? MonoFontFamily { get; set; }

    /// <summary>标题字号 = BaseFontSize × HeadingScale[level-1]。</summary>
    public List<double> HeadingScale { get; set; } = new() { 1.92, 1.55, 1.28, 1.12, 1.0, 0.94 };

    /// <summary>标题上间距倍数。</summary>
    public double HeadingMarginTop { get; set; } = 1.6;

    /// <summary>标题下间距倍数。</summary>
    public double HeadingMarginBottom { get; set; } = 0.5;

    /// <summary>段落间距倍数。</summary>
    public double ParagraphSpacing { get; set; } = 0.72;

    /// <summary>表格单元格内边距。</summary>
    public double TableCellPadding { get; set; } = 7;

    /// <summary>深拷贝（列表一并复制）。</summary>
    /// <returns>一份互不影响的排版副本。</returns>
    public ThemeTypography Clone() => new()
    {
        BaseFontSize = BaseFontSize,
        LineHeight = LineHeight,
        ContentMaxWidth = ContentMaxWidth,
        ContentPadding = ContentPadding,
        FontFamily = FontFamily,
        MonoFontFamily = MonoFontFamily,
        HeadingScale = new List<double>(HeadingScale),
        HeadingMarginTop = HeadingMarginTop,
        HeadingMarginBottom = HeadingMarginBottom,
        ParagraphSpacing = ParagraphSpacing,
        TableCellPadding = TableCellPadding,
    };
}

/// <summary>主题 JSON 序列化选项（源生成上下文驱动，裁剪/AOT 安全）。</summary>
public static class ThemeJson
{
    /// <summary>主题 JSON 读写的统一选项（CamelCase、忽略 null、允许注释/尾逗号、非有限 double 降级 null）。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        // 裁剪 / AOT 下反射元数据会被裁掉，必须交给源生成上下文；
        // 仍然保留这套 Options 是为了兼容 JsonNode.Deserialize 这类
        // 需要 JsonSerializerOptions 的调用点。
        TypeInfoResolver = AppJsonContext.Default,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // 非有限 double（NaN/Infinity）降级为 null，绝不让一次序列化失败
        // 拖垮整份配置的保存。详见 FiniteDoubleConverter 的说明。
        Converters = { new FiniteDoubleConverter() },
    };
}

/// <summary>语法着色的记号种类（代码块高亮分类）。</summary>
public enum SyntaxTokenKind
{
    /// <summary>普通文本（无着色）。</summary>
    Plain,
    /// <summary>关键字。</summary>
    Keyword,
    /// <summary>类型名。</summary>
    Type,
    /// <summary>字符串。</summary>
    String,
    /// <summary>数字。</summary>
    Number,
    /// <summary>注释。</summary>
    Comment,
    /// <summary>函数/方法名。</summary>
    Function,
    /// <summary>运算符。</summary>
    Operator,
    /// <summary>标点。</summary>
    Punctuation,
    /// <summary>变量/标识符。</summary>
    Variable,
    /// <summary>内置函数/关键字。</summary>
    Builtin,
}
