using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Model.Tasks;

namespace Emby.Server.Implementations.Memories;

/// <summary>Collects dates and events, then lets the memories be chosen.</summary>
public class GatherMemoriesTask(IMemoryService memories, ITaskManager taskManager) : IScheduledTask
{
    /// <inheritdoc />
    public string Name => "Gather dates for memories";

    /// <inheritdoc />
    public string Key => "GatherMemories";

    /// <inheritdoc />
    public string Description => "Reads dates and events from Jellyfin's list of photos and home videos and from the folder names. Then prepares memories.";

    /// <inheritdoc />
    public string Category => "Memories";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        memories.Gather(progress, cancellationToken);
        taskManager.QueueScheduledTask<PrepareMemoriesTask>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        =>
        [
            new() { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks },
            // The dates are only in memory, and the computer may have been off at night
            new() { Type = TaskTriggerInfoType.StartupTrigger }
        ];
}
