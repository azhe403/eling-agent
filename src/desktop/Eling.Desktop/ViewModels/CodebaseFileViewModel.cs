using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The codebase file viewer: the indexed chunks of one file with a chunk rail,
/// and the whole file read from disk on demand.
/// </summary>
public class CodebaseFileViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<CodebaseFileViewModel> _logger;

    private CodebaseSelectedFile? _file;
    private CodebaseChunkDto? _selectedChunk;
    private string _fullContent = "";
    private string _fullStatusMessage = "";
    private bool _fullLoaded;
    private bool _showChunks = true;
    private bool _isLoading;
    private string _errorMessage = "";

    /// <summary>The header's close button, and Escape in the view, ask the page to hide the viewer.</summary>
    public event Action? RequestClose;

    public CodebaseFileViewModel(
        ElingApiClient apiClient,
        ILogger<CodebaseFileViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        ShowChunksCommand = ReactiveCommand.Create(() => { ShowChunks = true; });
        ShowFullCommand = ReactiveCommand.CreateFromTask(LoadFullAsync);
        PrevChunkCommand = ReactiveCommand.Create(() => StepChunk(-1));
        NextChunkCommand = ReactiveCommand.Create(() => StepChunk(1));
        CloseCommand = ReactiveCommand.Create(() => RequestClose?.Invoke());
    }

    public ObservableCollection<CodebaseChunkDto> Chunks { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ShowChunksCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ShowFullCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> PrevChunkCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> NextChunkCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CloseCommand { get; }

    public string FilePath => _file?.Path ?? "";
    public string ProjectRoot => _file?.ProjectRoot ?? "";

    public string FullContent
    {
        get => _fullContent;
        private set => this.RaiseAndSetIfChanged(ref _fullContent, value);
    }

    public string FullStatusMessage
    {
        get => _fullStatusMessage;
        private set => this.RaiseAndSetIfChanged(ref _fullStatusMessage, value);
    }

    public bool ShowChunks
    {
        get => _showChunks;
        private set
        {
            this.RaiseAndSetIfChanged(ref _showChunks, value);
            this.RaisePropertyChanged(nameof(IsFullTab));
        }
    }

    public bool IsFullTab => !ShowChunks;

    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public CodebaseChunkDto? SelectedChunk
    {
        get => _selectedChunk;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedChunk, value);
            this.RaisePropertyChanged(nameof(ChunkPosition));
            this.RaisePropertyChanged(nameof(SelectedChunkLines));
        }
    }

    public string ChunkPosition =>
        Chunks.Count == 0 || SelectedChunk is null
            ? ""
            : $"{Chunks.IndexOf(SelectedChunk) + 1} / {Chunks.Count}";

    public string SelectedChunkLines =>
        SelectedChunk is null ? "" : $"line {SelectedChunk.StartLine}\u2013{SelectedChunk.EndLine}";

    public async Task OpenAsync(CodebaseSelectedFile file)
    {
        _file = file;
        _fullLoaded = false;
        FullContent = "";
        FullStatusMessage = "";
        ShowChunks = true;
        Chunks.Clear();
        SelectedChunk = null;
        ErrorMessage = "";
        this.RaisePropertyChanged(nameof(FilePath));
        this.RaisePropertyChanged(nameof(ProjectRoot));

        IsLoading = true;
        try
        {
            var detail = await _apiClient.GetCodebaseFileChunksAsync(file.Path, file.ProjectRoot);
            if (detail?.Chunks is { Count: > 0 } chunks)
            {
                foreach (var chunk in chunks)
                {
                    Chunks.Add(chunk);
                }

                SelectedChunk = chunks.FirstOrDefault(chunk =>
                    file.StartLine is null
                    || (chunk.StartLine <= file.StartLine && chunk.EndLine >= file.StartLine))
                    ?? chunks[0];
            }
            else
            {
                ErrorMessage = "No indexed chunks for this file.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load indexed chunks for {Path}", file.Path);
            ErrorMessage = $"Load failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void Close()
    {
        _file = null;
        Chunks.Clear();
        SelectedChunk = null;
        FullContent = "";
        FullStatusMessage = "";
        ErrorMessage = "";
        _fullLoaded = false;
        this.RaisePropertyChanged(nameof(FilePath));
        this.RaisePropertyChanged(nameof(ProjectRoot));
    }

    private void StepChunk(int delta)
    {
        if (Chunks.Count == 0)
        {
            return;
        }

        var index = SelectedChunk is null ? 0 : Chunks.IndexOf(SelectedChunk) + delta;
        SelectedChunk = Chunks[Math.Clamp(index, 0, Chunks.Count - 1)];
    }

    private async Task LoadFullAsync()
    {
        ShowChunks = false;
        if (_fullLoaded || _file is null)
        {
            return;
        }

        IsLoading = true;
        try
        {
            var content = await _apiClient.GetCodebaseFileContentAsync(_file.Path, _file.ProjectRoot);
            if (content is null)
            {
                FullStatusMessage = "Could not read this file.";
            }
            else
            {
                FullStatusMessage = DescribeContentStatus(content);
                FullContent = content.Content ?? "";
            }

            _fullLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read {Path} from disk", _file.Path);
            FullStatusMessage = $"Load failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Human-readable explanation for a non-ok content status, mirroring the dashboard.</summary>
    private static string DescribeContentStatus(CodebaseFileContentDto content) => content.Status switch
    {
        "notFound" => "This file is no longer on disk. The index is out of date - rebuild to refresh it.",
        "tooLarge" => $"This file is {FormatBytes(content.Size)}, over the viewer's limit. The indexed chunks are still available.",
        "binary" => "This file is binary, so there is no text to show.",
        "unreadable" => "This file could not be read - it may be locked or access-denied.",
        _ => ""
    };

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }
}
