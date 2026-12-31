using System;

namespace Jellyfin.Api.Files;

/// <summary>Files can't be changed. The message is shown to the user.</summary>
public class FileException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="FileException"/> class.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="code">The reason, for programs.</param>
    /// <param name="message">The reason, for people.</param>
    public FileException(int status, string code, string message)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    /// <summary>Gets the HTTP status.</summary>
    public int Status { get; }

    /// <summary>Gets the reason, for programs.</summary>
    public string Code { get; }
}
