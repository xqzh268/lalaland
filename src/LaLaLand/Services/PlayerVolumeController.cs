using LaLaLand.Models;

namespace LaLaLand.Services;

/// <summary>One audio session of a player, as seen by the volume logic (no COM here).</summary>
public interface IPlayerSession
{
    /// <summary>Session instance identifier: a restarted player or another output device gives a new one.</summary>
    string Id { get; }
    bool IsActive { get; }
    /// <summary>No streams left; such a session counts as new again once it comes back.</summary>
    bool IsExpired { get; }
    float Level { get; set; }
}

public enum SessionVolumeAction
{
    /// <summary>Leave the session alone.</summary>
    Keep,
    /// <summary>Write the remembered level to a session seen for the first time.</summary>
    Restore,
    /// <summary>Silence a new session of a player the user muted here.</summary>
    Mute,
    /// <summary>The level was changed outside this app: remember it.</summary>
    Adopt,
}

public readonly record struct VolumeState(float Level, bool Muted);

/// <summary>
/// Decides, per player, when to restore the remembered level, when to take over a change made elsewhere and when to
/// leave the sessions alone. The level is remembered per <see cref="PlayerKey"/>; which sessions were already seen is
/// tracked per source app. Not thread safe: <see cref="VolumeService"/> calls it under its lock.
/// </summary>
public sealed class PlayerVolumeController
{
    private const float Silence = 0.0005f;
    private const float Tolerance = 0.005f; // the mixer moves in steps of 0.01

    private sealed class Player
    {
        public readonly Dictionary<string, float> Seen = new(StringComparer.Ordinal);
        /// <summary>The user set this player to 0 here (mute button, slider or step).</summary>
        public bool Silenced;
        /// <summary>Level to return to after the mute button.</summary>
        public float? Unmute;
    }

    private readonly Dictionary<string, Player> _players = new(StringComparer.OrdinalIgnoreCase);
    private IDictionary<string, double> _memory = null!;
    private bool _memoryChanged;

    public static SessionVolumeAction Decide(float? lastSeen, float level, float? remembered, bool silenced)
    {
        if (lastSeen is { } previous)
            return level > Silence && Differs(level, previous) ? SessionVolumeAction.Adopt : SessionVolumeAction.Keep;
        // A session that starts silent stays silent: restoring must never unmute.
        if (level <= Silence)
            return SessionVolumeAction.Keep;
        if (silenced)
            return SessionVolumeAction.Mute;
        return remembered is { } wanted && Differs(level, wanted) ? SessionVolumeAction.Restore : SessionVolumeAction.Keep;
    }

    /// <summary>Whether the last operation changed a remembered level (and settings need saving).</summary>
    public bool TakeMemoryChanged()
    {
        bool changed = _memoryChanged;
        _memoryChanged = false;
        return changed;
    }

    public VolumeState? Get(string appId, IReadOnlyList<IPlayerSession> sessions, IDictionary<string, double> memory) =>
        Sync(appId, sessions, memory) is { } s ? State(s.Player, s.Level) : null;

    public VolumeState? Set(string appId, IReadOnlyList<IPlayerSession> sessions, IDictionary<string, double> memory, float level)
    {
        if (Sync(appId, sessions, memory) is not { } s)
            return null;
        return State(s.Player, Apply(appId, s.Player, sessions, level));
    }

    public VolumeState? Step(string appId, IReadOnlyList<IPlayerSession> sessions, IDictionary<string, double> memory, float delta)
    {
        if (Sync(appId, sessions, memory) is not { } s)
            return null;
        var current = State(s.Player, s.Level);
        float from = current.Muted ? 0 : current.Level;
        return State(s.Player, Apply(appId, s.Player, sessions, from + delta));
    }

    public VolumeState? ToggleMute(string appId, IReadOnlyList<IPlayerSession> sessions, IDictionary<string, double> memory)
    {
        if (Sync(appId, sessions, memory) is not { } s)
            return null;
        var (player, level) = s;
        if (level <= Silence)
            return State(player, Apply(appId, player, sessions, player.Unmute ?? Remembered(appId) ?? 1f));

        player.Unmute = level;
        player.Silenced = true;
        foreach (var session in sessions)
            Write(player, session, 0);
        return State(player, 0);
    }

