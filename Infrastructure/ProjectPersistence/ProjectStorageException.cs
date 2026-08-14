using System;

namespace AIPromptManager.Projects;

public sealed class ProjectStorageException : Exception
{
    public ProjectStorageException(
        ProjectErrorCode errorCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public ProjectErrorCode ErrorCode { get; }
}
