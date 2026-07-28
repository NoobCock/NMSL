namespace NMSL.Server.Core;

/// <summary>Injectable time source so timers and deadlines are testable.</summary>
public interface IClock
{
    long UnixMs { get; }
}

public sealed class SystemClock : IClock
{
    public long UnixMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
