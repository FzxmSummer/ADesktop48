using System.Text.Json;

namespace Desktop48.Members;

// Called by --check-ui only. Tests use the isolated test profile and no player/network callbacks.
internal static class LibraryChecks
{
    public static void Run(Action<bool, string> check)
    {
        DirectoryChecks(check);
        FlagChecks(check);
    }

    private static void DirectoryChecks(Action<bool, string> check)
    {
        check(MembersView.ColumnsFor(934) == 7 && MembersView.ColumnsFor(1174) == 9 &&
              MembersView.ColumnsFor(1378) == 10 && MembersView.ColumnsFor(1500) == 11 &&
              MembersView.ColumnsFor(1800) == 14 && MembersView.ColumnsFor(1378, compact:true) == 14 &&
              MembersView.ColumnsFor(2508) == 20 && MembersView.ColumnsFor(2508, compact:true) == 27 &&
              MembersView.ColumnsFor(3200) == 25 && MembersView.ColumnsFor(3200, compact:true) == 34,
              "Member cards adapt from the minimum window to wide and capped full screen layouts");
        check(MembersView.ColumnsFor(1255, 10) == 10 && MembersView.ColumnsFor(1255, 9) == 9 &&
              MembersView.ColumnsFor(1249, 10) == 9 && MembersView.ColumnsFor(1260, 9) == 10,
              "Minor width jitter at a column boundary does not rebuild the member rows");
        check(MemberDirectory.BirthdayKey("2000年2月29日") == "02-29" &&
              MemberDirectory.BirthdayKey("1998.3.15") == "03-15" && MemberDirectory.BirthdayKey("0315") == "03-15" &&
              MemberDirectory.BirthdayKey("2/30") == "" && MemberDirectory.BirthdayKey("1998") == "",
              "Birthday wall accepts common date formats, preserves leap days, and ignores incomplete or invalid dates");
        check(MemberDirectory.FormatPinyin("  lin   wanqing ") == "Lin Wanqing" &&
              MemberDirectory.FormatPinyin("Liu  YiHan") == "Liu YiHan" && MemberDirectory.FormatPinyin("-") == "",
              "Pinyin keeps mixed case and normalizes spacing, casing and invalid placeholders");
        var pocket = JsonElement.Parse("""
            {"teamInfo":[{"teamId":11,"teamName":"TEAM A","teamColor":"  "},
                         {"teamId":"11","teamColor":"#12ab34"},{"teamId":11,"teamColor":"000000"},
                         {"teamId":12,"teamName":"TEAM B","teamColor":"#"}],
             "starInfo":[{"userId":101,"realName":"甲","teamId":"011","teamColor":"112233"},
                         {"userId":102,"realName":"乙","teamId":12,"teamColor":" #f09 "},
                         {"userId":103,"realName":"丙","teamId":13,"teamColor":"invalid"},
                         {"userId":104,"realName":"丁","teamId":14},
                         {"userId":105,"realName":"戊","teamId":15}]}
            """);
        var site = JsonElement.Parse("""
            {"rows":[{"pocket_id":"101","sname":"甲","tcolor":"ffffff"},
                     {"pocket_id":102,"sname":"乙","tcolor":"abcdef"},
                     {"pocket_id":103,"sname":"丙","tcolor":"#456","gcolor":"222222"},
                     {"pocket_id":104,"sname":"丁","tcolor":"0","gcolor":"000000"}]}
            """);
        var directory = MemberDirectory.Merge(pocket, site).ToDictionary(m => m.UserId);
        var rooms=MemberDirectory.WithOfficials(directory.Values.ToList(),JsonElement.Parse("""
            {"officialInfo":[{"userId":63,"realName":"袋王","avatar":"/mediasource/avatar/daiwang.jpg"},
             {"userId":101,"realName":"duplicate"},{"userId":"63","nickname":"duplicate"},{"userId":0,"nickname":"invalid"}]}
            """));
        check(rooms.Count==6 && rooms.Last() is { UserId:"63",Name:"袋王",Official:true,
              Avatar:"https://source.48.cn/mediasource/avatar/daiwang.jpg" } && !directory.ContainsKey("63") &&
              !rooms.Single(m=>m.UserId=="101").Official,"Official room identities are distinct from performers and use official avatars");
        check(directory.Count == 5 && directory["101"] is { Team:"TEAM A", TeamColor:"12ab34" } &&
            directory["102"].TeamColor == "ff0099",
            "Use first valid teamInfo color by numeric team ID, then starInfo before website colors");
        check(directory["103"].TeamColor == "445566" && directory["104"].TeamColor == "000000" &&
            directory["105"].TeamColor == "", "Website team and group fallback keeps black and leaves missing colors unset");
    }

