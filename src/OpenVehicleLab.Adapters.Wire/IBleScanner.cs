namespace OpenVehicleLab.Adapters.Wire;

/// <summary>Searches the air for Bluetooth LE devices. Implementations never connect to one.</summary>
public interface IBleScanner
{
    /// <summary>Each device once. It always ends after <paramref name="duration"/>.</summary>
    /// <exception cref="IOException">This PC cannot search, for example because Bluetooth is off.</exception>
    Task<IReadOnlyList<BleSighting>> SearchAsync(TimeSpan duration, CancellationToken cancellationToken);
}
