namespace Stroma.Core.Updates;

public sealed class UpdateLimitException(DateTimeOffset retryAt) : HttpRequestException("Update request throttled.")
{
    public DateTimeOffset RetryAt { get; } = retryAt;
}
