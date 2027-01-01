namespace MC1.Core.Sstv;

// Mesh SSTV Recovery v3.2. Systematic 96-byte symbols and Cauchy repair rows
// over GF(256), with the same field polynomial as site/sstv/erasure.mjs.
internal static class SstvErasure
{
    private static readonly byte[] Exp = new byte[510], Log = new byte[256];

    static SstvErasure()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            Exp[i] = Exp[i + 255] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if (x >= 256) x ^= 0x11d;
        }
    }

    private static byte Inverse(int n) => Exp[255 - Log[n]];

    private static void Add(Span<byte> dest, ReadOnlySpan<byte> src, byte factor)
    {
        if (factor == 0) return;
        for (int j = 0; j < src.Length; j++)
            if (src[j] != 0) dest[j] ^= Exp[Log[src[j]] + Log[factor]];
    }

    internal static void Encode(ReadOnlySpan<byte> raw, int index, Span<byte> symbol)
    {
        int k = raw.Length / SstvWire.Symbol;
        if (index < k) raw.Slice(index * SstvWire.Symbol, SstvWire.Symbol).CopyTo(symbol);
        else for (int i = 0; i < k; i++)
            Add(symbol, raw.Slice(i * SstvWire.Symbol, SstvWire.Symbol), Inverse(index ^ i));
    }

    internal static byte[] Decode(IReadOnlyDictionary<int, byte[]> symbols)
    {
        int k = symbols.Count;
        var rows = new byte[k][];
        int n = 0;
        foreach (var (index, data) in symbols)
        {
            var row = rows[n++] = new byte[k + SstvWire.Symbol];
            if (index < k) row[index] = 1;
            else for (int i = 0; i < k; i++) row[i] = Inverse(index ^ i);
            data.CopyTo(row, k);
        }
        var raw = new byte[k * SstvWire.Symbol];
        for (int col = 0; col < k; col++)
        {
            int pivot = Array.FindIndex(rows, col, r => r[col] != 0);
            if (pivot < 0) throw new InvalidDataException("Invalid repair rows.");
            (rows[pivot], rows[col]) = (rows[col], rows[pivot]);
            var basis = rows[col];
            var scale = Inverse(basis[col]);
            for (int j = col; j < basis.Length; j++)
                if (basis[j] != 0) basis[j] = Exp[Log[basis[j]] + Log[scale]];
            for (int j = 0; j < k; j++)
                if (j != col) Add(rows[j], basis, rows[j][col]);
        }
        for (int i = 0; i < k; i++) Array.Copy(rows[i], k, raw, i * SstvWire.Symbol, SstvWire.Symbol);
        return raw;
    }
}
