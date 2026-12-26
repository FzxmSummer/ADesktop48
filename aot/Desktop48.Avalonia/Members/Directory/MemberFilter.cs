using System.Globalization;

namespace Desktop48.Members;

// Only the directory projects concurrent assignments into separate cards. Room and
// follow lookups still see one canonical member per account.
internal sealed record MemberCard(Member Person, TeamRole Role, bool Adjunct = false)
{
    public int Status => Adjunct ? 1 : Person.Status;
    internal int Joined { get; } = JoinedKey(Person.Joined);

    internal static int JoinedKey(string raw)
    {
        if (raw.Length == 4 && int.TryParse(raw, out int year)) return year * 10000;
        if (raw.Length == 8 && int.TryParse(raw, out int date)) return date;
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value.Year * 10000 + value.Month * 100 + value.Day : int.MaxValue;
    }
}

internal static class MemberFilter
{
    public static readonly string[] Sorts = ["默认排序", "姓名拼音", "入团时间", "生日顺序", "总选排名"];
    public static readonly string[] PrimaryGroups = ["SNH48", "GNZ48", "BEJ48", "CKG48", "CGT48"];

    public static MemberCard[] Cards(IReadOnlyList<Member> members)
    {
        var result = new List<MemberCard>(members.Count);
        foreach (var m in members)
        {
            result.Add(new(m, new(m.Group, m.Team, m.TeamId, m.TeamColor, m.TeamBadge, m.TeamOrder)));
            foreach (var role in m.Assignments) result.Add(new(m, role, true));
        }
        // Sort once per refresh. GroupBy keeps this section order for every sort mode.
        return result.OrderBy(c => c.Status == 0 ? 4 : c.Status)
            .ThenBy(c => Array.IndexOf(PrimaryGroups, c.Role.Group) switch { -1 => int.MaxValue, int i => i })
            .ThenBy(c => c.Role.Group)
            .ThenBy(c => c.Role.Order)
            .ThenBy(c => int.TryParse(c.Role.TeamId, out int key) ? key : int.MaxValue)
            .ToArray();
    }

    public static string[] Groups(MemberCard[] cards) =>
        PrimaryGroups.Union(cards.Select(m => m.Role.Group).Where(s => s.Length > 0)).Prepend("全部团体").ToArray();

    public static string[] Teams(MemberCard[] cards, string group) =>
        cards.Where(m => group == "" || m.Role.Group == group)
            .Select(m => m.Role.Team).Where(t => t.Length > 0).Distinct().Prepend("全部队伍").ToArray();

    public static MemberCard[] Apply(MemberCard[] cards, string? text, string group, string team, int scope)
    {
        var term = (text ?? "").Trim().Replace(" ", "").Replace("　", "");
        var month = DateTime.Today.ToString("MM-");
        return cards.Where(c =>
            (group == "" || group == c.Role.Group) && (team == "" || team == c.Role.Team) &&
            c.Person.Search.Contains(term, StringComparison.OrdinalIgnoreCase) &&
            scope switch
            {
                0 => c.Status == 1,
                2 => MemberFlags.IsFollowed(c.Person.UserId),
                3 => MemberFlags.IsLocalFollowed(c.Person.UserId),
                4 => MemberFlags.IsPocketFollowed(c.Person.UserId),
                5 => MemberFlags.IsBlocked(c.Person.UserId),
                6 => c.Status == 1 && c.Person.Birthday.StartsWith(month, StringComparison.Ordinal),
                7 => c.Status == 2,
                8 => c.Status == 3,
                _ => true
            }).ToArray();
    }

    public static MemberCard[] Sort(IEnumerable<MemberCard> section, int sort) => (sort switch
    {
        1 => section.OrderBy(c => c.Person.Pinyin.Length == 0).ThenBy(c => c.Person.Pinyin)
            .ThenBy(c => c.Person.Name),
        2 => section.OrderBy(c => c.Joined == int.MaxValue).ThenByDescending(c => c.Joined),
        3 => section.OrderBy(c => c.Person.Birthday.Length == 0).ThenBy(c => c.Person.Birthday),
        4 => section.OrderBy(c => ElectionArchive.Result(c.Person).Rank),
        _ => section.OrderBy(c => c.Adjunct).ThenBy(c => c.Joined).ThenBy(c => c.Person.SiteNumber)
    }).ToArray();
}
