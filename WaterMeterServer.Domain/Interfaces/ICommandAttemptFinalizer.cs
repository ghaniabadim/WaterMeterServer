namespace WaterMeterServer.Domain.Interfaces;

/// <summary>Persists the outcome of command attempts after transport write/flush.</summary>
public interface ICommandAttemptFinalizer
{
    /// <returns>The latest read-command attempt number when a read command was sent; otherwise null.</returns>
    Task<int?> FinalizeAsync(IReadOnlyCollection<long> attemptIds, bool sent, string? error);
}
