using OIDDA.Data;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Binary format of the state a server sends to a client (the Standard format, the only one): some players' snapshots, the group each
/// player is in, and the state of every group. The snapshot numbers are 16-bit values scaled to the range each one can have,
/// and each snapshot also carries the frustration and the challenge gap of the Player Experience Model.
/// Client and server must run builds with this format: a message of any other version (the earlier versions 2 and 3 included)
/// is rejected as a whole, so a client never misreads it. There is no fallback to an older format.
/// Decoding checks everything, so a malformed message is rejected instead of corrupting the client's state.
/// Every message is written straight into one array of exactly the right size.
/// Each message carries a sequence number, so a receiver can drop one that arrives after a newer one (needed on an unreliable channel).
/// </summary>
public static class OIDDANetworkCodec
{
    /// <summary> Version byte of the Standard format: the first byte of every message. </summary>
    public const byte Version = 4;

    public const int MaxPlayersPerMessage = 256;
    public const int MaxGroupsPerMessage = 255;

    // Header: version (1), flags (1, must be 0), player count (2), sequence number (2), group count (1).
    const int HeaderBytes = 1 + 1 + 2 + 2 + 1;

    // Snapshot: state (1), intensity, stress, fatigue, score, difficulty multiplier (5 x 16 bits), flags (1), player count (2),
    // frustration (16 bits), challenge gap (signed 16 bits).
    const int SnapshotBytes = 1 + 5 * 2 + 1 + 2 + 2 + 2;
    const int PlayerBytes = 4 + 4 + SnapshotBytes;
    const int GroupBytes = 4 + SnapshotBytes;

    // Snapshot flags: should spawn encounter, flow state, HasExperience.
    const byte SpawnFlag = 1, FlowFlag = 2, ExperienceFlag = 4;
    const byte KnownFlags = SpawnFlag | FlowFlag | ExperienceFlag;

    // Ranges of the snapshot numbers (the same ones decoding clamps to).
    const float MaxPercent = 100f;
    const float MaxScore = 1f;
    const float MaxMultiplier = 10f;
    const float MaxGap = 100f;

    /// <summary>
    /// True if <paramref name="sequence"/> comes after <paramref name="last"/>. The numbers wrap around: anything up to half the range
    /// ahead counts as newer, an equal or older number does not.
    /// </summary>
    public static bool IsNewer(ushort sequence, ushort last)
    {
        int ahead = (ushort)(sequence - last);
        return ahead > 0 && ahead < 0x8000;
    }

