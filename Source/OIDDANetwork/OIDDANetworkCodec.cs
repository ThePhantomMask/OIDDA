using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Turns the state a server sends to a client into bytes and back. Implement it to replace the built-in
/// <see cref="OIDDAStandardCodec"/> with a format of your own, then install it with <see cref="OIDDANetworkCodec.Current"/>.
/// </summary>
/// <remarks>
/// Server and client must use the same codec: a message only says what its codec wrote, not which codec wrote it.
/// <see cref="TryDecode"/> receives untrusted bytes: it must check them and return false (or throw) for a message it cannot read;
/// the frame it fills is discarded when it does. It must also set <see cref="OIDDAStateFrame.Sequence"/> to the sequence number
/// given to <see cref="Encode"/>, which the client uses to drop messages that arrive late.
/// </remarks>
public interface IOIDDANetworkCodec
{
    /// <summary> A message with the given players (each with the id of its group), groups and sequence number. Never null. </summary>
    byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> groups, ushort sequence);

    /// <summary> Decodes a message into <paramref name="frame"/>, which arrives empty. False if the message is not valid. </summary>
    bool TryDecode(byte[] data, OIDDAStateFrame frame);
}

/// <summary>
/// The codec the network module uses for state messages, and the sequence-number rule shared by every codec.
/// </summary>
public static class OIDDANetworkCodec
{
    /// <summary> The longest message of any codec, in bytes. A longer one is not sent, and is not looked at when it arrives. </summary>
    public const int MaxPayloadBytes = 1024 * 1024;

    static IOIDDANetworkCodec _current = OIDDAStandardCodec.Instance;

    /// <summary>
    /// The codec used by the server to write state messages and by the client to read them. <see cref="OIDDAStandardCodec"/> by
    /// default; null restores it. Set it on both sides before the network starts (for example in a game plugin's Initialize)
    /// and do not change it while connected.
    /// </summary>
    public static IOIDDANetworkCodec Current
    {
        get => _current;
        set => _current = value ?? OIDDAStandardCodec.Instance;
    }

    /// <summary> Encodes with <see cref="Current"/>. Throws if the codec gives nothing, or more than <see cref="MaxPayloadBytes"/>. </summary>
    public static byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> groups, ushort sequence = 0)
    {
        var payload = _current.Encode(players, groups, sequence) ?? throw new InvalidOperationException($"{_current.GetType().Name}.Encode returned null.");
        return payload.Length <= MaxPayloadBytes ? payload : throw new InvalidOperationException($"{_current.GetType().Name}.Encode returned {payload.Length} bytes: {MaxPayloadBytes} at most.");
    }

    /// <summary>
    /// Decodes with <see cref="Current"/> into <paramref name="frame"/> (which is cleared first). Atomic, whatever the codec: on any
    /// failure, an exception of the codec included, false is returned and the frame is left empty, never partly filled. A message longer than <see cref="MaxPayloadBytes"/>, or whose states have
    /// a number that is not finite, is a failure for every codec.
    /// </summary>
    public static bool TryDecode(byte[] data, OIDDAStateFrame frame)
    {
        frame.Clear();
        if (data == null || data.Length > MaxPayloadBytes) return false;

        try
        {
            // The Standard codec cannot write a number that is not finite: one of the game might.
            if (_current.TryDecode(data, frame) && (_current == OIDDAStandardCodec.Instance || (AreFinite(frame.Players) && AreFinite(frame.Groups)))) return true;
        }
        catch (Exception)
        {
            // A message a codec cannot read is rejected like any other malformed message.
        }

        frame.Clear();
        return false;
    }

    static bool AreFinite(Dictionary<uint, OIDDAStateSnapshot> states)
    {
        foreach (var s in states.Values)
        {
            if (!float.IsFinite(s.Intensity) || !float.IsFinite(s.Stress) || !float.IsFinite(s.Fatigue) || !float.IsFinite(s.Score) || !float.IsFinite(s.DifficultyMultiplier) ||
                !float.IsFinite(s.Frustration) || !float.IsFinite(s.ChallengeGap)) return false;
            if (s.ShortfallRisks == null) continue;
            foreach (var risk in s.ShortfallRisks)
                if (!float.IsFinite(risk.Risk)) return false;
        }
        return true;
    }

    /// <summary>
    /// True if <paramref name="sequence"/> comes after <paramref name="last"/>. The numbers wrap around: anything up to half the range
    /// ahead counts as newer, an equal or older number does not.
    /// </summary>
    public static bool IsNewer(ushort sequence, ushort last)
    {
        int ahead = (ushort)(sequence - last);
        return ahead > 0 && ahead < 0x8000;
    }
}