    /// <summary>Brings the sessions and the memory in line; returns the level that represents the player.</summary>
    private (Player Player, float Level)? Sync(string appId, IReadOnlyList<IPlayerSession> sessions, IDictionary<string, double> memory)
    {
        _memory = memory;
        if (!_players.TryGetValue(appId, out var player))
            _players[appId] = player = new Player();

        var live = sessions.Where(s => !s.IsExpired).ToList();
        var ids = live.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in player.Seen.Keys.Where(id => !ids.Contains(id)).ToList())
            player.Seen.Remove(gone);

        if (sessions.Count == 0)
        {
            // The player is closed: whatever starts next is a fresh instance.
            player.Silenced = false;
            player.Unmute = null;
            return null;
        }

        // Changes to known sessions first, so that a new session in the same read gets the adopted level.
        float? adopted = null;
        foreach (var session in live.OrderByDescending(s => s.IsActive))
        {
            if (!player.Seen.TryGetValue(session.Id, out float previous))
                continue;
            float level = session.Level;
            if (Decide(previous, level, null, player.Silenced) == SessionVolumeAction.Adopt)
            {
                adopted ??= level;
                player.Silenced = false;
                player.Unmute = null;
            }
            player.Seen[session.Id] = level;
        }
        if (adopted is { } changed)
            Remember(appId, changed);

        float? wanted = Remembered(appId);
        foreach (var session in live.Where(s => !player.Seen.ContainsKey(s.Id)))
        {
            float level = session.Level;
            switch (Decide(null, level, wanted, player.Silenced))
            {
                case SessionVolumeAction.Restore:
                    Write(player, session, wanted!.Value);
                    break;
                case SessionVolumeAction.Mute:
                    Write(player, session, 0);
                    break;
                default:
                    player.Seen[session.Id] = level;
                    break;
            }
        }

        float representative = adopted ?? Representative(sessions, wanted);
        // A player without a memory is only read: what it plays at now is what we remember.
        if (wanted is null && !player.Silenced)
            Remember(appId, representative);
        return (player, representative);
    }

    /// <summary>Audible sessions count first; among them the one at the remembered level.</summary>
    private static float Representative(IReadOnlyList<IPlayerSession> sessions, float? wanted)
    {
        var tier = sessions.Where(s => s.IsActive).ToList();
        if (tier.Count == 0)
            tier = sessions.Where(s => !s.IsExpired).ToList();
        if (tier.Count == 0)
            tier = sessions.ToList();
        var levels = tier.Select(s => s.Level).ToList();
        foreach (var level in levels)
        {
            if (wanted is { } w && !Differs(level, w))
                return level;
        }
        return levels[0];
    }

    /// <summary>A level chosen by the user: drive every session and remember it (but never silence).</summary>
    private float Apply(string appId, Player player, IReadOnlyList<IPlayerSession> sessions, float level)
    {
        level = Math.Clamp(level, 0f, 1f);
        player.Unmute = null;
        player.Silenced = level <= Silence;
        foreach (var session in sessions)
            Write(player, session, level);
        Remember(appId, level);
        return level;
    }

    private static void Write(Player player, IPlayerSession session, float level)
    {
        session.Level = level;
        if (!session.IsExpired)
            player.Seen[session.Id] = session.Level; // read back, so our own write never looks like an outside change
    }

    private static VolumeState State(Player player, float level) =>
        level <= Silence && player.Unmute is { } unmute ? new(unmute, true) : new(level, false);

    private float? Remembered(string appId) =>
        PlayerKey.From(appId) is { } key && _memory.TryGetValue(key, out double value) ? (float)value : null;

    private void Remember(string appId, float level)
    {
        if (level <= Silence || PlayerKey.From(appId) is not { } key)
            return;
        double value = Math.Round(Math.Min(level, 1f), 3);
        if (_memory.TryGetValue(key, out double old) && Math.Abs(old - value) < Silence)
            return;
        _memory[key] = value;
        _memoryChanged = true;
    }

    private static bool Differs(float a, float b) => Math.Abs(a - b) > Tolerance;
}
