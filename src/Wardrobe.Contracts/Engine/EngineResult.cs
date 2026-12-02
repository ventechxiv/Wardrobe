namespace Wardrobe.Contracts.Engine;

public enum EngineStatus
{
    Success,
    NothingChanged,
    Unsupported,
    EngineUnavailable,
    NotFound,
    InvalidArgument,
    Failed,
}

/// <summary>Outcome of an engine operation. Operations never throw for expected failures.</summary>
public readonly record struct EngineResult(EngineStatus Status, string? Message = null)
{
    public bool IsSuccess => Status is EngineStatus.Success or EngineStatus.NothingChanged;

    public static EngineResult Ok() => new(EngineStatus.Success);
    public static EngineResult Unchanged() => new(EngineStatus.NothingChanged);
    public static EngineResult Unsupported(string reason) => new(EngineStatus.Unsupported, reason);
    public static EngineResult Unavailable(string reason) => new(EngineStatus.EngineUnavailable, reason);
    public static EngineResult Fail(EngineStatus status, string message) => new(status, message);
}

public readonly record struct EngineResult<T>(EngineStatus Status, T? Value, string? Message = null)
{
    public bool IsSuccess => Status is EngineStatus.Success or EngineStatus.NothingChanged;

    public static EngineResult<T> Ok(T value) => new(EngineStatus.Success, value);
    public static EngineResult<T> Unsupported(string reason) => new(EngineStatus.Unsupported, default, reason);
    public static EngineResult<T> Unavailable(string reason) => new(EngineStatus.EngineUnavailable, default, reason);
    public static EngineResult<T> Fail(EngineStatus status, string message) => new(status, default, message);

    public EngineResult WithoutValue() => new(Status, Message);
}
