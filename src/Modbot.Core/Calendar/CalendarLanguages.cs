namespace Modbot.Core.Calendar;

/// <summary>
/// The languages VRChat's calendar accepts on an event, by VRChat's own code. VRChat refuses any
/// other value, so an event keeps these codes and a name or an ISO code is turned into one.
/// The web app keeps the same list in <c>calendarLanguages.ts</c>; a test on each side holds them together.
/// </summary>
public static class CalendarLanguages
{
    /// <summary>Every code VRChat allows, in VRChat's order, with a name to show.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("eng", "English"), ("spa", "Spanish"), ("jpn", "Japanese"), ("zho", "Chinese"), ("deu", "German"),
        ("fra", "French"), ("rus", "Russian"), ("por", "Portuguese"), ("kor", "Korean"), ("pol", "Polish"),
        ("ita", "Italian"), ("tha", "Thai"), ("nld", "Dutch"), ("ara", "Arabic"), ("swe", "Swedish"),
        ("nor", "Norwegian"), ("tur", "Turkish"), ("dan", "Danish"), ("mlt", "Maltese"), ("ukr", "Ukrainian"),
        ("ind", "Indonesian"), ("vie", "Vietnamese"), ("ces", "Czech"), ("hrv", "Croatian"), ("fin", "Finnish"),
        ("ron", "Romanian"), ("hun", "Hungarian"), ("heb", "Hebrew"), ("sfr", "Swiss French"), ("ben", "Bengali"),
        ("bul", "Bulgarian"), ("cmn", "Mandarin"), ("cym", "Welsh"), ("ell", "Greek"), ("est", "Estonian"),
        ("fil", "Filipino"), ("gla", "Scottish Gaelic"), ("gle", "Irish"), ("hin", "Hindi"), ("hmn", "Hmong"),
        ("hye", "Armenian"), ("isl", "Icelandic"), ("lav", "Latvian"), ("lit", "Lithuanian"), ("ltz", "Luxembourgish"),
        ("mar", "Marathi"), ("mkd", "Macedonian"), ("msa", "Malay"), ("sco", "Scots"), ("slk", "Slovak"),
        ("slv", "Slovenian"), ("tel", "Telugu"), ("mri", "Maori"), ("wuu", "Wu Chinese"), ("yue", "Cantonese"),
        ("tws", "Taiwanese Sign Language"), ("asf", "Australian Sign Language"), ("ase", "American Sign Language"),
        ("bfi", "British Sign Language"), ("nzs", "New Zealand Sign Language"), ("jsl", "Japanese Sign Language"),
        ("gsg", "German Sign Language"), ("fsl", "French Sign Language"), ("kvk", "Korean Sign Language"),
        ("dse", "Dutch Sign Language"), ("epo", "Esperanto"), ("tok", "Toki Pona"), ("zxx", "No language"),
    ];

    // The two-letter ISO 639-1 codes people type, each to VRChat's code.
    private static readonly Dictionary<string, string> TwoLetter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "eng", ["es"] = "spa", ["ja"] = "jpn", ["zh"] = "zho", ["de"] = "deu", ["fr"] = "fra",
        ["ru"] = "rus", ["pt"] = "por", ["ko"] = "kor", ["pl"] = "pol", ["it"] = "ita", ["th"] = "tha",
        ["nl"] = "nld", ["ar"] = "ara", ["sv"] = "swe", ["no"] = "nor", ["nb"] = "nor", ["nn"] = "nor",
        ["tr"] = "tur", ["da"] = "dan", ["mt"] = "mlt", ["uk"] = "ukr", ["id"] = "ind", ["vi"] = "vie",
        ["cs"] = "ces", ["hr"] = "hrv", ["fi"] = "fin", ["ro"] = "ron", ["hu"] = "hun", ["he"] = "heb",
        ["iw"] = "heb", ["bn"] = "ben", ["bg"] = "bul", ["cy"] = "cym", ["el"] = "ell", ["et"] = "est",
        ["tl"] = "fil", ["gd"] = "gla", ["ga"] = "gle", ["hi"] = "hin", ["hy"] = "hye", ["is"] = "isl",
        ["lv"] = "lav", ["lt"] = "lit", ["lb"] = "ltz", ["mr"] = "mar", ["mk"] = "mkd", ["ms"] = "msa",
        ["sk"] = "slk", ["sl"] = "slv", ["te"] = "tel", ["mi"] = "mri", ["eo"] = "epo",
    };

    private static readonly Dictionary<string, string> ByWord = BuildWords();

    private static Dictionary<string, string> BuildWords()
    {
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (code, name) in All)
        {
            words[code] = code;
            words[name] = code;
        }

        foreach (var (two, code) in TwoLetter)
            words[two] = code;

        return words;
    }

    public static bool IsCode(string? value) =>
        value is not null && All.Any(l => string.Equals(l.Code, value, StringComparison.Ordinal));

    /// <summary>
    /// VRChat's code for a code, a name or an ISO code in any case ("English", "en", "en-US" all give
    /// <c>eng</c>), or null when it is none of those.
    /// </summary>
    public static string? ToCode(string? value)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
            return null;

        if (ByWord.TryGetValue(text, out var code))
            return code;

        // en-US and pt_BR: the part before the region.
        var cut = text.IndexOfAny(['-', '_']);

        return cut > 0 && ByWord.TryGetValue(text[..cut], out var primary) ? primary : null;
    }

    /// <summary>The values as VRChat's codes, in order and once each; a value that is not a language is kept as it is.</summary>
    public static List<string> Normalize(IEnumerable<string>? values) =>
        [.. (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0)
            .Select(v => ToCode(v) ?? v).Distinct(StringComparer.Ordinal)];

    /// <summary>The values VRChat will take: each turned into its code, and the rest left out.</summary>
    public static List<string> Sendable(IEnumerable<string>? values) =>
        [.. (values ?? []).Select(ToCode).Where(c => c is not null).Select(c => c!).Distinct(StringComparer.Ordinal)];

    /// <summary>The values that are not a language VRChat knows, as they were saved.</summary>
    public static List<string> Unknown(IEnumerable<string>? values) =>
        [.. (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0 && ToCode(v) is null).Distinct(StringComparer.Ordinal)];
}