    /// <summary>
    /// A message with the given players (each with the id of its group) and groups. Either list can be empty; beyond
    /// <see cref="MaxPlayersPerMessage"/> players and <see cref="MaxGroupsPerMessage"/> groups the rest is left out.
    /// </summary>
    public static byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> groups, ushort sequence = 0)
    {
        int playerCount = Math.Min(players.Count, MaxPlayersPerMessage);
        int groupCount = Math.Min(groups.Count, MaxGroupsPerMessage);
        var data = new byte[HeaderBytes + playerCount * PlayerBytes + groupCount * GroupBytes];

        data[0] = Version;
        data[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)playerCount);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), sequence);
        data[6] = (byte)groupCount;

        int offset = HeaderBytes;
        for (int i = 0; i < playerCount; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), players[i].Id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 4), players[i].GroupId);
            offset = WriteSnapshot(data, offset + 8, players[i].State);
        }

        for (int i = 0; i < groupCount; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), groups[i].Key);
            offset = WriteSnapshot(data, offset + 4, groups[i].Value);
        }
        return data;
    }

    /// <summary>
    /// Decodes a message into <paramref name="frame"/> (which is cleared first). Atomic: on any failure (null or short data, another
    /// version, wrong length, flags or state byte) false is returned and the frame is left empty, never partly filled.
    /// </summary>
    public static bool TryDecode(byte[] data, OIDDAStateFrame frame)
    {
        frame.Clear();
        if (TryDecodeInto(data, frame)) return true;

        frame.Clear();
        return false;
    }

    static bool TryDecodeInto(byte[] data, OIDDAStateFrame frame)
    {
        if (data == null || data.Length < HeaderBytes || data[0] != Version || data[1] != 0) return false;

        int playerCount = data[2] | (data[3] << 8);
        if (playerCount > MaxPlayersPerMessage) return false;

        int groupCount = data[6];
        if (data.Length != HeaderBytes + playerCount * PlayerBytes + groupCount * GroupBytes) return false;

        int offset = HeaderBytes;
        for (int i = 0; i < playerCount; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            uint groupId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            offset += 8;

            if (!TryReadSnapshot(data, ref offset, out var snapshot)) return false;
            frame.Players[id] = snapshot;
            frame.PlayerGroups[id] = groupId;
        }

        for (int i = 0; i < groupCount; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            offset += 4;

            if (!TryReadSnapshot(data, ref offset, out var snapshot)) return false;
            frame.Groups[id] = snapshot;
        }

        frame.Sequence = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        return true;
    }

    // Without HasExperience the frustration and the gap are written as 0.
    static int WriteSnapshot(byte[] data, int offset, in OIDDAStateSnapshot s)
    {
        data[offset] = (byte)s.State;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 1), Quantize(s.Intensity, MaxPercent));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 3), Quantize(s.Stress, MaxPercent));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 5), Quantize(s.Fatigue, MaxPercent));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 7), Quantize(s.Score, MaxScore));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 9), Quantize(s.DifficultyMultiplier, MaxMultiplier));
        data[offset + 11] = (byte)((s.ShouldSpawnEncounter ? SpawnFlag : 0) | (s.IsInFlowState ? FlowFlag : 0) | (s.HasExperience ? ExperienceFlag : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 12), (ushort)Math.Clamp(s.PlayerCount, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 14), s.HasExperience ? Quantize(s.Frustration, MaxPercent) : (ushort)0);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 16), s.HasExperience ? QuantizeSigned(s.ChallengeGap, MaxGap) : (short)0);
        return offset + SnapshotBytes;
    }

    static bool TryReadSnapshot(byte[] data, ref int offset, out OIDDAStateSnapshot snapshot)
    {
        snapshot = default;

        byte state = data[offset];
        if (!Enum.IsDefined(typeof(DirectorState), (int)state)) return false;

        byte flags = data[offset + 11];
        if ((flags & ~KnownFlags) != 0) return false;

        // Without HasExperience both values must be 0, so a snapshot cannot carry numbers that mean nothing.
        bool experience = (flags & ExperienceFlag) != 0;
        ushort frustration = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 14));
        short gap = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 16));
        if (!experience && (frustration != 0 || gap != 0)) return false;

        snapshot = new OIDDAStateSnapshot
        {
            State = (DirectorState)state,
            Intensity = Dequantize(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 1)), MaxPercent),
            Stress = Dequantize(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 3)), MaxPercent),
            Fatigue = Dequantize(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 5)), MaxPercent),
            Score = Dequantize(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 7)), MaxScore),
            DifficultyMultiplier = Dequantize(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 9)), MaxMultiplier),
            ShouldSpawnEncounter = (flags & SpawnFlag) != 0,
            IsInFlowState = (flags & FlowFlag) != 0,
            PlayerCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 12)),
            HasExperience = experience,
            Frustration = Dequantize(frustration, MaxPercent),
            ChallengeGap = DequantizeSigned(gap, MaxGap)
        };

        offset += SnapshotBytes;
        return true;
    }

    // A number in 0..max as a 16-bit value: the step is max / 65535 (0.0015 for a percentage), so the error is at most half of it.
    // NaN and infinity become 0; anything outside the range is clamped to it.
    static ushort Quantize(float value, float max) => float.IsFinite(value) ? (ushort)MathF.Round(Math.Clamp(value, 0f, max) / max * ushort.MaxValue) : (ushort)0;

    static float Dequantize(ushort quantized, float max) => quantized * max / ushort.MaxValue;

    // A number in -max..max as a signed 16-bit value, symmetric around 0 (0 and both ends are exact): the step is max / 32767.
    // NaN and infinity become 0; anything outside the range is clamped to it. -32768 is read as -max.
    static short QuantizeSigned(float value, float max) => float.IsFinite(value) ? (short)MathF.Round(Math.Clamp(value, -max, max) / max * short.MaxValue) : (short)0;

    static float DequantizeSigned(short quantized, float max) => Math.Max(quantized, (short)-short.MaxValue) * max / short.MaxValue;
}
