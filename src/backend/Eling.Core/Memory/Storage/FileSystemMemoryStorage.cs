using Eling.Core.Memory.Serialization;

namespace Eling.Core.Memory.Storage;

public class FileSystemMemoryStorage : IMemoryStorage
{
    private readonly string _memoriesDir;

    public FileSystemMemoryStorage(string rootPath = ".eling")
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        _memoriesDir = Path.GetFullPath(Path.Combine(rootPath, "memories"));
    }

    private string GetFilePath(MemoryId id)
    {
        var filename = $"{id.Value}.md";
        var fullPath = Path.GetFullPath(Path.Combine(_memoriesDir, filename));

        if (!fullPath.StartsWith(_memoriesDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid memory ID or directory traversal attempt.", nameof(id));
        }

        return fullPath;
    }

    public async Task SaveAsync(Memory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        Directory.CreateDirectory(_memoriesDir);

        var filePath = GetFilePath(memory.Id);
        await File.WriteAllTextAsync(filePath, MemoryMarkdown.Write(memory));
    }

    public async Task<Memory?> GetByIdAsync(MemoryId id)
    {
        var filePath = GetFilePath(id);

        if (!File.Exists(filePath))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(filePath);
        return MemoryMarkdown.Parse(text);
    }

    public Task<bool> DeleteAsync(MemoryId id)
    {
        var filePath = GetFilePath(id);

        if (!File.Exists(filePath))
        {
            return Task.FromResult(false);
        }

        File.Delete(filePath);
        return Task.FromResult(true);
    }

    public async Task<IReadOnlyCollection<Memory>> ListAllAsync()
    {
        if (!Directory.Exists(_memoriesDir))
        {
            return Array.Empty<Memory>();
        }

        var files = Directory.GetFiles(_memoriesDir, "*.md");
        var memories = new List<Memory>();

        foreach (var file in files)
        {
            var text = await File.ReadAllTextAsync(file);
            var memory = MemoryMarkdown.Parse(text);
            if (memory != null)
            {
                memories.Add(memory);
            }
        }

        return memories.AsReadOnly();
    }
}

