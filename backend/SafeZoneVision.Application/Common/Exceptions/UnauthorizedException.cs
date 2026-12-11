namespace SafeZoneVision.Application.Common.Exceptions;

public sealed class UnauthorizedException : Exception
{
    public UnauthorizedException(string message = "Authentication is required or credentials are invalid.")
        : base(message)
    {
    }
}
