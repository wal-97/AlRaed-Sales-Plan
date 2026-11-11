using Utility;

namespace Domain;

/// <summary>
/// Outcome of an expected business operation. The UI maps <see cref="Code"/> (and optional
/// <see cref="Detail"/>, e.g. a field key or the name of a conflicting record) to text in Lang.resx.
/// Permission failures are exceptions, not results.
/// </summary>
public record Result(ResultCode Code, string? Detail = null, string? Arg = null)
{
    public bool IsOk => Code == ResultCode.Ok;
    public static Result Ok() => new(ResultCode.Ok);
    /// <param name="detail">A Lang.resx key describing the failure.</param>
    /// <param name="arg">Optional value substituted into that text (e.g. the owning product's name).</param>
    public static Result Fail(ResultCode code, string? detail = null, string? arg = null) => new(code, detail, arg);
}

public record Result<T>(ResultCode Code, T? Value, string? Detail = null, string? Arg = null) : Result(Code, Detail, Arg)
{
    public static Result<T> Ok(T value) => new(ResultCode.Ok, value);
    public static new Result<T> Fail(ResultCode code, string? detail = null, string? arg = null) => new(code, default, detail, arg);
    public static Result<T> From(Result r) => new(r.Code, default, r.Detail, r.Arg);
}
