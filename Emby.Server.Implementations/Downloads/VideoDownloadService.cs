using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Downloads;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Downloads;

/// <summary>
/// Converts videos to smaller MP4 files, one at a time, and keeps them for a day in the cache folder.
/// </summary>
public sealed class VideoDownloadService : IVideoDownloadService, IDisposable
{
    private const string Original = "original";
    private const string PartExtension = ".part";
    private const int AudioBitrate = 192000;
    private const int MaxJobsPerUser = 3;
    private const long ReservedBytes = 5L * 1024 * 1024 * 1024;

    /// <summary>Playing goes first, but it must not hold up a download for much longer than this.</summary>
    private static readonly TimeSpan _maxPause = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _keepFiles = TimeSpan.FromDays(1);

    /// <summary>Phones stop asking while their screen is off, so this is long.</summary>
    private static readonly TimeSpan _giveUpAfter = TimeSpan.FromMinutes(10);

    /// <summary>The side is the long one, so that upright videos are not made smaller than others.</summary>
    private static readonly Target[] _targets =
    [
        new("1080p60", 1920, 60, 10_000_000),
        new("1080p30", 1920, 30, 8_000_000),
        new("720p60", 1280, 60, 6_000_000),
        new("720p30", 1280, 30, 4_000_000)
    ];

    private readonly ILogger<VideoDownloadService> _logger;
    private readonly IServerConfigurationManager _config;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ITranscodeManager _transcodeManager;
    private readonly EncodingHelper _encodingHelper;
    private readonly string _folder;
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Timer _cleanUp;

