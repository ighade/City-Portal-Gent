namespace ParkingGent.Api.Services;

internal static class SearchText
{
    public static string Normalize(string value, bool keepSpaces = false)
    {
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (keepSpaces && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }
}
