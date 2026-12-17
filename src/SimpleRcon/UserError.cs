namespace SimpleRcon;

/// <summary>A problem the person using the panel can act on. The message is shown to them as is.</summary>
/// <param name="code">Lets a page offer a way forward for this problem, such as replacing a file.</param>
public sealed class UserError(string message, string? code = null) : Exception(message)
{
    public string? Code { get; } = code;
}
