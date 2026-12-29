using System;
using System.IO;

namespace MediaBrowser.Controller.Drawing;

/// <summary>
/// Photos that browsers and the image library can't read. They are shown as a converted copy in the cache, and the original stays as it is.
/// </summary>
public static class PhotoPreview
{
    /// <summary>Gets the file extensions, without a dot.</summary>
    public static string[] Extensions { get; } = ["heic", "heif"];

    /// <summary>Whether a photo needs a converted copy.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True for HEIC photos.</returns>
    public static bool IsNeeded(string? path)
    {
        var extension = Path.GetExtension(path);
        return !string.IsNullOrEmpty(extension) && Array.Exists(Extensions, e => extension.AsSpan(1).Equals(e, StringComparison.OrdinalIgnoreCase));
    }
}
