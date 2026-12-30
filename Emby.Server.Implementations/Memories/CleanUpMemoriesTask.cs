using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Model.Tasks;

namespace Emby.Server.Implementations.Memories;

/// <summary>Removes old memories.</summary>
public class CleanUpMemoriesTask(IMemoryService memories) : IScheduledTask
{
    /// <inheritdoc />
    public string Name => "Clean up memories";

    /// <inheritdoc />
    public string Key => "CleanUpMemories";

    /// <inheritdoc />
    public string Description => "Removes memories older than 60 days and those of deleted users. Runs after memories were prepared.";

    /// <inheritdoc />
    public string Category => "Memories";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        memories.CleanUp(cancellationToken);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];
}
