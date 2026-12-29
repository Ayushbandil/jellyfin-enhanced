using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Drawing;

/// <summary>
/// Converts HEIC photos to JPG with ffmpeg, and keeps the camera details and the color profile, which ffmpeg drops.
/// </summary>
public static class HeicConverter
{
    private const int MaxSegment = 65533;

    /// <summary>Converts a photo.</summary>
    /// <param name="ffmpegPath">The path of ffmpeg.</param>
    /// <param name="source">The HEIC file.</param>
    /// <param name="target">The JPG file to write.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public static async Task ConvertAsync(string ffmpegPath, string source, string target)
    {
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Phones and apps also export other photos with the name of a HEIC file. Those can be shown as they are.
            if (await IsOtherPhotoAsync(source).ConfigureAwait(false))
            {
                File.Copy(source, temp);
                File.Move(temp, target, true);
                return;
            }

            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(ffmpegPath)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                ArgumentList =
                {
                    "-v", "error", "-nostdin", "-y", "-protocol_whitelist", "file", "-f", "mov", "-i", "file:" + source,
                    "-frames:v", "1", "-pix_fmt", "yuvj420p", "-q:v", "2", "-f", "mjpeg", "file:" + temp
                }
            };
            process.Start();
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                throw new InvalidDataException("Converting the photo took too long");
            }

            var error = await errors.ConfigureAwait(false);
            var jpg = File.Exists(temp) ? await File.ReadAllBytesAsync(temp).ConfigureAwait(false) : [];
            if (process.ExitCode != 0 || jpg.Length < 4 || jpg[0] != 0xFF || jpg[1] != 0xD8)
            {
                throw new InvalidDataException("Unable to convert the photo: " + error);
            }

            var original = await File.ReadAllBytesAsync(source).ConfigureAwait(false);
            var output = new FileStream(temp, FileMode.Create, FileAccess.Write);
            await using (output.ConfigureAwait(false))
            {
                WriteHeader(output, original);
                await output.WriteAsync(jpg.AsMemory(2)).ConfigureAwait(false);
            }

            File.Move(temp, target, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Whether a file is a JPG, PNG, GIF or WebP photo, whatever its name says.</summary>
    /// <param name="header">The first 12 bytes.</param>
    /// <returns>True if it is one of them.</returns>
    public static bool IsOtherPhoto(ReadOnlySpan<byte> header)
        => header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
            || header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
            || header.StartsWith("GIF8"u8)
            || (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8));

    /// <summary>Gets the camera details, marked as already turned the right way up.</summary>
    /// <param name="heic">The content of the HEIC file.</param>
    /// <returns>The TIFF data, or nothing.</returns>
    public static byte[] GetExif(ReadOnlySpan<byte> heic)
    {
        var start = 0;
        while (true)
        {
            var found = heic[start..].IndexOf("Exif\0\0"u8);
            if (found < 0)
            {
                return [];
            }

            start += found + 6;
            var isLittle = heic[start..].StartsWith("II*\0"u8);
            if (!isLittle && !heic[start..].StartsWith("MM\0*"u8))
            {
                continue;
            }

            // The item has no length here. Everything after the end is ignored by readers, so take what fits.
            var tiff = heic.Slice(start, Math.Min(MaxSegment - 6, heic.Length - start)).ToArray();
            if (tiff.Length < 10)
            {
                return [];
            }

            ushort Read16(int at) => isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(at));
            var directory = isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(4));
            if (directory > tiff.Length - 2)
            {
                return [];
            }

            var count = Read16((int)directory);
            for (var i = 0; i < count; i++)
            {
                var entry = (int)directory + 2 + (i * 12);
                if (entry + 12 > tiff.Length)
                {
                    return [];
                }

                // ffmpeg has applied the rotation
                if (Read16(entry) == 0x0112)
                {
                    tiff[entry + 8] = (byte)(isLittle ? 1 : 0);
                    tiff[entry + 9] = (byte)(isLittle ? 0 : 1);
                }
            }

            return tiff;
        }
    }

    /// <summary>Gets the color profile.</summary>
    /// <param name="heic">The content of the HEIC file.</param>
    /// <returns>The ICC data, or nothing.</returns>
    public static byte[] GetColorProfile(ReadOnlySpan<byte> heic)
    {
        var box = heic.IndexOf("colrprof"u8);
        if (box < 4)
        {
            return [];
        }

        var size = BinaryPrimitives.ReadUInt32BigEndian(heic[(box - 4)..]);
        return size < 12 + 128 || size > MaxSegment || box - 4 + size > heic.Length ? [] : heic.Slice(box + 8, (int)size - 12).ToArray();
    }

    private static async Task<bool> IsOtherPhotoAsync(string path)
    {
        var header = new byte[12];
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await using (file.ConfigureAwait(false))
        {
            var read = await file.ReadAtLeastAsync(header, header.Length, false).ConfigureAwait(false);
            return IsOtherPhoto(header.AsSpan(0, read));
        }
    }

    private static void WriteHeader(Stream output, byte[] original)
    {
        output.Write([0xFF, 0xD8]);
        WriteSegment(output, 0xE1, "Exif\0\0"u8, GetExif(original));
        WriteSegment(output, 0xE2, "ICC_PROFILE\0\u0001\u0001"u8, GetColorProfile(original));
    }

    private static void WriteSegment(Stream output, byte marker, ReadOnlySpan<byte> prefix, byte[] data)
    {
        if (data.Length == 0 || prefix.Length + data.Length > MaxSegment)
        {
            return;
        }

        var length = 2 + prefix.Length + data.Length;
        output.Write([0xFF, marker, (byte)(length >> 8), (byte)length]);
        output.Write(prefix);
        output.Write(data);
    }
}
