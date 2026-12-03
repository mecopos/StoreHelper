namespace StoreHelper.Labels;

/// <summary>
/// Barkod deseni üretir: EAN-13, EAN-8 (rakam ve doğru uzunluk) yoksa Code 128-B.
/// Sonuç, modül biriminde siyah çubukların (başlangıç, genişlik) listesidir.
/// </summary>
public static class Barcode
{
    public sealed record Pattern(List<(int start, int width)> Bars, int TotalModules, string Text, string Kind,
        List<int> GuardBars); // GuardBars: EAN'da uzun çizilen çubukların indeksleri

    public static Pattern? Encode(string code)
    {
        code = (code ?? "").Trim();
        if (code.Length == 0) return null;
        if (code.All(char.IsAsciiDigit))
        {
            if (code.Length == 13 && Check(code[..12]) == code[12] - '0') return Ean13(code);
            if (code.Length == 12) return Ean13(code + Check(code));
            if (code.Length == 8 && Check(code[..7]) == code[7] - '0') return Ean8(code);
        }
        return Code128(code);
    }

    /// <summary>EAN/UPC kontrol hanesi (sağdan 3,1,3,1… ağırlıkları).</summary>
    public static int Check(string digits)
    {
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i] - '0';
            sum += i % 2 == 0 ? d * 3 : d;
        }
        return (10 - sum % 10) % 10;
    }

    private static readonly string[] L = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
    private static readonly string[] G = ["0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111"];
    private static readonly string[] R = ["1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100"];
    private static readonly string[] Parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

    private static Pattern Ean13(string c)
    {
        var bits = new System.Text.StringBuilder("101");
        var par = Parity[c[0] - '0'];
        for (int i = 1; i <= 6; i++) bits.Append(par[i - 1] == 'L' ? L[c[i] - '0'] : G[c[i] - '0']);
        bits.Append("01010");
        for (int i = 7; i <= 12; i++) bits.Append(R[c[i] - '0']);
        bits.Append("101");
        return FromBits(bits.ToString(), c, "EAN-13", [0, 2, 46, 48, 92, 94]);
    }

    private static Pattern Ean8(string c)
    {
        var bits = new System.Text.StringBuilder("101");
        for (int i = 0; i < 4; i++) bits.Append(L[c[i] - '0']);
        bits.Append("01010");
        for (int i = 4; i < 8; i++) bits.Append(R[c[i] - '0']);
        bits.Append("101");
        return FromBits(bits.ToString(), c, "EAN-8", [0, 2, 32, 34, 64, 66]);
    }

    /// <summary>Bit dizisini çubuklara çevirir; guardModules, uzun çizilecek çubukların başladığı modüllerdir.</summary>
    private static Pattern FromBits(string bits, string text, string kind, int[] guardModules)
    {
        var bars = new List<(int, int)>();
        var guards = new List<int>();
        for (int i = 0; i < bits.Length;)
        {
            if (bits[i] == '1')
            {
                int s = i;
                while (i < bits.Length && bits[i] == '1') i++;
                if (guardModules.Contains(s)) guards.Add(bars.Count);
                bars.Add((s, i - s));
            }
            else i++;
        }
        return new Pattern(bars, bits.Length, text, kind, guards);
    }

    // Code 128 desenleri (çubuk/boşluk genişlikleri), 0..106
    private static readonly string[] C128 =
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

    private static Pattern Code128(string text)
    {
        // Yalnızca yazdırılabilir ASCII (Code B); Türkçe karakterler '?' olur
        var chars = text.Select(ch => ch is >= ' ' and <= '~' ? ch : '?').ToArray();
        var codes = new List<int> { 104 };
        codes.AddRange(chars.Select(ch => ch - 32));
        int sum = 104;
        for (int i = 1; i < codes.Count; i++) sum += codes[i] * i;
        codes.Add(sum % 103);
        codes.Add(106);

        var bars = new List<(int, int)>();
        int pos = 0;
        foreach (var w in codes.Select(c => C128[c]))
            for (int i = 0; i < w.Length; i++)
            {
                int width = w[i] - '0';
                if (i % 2 == 0) bars.Add((pos, width));
                pos += width;
            }
        return new Pattern(bars, pos, new string(chars), "Code 128", []);
    }
}
