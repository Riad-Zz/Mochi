namespace SysMonitor.Core.Models;

public enum ProcessActionStatus
{
    Success,
    AccessDenied,
    NotFound,
    ProtectedProcess,
    Error
}

public sealed record ProcessActionResult(ProcessActionStatus Status, string Message)
{
    public bool IsSuccess => Status == ProcessActionStatus.Success;
}

