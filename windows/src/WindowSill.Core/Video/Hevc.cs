namespace WindowSill.Core.Video;

/// <summary>
/// The stream's HEVC as a Windows decoder takes it. The Mac sends hvcC-style access units (each NAL
/// unit behind a big-endian length of `nalUnitHeaderLength` bytes) and the VPS, SPS and PPS
/// separately (kind 0). Media Foundation's HEVC decoder takes Annex B: start codes, with the
/// parameter sets in band before each keyframe.
/// </summary>
public static class Hevc
{
    static readonly byte[] StartCode = [0, 0, 0, 1];

    /// <summary>An access unit in Annex B; with <paramref name="parameterSets"/> in front (a keyframe).</summary>
    public static byte[]? ToAnnexB(ReadOnlySpan<byte> accessUnit, int lengthSize, IReadOnlyList<byte[]>? parameterSets = null)
    {
        if (lengthSize is < 1 or > 4) return null;
        var output = new MemoryStream(accessUnit.Length + 64);
        if (parameterSets is not null)
            foreach (var ps in parameterSets) { output.Write(StartCode); output.Write(ps); }
        int offset = 0;
        while (offset < accessUnit.Length)
        {
            if (offset + lengthSize > accessUnit.Length) return null;
            int len = 0;
            for (int i = 0; i < lengthSize; i++) len = (len << 8) | accessUnit[offset + i];
            offset += lengthSize;
            if (len < 0 || offset + len > accessUnit.Length) return null;
            output.Write(StartCode);
            output.Write(accessUnit.Slice(offset, len));
            offset += len;
        }
        return output.ToArray();
    }

    /// <summary>The NAL unit type of an HEVC NAL (bits 1–6 of its first byte): 32 VPS, 33 SPS, 34 PPS.</summary>
    public static int NalType(ReadOnlySpan<byte> nal) => nal.Length == 0 ? -1 : (nal[0] >> 1) & 0x3F;

    /// <summary>The picture's displayed size from an SPS (its conformance window applied); null if it does not parse.</summary>
    public static (int Width, int Height)? SpsSize(ReadOnlySpan<byte> sps)
    {
        if (NalType(sps) != 33 || sps.Length < 4) return null;
        try
        {
            var r = new BitReader(RemoveEmulationPrevention(sps[2..]));   // skip the 2-byte NAL header
            r.Skip(4);                               // sps_video_parameter_set_id
            int maxSubLayersMinus1 = r.Bits(3);
            r.Skip(1);                               // sps_temporal_id_nesting_flag
            ProfileTierLevel(r, maxSubLayersMinus1);
            r.Ue();                                  // sps_seq_parameter_set_id
            int chromaFormat = r.Ue();
            if (chromaFormat == 3) r.Skip(1);        // separate_colour_plane_flag
            int width = r.Ue(), height = r.Ue();
            if (r.Bits(1) == 1)                      // conformance_window_flag
            {
                int left = r.Ue(), right = r.Ue(), top = r.Ue(), bottom = r.Ue();
                int subW = chromaFormat is 1 or 2 ? 2 : 1, subH = chromaFormat == 1 ? 2 : 1;
                width -= subW * (left + right);
                height -= subH * (top + bottom);
            }
            return width > 0 && height > 0 && width <= 16384 && height <= 16384 ? (width, height) : null;
        }
        catch (IndexOutOfRangeException) { return null; }
    }

    static void ProfileTierLevel(BitReader r, int maxSubLayersMinus1)
    {
        r.Skip(2 + 1 + 5);        // general_profile_space, tier, profile_idc
        r.Skip(32);               // general_profile_compatibility_flags
        r.Skip(4 + 43 + 1);       // progressive, interlaced, non_packed, frame_only; 43 reserved bits; inbld/reserved
        r.Skip(8);                // general_level_idc
        var profilePresent = new bool[maxSubLayersMinus1];
        var levelPresent = new bool[maxSubLayersMinus1];
        for (int i = 0; i < maxSubLayersMinus1; i++) { profilePresent[i] = r.Bits(1) == 1; levelPresent[i] = r.Bits(1) == 1; }
        if (maxSubLayersMinus1 > 0) for (int i = maxSubLayersMinus1; i < 8; i++) r.Skip(2);
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            if (profilePresent[i]) r.Skip(88);
            if (levelPresent[i]) r.Skip(8);
        }
    }

    /// <summary>The RBSP: every 0x000003 loses its 0x03.</summary>
    public static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length);
        int zeros = 0;
        foreach (var b in data)
        {
            if (zeros >= 2 && b == 3) { zeros = 0; continue; }
            output.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return output.ToArray();
    }

    sealed class BitReader(byte[] data)
    {
        int bit;
        public int Bits(int n)
        {
            int v = 0;
            for (int i = 0; i < n; i++)
            {
                v = (v << 1) | ((data[bit >> 3] >> (7 - (bit & 7))) & 1);
                bit++;
            }
            return v;
        }
        public void Skip(int n)
        {
            bit += n;
            if (bit > data.Length * 8) throw new IndexOutOfRangeException();
        }
        public int Ue()
        {
            int zeros = 0;
            while (Bits(1) == 0) { if (++zeros > 31) throw new IndexOutOfRangeException(); }
            return (int)((1L << zeros) - 1 + Bits(zeros));
        }
    }
}