    /// <summary>Initializes a new instance of the <see cref="VideoDownloadService"/> class.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="mediaEncoder">The media encoder.</param>
    /// <param name="mediaSourceManager">The media source manager.</param>
    /// <param name="transcodeManager">The transcode manager.</param>
    /// <param name="encodingHelper">The encoding helper.</param>
    public VideoDownloadService(
        ILogger<VideoDownloadService> logger,
        IServerConfigurationManager config,
        IMediaEncoder mediaEncoder,
        IMediaSourceManager mediaSourceManager,
        ITranscodeManager transcodeManager,
        EncodingHelper encodingHelper)
    {
        _logger = logger;
        _config = config;
        _mediaEncoder = mediaEncoder;
        _mediaSourceManager = mediaSourceManager;
        _transcodeManager = transcodeManager;
        _encodingHelper = encodingHelper;
        _folder = Path.Combine(config.CommonApplicationPaths.CachePath, "video-downloads");
        _cleanUp = new Timer(_ => CleanUp(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    /// <summary>Gets the sizes for a file. Nothing is offered that is not smaller in its picture or its frame rate.</summary>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="frameRate">The frame rate, if it is known.</param>
    /// <param name="size">The size of the file in bytes.</param>
    /// <param name="duration">The duration.</param>
    /// <returns>The sizes, the original first.</returns>
    public static IReadOnlyList<VideoDownloadOption> GetOptions(int width, int height, float? frameRate, long size, TimeSpan duration)
    {
        var options = new List<VideoDownloadOption> { new(Original, width, height, (int)Math.Round(frameRate ?? 0), size) };
        var side = Math.Max(width, height);
        if (side <= 0 || duration <= TimeSpan.Zero)
        {
            return options;
        }

        foreach (var target in _targets)
        {
            // Many cameras record slightly more or less than they say, such as 29.97 or 30.02
            var isFaster = frameRate > target.FrameRate + 1;
            var isLarger = side > target.Side * 1.02;
            if (target.FrameRate > 30 && !(frameRate > 31))
            {
                continue; // The same as the choice with 30 frames
            }

            var estimate = (long)(duration.TotalSeconds * target.Bitrate / 8);
            if ((!isFaster && !isLarger) || side < target.Side * 0.98 || estimate > size * 0.9)
            {
                continue;
            }

            var scale = Math.Min(1, (double)target.Side / side);
            options.Add(new VideoDownloadOption(
                target.Id,
                (int)Math.Round(width * scale / 2) * 2,
                (int)Math.Round(height * scale / 2) * 2,
                (int)Math.Round(Math.Min(frameRate ?? target.FrameRate, target.FrameRate)),
                estimate));
        }

        return options;
    }

    /// <inheritdoc />
    public IReadOnlyList<VideoDownloadOption> GetOptions(Video video)
    {
        ArgumentNullException.ThrowIfNull(video);
        var file = new FileInfo(video.Path);
        var size = file.Exists ? file.Length : video.Size ?? 0;
        var stream = video.VideoType == VideoType.VideoFile && video.IsFileProtocol && !video.IsStacked
            ? video.GetDefaultVideoStream()
            : null;
        return GetOptions(stream?.Width ?? video.Width, stream?.Height ?? video.Height, stream?.ReferenceFrameRate, size, stream is null ? TimeSpan.Zero : TimeSpan.FromTicks(video.RunTimeTicks ?? 0));
    }

    /// <inheritdoc />
    public VideoDownloadStatus? Start(Video video, string optionId, Guid userId)
    {
        var option = GetOptions(video).FirstOrDefault(i => i.Id == optionId && i.Id != Original)
            ?? throw new ArgumentException("There is no such size for this video", nameof(optionId));
        var path = GetPath(video, optionId);
        lock (_jobs)
        {
            if (GetFinished(path) is { } finished)
            {
                return finished;
            }

            if (_jobs.TryGetValue(path, out var job) && job.State is VideoDownloadState.Queued or VideoDownloadState.Converting)
            {
                job.Users.Add(userId);
                job.LastAsked = DateTime.UtcNow;
                return job.ToStatus();
            }

            if (_jobs.Values.Count(i => i.State is VideoDownloadState.Queued or VideoDownloadState.Converting && i.Users.Contains(userId)) >= MaxJobsPerUser)
            {
                return null;
            }

            Directory.CreateDirectory(_folder);
            job = new Job(path, CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token));
            job.Users.Add(userId);
            _jobs[path] = job;
            if (new DriveInfo(Path.GetFullPath(_folder)).AvailableFreeSpace < ReservedBytes + (option.Size * 2))
            {
                job.State = VideoDownloadState.NoSpace;
                return job.ToStatus();
            }

            _ = Task.Run(() => RunAsync(job, video, _targets.First(i => i.Id == optionId)));
            return job.ToStatus();
        }
    }

    /// <inheritdoc />
    public VideoDownloadStatus? GetStatus(Video video, string optionId)
    {
        var path = GetPath(video, optionId);
        lock (_jobs)
        {
            if (GetFinished(path) is { } finished)
            {
                return finished;
            }

            if (!_jobs.TryGetValue(path, out var job))
            {
                return null;
            }

            job.LastAsked = DateTime.UtcNow;
            return job.ToStatus();
        }
    }

    /// <inheritdoc />
    public void Cancel(Video video, string optionId, Guid userId)
    {
        lock (_jobs)
        {
            if (_jobs.TryGetValue(GetPath(video, optionId), out var job) && job.Users.Remove(userId) && job.Users.Count == 0)
            {
                _jobs.Remove(job.Path);
                job.Cancellation.Cancel();
            }
        }
    }

    /// <inheritdoc />
    public string? GetFile(Video video, string optionId)
    {
        var path = GetPath(video, optionId);
        return File.Exists(path) ? path : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cleanUp.Dispose();
        _shutdown.Cancel();
    }

    private static VideoDownloadStatus? GetFinished(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new VideoDownloadStatus(VideoDownloadState.Ready, 100, file.Length) : null;
    }

    /// <summary>The name changes with the file, so that a video that was replaced is converted again.</summary>
    private string GetPath(Video video, string optionId)
    {
        if (!_targets.Any(i => i.Id == optionId))
        {
            throw new ArgumentException("There is no such size", nameof(optionId));
        }

        var file = new FileInfo(video.Path);
        return Path.Combine(_folder, string.Create(
            CultureInfo.InvariantCulture,
            $"{video.Id:N}-{optionId}-{(file.Exists ? file.LastWriteTimeUtc.Ticks : 0):x}-{(file.Exists ? file.Length : 0):x}.mp4"));
    }

    private async Task RunAsync(Job job, Video video, Target target)
    {
        var part = job.Path + "." + Guid.NewGuid().ToString("N") + PartExtension;
        var hasTurn = false;
        try
        {
            await _oneAtATime.WaitAsync(job.Cancellation.Token).ConfigureAwait(false);
            hasTurn = true;
            job.State = VideoDownloadState.Converting;
            var arguments = GetArguments(video, target, part);
            _logger.LogInformation("Converting {Path} to {Size} for a download: {Arguments}", video.Path, target.Id, arguments);
            var timer = Stopwatch.StartNew();
            await ConvertAsync(job, arguments, TimeSpan.FromTicks(video.RunTimeTicks ?? 0)).ConfigureAwait(false);
            File.Move(part, job.Path, true);
            job.State = VideoDownloadState.Ready;
            _logger.LogInformation("Converted {Path} to {Size} in {Seconds:n1} s", video.Path, target.Id, timer.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Stopped converting {Path} for a download", video.Path);
            job.State = VideoDownloadState.Failed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not convert {Path} for a download", video.Path);
            job.State = VideoDownloadState.Failed;
        }
        finally
        {
            if (hasTurn)
            {
                _oneAtATime.Release();
            }

            TryDelete(part);
        }
    }

    private string GetArguments(Video video, Target target, string output)
    {
        var options = _config.GetEncodingOptions();
        var source = _mediaSourceManager.GetStaticMediaSources(video, false)[0];
        var request = new BaseEncodingJobOptions
        {
            Id = video.Id,
            Container = "mp4",
            VideoCodec = "h264",
            AudioCodec = "aac",
            MaxWidth = target.Side,
            MaxHeight = target.Side,
            MaxFramerate = target.FrameRate,
            VideoBitRate = target.Bitrate - AudioBitrate,
            AudioBitRate = AudioBitrate,
            MaxAudioChannels = 2,
            TranscodingMaxAudioChannels = 2,
            AllowVideoStreamCopy = false,
            SubtitleStreamIndex = -1,
            Context = EncodingContext.Static
        };
        var state = new EncodingJobInfo(TranscodingJobType.Progressive)
        {
            BaseRequest = request,
            IsVideoRequest = true,
            IsInputVideo = true,
            SupportedVideoCodecs = ["h264"],
            SupportedAudioCodecs = ["aac"],
            OutputContainer = "mp4",
            OutputFilePath = output
        };
        _encodingHelper.AttachMediaSourceInfo(state, options, source, "video.mp4");
        state.OutputVideoCodec = "h264";
        state.OutputVideoBitrate = _encodingHelper.GetVideoBitrateParamValue(request, state.VideoStream, "h264");
        state.OutputAudioCodec = "aac";
        state.OutputAudioChannels = _encodingHelper.GetNumAudioChannelsParam(state, state.AudioStream, "aac");
        state.OutputAudioBitrate = AudioBitrate;

        var encoder = _encodingHelper.GetVideoEncoder(state, options);
        return string.Join(' ', new[]
        {
            _encodingHelper.GetInputModifier(state, options, null),
            _encodingHelper.GetInputArgument(state, options, null),
            _encodingHelper.GetMapArgs(state),
            _encodingHelper.GetProgressiveVideoArguments(state, options, encoder, EncoderPreset.veryfast),
            "-threads " + EncodingHelper.GetNumberOfThreads(state, options, encoder).ToString(CultureInfo.InvariantCulture),
            _encodingHelper.GetProgressiveVideoAudioArguments(state, options),

            // Keeps the recording date and the place, and leaves the timecode tracks of cameras out
            "-map_metadata 0 -map_chapters -1 -write_tmcd 0 -f mp4 -movflags +faststart",
            "-progress pipe:1 -nostats -y \"" + output + "\""
        }.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()));
    }

    private async Task ConvertAsync(Job job, string arguments, TimeSpan duration)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _mediaEncoder.EncoderPath,
                Arguments = arguments,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ErrorDialog = false
            }
        };

