namespace Macaron.Union;

internal abstract record Result<TValue, TError>
    where TValue : notnull
    where TError : notnull
{
    public sealed record Success(TValue Value) : Result<TValue, TError>;

    public sealed record Failure(TError Error) : Result<TValue, TError>;
}
