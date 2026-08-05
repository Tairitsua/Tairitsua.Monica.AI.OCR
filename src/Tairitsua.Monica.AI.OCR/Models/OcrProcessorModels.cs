namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Describes one OCR processor.</summary>
public sealed record OcrProcessorDescriptor
{
    /// <summary>Creates and validates a processor descriptor.</summary>
    public OcrProcessorDescriptor(
        string id,
        string displayName,
        OcrProcessorCapabilities capabilities,
        string? version = null)
    {
        Id = ValidateId(id, nameof(id));
        DisplayName = ValidateText(displayName, nameof(displayName));
        Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        Version = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
    }

    /// <summary>Gets the stable lowercase processor identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the human-friendly processor name.</summary>
    public string DisplayName { get; }

    /// <summary>Gets typed operation, progress, and cancellation capabilities.</summary>
    public OcrProcessorCapabilities Capabilities { get; }

    /// <summary>Gets the optional implementation or model version.</summary>
    public string? Version { get; }

    private static string ValidateId(string value, string parameterName)
    {
        var id = ValidateText(value, parameterName);
        if (id.Length > 128 || !string.Equals(id, id.ToLowerInvariant(), StringComparison.Ordinal) ||
            id.Split('.').Any(static segment =>
                segment.Length == 0 ||
                !char.IsAsciiLetterOrDigit(segment[0]) ||
                !char.IsAsciiLetterOrDigit(segment[^1]) ||
                segment.Any(static character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
        {
            throw new ArgumentException(
                "OCR processor IDs must be lowercase dot-separated ASCII segments containing letters, digits, or internal hyphens.",
                parameterName);
        }

        return id;
    }

    private static string ValidateText(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }
}

/// <summary>Reports one processor's readiness.</summary>
public sealed record OcrProcessorHealth
{
    /// <summary>Creates a validated processor health result.</summary>
    public OcrProcessorHealth(
        OcrProcessorDescriptor processor,
        bool isAvailable,
        string? message,
        TimeSpan latency)
    {
        if (latency < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(latency), latency, "Health-check latency cannot be negative.");
        }

        Processor = processor ?? throw new ArgumentNullException(nameof(processor));
        IsAvailable = isAvailable;
        Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        Latency = latency;
    }

    /// <summary>Gets the checked processor.</summary>
    public OcrProcessorDescriptor Processor { get; }

    /// <summary>Gets whether the processor accepted the health probe.</summary>
    public bool IsAvailable { get; }

    /// <summary>Gets optional presentation-safe status detail.</summary>
    public string? Message { get; }

    /// <summary>Gets probe duration.</summary>
    public TimeSpan Latency { get; }
}
