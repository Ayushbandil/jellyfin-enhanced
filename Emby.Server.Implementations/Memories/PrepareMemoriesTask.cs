using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Model.Tasks;

namespace Emby.Server.Implementations.Memories;

/// <summary>Chooses the memories of the next days and makes their covers.</summary>
public class PrepareMemoriesTask(IMemoryService memories, ITaskManager taskManager) : IScheduledTask
{
    /// <inheritdoc />
    public string Name => "Prepare memories";

    /// <inheritdoc />
    public string Key => "PrepareMemories";

    /// <inheritdoc />
    public string Description => "Chooses the memories of the next 7 days for every user and makes their covers, one at a time and not while someone is watching. Runs after the dates were gathered.";

    /// <inheritdoc />
    public string Category => "Memories";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await memories.PrepareAsync(progress, cancellationToken).ConfigureAwait(false);
        taskManager.QueueScheduledTask<CleanUpMemoriesTask>();
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];
}
