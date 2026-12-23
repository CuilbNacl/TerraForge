namespace Merch.Core;

public static class Code128
{
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    public static IReadOnlyList<int> Encode(string value)
    {
        var clean = string.Concat(value.Where(c => c is >= ' ' and <= '~'));
        if (clean.Length == 0)
            return [];

        int CountDigits(int index)
        {
            int end = index;
            while (end < clean.Length && char.IsAsciiDigit(clean[end]))
                end++;
            return end - index;
        }

        int lead = CountDigits(0);
        bool modeC = lead >= 4 || (lead == clean.Length && lead >= 2 && lead % 2 == 0);
        var codes = new List<int> { modeC ? 105 : 104 };
        int digitEnd = -1;
        for (int i = 0; i < clean.Length;)
        {
            if (i >= digitEnd)
                digitEnd = i + CountDigits(i);
            int digits = Math.Max(0, digitEnd - i);
            if (modeC && digits >= 2)
            {
                codes.Add((clean[i] - '0') * 10 + clean[i + 1] - '0');
                i += 2;
            }
            else if (modeC || digits >= 4)
            {
                codes.Add(modeC ? 100 : 99);
                modeC = !modeC;
            }
            else
            {
                codes.Add(clean[i++] - ' ');
            }
        }

        long checksum = codes[0];
        for (int i = 1; i < codes.Count; i++)
            checksum += (long)codes[i] * i;
        codes.Add((int)(checksum % 103));
        codes.Add(106);
        return codes.SelectMany(code => Patterns[code].Select(c => c - '0')).ToArray();
    }
}
