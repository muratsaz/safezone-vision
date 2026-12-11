namespace SafeZoneVision.Application.Common.Exceptions;

public sealed class BusinessValidationException : Exception
{
    public BusinessValidationException(string message)
        : base(message)
    {
        Errors = new Dictionary<string, string[]>();
    }

    public BusinessValidationException(string field, string errorMessage)
        : base(errorMessage)
    {
        Errors = new Dictionary<string, string[]>
        {
            [field] = new[] { errorMessage }
        };
    }

    public BusinessValidationException(IDictionary<string, string[]> errors, string message = "One or more validation errors occurred.")
        : base(message)
    {
        Errors = new Dictionary<string, string[]>(errors);
    }

    public IReadOnlyDictionary<string, string[]> Errors { get; }
}
