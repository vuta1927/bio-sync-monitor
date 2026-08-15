namespace BioQueueMonitor.RabbitMq;

internal sealed class ManagementApiException : Exception
{
    public ManagementApiException(ManagementApiErrorKind kind, int statusCode, string message)
        : base($"management API error ({statusCode}): {message}")
    {
        Kind = kind;
        StatusCode = statusCode;
    }

    public ManagementApiErrorKind Kind { get; }
    public int StatusCode { get; }
}
