namespace Merch.Core;

public readonly record struct BarcodeRun(bool IsBar, int Modules);

public static class Code39
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%*";
    // Bit 8 describes the first bar. Set bits denote wide elements.
    private static readonly int[] Patterns =
    [
        0x034, 0x121, 0x061, 0x160, 0x031, 0x130, 0x070, 0x025, 0x124, 0x064,
        0x109, 0x049, 0x148, 0x019, 0x118, 0x058, 0x00d, 0x10c, 0x04c, 0x01c,
        0x103, 0x043, 0x142, 0x013, 0x112, 0x052, 0x007, 0x106, 0x046, 0x016,
        0x181, 0x0c1, 0x1c0, 0x091, 0x190, 0x0d0, 0x085, 0x184, 0x0c4, 0x0a8,
        0x0a2, 0x08a, 0x02a, 0x094
    ];

    public static IReadOnlyList<BarcodeRun> Encode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string payload = value.ToUpperInvariant();
        if (payload.Any(symbol => symbol == '*' || !Alphabet.Contains(symbol)))
            throw new ArgumentException("Code 39 payload contains an unsupported character.", nameof(value));
        var runs = new List<BarcodeRun> { new(false, 10) };
        foreach (var symbol in $"*{payload}*")
        {
            var index = Alphabet.IndexOf(symbol);
            for (int bit = 8; bit >= 0; bit--)
                runs.Add(new BarcodeRun(bit % 2 == 0, (Patterns[index] & (1 << bit)) != 0 ? 3 : 1));
            runs.Add(new BarcodeRun(false, 1));
        }
        runs[^1] = new BarcodeRun(false, 10);
        return runs.AsReadOnly();
    }

    public static IReadOnlyList<Code39Bar> Layout(string value, float module, float maximum,
        float ratio, bool startStop, float edgeStroke, bool fromBottom = false)
    {
        string payload = string.Concat(value.ToUpperInvariant().Where(c => c != '*' && Alphabet.Contains(c)));
        if (payload.Length == 0)
            return [];
        if (startStop)
            payload = $"*{payload}*";
        ratio = Math.Clamp(float.IsFinite(ratio) ? ratio : 3, 1.8f, 4.5f);
        float total = payload.Length * (6 + 3 * ratio) + payload.Length - 1;
        float unit = Math.Min(module, maximum / total);
        float stroke = Math.Clamp(edgeStroke, -0.55f, 0.55f) * unit;
        float pos = fromBottom ? -total * unit : 0;
        var bars = new List<Code39Bar>();
        foreach (char symbol in payload)
        {
            int pattern = Patterns[Alphabet.IndexOf(symbol)];
            for (int bit = 8; bit >= 0; bit--)
            {
                float extent = (pattern & (1 << bit)) != 0 ? unit * ratio : unit;
                if (bit % 2 == 0)
                {
                    float ink = Math.Max(unit * 0.25f, extent + stroke);
                    bars.Add(new Code39Bar(pos + (extent - ink) / 2, ink));
                }
                pos += extent;
            }
            pos += unit;
        }
        return bars;
    }
}

public readonly record struct Code39Bar(float Offset, float Extent);
