using System.Security.Cryptography;
using System.Text;

namespace Jibo.Cloud.Infrastructure.Audio;

public sealed class BeefyErOptions
{
    public bool Enabled { get; set; }
    public bool LowMemoryMode { get; set; } = true;
    public TimeSpan LocalModelIdleTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public string? SharedSecret { get; set; }
    public int SendQueueCapacity { get; set; } = 128;
    public int MaxConcurrentTurns { get; set; } = 1;
    public TimeSpan FinalTimeout { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan HeartbeatTimeout { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>Extra time past a turn's speech limit and final timeout before its worker slot is reclaimed.</summary>
    public TimeSpan StaleTurnGrace { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>This long with no reply for a turn AND no heartbeat pong means the worker is stuck, so the turn
    /// moves to local recognition. A healthy worker sends nothing while it hears no words, so silence alone is normal.</summary>
    public TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(4);
    /// <summary>After a stall, new turns use local recognition for this long instead of waiting on the worker.</summary>
    public TimeSpan StallCooldown { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Minimum similarity for a worker sentence match to replace the chat fall-through. Tuned on held-out failed
    /// requests for near-zero wrong actions (0.84: 0.13% of no-meaning requests grabbed, 0 wrong intents).</summary>
    public double NluMinScore { get; set; } = 0.84;
    public TimeSpan NluTimeout { get; set; } = TimeSpan.FromMilliseconds(300);

    public void Validate()
    {
        if (Enabled && (string.IsNullOrWhiteSpace(SharedSecret) || SharedSecret.Length < 32))
            throw new ArgumentException("BEefyER requires a separate shared secret of at least 32 characters.");
        if (SendQueueCapacity < 4 || MaxConcurrentTurns < 1 || FinalTimeout <= TimeSpan.Zero ||
            HeartbeatTimeout < TimeSpan.FromSeconds(2) || LocalModelIdleTimeout <= TimeSpan.Zero)
            throw new ArgumentException("Invalid BEefyER capacity or timeout settings.");
    }

    public bool Authenticate(string? authorization)
    {
        if (!Enabled || string.IsNullOrEmpty(SharedSecret) || authorization is null ||
            !authorization.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        // Hash both inputs so the comparison length cannot disclose the configured secret length.
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(SharedSecret)),
            SHA256.HashData(Encoding.UTF8.GetBytes(authorization[7..])));
    }
}
