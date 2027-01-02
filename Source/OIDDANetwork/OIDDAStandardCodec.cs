using OIDDA.Data;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace OIDDA.Network;

/// <summary>
/// The built-in codec (the Standard format), used unless the game installs its own with <see cref="OIDDANetworkCodec.Current"/>.
/// It writes some players' snapshots, the group each player is in, and the state of every group. The snapshot numbers are 16-bit
/// values scaled to the range each one can have, and each snapshot also carries the frustration and the challenge gap of the
/// Player Experience Model, and the risks that a resource runs out (see <c>OIDDAConfig.UseForecast</c>).
/// Client and server must use the same codec.
/// Decoding checks everything, so a malformed message is rejected instead of corrupting the client's state. It allocates nothing that the length of the message
/// does not pay for, and a message longer than <see cref="MaxMessageBytes"/> is not looked at.
/// Every message is written straight into one array of exactly the right size.
/// </summary>
public sealed class OIDDAStandardCodec : IOIDDANetworkCodec
{
    /// <summary> The shared instance. The codec keeps no state, so one is enough. </summary>
    public static readonly OIDDAStandardCodec Instance = new();

    public const int MaxPlayersPerMessage = 256;
    public const int MaxGroupsPerMessage = 255;

    /// <summary> Resources whose risk is sent. The rest is left out, like a name longer than 255 bytes. </summary>
    public const int MaxRisksPerMessage = 255;

    // Header: flags (1, must be 0), player count (2), sequence number (2), group count (1), resource count (1).
    // Then the name of each resource: its length in bytes (1) and the UTF-8 text. The names are there once for the whole message.
    const int HeaderBytes = 1 + 2 + 2 + 1 + 1;
    const int MaxNameBytes = 255;

    // Snapshot: state (1), intensity, stress, fatigue, score, difficulty multiplier (5 x 16 bits), flags (1), player count (2),
    // frustration (16 bits), challenge gap (signed 16 bits). Then a byte for each resource of the message: its risk, or UnknownRisk.
    const int SnapshotBytes = 1 + 5 * 2 + 1 + 2 + 2 + 2;
    const int PlayerBytes = 4 + 4 + SnapshotBytes;
    const int GroupBytes = 4 + SnapshotBytes;

    /// <summary> The longest message there can be: every player, group and resource, with the longest names. </summary>
    public const int MaxMessageBytes = HeaderBytes + MaxRisksPerMessage * (1 + MaxNameBytes) + MaxPlayersPerMessage * (PlayerBytes + MaxRisksPerMessage) + MaxGroupsPerMessage * (GroupBytes + MaxRisksPerMessage);

    // Snapshot flags: should spawn encounter, flow state, HasExperience.
    const byte SpawnFlag = 1, FlowFlag = 2, ExperienceFlag = 4;
    const byte KnownFlags = SpawnFlag | FlowFlag | ExperienceFlag;

    // Ranges of the snapshot numbers (the same ones decoding clamps to).
    const float MaxPercent = 100f;
    const float MaxScore = 1f;
    const float MaxMultiplier = 10f;
    const float MaxGap = 100f;

    // A risk from 0 to 1 is 0..254.
    const byte UnknownRisk = 255;
    const float MaxRiskByte = 254f;

