# 桌面使用指南

[项目首页](../README.md) · [飞牛网页端](LINUX-FNOS.md) · [构建与自检](BUILDING.md)

## 打开文件和目录

按 `Ctrl+O` 选择一个或多个文件，或按 `Ctrl+Shift+O` 打开文件夹。左侧文件树随展开加载子目录，跳过隐藏项和符号链接。再次打开同一路径会定位到已有标签。Linux 上大小写不同的路径可以分别打开。

从命令行启动也可以一次传入多个现有文件。在同一账号再次启动兼容版本时，已有窗口会接收这些路径。以下示例在项目根目录运行，分别使用 Windows 的原生发布目录和 Linux 的已安装命令。

```powershell
.\dist-win-x64\LiteReader.exe .\docs\examples\before.sql .\docs\examples\after.sql
```

```bash
litereader docs/examples/before.sql docs/examples/after.sql
```

## 阅读和编辑代码

![One Dark Pro 主题中的多标签、代码补全和行号](screenshots/editor-dark.png)

- **定位定义**　将光标放在标识符上，按 `F12` 或按住 `Ctrl` 单击。结果根据当前文件中的声明特征推断，同名符号可能需要手动核对。
- **查找**　`Ctrl+F` 打开查找条。`Aa` 切换大小写匹配。`F3` 和 `Shift+F3` 循环导航，在查找框里也可以用 `Enter` 和 `Shift+Enter`。命中计数按不重叠匹配计算。
- **选择**　双击选中整词并高亮同词，三击选中整行。单击清除高亮。SQL 的 `BEGIN`、`END`、`CASE` 只选中当前词，便于查看块配对。
- **补全**　输入前缀后用方向键选候选，按 `Tab` 或 `Enter` 确认，`Esc` 收起。候选来自当前文档的函数名和语言关键字。在「视图 → 代码补全」中可同时关闭候选和括号自动配对。
- **移动**　拖动右侧导航条跳转。按住 `Shift` 滚动可横向浏览，按住 `Ctrl` 滚动可在 8 至 32 之间调节字号。
- **终端**　按 `Ctrl+Alt+T` 在文件所在目录打开终端。没有当前文件时，依次尝试上次打开的文件夹和用户主目录。

### 双列对比

在同一窗口中打开至少两个文件，右键任一文件的标签或代码正文，选择 **对比差异**，再选择另一个标签。右键所在文件在左，目标文件在右。同名文件会显示所在目录。只有一个标签时菜单自动隐藏。

