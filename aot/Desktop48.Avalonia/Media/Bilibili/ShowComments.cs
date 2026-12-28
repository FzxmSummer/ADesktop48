using System.Text;

namespace Desktop48.Media;

public partial class BiliView
{
    // The show feed and Bilibili use different IDs. Only consider the official rooms,
    // and require actual stage-name evidence even when the group ID matches.
    private static string NormalizeTitle(string value) =>
        new(value.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool Specific(string word) =>
        word.Length >= 2 && !word.All(char.IsDigit) &&
        !word.StartsWith("TEAM") && !Groups.ContainsValue(word) &&
        !(word.StartsWith('第') && word.EndsWith('场')) &&
        word is not ("公演" or "剧场" or "直播" or "剧场公演" or "特别公演" or "生日公演" or "联合公演" or
            "原创公演" or "剧目公演" or "上半场" or "下半场" or "首演" or "末场" or "巡演" or "NII" or "NIII" or "SII" or "HII");

    private static IEnumerable<string> StageNames(string title)
    {
        foreach (string part in title.Split('《').Skip(1))
        {
            int end=part.IndexOf('》');
            if (end<=0) continue;
            var name=NormalizeTitle(part[..end]);
            if (Specific(name) || name.Length==1 && char.IsLetter(name[0])) yield return name;
        }
    }

    private static long[] Candidates(Broadcast show)
    {
        int index=Array.IndexOf(FeedQuery.GroupIds,show.ShowGroup);
        string hints=NormalizeTitle(show.Group+show.FullTitle);
        var ids=Groups.Where(pair=>index>0 ? pair.Value==FeedQuery.GroupNames[index] : hints.Contains(pair.Value))
            .Select(pair=>pair.Key).ToArray();
        if (ids.Length>0) return ids;
        long byTeam=NormalizeTitle(show.Group) switch
        {
            "TEAMSII" or "TEAMNII" or "TEAMHII" or "TEAMX"=>63727,
            "TEAMB" or "TEAME" or "TEAMJ"=>383045,
            "TEAMNIII" or "TEAMG" or "TEAMZ"=>391199,
            "TEAMK"=>6015846,
            _=>0
        };
        return byTeam>0 ? [byTeam] : Groups.Keys.ToArray();
    }

    internal static long PickStage(Broadcast show, IEnumerable<(long Official,Room Room)> rooms)
    {
        if (!show.IsLive || !show.IsShow) return 0;
        string[] titles=[show.Title,show.Host];
        var names=titles.SelectMany(StageNames).Distinct().ToArray();
        var phrases=titles.SelectMany(t=>t.Split(" ·：:、，,/|【】()（）-《》".ToCharArray(),StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeTitle).Where((p,i)=>Specific(p) && (i==0 || p.Length>=4))).Distinct().ToArray();
        var candidates=Candidates(show);
        long match=0;
        foreach (var (id,room) in rooms)
        {
            if (!candidates.Contains(id) || !room.Live || room.Unknown || room.Rerun) continue;
            var title=NormalizeTitle(room.Title);
            var named=StageNames(room.Title).ToArray();
            // A one-character name such as 《域》 is safe only as an exact named stage.
            bool matches=names.Length>0 && named.Length>0
                ? names.Intersect(named).Any()
                : (names.Length>0 ? names : phrases).Any(p=>p.Length>=2 && title.Contains(p));
            if (!matches) continue;
            if (match!=0 && match!=room.Id) return 0;
            match=room.Id;
        }
        return match;
    }

    internal static async Task<long> FindStage(Broadcast show,CancellationToken ct,bool waitForStart=true)
    {
        var ids=Candidates(show);
        async Task<(long Official,Room Room)?> Lookup(long id)
        {
            try { return (id,await BiliLiveApi.RoomAsync(id,null,ct)); }
            catch (BiliLiveApi.Problem) { return null; }
        }
        foreach (int delay in waitForStart ? new[]{0,8000,16000,32000,48000} : [0])
        {
            await Task.Delay(delay,ct);
            var results=await Task.WhenAll(ids.Select(Lookup));
            if (results.All(r=>r==null)) throw new BiliLiveApi.Problem(BiliLiveApi.ConnectionError);
            long room=PickStage(show,results.Where(r=>r.HasValue).Select(r=>r.GetValueOrDefault()));
            if (room>0) return room;
        }
        return 0;
    }
}
