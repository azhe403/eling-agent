using System.Collections.Generic;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>A document that is being written. It stays until it is saved or cancelled.</summary>
public sealed class DocDraftViewModel : ViewModelBase
{
    private const int DocKindIndex = 2;

    private string _pathText = "";
    private string _contentText = "";
    private string _topicText = "";
    private int _kindIndex = DocKindIndex;
    private decimal? _statusNumber = 0;
    private decimal? _orderNumber = 0;

    public IReadOnlyList<string> Kinds { get; } = ["Spec", "Plan", "Doc", "Scratch"];

    public string Path { get => _pathText; set => Change(ref _pathText, value ?? ""); }
    public string Content { get => _contentText; set => Change(ref _contentText, value ?? ""); }
    public string Topic { get => _topicText; set => this.RaiseAndSetIfChanged(ref _topicText, value ?? ""); }
    public int KindIndex { get => _kindIndex; set => this.RaiseAndSetIfChanged(ref _kindIndex, value); }
    public decimal? Status { get => _statusNumber; set => this.RaiseAndSetIfChanged(ref _statusNumber, value); }
    public decimal? Order { get => _orderNumber; set => this.RaiseAndSetIfChanged(ref _orderNumber, value); }

    public bool IsComplete => !string.IsNullOrWhiteSpace(Path) && !string.IsNullOrWhiteSpace(Content);

    public DocSaveDto ToRequest() => new(
        Path.Trim(),
        Content,
        Kinds[KindIndex < 0 ? DocKindIndex : KindIndex],
        string.IsNullOrWhiteSpace(Topic) ? null : Topic.Trim(),
        ((int)(Status ?? 0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        (int)(Order ?? 0));

    public void Reset()
    {
        Path = "";
        Content = "";
        Topic = "";
        KindIndex = DocKindIndex;
        Status = 0;
        Order = 0;
    }

    private void Change(ref string field, string value)
    {
        this.RaiseAndSetIfChanged(ref field, value);
        this.RaisePropertyChanged(nameof(IsComplete));
    }
}
