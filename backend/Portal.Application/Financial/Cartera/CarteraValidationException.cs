namespace Portal.Application.Financial.Cartera;

public sealed class CarteraValidationException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}
