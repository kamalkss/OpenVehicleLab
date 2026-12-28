namespace OpenVehicleLab.Mcp;

/// <summary>A question that cannot be answered. Its text is fixed wording, so it can be shown to the AI client.</summary>
public sealed class ToolInputException : Exception
{
    public ToolInputException()
    {
    }

    public ToolInputException(string message)
        : base(message)
    {
    }

    public ToolInputException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
