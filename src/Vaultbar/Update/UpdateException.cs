namespace Vaultbar.Update;

/// <summary>An update that could not go ahead, with a message the bar can show as it is.</summary>
internal sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