    // Throws on bytes that are not valid text.
    static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// A message with the given players (each with the id of its group) and groups. Either list can be empty; beyond
    /// <see cref="MaxPlayersPerMessage"/> players and <see cref="MaxGroupsPerMessage"/> groups the rest is left out.
    /// </summary>
    public byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> groups, ushort sequence)
    {
        int playerCount = Math.Min(players.Count, MaxPlayersPerMessage);
        int groupCount = Math.Min(groups.Count, MaxGroupsPerMessage);

        // Null when no risk is known: nothing is allocated for them.
        List<string> names = null;
        int nameBytes = 0;
        for (int i = 0; i < playerCount; i++) AddNames(players[i].State, ref names, ref nameBytes);
        for (int i = 0; i < groupCount; i++) AddNames(groups[i].Value, ref names, ref nameBytes);
        int riskCount = names?.Count ?? 0;

        var data = new byte[HeaderBytes + nameBytes + playerCount * (PlayerBytes + riskCount) + groupCount * (GroupBytes + riskCount)];

        data[0] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)playerCount);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), sequence);
        data[5] = (byte)groupCount;
        data[6] = (byte)riskCount;

        int offset = HeaderBytes;
        for (int i = 0; i < riskCount; i++)
        {
            int length = Encoding.UTF8.GetBytes(names[i], data.AsSpan(offset + 1));
            data[offset] = (byte)length;
            offset += 1 + length;
        }

        for (int i = 0; i < playerCount; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), players[i].Id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 4), players[i].GroupId);
            offset = WriteSnapshot(data, offset + 8, players[i].State, names);
        }

        for (int i = 0; i < groupCount; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), groups[i].Key);
            offset = WriteSnapshot(data, offset + 4, groups[i].Value, names);
        }
        return data;
    }

    /// <summary>
    /// Decodes a message into <paramref name="frame"/>, which arrives empty. False on null, short or too long data, wrong length, flags, state byte or resource names, and
    /// on a player or a group that is there twice. The frame is then left empty.
    /// </summary>
    public bool TryDecode(byte[] data, OIDDAStateFrame frame)
    {
        if (TryFill(data, frame)) return true;

        frame.Clear();
        return false;
    }

    static bool TryFill(byte[] data, OIDDAStateFrame frame)
    {
        if (data == null || data.Length < HeaderBytes || data.Length > MaxMessageBytes || data[0] != 0) return false;

        int playerCount = data[1] | (data[2] << 8);
        if (playerCount > MaxPlayersPerMessage) return false;

        int groupCount = data[5];
        int offset = HeaderBytes;
        if (!TryReadNames(data, data[6], ref offset, out var names)) return false;
        if (data.Length != offset + playerCount * (PlayerBytes + names.Length) + groupCount * (GroupBytes + names.Length)) return false;

        for (int i = 0; i < playerCount; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            uint groupId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            offset += 8;

            if (!TryReadSnapshot(data, names, ref offset, out var snapshot)) return false;
            if (!frame.Players.TryAdd(id, snapshot)) return false;
            frame.PlayerGroups[id] = groupId;
        }

        for (int i = 0; i < groupCount; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            offset += 4;

            if (!TryReadSnapshot(data, names, ref offset, out var snapshot)) return false;
            if (!frame.Groups.TryAdd(id, snapshot)) return false;
        }

        frame.Sequence = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(3));
        return true;
    }

    // Adds the resources of a snapshot that are not in the message yet.
    static void AddNames(in OIDDAStateSnapshot s, ref List<string> names, ref int bytes)
    {
        if (s.ShortfallRisks == null) return;

        foreach (var risk in s.ShortfallRisks)
        {
            if (string.IsNullOrEmpty(risk.VariableName) || (names != null && (names.Count >= MaxRisksPerMessage || names.Contains(risk.VariableName)))) continue;

            int length = Encoding.UTF8.GetByteCount(risk.VariableName);
            if (length > MaxNameBytes) continue;
            (names ??= new List<string>()).Add(risk.VariableName);
            bytes += 1 + length;
        }
    }

    // False if a name is empty, cut, not valid text or there twice.
    static bool TryReadNames(byte[] data, int count, ref int offset, out string[] names)
    {
        names = count == 0 ? Array.Empty<string>() : new string[count];
        for (int i = 0; i < count; i++)
        {
            if (offset >= data.Length) return false;
            int length = data[offset++];
            if (length == 0 || offset + length > data.Length) return false;

            string name;
            try { name = Utf8.GetString(data, offset, length); }
            catch (DecoderFallbackException) { return false; }

            if (Array.IndexOf(names, name, 0, i) >= 0) return false;
            names[i] = name;
            offset += length;
        }
        return true;
    }

    // Without HasExperience the frustration and the gap are written as 0.
    static int WriteSnapshot(byte[] data, int offset, in OIDDAStateSnapshot s, List<string> names)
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
        offset += SnapshotBytes;

        if (names != null)
            foreach (var name in names)
                data[offset++] = s.TryGetShortfallRisk(name, out var risk) && float.IsFinite(risk) ? (byte)MathF.Round(Math.Clamp(risk, 0f, 1f) * MaxRiskByte) : UnknownRisk;
        return offset;
    }

    static bool TryReadSnapshot(byte[] data, string[] names, ref int offset, out OIDDAStateSnapshot snapshot)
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
        snapshot.ShortfallRisks = ReadRisks(data, names, offset);
        offset += names.Length;
        return true;
    }

    // Only the known ones, as on the server. Null when there are none.
    static ResourceRisk[] ReadRisks(byte[] data, string[] names, int offset)
    {
        int count = 0;
        for (int i = 0; i < names.Length; i++) if (data[offset + i] != UnknownRisk) count++;
        if (count == 0) return null;

        var risks = new ResourceRisk[count];
        count = 0;
        for (int i = 0; i < names.Length; i++)
            if (data[offset + i] != UnknownRisk) risks[count++] = new ResourceRisk(names[i], data[offset + i] / MaxRiskByte);
        return risks;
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
