using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Desktop48.Members;

internal sealed record TeamRole(string Group, string Team, string TeamId, string Color, string Badge, int Order);

public sealed class Member
{
    public string UserId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Nickname { get; init; } = "";
    public string Abbr { get; init; } = "";
    public string Pinyin { get; init; } = "";
    public string GroupId { get; init; } = "";
    public string Group { get; init; } = "";
    public string TeamId { get; init; } = "";
    public string Team { get; init; } = "";
    public string TeamColor { get; init; } = "";
    internal string TeamBadge { get; init; } = "";
    internal int TeamOrder { get; init; } = int.MaxValue;
    internal int WebsiteRank { get; init; }
    internal int SiteNumber { get; init; } = int.MaxValue;
    public string Avatar { get; init; } = "";
    public string[] Photos { get; init; } = [];
    public int Status { get; init; }
    public string Birthday { get; init; } = "";
    public string Period { get; init; } = "";
    public string Joined { get; init; } = "";
    public string Weibo { get; init; } = "";
    public string Experience { get; init; } = "";
    public string Profile { get; init; } = "";
    internal TeamRole[] Assignments { get; init; } = [];
    public string Initial => Name.Length > 0 ? Name[..1] : "·";
    public string TeamLine => string.Join("  ", new[] { Group, Team }.Where(s => s.Length > 0));
    public string Title => Name + "   " + TeamLine;
    public string State => Status switch { 1 => "在团", 2 => "暂休", 3 => "离团", _ => "未出道" };
    public string Caption => string.Join("   ·   ", new[] { Birthday, Status == 1 ? "" : State,
        MemberFlags.IsBlocked(UserId) ? "已屏蔽" : MemberFlags.IsFollowed(UserId) ? "★" : "" }.Where(s => s.Length > 0));
    internal bool Official { get; init; }
    public bool HasAccount => UserId.Length > 0;
    public override string ToString() => Title;
    internal string Search { get; init; } = "";
}

public static class MemberDirectory
{
    private static readonly HttpClient Website = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string Cache(string filename) => Path.Combine(AppState.DataFolder, filename);
    private sealed record Snapshot(IReadOnlyList<Member> Members,IReadOnlyList<Member> Rooms);
    private static volatile Snapshot? current;
    internal static IReadOnlyList<Member> RoomAccounts => current?.Rooms ?? [];
    internal static async Task<IReadOnlyList<Member>> RoomsAsync(CancellationToken ct)
    {
        var members=await GetAsync(ct).ConfigureAwait(false);
        return current?.Rooms ?? members;
    }

    // Official accounts are valid follow targets but never performers, election candidates or birthdays.
    internal static IReadOnlyList<Member> WithOfficials(IReadOnlyList<Member> members,JsonElement data)
    {
        if (!HasItems(data,"officialInfo")) return members;
        var ids=members.Select(m=>m.UserId).ToHashSet();
        var rooms=new List<Member>(members);
        foreach (var item in data.At("officialInfo").Items())
        {
            var id=Clean(item.Str("userId"));
            var name=Pick(item.Str("realName"),item.Str("nickname"));
            if (name.Length==0 || !long.TryParse(id,out var n) || n<=0 || !ids.Add(id)) continue;
            string abbr=Clean(item.Str("abbr")), pinyin=Clean(item.Str("pinyin")), nick=Clean(item.Str("nickname"));
            rooms.Add(new Member
            {
                UserId=id,Name=name,Nickname=nick,Official=true,Team=Appearance.English ? "Official" : "官方",
                Avatar=Social.ChatMessage.MediaUrl(item.Str("avatar"),true),Abbr=abbr,Pinyin=pinyin,
                Search=$"{name} {nick} {abbr} {pinyin} {id}"
            });
        }
        return rooms.AsReadOnly();
    }

