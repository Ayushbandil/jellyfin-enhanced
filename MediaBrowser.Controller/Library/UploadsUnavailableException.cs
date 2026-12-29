using System;
using System.IO;

namespace MediaBrowser.Controller.Library;

/// <summary>The uploads folder can't be read, so a scan must stop instead of treating the uploads as removed.</summary>
public class UploadsUnavailableException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="UploadsUnavailableException"/> class.</summary>
    /// <param name="inner">The cause.</param>
    public UploadsUnavailableException(Exception? inner = null)
        : base("The uploads folder is not available", inner)
    {
    }
}
