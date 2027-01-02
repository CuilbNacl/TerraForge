using System.Globalization;

namespace Merch.Core;

internal static class ParameterInput
{
    // A small bounded grammar for numeric fields. No scripting, functions or variable names.
    public static bool TryEvaluate(string? text, out double result)
    {
        result = 0;
        if (text is null || text.Length is 0 or > 96) return false;
        string input = text.Trim().Replace('−', '-').Replace('×', '*').Replace('÷', '/');
        foreach (string suffix in new[] { "%", "°", "px", "mm" })
            if (input.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            { input = input[..^suffix.Length].TrimEnd(); break; }
        if (CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ",") input = input.Replace(',', '.');
        int pos = 0;
        bool Take(char c)
        {
            while (pos < input.Length && char.IsWhiteSpace(input[pos])) pos++;
            if (pos == input.Length || input[pos] != c) return false;
            pos++;
            return true;
        }
        double Factor()
        {
            double sign = Take('-') ? -1 : 1;
            if (sign == 1) Take('+');
            if (Take('('))
            {
                double v = Sum();
                return Take(')') ? sign * v : double.NaN;
            }
            int start = pos;
            while (pos < input.Length && (char.IsAsciiDigit(input[pos]) || input[pos] == '.')) pos++;
            if (pos < input.Length && input[pos] is 'e' or 'E')
            {
                pos++;
                if (pos < input.Length && input[pos] is '-' or '+') pos++;
                while (pos < input.Length && char.IsAsciiDigit(input[pos])) pos++;
            }
            return double.TryParse(input.AsSpan(start, pos - start), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? sign * n : double.NaN;
        }
        double Product()
        {
            double value = Factor();
            while (true)
            {
                if (Take('*')) value *= Factor();
                else if (Take('/')) value /= Factor();
                else return value;
                if (!double.IsFinite(value)) return double.NaN;
            }
        }
        double Sum()
        {
            double value = Product();
            while (true)
            {
                if (Take('+')) value += Product();
                else if (Take('-')) value -= Product();
                else return value;
                if (!double.IsFinite(value)) return double.NaN;
            }
        }
        var number = Sum();
        if (pos != input.Length || !double.IsFinite(number)) return false;
        result = number;
        return true;
    }

    public static double Step(double unit, bool shift, bool alt, bool whole) =>
        whole && alt ? 1 : unit * (alt ? .1 : shift ? 10 : 1);

    public static string? Sample(RgbaBuffer image, double u, double v)
    {
        if (!(u >= 0 && u < 1 && v >= 0 && v < 1) || image.Width <= 0 || image.Height <= 0) return null;
        long index = ((long)(v * image.Height) * image.Width + (int)(u * image.Width)) * 4;
        if (index < 0 || index + 3 >= image.Pixels.Length || image.Pixels[index + 3] == 0) return null;
        return $"#{image.Pixels[index]:x2}{image.Pixels[index + 1]:x2}{image.Pixels[index + 2]:x2}";
    }
}
