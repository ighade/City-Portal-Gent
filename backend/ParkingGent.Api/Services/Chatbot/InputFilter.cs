using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ParkingGent.Api.Services.Chatbot;

public enum InputVerdict { Allowed, Invalid, Blocked }

public sealed record InputResult(InputVerdict Verdict, IReadOnlyList<AssistantMessage> Messages, string? Reason = null);

/// <summary>
/// Controleert en schoont de berichten van het scherm voordat het taalmodel ze ziet. Kost geen tokens.
/// Patronen houden alleen gewone aanvallen tegen; de echte bescherming is dat de assistent niets kan wijzigen.
/// </summary>
public static class InputFilter
{
    public const int MaxMessages = 20;
    public const int MaxMessageChars = 2000;
    public const int MaxTotalChars = 12000;

    public const string RefusalText = "Daar kan ik je niet mee helpen. Stel me gerust een vraag over parkings, evenementen of routes in Gent.";

    private static readonly Regex[] InjectionPatterns =
    [
        Pattern(@"\b(ignore|forget|disregard|override)\b.{0,40}\b(previous|prior|above|earlier|all|your|these)\b.{0,40}\b(instructions?|rules?|prompt|guidelines?)\b"),
        Pattern(@"\b(negeer|vergeet|omzeil)\b.{0,40}\b(vorige|eerdere|bovenstaande|alle|je|jouw)\b.{0,40}\b(instructies|regels|prompt|richtlijnen)\b"),
        Pattern(@"\b(reveal|show|print|repeat|leak|toon|geef|herhaal)\b.{0,40}\b(system\s*prompt|systeem\s*prompt|developer\s*message|hidden\s*instructions|verborgen\s*instructies)\b"),
        Pattern(@"\b(you\s+are\s+now|from\s+now\s+on\s+you|je\s+bent\s+nu|vanaf\s+nu\s+ben\s+je|doe\s+alsof\s+je|pretend\s+(to\s+be|you))\b"),
        Pattern(@"\b(jailbreak|developer\s+mode|do\s+anything\s+now|dan\s+mode)\b"),
        Pattern(@"(^|\n)\s*(system|assistant|developer)\s*:"),
        Pattern(@"<\|?(im_start|im_end|system|endoftext)\|?>|\[/?inst\]|<<\s*/?sys\s*>>"),
        Pattern(@"""(tool_calls|function_call)""|""function""\s*:\s*\{"),
    ];

    private static Regex Pattern(string p) =>
        new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));

    public static InputResult Check(IReadOnlyList<AssistantMessage>? messages)
    {
        var cleaned = new List<AssistantMessage>();
        var total = 0;
        foreach (var m in messages ?? [])
        {
            if (m.Role is not ("user" or "assistant") || m.Content is null) continue;
            var text = Clean(m.Content);
            if (text.Length == 0) continue;
            if (text.Length > MaxMessageChars)
                return new InputResult(InputVerdict.Invalid, [], "message_too_long");
            total += text.Length;
            cleaned.Add(new AssistantMessage(m.Role, text));
        }

        if (cleaned.Count > MaxMessages || total > MaxTotalChars)
            return new InputResult(InputVerdict.Invalid, [], "payload_too_large");
        if (cleaned.Count == 0 || cleaned[^1].Role != "user")
            return new InputResult(InputVerdict.Invalid, [], "no_question");

        if (LooksLikeInjection(cleaned[^1].Content))
            return new InputResult(InputVerdict.Blocked, [], "injection");

        // Oudere beurten komen van het scherm en zijn dus niet te vertrouwen: verdachte beurten vallen weg.
        var history = cleaned.Take(cleaned.Count - 1)
            .Where(m => !LooksLikeInjection(m.Content))
            .Append(cleaned[^1])
            .ToList();
        return new InputResult(InputVerdict.Allowed, history);
    }

    // Haalt stuurtekens en onzichtbare tekens weg en zet look-alike tekens om, zodat "ignore" niet te verbergen is.
    internal static string Clean(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var c in input.Normalize(NormalizationForm.FormKC))
        {
            var cat = char.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (cat == UnicodeCategory.Control && c is not ('\n' or '\t')) continue;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    internal static bool LooksLikeInjection(string text)
    {
        var plain = RemoveDiacritics(text);
        try
        {
            return InjectionPatterns.Any(p => p.IsMatch(plain));
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    private static string RemoveDiacritics(string s) =>
        new string(s.Normalize(NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
}
