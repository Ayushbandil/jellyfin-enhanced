using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Files;

/// <summary>
/// Finishes file operations that a restart interrupted.
/// </summary>
public sealed class FileRecoveryHost : BackgroundService
{
    private readonly FileService _files;
    private readonly IServerApplicationHost _host;
    private readonly ILogger<FileRecoveryHost> _logger;

    /// <summary>Initializes a new instance of the <see cref="FileRecoveryHost"/> class.</summary>
    /// <param name="files">The file service.</param>
    /// <param name="host">The server.</param>
    /// <param name="logger">The logger.</param>
    public FileRecoveryHost(FileService files, IServerApplicationHost host, ILogger<FileRecoveryHost> logger)
    {
        _files = files;
        _host = host;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!_host.CoreStartupHasCompleted)
            {
                await Task.Delay(200, stoppingToken).ConfigureAwait(false);
            }

            await _files.RecoverAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The server stops
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to finish interrupted file operations");
        }
    }
}
