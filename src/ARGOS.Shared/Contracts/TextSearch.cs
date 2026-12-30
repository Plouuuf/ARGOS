using System.Globalization;
using System.Text;

namespace Argos.Shared.Contracts;

/// <summary>Recherche sans accents ni majuscules : « Équipe-Alpha » → « equipe alpha ».</summary>
public static class TextSearch
{
    public static string Normalize(string? text)
    {
        var decomposed = (text ?? string.Empty).Replace('’', '\'').Replace('-', ' ').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) || c == '\'' ? char.ToLowerInvariant(c) : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
