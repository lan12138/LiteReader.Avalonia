using System.Text;
using CommunityToolkit.Mvvm.Input;
using LiteReader.Models;

namespace LiteReader.ViewModels;

internal enum SavePrompt { UnsavedChanges, ConvertToUtf8 }
internal enum SaveChoice { Cancel, Save, Discard }

public sealed partial class MainWindowViewModel
{
    // Ctrl+S、标签按钮、菜单和窗口退出共用同一组提示和重入保护。
    internal Func<DocumentModel, SavePrompt, Task<SaveChoice>>? AskSaveAsync { get; set; }
    internal bool SaveInProgress { get; private set; }

    private Task<SaveChoice> AskAsync(DocumentModel doc, SavePrompt prompt)
        => AskSaveAsync?.Invoke(doc, prompt) ?? Task.FromResult(SaveChoice.Cancel);

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (SelectedTab is not { } tab || SaveInProgress) return;
        SaveInProgress = true;
        try { await TrySaveAsync(tab.Document); }
        finally { SaveInProgress = false; }
    }

    private async Task<bool> TrySaveAsync(DocumentModel doc)
    {
        try
        {
            try { doc.Save(); }
            catch (EncoderFallbackException) when (doc.EncodingName is "GBK" or "GB18030" or "BIG5" or "ISO-8859-1")
            {
                int version = doc.Version;
                if (await AskAsync(doc, SavePrompt.ConvertToUtf8) != SaveChoice.Save || doc.Version != version)
                {
                    StatusText = "已取消保存：" + doc.FileName;
                    return false;
                }
                doc.Save(convertToUtf8: true);
            }
            StatusText = "已保存：" + doc.FilePath;
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"保存 {doc.FileName} 失败：{ex.Message}";
            return false;
        }
    }

    [RelayCommand]
    private async Task CloseTabAsync(DocumentTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null) return;
        int index = Tabs.IndexOf(tab);
        if (index < 0 || !await ConfirmCloseAsync([tab])) return;
        var selected = SelectedTab;
        Tabs.Remove(tab);
        SelectedTab = selected != tab && selected is not null ? selected
            : Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        StatusText = "已关闭标签";
    }

    [RelayCommand]
    private Task CloseTabsToRightAsync(DocumentTabViewModel? tab) => CloseSideAsync(tab, right: true);

    [RelayCommand]
    private Task CloseTabsToLeftAsync(DocumentTabViewModel? tab) => CloseSideAsync(tab, right: false);

    private async Task CloseSideAsync(DocumentTabViewModel? tab, bool right)
    {
        tab ??= SelectedTab;
        if (tab is null) return;
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        string side = right ? "右侧" : "左侧";
        var targets = (right ? Tabs.Skip(index + 1) : Tabs.Take(index)).ToArray();
        if (targets.Length == 0) { StatusText = side + "没有可关闭的标签"; return; }
        if (!await ConfirmCloseAsync(targets)) return;
        SelectedTab = tab;
        foreach (var target in targets) Tabs.Remove(target);
        StatusText = $"已关闭{side} {targets.Length} 个标签";
    }

    [RelayCommand]
    private async Task CloseAllTabsAsync()
    {
        if (Tabs.Count == 0) { StatusText = "没有打开的标签"; return; }
        var targets = Tabs.ToArray();
        if (!await ConfirmCloseAsync(targets)) return;
        if (targets.Length == Tabs.Count) Tabs.Clear();
        else foreach (var tab in targets) Tabs.Remove(tab);
        SelectedTab = Tabs.FirstOrDefault();
        StatusText = $"已关闭 {targets.Length} 个标签";
    }

    internal async Task<bool> ConfirmExitAsync()
    {
        var targets = Tabs.ToArray();
        return await ConfirmCloseAsync(targets) && Tabs.SequenceEqual(targets);
    }

    // 整批确认完成后才移除标签。即使前一个文件选了“放弃”，后面取消也能继续编辑。
    private async Task<bool> ConfirmCloseAsync(DocumentTabViewModel[] targets)
    {
        if (SaveInProgress) return false;
        SaveInProgress = true;
        try
        {
            var versions = targets.Select(tab => tab.Document.Version).ToArray();
            for (int i = 0; i < targets.Length; i++)
            {
                var doc = targets[i].Document;
                if (!doc.IsDirty) continue;
                SaveChoice choice = await AskAsync(doc, SavePrompt.UnsavedChanges);
                if (doc.Version != versions[i])
                {
                    StatusText = "确认期间文档发生变化，请重新关闭";
                    return false;
                }
                if (choice == SaveChoice.Cancel)
                {
                    StatusText = "已取消关闭";
                    return false;
                }
                if (choice == SaveChoice.Save && !await TrySaveAsync(doc)) return false;
            }

            // 对话框打开时仍可能有未完成的异步剪切、粘贴或文件转发。
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i].Document.Version == versions[i]) continue;
                StatusText = "确认期间文档发生变化，请重新关闭";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"已取消关闭：{ex.Message}";
            return false;
        }
        finally { SaveInProgress = false; }
    }
}
