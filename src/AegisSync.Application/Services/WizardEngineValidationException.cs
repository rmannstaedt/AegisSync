namespace AegisSync.Application;

// Provides structured wizard input errors to the control surface.
public sealed class WizardEngineValidationException : InvalidOperationException
{
    public WizardEngineValidationException(string errorCode, string message, string? value = null)
        : base(message)
    {
        ErrorCode = errorCode;
        Value = value;
    }

    public string ErrorCode { get; }

    public string? Value { get; }
}
