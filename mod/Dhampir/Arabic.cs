using System.Collections.Generic;
using System.Text;

namespace Dhampir;

/// Joins Arabic letters. The game's text engine draws one glyph per character and knows nothing of joining, but it
/// can lay a line out from right to left; so letters become their joined forms here, and runs of Latin letters and
/// digits are turned round so that they read forwards again.
internal static class Arabic
{
    // letter -> isolated, final, initial, medial (0 where it never joins the next one)
    private static readonly Dictionary<char, char[]> Forms = new();

    static Arabic()
    {
        void Two(char c, int at) => Forms[c] = new[] { (char)at, (char)(at + 1), '\0', '\0' };
        void Four(char c, int at) => Forms[c] = new[] { (char)at, (char)(at + 1), (char)(at + 2), (char)(at + 3) };
        Forms['ء'] = new[] { '\uFE80', '\0', '\0', '\0' };
        Two('آ', 0xFE81); Two('أ', 0xFE83); Two('ؤ', 0xFE85); Two('إ', 0xFE87); Four('ئ', 0xFE89); Two('ا', 0xFE8D); Four('ب', 0xFE8F); Two('ة', 0xFE93);
        Four('ت', 0xFE95); Four('ث', 0xFE99); Four('ج', 0xFE9D); Four('ح', 0xFEA1); Four('خ', 0xFEA5); Two('د', 0xFEA9); Two('ذ', 0xFEAB); Two('ر', 0xFEAD); Two('ز', 0xFEAF);
        Four('س', 0xFEB1); Four('ش', 0xFEB5); Four('ص', 0xFEB9); Four('ض', 0xFEBD); Four('ط', 0xFEC1); Four('ظ', 0xFEC5); Four('ع', 0xFEC9); Four('غ', 0xFECD);
        Four('ف', 0xFED1); Four('ق', 0xFED5); Four('ك', 0xFED9); Four('ل', 0xFEDD); Four('م', 0xFEE1); Four('ن', 0xFEE5); Four('ه', 0xFEE9); Two('و', 0xFEED); Two('ى', 0xFEEF); Four('ي', 0xFEF1);
        Forms['ـ'] = new[] { 'ـ', 'ـ', 'ـ', 'ـ' };
    }

    private static bool Mark(char c) => c is >= '\u064B' and <= '\u0652' or '\u0670';

    internal static string Shape(string text)
    {
        var s = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!Forms.TryGetValue(c, out var f)) { s.Append(c); continue; }
            var p = i - 1; while (p >= 0 && Mark(text[p])) p--;
            var n = i + 1; while (n < text.Length && Mark(text[n])) n++;
            var before = p >= 0 && Forms.TryGetValue(text[p], out var a) && a[2] != 0 && f[1] != 0;
            if (c == 'ل' && n == i + 1 && n < text.Length && (text[n] is 'آ' or 'أ' or 'إ' or 'ا'))
            {
                var pair = text[n] switch { 'آ' => 0xFEF5, 'أ' => 0xFEF7, 'إ' => 0xFEF9, _ => 0xFEFB };
                s.Append((char)(pair + (before ? 1 : 0)));
                i = n;
                continue;
            }
            var after = f[2] != 0 && n < text.Length && Forms.TryGetValue(text[n], out var b) && b[1] != 0;
            s.Append(before ? after ? f[3] : f[1] : after ? f[2] : f[0]);
        }
        return Turn(s.ToString());
    }

    private static bool Forward(char c) => c < 0x250 && (char.IsLetterOrDigit(c)) || char.IsDigit(c);

    /// Latin words and numbers keep their own direction inside a line laid out from the right; brackets change sides.
    private static string Turn(string text)
    {
        var s = new StringBuilder();
        for (var i = 0; i < text.Length;)
        {
            if (!Forward(text[i])) { s.Append(text[i] switch { '(' => ')', ')' => '(', '«' => '»', '»' => '«', '[' => ']', ']' => '[', var c => c }); i++; continue; }
            var e = i;
            for (var j = i; j < text.Length && (Forward(text[j]) || text[j] is ' ' or '.' or ',' or '-' or '\''); j++) if (Forward(text[j])) e = j;
            for (var j = e; j >= i; j--) s.Append(text[j] == ' ' ? '\u00A0' : text[j]); // turned round it must not break into two lines
            i = e + 1;
        }
        return s.ToString();
    }
}