    private static void FlagChecks(Action<bool, string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("An isolated test profile is required.");
        const string id = "9007199254740993";
        var old = MemberFlags.ReadFlags(JsonElement.Parse("""
            {"favorites":["101","101"],"blocked":["102"]}
            """));
        check(old.Favorites.SetEquals(["101"]) && old.Blocked.SetEquals(["102"]),
            "Existing Avalonia local favorites and blocks remain readable");
        using var import = new MemoryStream("""
            {"followedMemberIds":[9007199254740993,"09007199254740993",0,-1,null,"abc"],
             "blockedMemberIds":["9007199254740993"],"hiddenMemberIds":["42"],
             "memberTeamPromotions":[{"ownerId":"never-imported"}],"config":{"token":"never-imported"}}
            """u8.ToArray());
        var electron = MemberFlags.ReadImportAsync(import, default).GetAwaiter().GetResult();
        check(electron.Favorites.SetEquals([id]) && electron.Blocked.SetEquals([id]),
            "Electron member flags normalize numeric and string IDs without losing precision");
        var legacy = MemberFlags.ReadFlags(JsonElement.Parse("""{"hiddenMemberIds":["93"],"starInfo":[]}"""));
        check(legacy.Blocked.SetEquals(["93"]) && legacy.Favorites.Count == 0, "Legacy Electron hidden member migration");
        bool invalid = false;
        try { MemberFlags.ReadFlags(JsonElement.Parse("""{"config":{"token":"never-imported"}}""")); }
        catch (InvalidDataException) { invalid = true; }
        check(invalid, "Reject unrelated JSON instead of replacing the local lists");

        int changes = 0;
        void CountChanges() => changes++;
        MemberFlags.Changed += CountChanges;
        try
        {
            bool canceled = false;
            try { MemberFlags.MergeLocalAsync(electron, new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { canceled = true; }
            check(canceled && changes == 0 && !MemberFlags.IsLocalFollowed(id), "Canceled import leaves local flags untouched");
            bool Merge() => MemberFlags.MergeLocalAsync(electron, default).GetAwaiter().GetResult();
            bool added = Merge();
            check(added && !Merge() && changes == 1,
                "Local list imports merge idempotently and notify once");
            var saved = File.ReadAllText(Path.Combine(AppState.DataFolder, "member-flags.json"));
            var roundTrip = MemberFlags.ReadFlags(JsonElement.Parse(saved));
            check(roundTrip.Favorites.Contains(id) && roundTrip.Blocked.Contains(id) &&
                  !saved.Contains("never-imported"), "Only local follow and block IDs reach the local flag file");
            check(MemberFlags.IsFollowed(id) && MemberFlags.IsLocalFollowed(id) && !MemberFlags.IsPocketFollowed(id)
                && !MemberFlags.PocketReady && MemberFlags.PocketFollowIds.Length == 0,
                "Local follow cannot imply a Pocket48 friendship");
            var snapshot = MemberFlags.LocalFollowIds;
            Array.Clear(snapshot);
            check(MemberFlags.IsLocalFollowed(id), "Local follow snapshots are independent");
            MemberFlags.ToggleBlock(id);
            check(!MemberFlags.IsBlocked(id) && MemberFlags.IsLocalFollowed(id), "Unblocking preserves local follows");
            MemberFlags.ToggleLocalFollow(id);
            check(!MemberFlags.IsFollowed(id) && changes == 3, "Removing a local follow updates all subscribers");
        }
        finally { MemberFlags.Changed -= CountChanges; }
    }

    // Call after Avalonia initialization, before constructing any windows.
    internal static void AppearanceChecks(Action<bool, string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("An isolated test profile is required.");
        var path = Path.Combine(AppState.DataFolder, "appearance.json");
        var initial = Appearance.English;
        var pending = Appearance.NextEnglish;
        var dark = Appearance.Dark;
        var family = Appearance.Font.Name;
        var names = Appearance.FontNames();
        var alternate = names.FirstOrDefault(name => name != family && name is "Segoe UI" or "Arial")
            ?? names.FirstOrDefault(name => name != family);
        int changes = 0;
        void CountChanges() => changes++;
        Appearance.Changed += CountChanges;
        try
        {
            check(Appearance.SetLanguage(!pending) && Appearance.English == initial &&
                Appearance.NextEnglish == !pending && Appearance.Read(path).English == !pending && changes == 0,
                "Language applies only on next launch and does not trigger a live theme change");
            check(Appearance.SetDark(!dark) && Appearance.Dark == !dark && Appearance.Read(path).Dark == !dark &&
                Appearance.Read(path).English == !pending && changes == 1,
                "Light/dark switch notifies immediately and preserves pending language");
            check(alternate != null && Appearance.SetFont(alternate) && Appearance.Font.Name == alternate &&
                Appearance.Read(path).FontName == alternate && Appearance.Read(path).English == !pending && changes == 2,
                "Installed font change notifies immediately and persists alongside pending language");
            check(!Appearance.SetFont("file:///not-a-system-font") && changes == 2,
                "Reject non-system font sources");
        }
        finally
        {
            Appearance.Changed -= CountChanges;
            if (!Appearance.SetFont(family) || !Appearance.SetDark(dark) || !Appearance.SetLanguage(pending))
                throw new IOException("Could not restore the isolated appearance preferences.");
        }
    }
}