    internal static string CachedTeamColor(string team,string hostId)
    {
        var members=current?.Members;
        if (members==null) return "";
        if (team.Length>0)
        {
            var match=members.FirstOrDefault(m=>m.TeamColor.Length>0 &&
                (m.Team.Equals(team,StringComparison.OrdinalIgnoreCase) ||
                m.Team.Equals("TEAM "+team,StringComparison.OrdinalIgnoreCase)));
            return match?.TeamColor ?? "";
        }
        return hostId.Length==0 ? "" : members.FirstOrDefault(m=>m.UserId==hostId)?.TeamColor ?? "";
    }
    internal static string Note { get; private set; } = "";
    internal static DateTime UpdatedAt { get; private set; }

    /// <summary>可见页面共享同一份只读目录。网络与 JSON 解析均在工作线程运行。</summary>
    public static Task<IReadOnlyList<Member>> GetAsync(CancellationToken ct = default) =>
        current is { } cached ? Task.FromResult(cached.Members) : LoadAsync(false, ct);

    internal static Task<IReadOnlyList<Member>> LoadAsync(bool refresh, CancellationToken ct) =>
        Task.Run(async () =>
        {
            await Gate.WaitAsync(ct);
            try
            {
                if (!refresh && current is { } cached) return cached.Members;
                var stars = Read("members.json", "starInfo");
                var website = Read("allmembers.json", "rows");
                bool haveCache = stars.ValueKind == JsonValueKind.Object;
                if (haveCache) UpdatedAt = File.GetLastWriteTime(Cache("members.json"));
                if (refresh || !haveCache)
                {
                    var extraTask = FetchWebsite(ct);
                    try
                    {
                        var data = await Pocket.PostAsync("/user/api/v1/client/update/group_team_star", new JsonObject(), ct, "");
                        if (!HasItems(data, "starInfo")) throw new InvalidDataException("成员名单为空");
                        stars = data;
                        UpdatedAt = DateTime.Now;
                        Note = Save("members.json", stars) ? "" : "未能写入缓存";
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        Note = haveCache ? "同步失败，已恢复上次名单" : "仅官网名单，部分功能暂不可用";
                    }
                    var extra = await extraTask;
                    ct.ThrowIfCancellationRequested();
                    if (HasItems(extra, "rows"))
                    {
                        website = extra;
                        Save("allmembers.json", website);
                    }
                }

                var merged = Merge(stars, website);
                if (merged.Count == 0) throw new InvalidDataException("暂时无法获取成员信息，请检查网络后重试。");
                current = new(merged,WithOfficials(merged,stars));
                return merged;
            }
            finally { Gate.Release(); }
        }, ct);

    internal static bool Stale => DateTime.Now - UpdatedAt > TimeSpan.FromDays(1);

    internal static void ResetForTests()
    {
        current = null;
        UpdatedAt = default;
        Note = "";
    }

    private static bool HasItems(JsonElement data, string key) =>
        data.At(key) is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0;

