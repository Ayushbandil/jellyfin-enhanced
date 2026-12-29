using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Api.Uploads;

/// <summary>Checks that an upload really is a photo or video.</summary>
public static class UploadFileChecker
{
    private const int HeaderLength = 512;
    private const string MaxPixels = "300000000";

    // The extension, the ffmpeg format that it must be read as, and whether it is a photo.
    // Forcing the format keeps ffmpeg from following playlists and other files that point elsewhere.
    private static readonly Dictionary<string, (string Format, bool IsPhoto)> _types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = ("jpeg_pipe", true),
        [".jpeg"] = ("jpeg_pipe", true),
        [".png"] = ("png_pipe", true),
        [".gif"] = ("gif", true),
        [".webp"] = ("webp_pipe", true),
        [".heic"] = ("mov", true),
        [".heif"] = ("mov", true),
        [".mp4"] = ("mov", false),
        [".m4v"] = ("mov", false),
        [".mov"] = ("mov", false),
        [".3gp"] = ("mov", false),
        [".mkv"] = ("matroska", false),
        [".webm"] = ("matroska", false),
        [".avi"] = ("avi", false),
        [".mts"] = ("mpegts", false)
    };

    private static readonly string[] _webPhotoFormats = ["jpeg_pipe", "png_pipe", "gif", "webp_pipe"];
    private static readonly string[] _heicBrands = ["heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1"];
    private static readonly string[] _movAtoms = ["ftyp", "moov", "mdat", "wide", "free", "skip", "pnot"];

    /// <summary>Gets the accepted file extensions.</summary>
    public static IReadOnlyCollection<string> Extensions => _types.Keys;

    /// <summary>Whether a file name has an accepted extension.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True if it does.</returns>
    public static bool IsAcceptedName(string name) => _types.ContainsKey(Path.GetExtension(name));

    /// <summary>Whether the start of a file matches its extension.</summary>
    /// <param name="extension">The extension.</param>
    /// <param name="header">The first bytes.</param>
    /// <returns>True if they match.</returns>
    public static bool HasMatchingHeader(string extension, ReadOnlySpan<byte> header)
        => GetFormat(extension, header) is not null;

    // Phones and apps often give photos the extension of another type, and browsers show those anyway.
    // Only HEIC needs its own extension, because that decides whether a preview is made.
    private static string? GetFormat(string extension, ReadOnlySpan<byte> header)
    {
        if (!_types.TryGetValue(extension, out var type) || header.Length < 12)
        {
            return null;
        }

        if (HasFormat(type.Format, type.IsPhoto, header))
        {
            return type.Format;
        }

        if (type.IsPhoto)
        {
            foreach (var format in _webPhotoFormats)
            {
                if (HasFormat(format, true, header))
                {
                    return format;
                }
            }
        }

        return null;
    }

    private static bool HasFormat(string format, bool isPhoto, ReadOnlySpan<byte> header)
    {
        var atom = System.Text.Encoding.Latin1.GetString(header.Slice(4, 4));
        switch (format)
        {
            case "jpeg_pipe":
                return header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
            case "png_pipe":
                return header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            case "gif":
                return header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8);
            case "webp_pipe":
                return header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8);
            case "avi":
                return header.StartsWith("RIFF"u8) && header[8..].StartsWith("AVI "u8);
            case "matroska":
                return header.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]);
            case "mpegts":
                return (header.Length > 188 && header[0] == 0x47 && header[188] == 0x47)
                    || (header.Length > 196 && header[4] == 0x47 && header[196] == 0x47);
            default:
                var brand = System.Text.Encoding.Latin1.GetString(header.Slice(8, 4));
                return isPhoto ? atom == "ftyp" && _heicBrands.Contains(brand) : _movAtoms.Contains(atom) && !(atom == "ftyp" && _heicBrands.Contains(brand));
        }
    }

    /// <summary>Checks a complete file.</summary>
    /// <param name="path">The file. Its own name does not matter.</param>
    /// <param name="extension">The extension that it will get.</param>
    /// <param name="ffmpegPath">The path of ffmpeg.</param>
    /// <param name="ffprobePath">The path of ffprobe.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if it is a readable photo or video of that type.</returns>
    public static async Task<bool> IsReadableAsync(string path, string extension, string ffmpegPath, string ffprobePath, CancellationToken cancellationToken)
    {
        string? format;
        var header = new byte[HeaderLength];
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using (file.ConfigureAwait(false))
        {
            var read = await file.ReadAtLeastAsync(header, header.Length, false, cancellationToken).ConfigureAwait(false);
            format = GetFormat(extension, header.AsSpan(0, read));
            if (format is null)
            {
                return false;
            }
        }

        string[] input = ["-v", "error", "-protocol_whitelist", "file", "-f", format, "-i", "file:" + path];
        var (probeCode, json) = await RunAsync(ffprobePath, [.. input, "-show_entries", "stream=codec_type,width,height:stream_disposition=attached_pic", "-of", "json"], cancellationToken).ConfigureAwait(false);
        if (probeCode != 0 || !HasPicture(json))
        {
            return false;
        }

        // Reading one picture finds files that are cut off or only look right at the start
        var (decodeCode, frames) = await RunAsync(ffmpegPath, ["-nostdin", "-max_pixels", MaxPixels, "-xerror", .. input, "-frames:v", "1", "-an", "-sn", "-dn", "-f", "framecrc", "-"], cancellationToken).ConfigureAwait(false);
        return decodeCode == 0 && frames.Split('\n').Any(l => l.Length > 0 && l[0] != '#');
    }

    private static bool HasPicture(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("streams", out var streams) && streams.EnumerateArray().Any(s =>
                s.TryGetProperty("codec_type", out var type) && type.GetString() == "video"
                && s.TryGetProperty("width", out var width) && width.GetInt32() > 0
                && s.TryGetProperty("height", out var height) && height.GetInt32() > 0
                && !(s.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty("attached_pic", out var cover) && cover.GetInt32() == 1));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string program, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(program, arguments) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true } };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Unable to start {0}", program), ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            cancellationToken.ThrowIfCancellationRequested();
            return (-1, string.Empty);
        }
    }
}
