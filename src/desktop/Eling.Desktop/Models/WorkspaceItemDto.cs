using System;
using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One workspace row. Identity (root, name, repository) is fixed at
/// construction; the runtime telemetry below is refreshed in place by the
/// live metrics poll, so a refresh never rebuilds the list.
/// </summary>
public sealed class WorkspaceItemDto : ReactiveObject
{
    private bool _isExpanded;
    private bool _isRunning;
    private int _processCount;
    private int? _singlePid;
    private string? _transport;
    private int? _ownerPort;
    private DateTimeOffset _lastHeartbeat;
    private long? _totalMemoryBytes;
    private double? _totalCpuPercent;
    private IReadOnlyList<WorkspaceProcessItem> _processes;

    public string Root { get; }
    public string? RepositoryRoot { get; }
    public string Name { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            this.RaisePropertyChanged(nameof(IsRunning));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
            this.RaisePropertyChanged(nameof(StatusBadgeBg));
            this.RaisePropertyChanged(nameof(StatusBadgeFg));
            this.RaisePropertyChanged(nameof(DotColor));
            this.RaisePropertyChanged(nameof(HasMultipleProcesses));
        }
    }

    public int ProcessCount
    {
        get => _processCount;
        private set
        {
            if (_processCount == value) return;
            _processCount = value;
            this.RaisePropertyChanged(nameof(ProcessCount));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
            this.RaisePropertyChanged(nameof(HasMultipleProcesses));
        }
    }

    public int? SinglePid
    {
        get => _singlePid;
        private set
        {
            if (_singlePid == value) return;
            _singlePid = value;
            this.RaisePropertyChanged(nameof(SinglePid));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
        }
    }

    public string? Transport
    {
        get => _transport;
        private set
        {
            if (_transport == value) return;
            _transport = value;
            this.RaisePropertyChanged(nameof(Transport));
        }
    }

    public int? OwnerPort
    {
        get => _ownerPort;
        private set
        {
            if (_ownerPort == value) return;
            _ownerPort = value;
            this.RaisePropertyChanged(nameof(OwnerPort));
        }
    }

    public DateTimeOffset LastHeartbeat
    {
        get => _lastHeartbeat;
        private set
        {
            if (_lastHeartbeat == value) return;
            _lastHeartbeat = value;
            this.RaisePropertyChanged(nameof(LastHeartbeat));
            this.RaisePropertyChanged(nameof(LastActiveDisplay));
        }
    }

    public long? TotalMemoryBytes
    {
        get => _totalMemoryBytes;
        private set
        {
            if (_totalMemoryBytes == value) return;
            _totalMemoryBytes = value;
            this.RaisePropertyChanged(nameof(TotalMemoryBytes));
            this.RaisePropertyChanged(nameof(MemoryDisplay));
        }
    }

    public double? TotalCpuPercent
    {
        get => _totalCpuPercent;
        private set
        {
            if (_totalCpuPercent == value) return;
            _totalCpuPercent = value;
            this.RaisePropertyChanged(nameof(TotalCpuPercent));
            this.RaisePropertyChanged(nameof(CpuDisplay));
        }
    }

    public IReadOnlyList<WorkspaceProcessItem> Processes
    {
        get => _processes;
        private set
        {
            if (ReferenceEquals(_processes, value)) return;
            _processes = value;
            this.RaisePropertyChanged(nameof(Processes));
            this.RaisePropertyChanged(nameof(HasMultipleProcesses));
        }
    }

    public int Files { get; }
    public int Chunks { get; }
    public string? LastIndexedAt { get; }
    public string? DbFileName { get; }
    public string? DbPath { get; }
    public long DbSizeBytes { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => this.RaiseAndSetIfChanged(ref _isExpanded, value);
    }

    public bool HasMultipleProcesses => IsRunning && Processes.Count > 1;

    public WorkspaceItemDto(
        string root,
        string? repositoryRoot,
        string name,
        bool isRunning,
        int processCount,
        int? singlePid,
        string? transport,
        int? ownerPort,
        DateTimeOffset lastHeartbeat,
        long? totalMemoryBytes,
        double? totalCpuPercent,
        int files,
        int chunks,
        string? lastIndexedAt,
        string? dbFileName,
        string? dbPath,
        long dbSizeBytes,
        IReadOnlyList<WorkspaceProcessItem> processes)
    {
        Root = root;
        RepositoryRoot = repositoryRoot;
        Name = name;
        _isRunning = isRunning;
        _processCount = processCount;
        _singlePid = singlePid;
        _transport = transport;
        _ownerPort = ownerPort;
        _lastHeartbeat = lastHeartbeat;
        _totalMemoryBytes = totalMemoryBytes;
        _totalCpuPercent = totalCpuPercent;
        Files = files;
        Chunks = chunks;
        LastIndexedAt = lastIndexedAt;
        DbFileName = dbFileName;
        DbPath = dbPath;
        DbSizeBytes = dbSizeBytes;
        _processes = processes;
    }

    /// <summary>
    /// Copies the runtime telemetry of a freshly aggregated row for the same
    /// root. Identity, index info and the expanded state are left untouched.
    /// </summary>
    public void UpdateRuntime(WorkspaceItemDto fresh)
    {
        IsRunning = fresh.IsRunning;
        ProcessCount = fresh.ProcessCount;
        SinglePid = fresh.SinglePid;
        Transport = fresh.Transport;
        OwnerPort = fresh.OwnerPort;
        LastHeartbeat = fresh.LastHeartbeat;
        TotalMemoryBytes = fresh.TotalMemoryBytes;
        TotalCpuPercent = fresh.TotalCpuPercent;
        Processes = fresh.Processes;
    }

    public string StatusBadgeText => IsRunning
        ? (ProcessCount == 1 ? $"Running (PID: {SinglePid})" : $"Running · {ProcessCount} instances")
        : "Offline";

    public string StatusBadgeBg => IsRunning ? "#143a25" : "#262626";
    public string StatusBadgeFg => IsRunning ? "#4ade80" : "#9ca3af";
    public string DotColor => IsRunning ? "#22c55e" : "#6b7280";

    public string MemoryDisplay => TotalMemoryBytes.HasValue
        ? $"{TotalMemoryBytes.Value / 1024.0 / 1024.0:F1} MB"
        : "—";

    public string CpuDisplay => TotalCpuPercent.HasValue
        ? $"{TotalCpuPercent.Value:F1}%"
        : "—";

    public string DbSizeDisplay => DbSizeBytes > 0
        ? FormatBytes(DbSizeBytes)
        : "—";

    public string FilesDisplay => Files > 0 || Chunks > 0
        ? $"{Files:N0} files ({Chunks:N0} chunks)"
        : "0 files";

    public string LastActiveDisplay => LastHeartbeat != default
        ? LastHeartbeat.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "—";

    public string IndexedDisplay => !string.IsNullOrEmpty(LastIndexedAt) && DateTimeOffset.TryParse(LastIndexedAt, out var dt)
        ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "Never";

    public bool HasDbInfo => !string.IsNullOrEmpty(DbFileName) && (DbSizeBytes > 0 || !string.IsNullOrEmpty(LastIndexedAt));

    public string ChevronGlyph => IsExpanded ? "▴" : "▾";

    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        this.RaisePropertyChanged(nameof(ChevronGlyph));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MB";
        return $"{bytes / 1024.0 / 1024.0 / 1024.0:F1} GB";
    }
}
