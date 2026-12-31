using CommunityToolkit.Mvvm.Input;
using LiteReader.Models;
using LiteReader.Services;

namespace LiteReader.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int BackgroundSearchThreshold = 64 * 1024;
    private CancellationTokenSource? _pendingScan;
    private MatchIndex? _matches;
    private int _searchVersion = -1;
    private int? _findOrigin;

    internal Task<bool> PendingFind { get; private set; } = Task.FromResult(false);

    partial void OnFindMatchCaseChanged(bool value)
    {
        AppConfigStore.Persist(c => c.FindMatchCase = value);
        RefreshFind();
    }

    partial void OnFindQueryChanged(string value) => RefreshFind();

    partial void OnFindVisibleChanged(bool value)
    {
        if (!value) ResetFind();
    }

    private void OnSearchDocumentChanged()
    {
        if (_searchVersion != -1 && SelectedTab?.Document.Version != _searchVersion) ResetFind();
    }

    internal void ResetFind()
    {
        _pendingScan?.Cancel();
        _pendingScan = null;
        _matches = null;
        _searchVersion = -1;
        _findOrigin = null;
        FindStatus = string.Empty;
    }

    private void RefreshFind()
    {
        // 用户逐字补全查询时，保留首次输入前的起点。只有显式导航才推进起点。
        _matches = null;
        PendingFind = SearchAsync(forward: true, incremental: true);
    }

    [RelayCommand]
    private void ToggleFind() => FindVisible = !FindVisible;

    [RelayCommand]
    private void CloseFind()
    {
        FindVisible = false;
        ResetFind();
    }

    [RelayCommand]
    private void FindNext() => _ = DoFindAsync(forward: true);

    [RelayCommand]
    private void FindPrev() => _ = DoFindAsync(forward: false);

    public Task<bool> DoFindAsync(bool forward) => PendingFind = SearchAsync(forward, incremental: false);

    private async Task<bool> SearchAsync(bool forward, bool incremental)
    {
        _pendingScan?.Cancel();
        _pendingScan = null;
        string query = FindQuery;
        if (string.IsNullOrEmpty(query) || SelectedTab is not { } tab)
        {
            ResetFind();
            if (!string.IsNullOrEmpty(query)) FindStatus = "没有打开的文档";
            return false;
        }

        var doc = tab.Document;
        int origin = incremental ? (_findOrigin ??= tab.CaretOffset) : tab.CaretOffset;
        // 只缓存当前标签的一个结果。切标签、文本版本、查询词或大小写变化都会失效。
        if (_matches is null || _searchVersion != doc.Version)
        {
            int version = _searchVersion = doc.Version;
            string snapshot = doc.Text;
            bool matchCase = FindMatchCase;
            if (snapshot.Length < BackgroundSearchThreshold)
                _matches = new MatchIndex(snapshot, query, matchCase);
            else
            {
                var selection = (tab.AnchorOffset, tab.CaretOffset);
                using var source = new CancellationTokenSource();
                _pendingScan = source;
                FindStatus = "正在查找…";
                try
                {
                    var token = source.Token;
                    // 同一轮输入中若又改了查询或移动了光标，先让 UI 处理完再启动扫描。
                    await Task.Yield();
                    if (token.IsCancellationRequested) return false;
                    var index = await Task.Run(() => new MatchIndex(snapshot, query, matchCase, token), token);
                    if (source.IsCancellationRequested || tab != SelectedTab || version != doc.Version) return false;
                    _matches = index;
                    if (selection != (tab.AnchorOffset, tab.CaretOffset))
                    {
                        FindStatus = string.Empty;
                        _findOrigin = null;
                        return false;
                    }
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested) { return false; }
                finally { if (_pendingScan == source) _pendingScan = null; }
            }
        }

        var (hit, ordinal) = _matches.Find(origin, forward);
        if (hit < 0)
        {
            FindStatus = "未找到";
            return false;
        }
        if (!incremental) _findOrigin = hit;
        tab.AnchorOffset = hit;
        tab.CaretOffset = hit + query.Length;
        FindStatus = _matches.Count > 1 ? $"第 {ordinal} / 共 {_matches.Count} 项" : "已找到";
        return true;
    }
}
