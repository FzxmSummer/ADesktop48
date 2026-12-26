using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desktop48.Members;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Election[]))]
[JsonSerializable(typeof(MemberFlags.Flags))]
internal partial class MemberJson : JsonSerializerContext;

internal sealed record Election(int Ordinal, int Year, string Theme, string Date, Entry[] Members, Entry[] Newcomers)
{
    public string Caption => $"第 {Ordinal} 届    ·    {Date.Replace('-', '.')}    ·    入选 {Members.Length} 人";
}

internal sealed record Entry(int Rank, string Name, string Group, string? Sid, long UserId, decimal? Votes)
{
    public string Initial => Name[..1];
    public string Avatar => MemberDirectory.Photo(Sid ?? "");
    public string VoteText => Votes is null ? "票数未公布" : $"{Votes:#,0.####################} 票";
    public string RankText => Rank.ToString("D2");
    public string Medal => Rank switch { 1 => "#B0781D", 2 => "#657DA5", _ => "#B56542" };
    public string MedalLabel => Rank switch { 1 => "冠军", 2 => "亚军", _ => "季军" };
    public string Section => Rank switch { <= 16 => "星光组", <= 32 => "高飞组", <= 48 => "梦想组", _ => "未来组" };
    public string Change { get; set; } = "";
}

internal sealed record RecordYear(int Year, int Rank, string Theme, string Votes);

internal static class ElectionArchive
{
    internal static readonly Election[] Years = Read();

    private static Election[] Read()
    {
        using var stream = typeof(ElectionArchive).Assembly.GetManifestResourceStream("Desktop48.Members.elections.json")
            ?? throw new InvalidOperationException("缺少历届总选资料。");
        var years = JsonSerializer.Deserialize(stream, MemberJson.Default.ElectionArray)!;
        var previous = new Dictionary<long, int>();
        var seen = new HashSet<long>();
        foreach (var year in years)
        {
            foreach (var entry in year.Members)
            {
                if (year == years[0]) continue;
                if (previous.TryGetValue(entry.UserId, out int old))
                {
                    int delta = old - entry.Rank;
                    entry.Change = delta > 0 ? "↑ " + delta : delta < 0 ? "↓ " + -delta : "持平";
                }
                else entry.Change = seen.Contains(entry.UserId) ? "回归" : "新入选";
            }
            previous.Clear();
            foreach (var entry in year.Members)
            {
                previous[entry.UserId] = entry.Rank;
                seen.Add(entry.UserId);
            }
        }
        return years;
    }

    // Preserve a member's last published result even after retirement. Replacing
    // both values together keeps the tooltip year tied to the actual result.
    private static readonly Dictionary<string, (int Rank, int Year)> Latest = Index();
    private static Dictionary<string, (int Rank, int Year)> Index()
    {
        var result = new Dictionary<string, (int Rank, int Year)>();
        foreach (var year in Years)
            foreach (var entry in year.Members)
                if (entry.UserId > 0 && entry.Rank > 0) result[entry.UserId.ToString()] = (entry.Rank, year.Year);
        return result;
    }

    public static (int Rank, int Year) Result(Member person) =>
        person.WebsiteRank > 0 ? (person.WebsiteRank, 0) : Latest.GetValueOrDefault(person.UserId, (int.MaxValue, 0));

    public static IEnumerable<RecordYear> History(string userId)
    {
        if (!long.TryParse(userId, out var id)) yield break;
        foreach (var year in Years.Reverse())
        {
            var entry = year.Members.FirstOrDefault(e => e.UserId == id);
            if (entry is not null) yield return new RecordYear(year.Year, entry.Rank, year.Theme, entry.VoteText);
        }
    }
}
