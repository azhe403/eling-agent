using Eling.Core.Database.SqlFiles;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One SQL file as it is on this screen: the stored version plus unsaved typing.</summary>
public sealed class SqlFileTab : ReactiveObject
{
    private string _nameText = "";
    private string _statusText = "saved";
    private SqlFile? _conflictFile;
    private bool _isActive;

    public SqlFileTab(SqlFile file)
    {
        Id = file.Id;
        Source = file.Source;
        Adopt(file);
    }

    public string Id { get; }

    public string Source { get; }

    public string Name
    {
        get => _nameText;
        set => this.RaiseAndSetIfChanged(ref _nameText, value);
    }

    public string Sql { get; set; } = "";

    public string? ConnectionId { get; set; }

    public string? Database { get; set; }

    public int Version { get; set; }

    /// <summary>Counts the local changes, to tell whether a save carried the last one.</summary>
    public int Revision { get; set; }

    public bool IsDirty { get; set; }

    public bool IsSaving { get; set; }

    /// <summary>The file is the one in the editor.</summary>
    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public string Status
    {
        get => _statusText;
        set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    /// <summary>The newer version someone else saved while this one had changes.</summary>
    public SqlFile? Conflict
    {
        get => _conflictFile;
        set
        {
            this.RaiseAndSetIfChanged(ref _conflictFile, value);
            this.RaisePropertyChanged(nameof(HasConflict));
        }
    }

    public bool HasConflict => Conflict is not null;

    public void Adopt(SqlFile file)
    {
        Name = file.Name;
        Sql = file.Sql;
        ConnectionId = file.ConnectionId;
        Database = file.Database;
        Version = file.Version;
        IsDirty = false;
        Conflict = null;
        Status = "saved";
    }
}
