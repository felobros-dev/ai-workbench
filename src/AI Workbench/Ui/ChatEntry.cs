using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AIWorkbenchForVisualStudio.Ui;

public sealed class ChatEntry : INotifyPropertyChanged
{
    private string title = "";
    private string text = "";
    private bool isCommand;
    private bool isExpanded;
    private bool isFailed;
    public string Id { get; set; } = "";
    public bool IsReasoning { get; set; }
    public bool IsCommand { get => isCommand; set { isCommand = value; Changed(); } }
    public bool IsExpanded { get => isExpanded; set { isExpanded = value; Changed(); } }
    public bool IsFailed { get => isFailed; set { isFailed = value; Changed(); } }
    public string Title { get => title; set { title = value; Changed(); } }
    public string Text { get => text; set { text = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
