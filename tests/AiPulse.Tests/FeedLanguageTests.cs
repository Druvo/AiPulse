using AiPulse.Models;
using AiPulse.Services;
using Xunit;

namespace AiPulse.Tests;

public class FeedLanguageTests
{
    [Theory]
    [InlineData("OpenAI releases a new reasoning model for developers")]
    [InlineData("Claude Opus 5.6 vs Sonnet 5.6: pricing, context window and benchmarks")]
    [InlineData("Show HN: json-repair fixed 13 of 15 malformed model outputs")]
    [InlineData("Gemini 3 launches")]                                   // short and neutral: keep
    [InlineData("Café Ristretto ships Nvidia's Blackwell")]                  // short, accented, but English
    [InlineData("Van Gogh in the age of AI image models")]                    // "van" is a Dutch word and an English surname
    [InlineData("Des Moines startup raises $20M for LLM tooling")]            // "des" is a French word and an English place name
    [InlineData("GPT-5.5")]
    [InlineData("Why we moved our agents from LangChain to plain Python")]
    [InlineData("Nvidia's $13 billion AI deal draws questions from senators")]
    [InlineData("Alibaba's 通义 and Moonshot's 月之暗面 now compete with OpenAI on price")]                          // a couple of quoted names
    [InlineData("A café for developers: lessons from the naïve résumé parser")] // a few accents in English prose
    [InlineData("এআই এজেন্ট কীভাবে কাজ করে: একটি সহজ পরিচিতি")]              // Bangla
    [InlineData("কৃত্রিম বুদ্ধিমত্তা নিয়ে নতুন গবেষণা প্রকাশিত হয়েছে")]
    [InlineData("ChatGPT ব্যবহার করে বাংলায় কনটেন্ট লেখার কৌশল | How to use ChatGPT")] // Bangla + English
    public void English_and_Bangla_are_kept(string text) => Assert.True(FeedLanguage.IsEnglishOrBangla(text), text);

    [Theory]
    [InlineData("Zorgen over persoonlijke AI-agents: 'Verleidelijk, maar je privacy is weg'")]            // Dutch
    [InlineData("Die neue KI von Google ist nicht nur schneller, sondern auch deutlich günstiger")]       // German
    [InlineData("Les nouveaux modèles d'IA sont plus rapides et sont disponibles dans les pays européens")] // French
    [InlineData("Los nuevos modelos de inteligencia artificial son más rápidos y están disponibles para todos")] // Spanish
    [InlineData("Os novos modelos de IA são mais rápidos e você pode usar em todos os países")]            // Portuguese
    [InlineData("Il nuovo modello di intelligenza artificiale è più veloce e sono disponibili anche in Europa")] // Italian
    [InlineData("Model AI baru ini lebih cepat dan dapat digunakan untuk semua orang yang ada di sini")]   // Indonesian
    [InlineData("Yapay zeka için yeni model daha hızlı ve çok daha ucuz olarak sunuldu")]                  // Turkish
    [InlineData("OpenAI の新しいモデルは以前より高速で、開発者向けに公開されました")]                              // Japanese
    [InlineData("以后会出现一种很尴尬的情况，你亲眼看着别人抄你的作品，最后却不确定他到底算不算抄袭")]             // Chinese
    [InlineData("Новая модель искусственного интеллекта работает быстрее и стоит дешевле")]                // Russian
    [InlineData("नया एआई मॉडल पहले से तेज़ है और डेवलपर्स के लिए उपलब्ध कराया गया है")]                       // Hindi
    [InlineData("نموذج الذكاء الاصطناعي الجديد أسرع وأرخص ومتاح للمطورين")]                                // Arabic
    [InlineData("새로운 인공지능 모델은 더 빠르고 개발자에게 제공됩니다")]                                      // Korean
    [InlineData("Uusi tekoälymalli on nopeampi ja ei maksa mitään, mutta myös oli ongelmia")]                      // Finnish
    [InlineData("Nový model umělé inteligence je rychlejší, ale také dražší a není pro každého")]                  // Czech
    [InlineData("Noul model de inteligență artificială este mai rapid și sunt disponibile pentru toți")]            // Romanian
    [InlineData("Az új mesterséges intelligencia modell gyorsabb és nem kerül sokba, csak egy hónapig")]            // Hungarian
    [InlineData("Mô hình trí tuệ nhân tạo mới nhanh hơn và được cung cấp cho các nhà phát triển")]                 // Vietnamese
    [InlineData("Wie KI die Arbeit verändert: Mehr Tempo, aber nur für wenige Firmen")]                          // German, short
    [InlineData("Nuevo modelo de IA: muy rápido, pero puede costar más desde hoy")]                              // Spanish
    [InlineData("Wordt AI geen bedreiging? Wij kunnen het niet zeggen")]                                          // Dutch, short
    [InlineData("Mascotes em agentes de IA facilitam a identificação, mas podem influenciar a percepção dos usuários")] // Portuguese, few distinctive words
    [InlineData("UK iTunes！これは驚きましたですね Anti-BBC Protest Song Returns to Apple Music After a Week")]          // Japanese sentence inside English
    [InlineData("Claude Opus 5.6 e Sonnet 5.6 puntano su codice e design. Su FrontierCode 2.0 il nuovo modello è più veloce")] // Italian
    public void Other_languages_are_dropped(string text) => Assert.False(FeedLanguage.IsEnglishOrBangla(text), text);

