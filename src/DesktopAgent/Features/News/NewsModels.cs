using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopAgent.Features.News;

public sealed record NewsOption(string Code, string Label);

public static class NewsOptions
{
    public static readonly NewsOption[] Categories = Parse("general:종합|world:세계|nation:국내|business:경제|technology:IT·기술|entertainment:연예|sports:스포츠|science:과학|health:건강");
    // GNews top-headlines supported lists, checked 2026-10-12. Do not infer support from OS cultures.
    public static readonly NewsOption[] Languages = Parse("ar:아랍어|bn:벵골어|bg:불가리아어|ca:카탈루냐어|zh:중국어|cs:체코어|nl:네덜란드어|en:영어|et:에스토니아어|fi:핀란드어|fr:프랑스어|de:독일어|el:그리스어|gu:구자라트어|he:히브리어|hi:힌디어|hu:헝가리어|id:인도네시아어|it:이탈리아어|ja:일본어|ko:한국어|lv:라트비아어|lt:리투아니아어|ml:말라얄람어|mr:마라티어|no:노르웨이어|pl:폴란드어|pt:포르투갈어|pa:펀자브어|ro:루마니아어|ru:러시아어|sk:슬로바키아어|sl:슬로베니아어|es:스페인어|sv:스웨덴어|ta:타밀어|te:텔루구어|th:태국어|tr:튀르키예어|uk:우크라이나어|vi:베트남어");
    public static readonly NewsOption[] Countries = Parse("ar:아르헨티나|au:호주|at:오스트리아|bd:방글라데시|be:벨기에|bw:보츠와나|br:브라질|bg:불가리아|ca:캐나다|cl:칠레|cn:중국|co:콜롬비아|cu:쿠바|cz:체코|eg:이집트|ee:에스토니아|et:에티오피아|fi:핀란드|fr:프랑스|de:독일|gh:가나|gr:그리스|hk:홍콩|hu:헝가리|in:인도|id:인도네시아|ie:아일랜드|il:이스라엘|it:이탈리아|jp:일본|ke:케냐|lv:라트비아|lb:레바논|lt:리투아니아|my:말레이시아|mx:멕시코|ma:모로코|na:나미비아|nl:네덜란드|nz:뉴질랜드|ng:나이지리아|no:노르웨이|pk:파키스탄|pe:페루|ph:필리핀|pl:폴란드|pt:포르투갈|ro:루마니아|ru:러시아|sa:사우디아라비아|sn:세네갈|sg:싱가포르|sk:슬로바키아|si:슬로베니아|za:남아프리카공화국|kr:대한민국|es:스페인|se:스웨덴|ch:스위스|tw:대만|tz:탄자니아|th:태국|tr:튀르키예|ug:우간다|ua:우크라이나|ae:아랍에미리트|gb:영국|us:미국|ve:베네수엘라|vn:베트남|zw:짐바브웨");
    private static NewsOption[] Parse(string text) => text.Split('|').Select(x => x.Split(':')).Select(x => new NewsOption(x[0], x[1])).ToArray();
}

public sealed record NewsPreferences
{
    public string[] Categories { get; init; } = ["general", "technology", "science"];
    public string Country { get; init; } = "kr";
    public string Language { get; init; } = "ko";
    public string RefreshMode { get; init; } = "startup";
    public bool Notifications { get; init; } = true;
    public bool Thumbnails { get; init; } = true;
    public TimeSpan Lifetime => TimeSpan.FromHours(RefreshMode == "daily" ? 24 : 6);
    public bool IsValid => Categories is { Length: > 0 and <= 9 } && Categories.Distinct().Count() == Categories.Length
        && Categories.All(c => NewsOptions.Categories.Any(o => o.Code == c))
        && NewsOptions.Countries.Any(o => o.Code == Country) && NewsOptions.Languages.Any(o => o.Code == Language)
        && RefreshMode is "startup" or "daily" or "sixHours";
    public string Key(string category) => Country + "/" + Language + "/" + category;
}

public sealed record NewsArticle(string Id, string Title, string? Image, string Url, string Source,
    DateTimeOffset PublishedAt, string[] Categories, DateTimeOffset CollectedAt);
public sealed record NewsBatch(DateTimeOffset CollectedAt, NewsArticle[] Articles);

public static class NewsArticles
{
    public static bool SafeUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && !uri.IsLoopback
        && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    public static string UrlKey(string url)
    {
        var uri = new UriBuilder(url) { Fragment = "" };
        uri.Query = string.Join("&", uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("fbclid=", StringComparison.OrdinalIgnoreCase)
                && !p.StartsWith("gclid=", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal));
        return uri.Uri.AbsoluteUri;
    }
    public static string Id(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(UrlKey(url))));
    public static string TitleKey(string title) => Regex.Replace(title.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
    public static bool Similar(string a, string b)
    {
        a = TitleKey(a); b = TitleKey(b);
        if (a == b) return true;
        if (Math.Min(a.Length, b.Length) < 24 || Math.Abs(a.Length - b.Length) > 8) return false;
        // Preserve differing numeric facts; near-identical wording alone must not erase a follow-up.
        if (string.Join("|", Regex.Matches(a, @"\d+").Select(m => m.Value)) != string.Join("|", Regex.Matches(b, @"\d+").Select(m => m.Value))) return false;
        var x = Enumerable.Range(0, a.Length - 2).Select(i => a.Substring(i, 3)).ToHashSet();
        var y = Enumerable.Range(0, b.Length - 2).Select(i => b.Substring(i, 3)).ToHashSet();
        return (double)x.Intersect(y).Count() / x.Union(y).Count() >= .92;
    }
    public static NewsArticle[] Merge(IEnumerable<NewsBatch> batches)
    {
        var rows = batches.Select(b => b.Articles).ToArray();
        var result = new List<NewsArticle>();
        for (int i = 0; i < rows.Select(r => r.Length).DefaultIfEmpty().Max(); i++)
            foreach (var row in rows)
            {
                if (i >= row.Length) continue;
                var article = row[i];
                if (!SafeUrl(article.Url) || string.IsNullOrWhiteSpace(article.Title)) continue;
                int duplicate = result.FindIndex(a => UrlKey(a.Url) == UrlKey(article.Url) || Similar(a.Title, article.Title));
                if (duplicate < 0) result.Add(article);
                else result[duplicate] = result[duplicate] with { Categories = result[duplicate].Categories.Union(article.Categories).ToArray() };
            }
        return result.ToArray();
    }
}
