using System;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One OpenAPI source row with its inline edit state. The card shows the
/// effective name - a custom override, else the generated one - and the URL
/// edit and the name edit happen in place, each with its own draft.
/// </summary>
public sealed class ApikerSourceRow : ReactiveObject
{
    private ApikerSpecSourceDto _source;
    private bool _editingUrl;
    private string _urlDraft = "";
    private bool _editingName;
    private string _nameDraft = "";

    public ApikerSourceRow(ApikerSpecSourceDto source) => _source = source;

    public ApikerSpecSourceDto Source => _source;

    public string Id => _source.Id;

    public bool IsUrlSource => string.Equals(_source.Kind, "url", StringComparison.Ordinal);

    public bool HasLocation =>
        !string.IsNullOrEmpty(_source.Url) || !string.IsNullOrEmpty(_source.OriginalFileName);

    /// <summary>A source with neither a URL nor a file: the card offers a picker.</summary>
    public bool NeedsFile => !HasLocation;

    /// <summary>A stored file source: reimport replaces it in place.</summary>
    public bool CanReimportFile => !IsUrlSource && !NeedsFile;

    public string FileName => _source.OriginalFileName ?? "";

    /// <summary>The generated name: Title | Version, then the URL, file name or id.</summary>
    public string GeneratedName
    {
        get
        {
            if (string.IsNullOrEmpty(_source.Title))
            {
                return _source.Url ?? _source.OriginalFileName ?? _source.Id;
            }

            return string.IsNullOrEmpty(_source.Version) ? _source.Title : $"{_source.Title} | {_source.Version}";
        }
    }

    /// <summary>The name the source shows: a custom override, else the generated one.</summary>
    public string EffectiveName =>
        string.IsNullOrWhiteSpace(_source.NameOverride) ? GeneratedName : _source.NameOverride.Trim();

    public bool HasNameOverride => !string.IsNullOrWhiteSpace(_source.NameOverride);

    public string KindText => $"{(IsUrlSource ? "URL" : "file")} · {_source.OperationCount} ops";

    public string UrlText => _source.Url ?? "";

    public string StatusText => _source.LastStatus switch
    {
        "ok" => "in use",
        "error" => "error",
        "skipped" => "skipped",
        _ => "never run"
    };

    public string StatusColor => _source.LastStatus switch
    {
        "ok" => "#34d399",
        "error" => "#ef4444",
        _ => "#9ca3af"
    };

    public bool HasError => !string.IsNullOrEmpty(_source.LastError);

    public string LastError => _source.LastError ?? "";

    public bool EditingUrl
    {
        get => _editingUrl;
        set => this.RaiseAndSetIfChanged(ref _editingUrl, value);
    }

    public string UrlDraft
    {
        get => _urlDraft;
        set => this.RaiseAndSetIfChanged(ref _urlDraft, value);
    }

    public bool EditingName
    {
        get => _editingName;
        set => this.RaiseAndSetIfChanged(ref _editingName, value);
    }

    public string NameDraft
    {
        get => _nameDraft;
        set => this.RaiseAndSetIfChanged(ref _nameDraft, value);
    }

    /// <summary>Replaces the record after a save or a reload and repaints the card.</summary>
    public void Apply(ApikerSpecSourceDto source)
    {
        _source = source;
        this.RaisePropertyChanged(nameof(Source));
        this.RaisePropertyChanged(nameof(IsUrlSource));
        this.RaisePropertyChanged(nameof(HasLocation));
        this.RaisePropertyChanged(nameof(NeedsFile));
        this.RaisePropertyChanged(nameof(CanReimportFile));
        this.RaisePropertyChanged(nameof(FileName));
        this.RaisePropertyChanged(nameof(GeneratedName));
        this.RaisePropertyChanged(nameof(EffectiveName));
        this.RaisePropertyChanged(nameof(HasNameOverride));
        this.RaisePropertyChanged(nameof(KindText));
        this.RaisePropertyChanged(nameof(UrlText));
        this.RaisePropertyChanged(nameof(StatusText));
        this.RaisePropertyChanged(nameof(StatusColor));
        this.RaisePropertyChanged(nameof(HasError));
        this.RaisePropertyChanged(nameof(LastError));
    }
}
