namespace MediaBrowser.Controller.Memories;

/// <summary>Help with a question. Each kind works once in a round and costs points.</summary>
public enum MemoryHelpKind
{
    /// <summary>Takes a wrong option away.</summary>
    Drop,

    /// <summary>Shows another photo of the event.</summary>
    Peek
}
