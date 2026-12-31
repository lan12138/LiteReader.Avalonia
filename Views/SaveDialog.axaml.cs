using Avalonia.Controls;
using Avalonia.Interactivity;
using LiteReader.Models;
using LiteReader.ViewModels;

namespace LiteReader.Views;

public partial class SaveDialog : Window
{
    public SaveDialog() => InitializeComponent();

    internal Task<SaveChoice> AskAsync(Window owner, DocumentModel document, SavePrompt prompt)
    {
        bool convert = prompt == SavePrompt.ConvertToUtf8;
        Title = convert ? "文件编码 · LiteReader" : "未保存的更改 · LiteReader";
        Question.Text = convert ? "将文件转存为 UTF-8？" : $"保存对“{document.FileName}”的更改？";
        PathLabel.Text = document.FilePath;
        ToolTip.SetTip(PathLabel, document.FilePath);
        Detail.Text = convert
            ? $"文件中有 {document.EncodingName} 无法表示的字符。转存会用 UTF-8（无 BOM）替换原文件，保留全部字符。"
            : "放弃更改后，尚未保存的内容将丢失。";
        SaveButton.Content = convert ? "转存为 UTF-8" : "保存";
        DiscardButton.IsVisible = !convert;
        return ShowDialog<SaveChoice>(owner);
    }

    private void SaveClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.Save);
    private void DiscardClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.Discard);
    private void CancelClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.Cancel);
}
