using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Persistence;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Files;

/// <summary>
/// Remembers what was done with files, to undo it and to go on after a crash. An operation is written before its first file moves.
/// </summary>
public sealed class FileJournal
{
    private static readonly JsonSerializerOptions _options = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly string _folder;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private Dictionary<Guid, FileOperation>? _operations;

    /// <summary>Initializes a new instance of the <see cref="FileJournal"/> class.</summary>
    /// <param name="folder">Where to store it.</param>
    /// <param name="logger">The logger.</param>
    public FileJournal(string folder, ILogger logger)
    {
        _folder = folder;
        _logger = logger;
    }

    /// <summary>Gets everything that was done, the newest first.</summary>
    /// <returns>The operations.</returns>
    public IReadOnlyList<FileOperation> GetAll()
    {
        lock (_lock)
        {
            return Load().Values.OrderByDescending(o => o.Time).ToArray();
        }
    }

    /// <summary>Gets an operation.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The operation, or null.</returns>
    public FileOperation? Get(Guid id)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(id);
        }
    }

    /// <summary>Stores an operation.</summary>
    /// <param name="operation">The operation.</param>
    public void Save(FileOperation operation)
    {
        lock (_lock)
        {
            Load()[operation.Id] = operation;
            Write(GetPath(operation.Id), operation);
        }
    }

    /// <summary>Stores what users did with the files of an operation.</summary>
    /// <param name="id">The operation.</param>
    /// <param name="items">The files.</param>
    public void SaveItems(Guid id, IReadOnlyList<SavedItem> items) => Write(GetItemsPath(id), items);

    /// <summary>Gets what users did with the files of an operation.</summary>
    /// <param name="id">The operation.</param>
    /// <returns>The files.</returns>
    public IReadOnlyList<SavedItem> GetItems(Guid id)
        => File.Exists(GetItemsPath(id)) ? JsonSerializer.Deserialize<SavedItem[]>(File.ReadAllText(GetItemsPath(id)), _options) ?? [] : [];

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path + ".tmp", FileMode.Create))
        {
            JsonSerializer.Serialize(stream, value, _options);
            stream.Flush(true);
        }

        File.Move(path + ".tmp", path, true);
    }

    private string GetPath(Guid id) => Path.Combine(_folder, id.ToString("N") + ".json");

    private string GetItemsPath(Guid id) => Path.Combine(_folder, id.ToString("N") + ".items.json");

    private Dictionary<Guid, FileOperation> Load()
    {
        if (_operations is not null)
        {
            return _operations;
        }

        var operations = new Dictionary<Guid, FileOperation>();
        if (Directory.Exists(_folder))
        {
            foreach (var path in Directory.EnumerateFiles(_folder, "*.json").Where(p => !p.EndsWith(".items.json", StringComparison.Ordinal)))
            {
                try
                {
                    var operation = JsonSerializer.Deserialize<FileOperation>(File.ReadAllText(path), _options)!;
                    operations[operation.Id] = operation;
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    _logger.LogError(ex, "Unable to read {Path}", path);
                }
            }
        }

        return _operations = operations;
    }
}