    [Fact]
    public void Empty_or_very_short_text_is_not_judged()
    {
        Assert.True(FeedLanguage.IsEnglishOrBangla(""));
        Assert.True(FeedLanguage.IsEnglishOrBangla(null));
        Assert.True(FeedLanguage.IsEnglishOrBangla("v2.1"));
    }

    [Fact]
    public void An_item_is_judged_on_its_headline_and_the_start_of_its_summary()
    {
        FeedItem Make(string title, string summary) => new() { Title = title, Summary = summary, Link = "https://x.example/1", SourceName = "s", Category = "c", ContentType = "News" };

        Assert.False(FeedLanguage.IsAllowed(Make("AI", "Die neue KI von Google ist nicht nur schneller, sondern auch deutlich günstiger als bisher")));
        Assert.True(FeedLanguage.IsAllowed(Make("OpenAI ships a new model", "It is faster and cheaper than the previous release, the company says.")));
    }

    [Fact]
    public void A_hashtag_timeline_still_keeps_English_AI_posts_and_now_keeps_Bangla_ones()
    {
        FeedItem Post(string t) => new() { Title = t, Link = "https://x.example/" + Guid.NewGuid(), SourceName = "Mastodon · #AI", Category = "Social", ContentType = "Discussion" };

        Assert.True(FeedQuality.Keep(Post("Anthropic updates Claude's rules to stop agents acting without approval")));
        Assert.True(FeedQuality.Keep(Post("কৃত্রিম বুদ্ধিমত্তা নিয়ে নতুন গবেষণা প্রকাশিত হয়েছে এবং বিশেষজ্ঞরা বলছেন")));
        Assert.False(FeedQuality.Keep(Post("Zorgen over persoonlijke AI-agents: 'Verleidelijk, maar je privacy is weg' voor iedereen")));
    }
}

public class BanglaSourceTests
{
    [Fact]
    public void The_seed_list_includes_a_Bangla_source_and_its_real_headlines_pass_the_language_filter()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "sources.json");
        if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Data", "sources.json");
        var json = File.ReadAllText(path);
        Assert.Contains("techshohor.com/feed", json);

        foreach (var title in new[] { "এআই হাব গড়তে ডিজিটাল অবকাঠামো উন্নয়নে জোর", "ইজিএসএম নিলামে বিটিআরসির ২৫৬ কোটি টাকার স্পেকট্রাম" })
            Assert.True(FeedLanguage.IsEnglishOrBangla(title), title);
    }
}

public class AiOnlySourceTests
{
    private static FeedItem Make(string title, string summary = "") => new() { Title = title, Summary = summary, Link = "https://x.example/" + Guid.NewGuid(), SourceName = "s", Category = "News", ContentType = "News" };

    [Theory]
    [InlineData("এআই হাব গড়তে ডিজিটাল অবকাঠামো উন্নয়নে জোর", "")]
    [InlineData("কৃত্রিম বুদ্ধিমত্তা নিয়ে নতুন গবেষণা", "")]
    [InlineData("সরকারি অফিসে চ্যাটজিপিটি ব্যবহারের নির্দেশ", "")]
    [InlineData("স্কুলে নতুন প্রযুক্তি", "শিক্ষামন্ত্রী বলেন, এআই দিয়ে পাঠদান সহজ হবে")]   // only the summary says it
    [InlineData("OpenAI সম্পর্কে নতুন খবর", "")]                                            // Bangla headline naming an English AI term
    public void Stories_about_AI_are_kept(string title, string summary) => Assert.True(FeedQuality.IsAboutAi(Make(title, summary)), title);

    [Theory]
    [InlineData("কুড়িগ্রাম সীমান্তে বিএসএফের খাল খননের অভিযোগ", "সীমান্তে উত্তেজনা বেড়েছে")]
    [InlineData("রোনালদোদের সাবেক কোচ এখন যুক্তরাষ্ট্রের দায়িত্বে", "")]
    [InlineData("Local election results announced", "Turnout was high")]
    public void General_news_is_dropped(string title, string summary) => Assert.False(FeedQuality.IsAboutAi(Make(title, summary)), title);

    [Fact]
    public void The_seed_list_marks_the_general_Bangla_news_sites_AI_only_and_the_tech_site_not()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "sources.json");
        if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Data", "sources.json");
        var sources = System.Text.Json.JsonSerializer.Deserialize<List<FeedSource>>(File.ReadAllText(path))!;

        Assert.All(sources.Where(s => s.Url.Contains("prothomalo.com") || s.Url.Contains("bbci.co.uk/bengali") || s.Url.Contains("jagonews24.com")), s => Assert.True(s.AiOnly, s.Name));
        Assert.Contains(sources, s => s.Url.Contains("prothomalo.com"));
        Assert.DoesNotContain(sources.Where(s => s.Url.Contains("techshohor.com")), s => s.AiOnly);
    }
}
