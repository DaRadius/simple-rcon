namespace SimpleRcon;

/// <summary>A problem the person using the panel can act on. The message is shown to them as is.</summary>
public sealed class UserError(string message) : Exception(message);
