namespace Portal.Application.Commercial.Rmfc;

public sealed class RmfcValidationException(string message, int statusCode = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
