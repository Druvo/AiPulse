using System.Text.RegularExpressions;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// The feed is for readers of English and Bangla only: stories in any other language are dropped. Pure heuristics, no AI and no
/// network: the writing system settles most cases (Japanese, Chinese, Korean, Cyrillic, Arabic, Hindi/Devanagari, Thai ... are all
/// outside Latin and Bengali), and for Latin-script text the words give it away - Dutch, German, French, Spanish, Portuguese,
/// Italian, Indonesian, Turkish, Polish and Swedish each have common words English does not. When there is no evidence either way
/// (a short product name, a version number) the item is kept, so the filter errs towards showing things.
/// </summary>
internal static class FeedLanguage
{
    private static readonly Regex Words = new(@"[\p{L}\p{M}']+", RegexOptions.Compiled);

    private static readonly HashSet<string> English = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "of", "to", "in", "is", "for", "on", "with", "that", "this", "are", "as", "it", "by", "from", "at", "be", "or",
        "an", "how", "why", "what", "new", "you", "your", "we", "our", "can", "will", "has", "have", "not", "but", "about", "into",
        "more", "using", "use", "its", "was", "were", "when", "which", "their", "they", "who", "all", "get", "now", "just", "than"
    };

    // Distinctive words only: anything that is also an ordinary English word (die, war, an, was, per, come, ...) is left out.
    private static readonly HashSet<string> Foreign = new(StringComparer.OrdinalIgnoreCase)
    {
        // German
        "der", "das", "und", "nicht", "mit", "für", "von", "den", "ein", "eine", "auf", "sich", "auch", "wird", "werden", "sind", "oder", "bei", "über", "dem", "des", "ist", "zum", "zur",
        // Dutch
        "het", "een", "van", "niet", "voor", "zijn", "ook", "naar", "deze", "maar", "wordt", "persoonlijke", "je", "dat", "uit", "hun", "wij", "jouw", "nieuwe",
        // French
        "les", "des", "est", "une", "pour", "dans", "pas", "sur", "qui", "avec", "sont", "du", "aux", "et", "nous", "vous", "être", "ça", "cette", "mais",
        // Spanish
        "los", "las", "una", "por", "con", "para", "más", "del", "pero", "sobre", "está", "cómo", "también", "esta", "este",
        // Portuguese
        "não", "uma", "você", "são", "dos", "das", "pelo", "pela", "também", "está", "isso", "como", "em", "mas", "podem", "para", "nos", "nas", "aos", "foi", "têm", "mais", "ser", "seus", "suas", "ainda", "entre",
        // Italian
        "il", "che", "sono", "più", "della", "degli", "delle", "nel", "nella", "anche", "questo", "questa",
        // Indonesian / Malay
        "yang", "dan", "untuk", "dengan", "ini", "itu", "dari", "pada", "adalah", "tidak", "akan", "juga", "bisa",
        // Turkish
        "bir", "ve", "için", "ile", "çok", "daha", "olarak", "gibi",
        // Polish
        "nie", "się", "jest", "że", "dla", "oraz", "tego",
        // Swedish / Danish / Norwegian
        "och", "att", "det", "för", "är", "inte", "som", "og", "ikke", "på", "med", "till", "kan", "ett", "har", "skal", "være", "fra", "eller", "dette",
        // Finnish
        "ja", "ei", "että", "kuin", "mutta", "tämä", "myös", "oli", "ovat", "jos", "sekä", "nyt", "uusi",
        // Czech / Slovak
        "jsou", "jako", "ale", "nebo", "také", "jak", "který", "která", "není", "byl", "budou",
        // Romanian
        "este", "pentru", "care", "sunt", "din", "mai", "dar", "sau", "acest", "această", "și", "într",
        // Hungarian
        "és", "hogy", "nem", "egy", "vagy", "mint", "csak", "már",
        // Vietnamese
        "và", "của", "là", "một", "những", "được", "cho", "trong", "không", "các",
        // more German / Dutch / French / Spanish
        "wie", "aber", "wenn", "nach", "dass", "kann", "noch", "nur", "wir", "diese", "haben", "mehr", "jetzt",
        "geen", "zich", "kunnen", "heeft", "hebben", "moet", "nog", "wel",
        "aussi", "tout", "très", "leur", "ont", "ses", "comme",
        "pero", "esto", "muy", "todo", "desde", "hasta", "cuando", "puede"
    };

    private const double MaxOtherScriptShare = 0.15;   // CJK, Cyrillic, Arabic, Devanagari ... letters tolerated in an otherwise fine item
    private const int MaxOtherScriptLetters = 7;       // ...and a sentence in another script is more than a quoted name, however much English surrounds it
    private const double BanglaShareToAccept = 0.2;    // an item with this much Bengali script is a Bangla (or Bangla/English) item
    private const double DiacriticShare = 0.04;        // é ü ñ ç ã ö ... are rare in English prose
    private const int MinLettersToJudge = 8;

    /// <summary>True for English or Bangla text, or text too short or neutral to tell.</summary>
    public static bool IsEnglishOrBangla(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;

        int letters = 0, bengali = 0, latin = 0, diacritics = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c is >= '\u0980' and <= '\u09FF') bengali++;
            else if (c < 0x250)
            {
                latin++;
                if (c > 0x7F) diacritics++;
            }
        }
        if (letters < MinLettersToJudge) return true;

        var other = letters - bengali - latin;
        if ((double)other / letters > MaxOtherScriptShare) return false;     // some other writing system
        if (other > MaxOtherScriptLetters && (double)bengali / letters < BanglaShareToAccept) return false; // a foreign sentence inside English text
        if ((double)bengali / letters >= BanglaShareToAccept) return true;   // Bangla, or Bangla mixed with English

        // Latin script: English, or one of many other languages that share it.
        int en = 0, foreign = 0;
        foreach (Match m in Words.Matches(text))
        {
            var w = m.Value.Trim('\'');
            if (English.Contains(w)) en++;
            else if (Foreign.Contains(w)) foreign++;
        }

        if (foreign >= 2 && foreign > en) return false;
        // A short headline has few words to go on, so one distinctive foreign word and not a single English one is enough
        // when an accented letter backs it up (the same combination that gives "Cyberangriff auf Bedag" away).
        var wordCount = Words.Matches(text).Count;
        if (wordCount <= 7 && foreign >= 1 && en == 0 && diacritics >= 1) return false;
        if (latin > 0 && (double)diacritics / latin >= DiacriticShare && en < 2 && foreign >= 1) return false;
        if (latin > 0 && (double)diacritics / latin >= 0.08 && en < 2) return false;
        return true;
    }

    /// <summary>Whether a story is in a language this site shows. Judged on the headline plus the start of the summary.</summary>
    public static bool IsAllowed(FeedItem item)
    {
        var summary = item.Summary ?? "";
        if (summary.Length > 400) summary = summary[..400];
        return IsEnglishOrBangla(FeedQuality.ReadableText(item.Title + " " + summary));
    }
}