        var errors = new Queue<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (errors)
            {
                errors.Enqueue(e.Data);
                if (errors.Count > 15)
                {
                    errors.Dequeue();
                }
            }
        };
        process.OutputDataReceived += (_, e) =>
        {
            const string Key = "out_time_us=";
            if (e.Data?.StartsWith(Key, StringComparison.Ordinal) == true
                && long.TryParse(e.Data.AsSpan(Key.Length), CultureInfo.InvariantCulture, out var time)
                && duration > TimeSpan.Zero)
            {
                job.Progress = Math.Clamp(time / 10 / duration.TotalMilliseconds, job.Progress, 99);
            }
        };

        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not lower the priority of the conversion");
        }

        try
        {
            var exited = process.WaitForExitAsync(job.Cancellation.Token);
            var paused = Stopwatch.StartNew();
            paused.Reset();
            while (await Task.WhenAny(exited, Task.Delay(500, job.Cancellation.Token)).ConfigureAwait(false) != exited)
            {
                job.Cancellation.Token.ThrowIfCancellationRequested();
                await PauseForPlaybackAsync(process, paused).ConfigureAwait(false);
            }

            await exited.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            string message;
            lock (errors)
            {
                message = string.Join(Environment.NewLine, errors);
            }

            throw new InvalidOperationException($"ffmpeg ended with {process.ExitCode}: {message}");
        }
    }

    private async Task PauseForPlaybackAsync(Process process, Stopwatch paused)
    {
        if (!_mediaEncoder.IsPkeyPauseSupported)
        {
            return;
        }

        var shouldPause = paused.Elapsed < _maxPause && _transcodeManager.HasRunningVideoJob;
        if (shouldPause == paused.IsRunning)
        {
            return;
        }

        try
        {
            await process.StandardInput.WriteAsync(shouldPause ? "p" : "u").ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
            return; // It has just ended
        }

        _logger.LogInformation("{Action} the conversion for a download", shouldPause ? "Pausing" : "Resuming");
        if (shouldPause)
        {
            paused.Start();
        }
        else
        {
            paused.Stop();
        }
    }

    private void CleanUp()
    {
        try
        {
            lock (_jobs)
            {
                var now = DateTime.UtcNow;
                foreach (var job in _jobs.Values.Where(i => now - i.LastAsked > _giveUpAfter).ToList())
                {
                    _jobs.Remove(job.Path);
                    job.Cancellation.Cancel();
                }

                if (!Directory.Exists(_folder))
                {
                    return;
                }

                foreach (var file in new DirectoryInfo(_folder).EnumerateFiles())
                {
                    // Unfinished files of a server that was stopped have no job
                    var isLeftOver = file.Extension == PartExtension && now - file.LastWriteTimeUtc > _giveUpAfter;
                    if (isLeftOver || now - file.LastWriteTimeUtc > _keepFiles)
                    {
                        TryDelete(file.FullName);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not clean up the converted videos");
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Someone still downloads it. The next clean-up tries again.
            _logger.LogDebug(ex, "Could not delete {Path}", path);
        }
    }

    private sealed record Target(string Id, int Side, int FrameRate, int Bitrate);

    private sealed class Job(string path, CancellationTokenSource cancellation)
    {
        public string Path { get; } = path;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        public HashSet<Guid> Users { get; } = [];

        public DateTime LastAsked { get; set; } = DateTime.UtcNow;

        public VideoDownloadState State { get; set; }

        public double Progress { get; set; }

        public VideoDownloadStatus ToStatus() => new(State, Math.Round(Progress, 1), 0);
    }
}