![对比包含未保存更改的两份 C# 代码](screenshots/diff.png)

红色表示左侧删减，绿色表示右侧新增，深色标记行内变化。`F7` 前进，`Shift+F7` 后退，`Esc` 关闭。对比使用当前文本快照，保留未保存的更改，忽略 LF 与 CRLF 的区别。重复行很多时，相邻修改可能被合并显示。要编辑或重新比较，请先返回编辑器。

### 识别规则

桌面端依据扩展名选择模式。文件类别见 [LanguageMode.cs](../Models/LanguageMode.cs)，Markdown 扩展名见 [DocumentModel.cs](../Models/DocumentModel.cs)。

| 类别 | 文件扩展名 | 行为 |
| --- | --- | --- |
| Markdown | `.md` `.markdown` `.mdown` `.mkdn` `.mkd` `.mdwn` `.mdtxt` `.mdtext` `.qmd` `.mdx` | 默认进入排版视图，脚本和组件按文本处理 |
| SQL | `.sql` `.ddl` `.dml` `.pks` `.pkb` | 匹配 `BEGIN`、`CASE` 与 `END`，跳过字符串、行注释和嵌套块注释 |
| Python | `.py` `.pyw` `.pyi` | 识别三引号、`#` 注释和 `//` 整除运算 |
| 标记语言 | `.html` `.htm` `.xhtml` `.xml` `.xaml` `.axaml` `.aspx` `.ascx` `.cshtml` `.vbhtml` `.svg` `.xsd` `.xsl` `.config` `.csproj` `.props` `.targets` `.resx` `.plist` | 区分标签、属性、注释及内嵌脚本、样式 |
| 通用代码 | `.cs` `.c` `.h` `.cpp` `.cc` `.cxx` `.hpp` `.hh` `.hxx` `.java` `.kt` `.kts` `.js` `.mjs` `.cjs` `.jsx` `.ts` `.tsx` `.go` `.rs` `.css` `.scss` `.less` `.php` `.swift` `.m` `.mm` `.json` `.jsonc` | 共用词法规则和括号配对 |
| 纯文本 | 其他扩展名 | 可编辑、查找、对比，补全候选取自文档 |

## Markdown 编辑

在排版视图直接点击要修改的位置。未打开文件夹时，左侧文档大纲可按标题导航。按 `Ctrl+E` 或点击工具栏右侧的模式按钮切换源码和排版视图。两个视图共享原文、选区和撤销历史。

| 操作 | 用法 |
| --- | --- |
| 设置格式 | 选中文字后按 `Ctrl+B` 加粗，`Ctrl+I` 斜体，`Ctrl+K` 插入链接。工具栏另有删除线、高亮和行内代码 |
| 列表和引用 | `Enter` 续写，空条目再按一次退出。单击任务框可勾选或取消 |
| 表格 | `Tab` 或 `Shift+Tab` 切换单元格，`Enter` 在格内换行。输入竖线时会自动转义 |
| 围栏代码块 | 在独立的起始围栏后按 `Enter` 自动补全。`Ctrl+Enter` 离开代码块或表格 |
| 链接 | 按住 `Ctrl` 单击可定位标题或脚注、打开本地 Markdown 文件，或交给浏览器打开 HTTP(S) 地址 |

独立成段的本地位图和 Base64 位图可以预览。远程图片不会自动下载，行内图片显示替代文字。HTML 块、公式和 Mermaid 图保留为文本或代码。处理 YAML 头部、链接目标和复杂嵌套结构时，可切换到源码视图。

## 保存和关闭

- `Ctrl+S` 保存，`Ctrl+W` 关闭当前标签。右键标签还可关闭左侧、右侧或全部标签。标题上的星号表示尚未保存。`Ctrl+Z` 撤销，`Ctrl+Y` 或 `Ctrl+Shift+Z` 重做。撤销回保存点后星号消失。
- 关闭时逐个确认已修改的文件。选择取消或保存失败会保留整批标签。此前已确认保存的文件会保留磁盘上的修改。
- 普通代码文件支持 UTF-8、带 BOM 的 UTF-8、带 BOM 的 UTF-16 LE/BE 和 GBK。Markdown 还检测带 BOM 的 UTF-32、GB18030、Big5 等编码。没有 BOM 的旧编码有时难以区分，请在保存前检查状态栏与中文内容。
- 保存会在目标目录写临时文件，完成后替换原件。原编码无法表示新增字符时，可选择转存为无 BOM 的 UTF-8 或取消。若文件或目录只读，先保留编辑窗口并检查写入权限。

## 主题与设置

在「视图 → 主题」切换配色。主窗口、对比窗口和对话框共用当前主题的图标，更换主题后立即生效。Windows 11 可同步标题栏和外边框颜色。Windows 10 支持程度取决于系统版本。

| One Dark Pro | One Light | VS Code Dark | IntelliJ IDEA | 极致黑 AMOLED |
| :---: | :---: | :---: | :---: | :---: |
| <img src="../Assets/icon-one-dark.png" width="48" alt="深灰与天蓝"> | <img src="../Assets/icon-one-light.png" width="48" alt="浅底与深蓝"> | <img src="../Assets/icon-vscode.png" width="48" alt="蓝色"> | <img src="../Assets/icon-idea.png" width="48" alt="紫色与暖橙"> | <img src="../Assets/icon-amoled.png" width="48" alt="纯黑与薄荷绿"> |

![One Light 主题下的完整桌面窗口](screenshots/window-one-light.png)

配置包含主题、字号、制表宽度、补全开关、查找大小写、窗口位置和上次打开的文件夹。

| 平台 | 配置文件 |
| --- | --- |
| Windows | `%APPDATA%\LiteReader\config.json` |
| Linux | `$XDG_CONFIG_HOME/lite-reader/config.json`，未设置时用 `~/.config/lite-reader/config.json` |
| macOS | `~/Library/Application Support/LiteReader/config.json`，路径来自代码，尚未实机验证 |

## 系统文件关联

Windows 上在「工具 → 注册为『打开方式』」添加当前用户的候选应用。若解压到了新目录，请在新版里再注册一次，让资源管理器指向新的 `LiteReader.exe`。这会更新同名程序的启动路径和图标，保留已有的默认应用选择。

资源管理器和「打开方式」使用 EXE 中的通用 `LR` 图标，按显示缩放比例选择合适的尺寸。切换编辑器主题时不会修改文件关联。若某个文件夹仍显示旧图标，刷新或重新打开该窗口。

Linux 上同一操作会写入 `lite-reader.desktop`，并尝试运行 `xdg-mime default`，这可能改变多个文本类型的默认应用。若只希望试用，可用命令行传入文件路径。执行注册前可用 `xdg-mime query default text/plain` 记录原有桌面文件名。要恢复某个类型，请在桌面的默认应用设置中选回原程序，或把下面的文件名和 MIME 类型换成原值。

```sh
xdg-mime default previous-editor.desktop text/plain
```

飞牛的关联独立于桌面系统，操作见[飞牛文件权限与双击打开](LINUX-FNOS.md#飞牛文件权限与双击打开)。