    private static JsonElement Read(string file, string key)
    {
        try
        {
            if (File.Exists(Cache(file)))
            {
                var data = JsonElement.Parse(File.ReadAllBytes(Cache(file)));
                if (HasItems(data, key)) return data;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return default;
    }

    private static bool Save(string file, JsonElement data)
    {
        var path = Cache(file);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(AppState.DataFolder);
            try
            {
                File.WriteAllText(tmp, data.GetRawText());
                File.Move(tmp, path, true);
                return true;
            }
            finally { File.Delete(tmp); }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }

    private static async Task<JsonElement> FetchWebsite(CancellationToken ct)
    {
        foreach (var path in new[] { "json/allmembers_0.jsonp", "jsonp/allmembers.php?gid=00" })
        {
            try
            {
                var raw = await Website.GetStringAsync("https://h5.48.cn/resource/" + path, ct);
                var start = raw.IndexOf('{');
                var end = raw.LastIndexOf('}');
                if (start < 0 || end <= start) continue;
                var payload = JsonElement.Parse(raw.AsSpan(start, end - start + 1));
                if (HasItems(payload, "rows")) return payload;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
            {
                if (ct.IsCancellationRequested) break;
            }
        }
        return default;
    }

    private static readonly Dictionary<string, (string Short, string Full)> Corrections = new()
    {
        ["1544"] = ("ljr", ""), ["6745"] = ("ymj", ""), ["63575"] = ("yjy", ""),
        ["327563"] = ("cnx", ""), ["399673"] = ("zxw", ""), ["417324"] = ("wqn", "Wang QianNuo"),
        ["614734"] = ("rw", ""), ["614736"] = ("twr", ""), ["614750"] = ("lyh", "Liu YiHan"),
        ["677403"] = ("zx", "Zhang Xi"), ["711726"] = ("gwr", ""), ["64422010"] = ("xzy", ""),
        ["89653513"] = ("tsh", ""), ["135463881"] = ("yqy", ""), ["149356896"] = ("sy", ""),
        ["149356897"] = ("qkm", ""), ["161808451"] = ("zxt", ""), ["161808452"] = ("zxy", ""),
        ["167444520"] = ("yxg", "Yu XiGuo"), ["184156252"] = ("lyz", "Liang YunZhao"),
        ["407132"] = ("ln", ""), ["58785983"] = ("lty", "Lu TingYu")
    };

    private static string Clean(string value) => value.Trim() is "" or "0" or "-" ? "" : value.Trim();
    private static string Pick(params ReadOnlySpan<string?> values)
    {
        foreach (string? value in values)
            if (Clean(value ?? "") is { Length: > 0 } result) return result;
        return "";
    }

    // Keep a single representation across the room list, header and member cards.
    internal static string NormalizeTeamColor(string? value)
    {
        var hex = value?.Trim() ?? "";
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length is not (3 or 6)) return "";
        foreach (char ch in hex)
            if (!char.IsAsciiHexDigit(ch)) return "";
        return hex.Length == 6 ? hex : $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
    }

    private static string TeamKey(JsonElement row) => Clean(row.Str("teamId")).TrimStart('0');
    private static string Badge(JsonElement row) => Pick(row.Str("seineTeamBadge"), row.Str("teamBadge"));
    private static int Order(JsonElement row) => int.TryParse(row.Str("teamSort"), out var n) ? n : int.MaxValue;
    private static string GroupName(string group) =>
        group is "SNH" or "BEJ" or "GNZ" or "SHY" or "CKG" or "CGT" ? group + "48" : group;

    internal static string BirthdayKey(string raw)
    {
        if (raw.Length == 0) return "";
        var parts = raw.Trim().TrimEnd('日').Split(['-', '.', '/', '年', '月'], StringSplitOptions.TrimEntries);
        if (parts is [var shortDate] && shortDate.Length == 4 && shortDate.All(char.IsAsciiDigit))
            parts = [shortDate[..2], shortDate[2..]];
        if (parts.Length is not (2 or 3) || parts.Length == 3 && (parts[0].Length != 4 || !parts[0].All(char.IsAsciiDigit)) ||
            parts[^2].Length > 2 || parts[^1].Length > 2 || !int.TryParse(parts[^2], out int month) ||
            !int.TryParse(parts[^1], out int day) || month is < 1 or > 12 ||
            day < 1 || day > DateTime.DaysInMonth(2000, month)) return "";
        return $"{month:00}-{day:00}";
    }

    internal static string FormatPinyin(string raw)
    {
        if (!raw.Any(char.IsAsciiLetter)) return "";
        bool mixed = raw.Any(char.IsAsciiLetterUpper) && raw.Any(char.IsAsciiLetterLower);
        var words = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', mixed ? words : words.Select(word =>
            char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
    }
    private static string SiteGroup(JsonElement x) => x.Str("gid") switch
    {
        "10" => "10", "20" => "11", "30" => "12", "40" => "13",
        "50" => "14", "60" => "21", "70" => "15", _ => ""
    };
    private static string Key(string name) => name.Replace(" ", "").Replace("　", "");
    private static string SiteId(JsonElement star) => Regex.Match(star.Str("avatar"), @"zp_(\d+)\.jpg").Groups[1].Value;
    internal static string Photo(string sid) => string.IsNullOrEmpty(sid) || !sid.All(char.IsAsciiDigit)
        ? "" : "https://www.snh48.com/images/member/zp_" + sid + ".jpg";

    // 同一个人的官网 id 与口袋 userId 不同。依次按口袋 ID、头像、同团同名、姓名认领。
    internal static IReadOnlyList<Member> Merge(JsonElement data, JsonElement website)
    {
        var groups = data.At("groupInfo").Items().GroupBy(g => g.Str("groupId"))
            .ToDictionary(g => g.Key, g => g.First().Str("groupName"));
        var teams = new Dictionary<string, JsonElement>();
        var colors = new Dictionary<string, string>();
        // database.ts indexes the first nonempty team color by numeric team ID.
        foreach (var row in data.At("teamInfo").Items())
        {
            string key = TeamKey(row);
            if (key.Length == 0) continue;
            teams.TryAdd(key, row);
            if (NormalizeTeamColor(row.Str("teamColor")) is { Length: > 0 } color)
                colors.TryAdd(key, color);
        }
        var adjuncts = data.At("starAdjunctInfo").Items().Where(a => a.Str("status") == "1")
            .ToLookup(a => a.Str("userId"));
        var stars = data.At("starInfo").Items().Where(x => Clean(x.Str("userId")) != "")
            .DistinctBy(x => x.Str("userId")).ToArray();
        var pending = website.At("rows").Items().ToList();
        var matched = new Dictionary<string, JsonElement>();

        void Match(Func<JsonElement, string> primaryKey, Func<JsonElement, string> extraKey)
        {
            var index = stars.Where(s => !matched.ContainsKey(s.Str("userId"))).ToLookup(primaryKey, s => s.Str("userId"));
            pending.RemoveAll(item =>
            {
                var k = Clean(extraKey(item));
                if (k == "") return false;
                var id = index[k].FirstOrDefault(uid => !matched.ContainsKey(uid));
                return id != null && matched.TryAdd(id, item);
            });
        }
        Match(s => s.Str("userId"), s => s.Str("pocket_id"));
        Match(SiteId, s => s.Str("sid"));
        Match(s => Key(s.Str("realName")) + "|" + s.Str("groupId"), s => Key(s.Str("sname")) + "|" + SiteGroup(s));
        Match(s => Key(s.Str("realName")), s => Key(s.Str("sname")));

        string Mirror(JsonElement e) => Key(e.Str("sname")) + "|" + e.Str("pname");
        var duplicates = matched.Values.Select(Mirror).ToHashSet();
        var members = new List<Member>(stars.Length + pending.Count);
        foreach (var star in stars) Add(star, matched.GetValueOrDefault(star.Str("userId")));
        foreach (var extra in pending) if (duplicates.Add(Mirror(extra))) Add(default, extra);
        return members.AsReadOnly();

        void Add(JsonElement star, JsonElement extra)
        {
            string Field(string a, string b) => Pick(star.Str(a), extra.Str(b));
            var name = Field("realName", "sname");
            var gid = Pick(star.Str("groupId"), SiteGroup(extra));
            if (gid == "19") gid = "10";
            if (name == "" || gid is "20" or "22" or "80" or "81") return;
            var group = GroupName(Pick(groups.GetValueOrDefault(gid), star.Str("groupName"), extra.Str("gname")));
            var uid = Clean(star.Str("userId"));
            var tid = TeamKey(star);
            var team = teams.GetValueOrDefault(tid);
            var teamName = Pick(team.Str("teamName"), star.Str("teamName"), extra.Str("tname"));
            // Preserve Electron's teamInfo -> starInfo order. The website is an
            // additional fallback for members missing from the Pocket48 directory.
            if (!colors.TryGetValue(tid, out string? teamColor))
                teamColor = Pick(NormalizeTeamColor(star.Str("teamColor")),
                    NormalizeTeamColor(extra.Str("tcolor")), NormalizeTeamColor(extra.Str("gcolor")));
            var nickname = Field("nickname", "nickname");
            var fix = Corrections.GetValueOrDefault(uid);
            var abbr = Pick(fix.Short, Field("abbr", "abbr")).ToUpperInvariant();
            var pinyin = FormatPinyin(Pick(fix.Full, Field("pinyin", "pinyin")));
            var period = Field("periodName", "pname");
            var birthday = Field("birthday", "birth_day").Replace('.', '-');
            var joined = Field("joinTime", "join_day");
            var place = Field("birthplace", "birth_place");
            var roles = adjuncts[uid].Where(a => TeamKey(a) != tid && teams.ContainsKey(TeamKey(a)))
                .Select(a =>
                {
                    var key = TeamKey(a);
                    var target = teams[key];
                    var id = Pick(a.Str("groupId"), target.Str("groupId"));
                    return new TeamRole(GroupName(Pick(groups.GetValueOrDefault(id), target.Str("groupName"), a.Str("groupName"))),
                        target.Str("teamName"), key, colors.GetValueOrDefault(key) ?? "", Badge(target), Order(target));
                }).Where(r => r.Group.Length > 0 && r.Team.Length > 0).Distinct().ToArray();
            string sid = Pick(extra.Str("sid"), SiteId(star));
            var details = new List<string>();
            void Line(string label, string value) { if (value != "") details.Add($"{label}    {value}"); }
            Line("昵称", nickname);
            Line("期数", period);
            Line("兼任", string.Join("、", roles.Select(r => r.Group + " " + r.Team)));
            Line("加入", joined);
            Line("生日", birthday);
            Line("星座", Field("constellation", "star_sign_12"));
            Line("血型", Field("bloodType", "blood_type"));
            var height = Field("height", "height");
            Line("身高", height.Length > 0 && height.All(char.IsAsciiDigit) ? height + " cm" : height);
            Line("家乡", place);
            Line("特长", Field("specialty", "speciality"));
            Line("爱好", Field("hobbies", "hobby"));
            Line("公司", Clean(extra.Str("company")));
            Line("口袋 ID", uid);

            members.Add(new Member
            {
                Name = name, Nickname = nickname, Pinyin = pinyin, Abbr = abbr, UserId = uid,
                Group = group, GroupId = gid, TeamId = tid, Team = teamName, Assignments = roles,
                TeamColor = teamColor, TeamBadge = Badge(team), TeamOrder = Order(team),
                WebsiteRank = int.TryParse(extra.Str("ranking"), out int rank) && rank > 0 ? rank : 0,
                SiteNumber = int.TryParse(sid, out int number) && number > 0 ? number : int.MaxValue,
                Avatar = Pick(star.Str("avatar"), Photo(sid)),
                Photos = Enumerable.Range(1, 4).Select(i => Clean(star.Str($"fullPhoto{i}"))).Where(s => s.Length > 0).Distinct().ToArray(),
                Birthday = BirthdayKey(birthday), Period = period, Joined = joined,
                Status = int.TryParse(star.Str("status"), out var n) ? n : extra.Str("status") == "99" ? 1 : 3,
                Experience = Regex.Replace(Clean(extra.Str("experience")), @"<br\s*/?>", "\n", RegexOptions.IgnoreCase),
                Profile = string.Join("\n", details),
                Weibo = Clean(extra.ValueKind == JsonValueKind.Object ? extra.Str("weibo_uid") : star.Str("wbUid")),
                Search = Key(string.Join("|", name, pinyin, abbr, nickname, uid, period, teamName, group, place, sid))
            });
        }
    }
}
