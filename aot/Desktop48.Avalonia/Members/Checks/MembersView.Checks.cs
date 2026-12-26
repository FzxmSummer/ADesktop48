using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Desktop48.Members;

public sealed partial class MembersView
{
    internal void PreviewProfiles(Control root,string path)
    {
        if (!StartupProbe.Preview) throw new InvalidOperationException();
        void WaitFor(Func<bool> ready)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                root.UpdateLayout();
                if (ready()) return;
                Thread.Sleep(20);
            } while (timer.ElapsedMilliseconds<12000);
            throw new TimeoutException("Directory preview not ready");
        }
        WaitFor(()=>cards.GetVisualDescendants().OfType<Image>().Count(i=>i.Source!=null)>3);
        void SettleImages()
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            WaitFor(()=>Images.PendingPreviewCount==0 || watch.ElapsedMilliseconds>=4500);
        }
        SettleImages();
        using var snapshot = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)root.Bounds.Width,(int)root.Bounds.Height));
        snapshot.Render(root);
        snapshot.Save(Path.Combine(path,"Directory.png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        var sample=cards.GetVisualDescendants().OfType<MemberSpotlight>().Skip(2).First();
        sample.Highlight(true);
        root.UpdateLayout();
        snapshot.Render(root);
        snapshot.Save(Path.Combine(path,"Hover.png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        sample.Highlight(false);
        var birthday=birthdayHost.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>b.Name=="BirthdayToggle");
        if (birthday!=null)
        {
            birthday.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SettleImages();
            snapshot.Render(root);
            snapshot.Save(Path.Combine(path,"Month.png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            birthday.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.UpdateLayout();
        }
        var person=visible.Select(c=>c.Person).Where(m=>m.Photos.Length>0 && m.HasAccount)
            .OrderByDescending(m=>ElectionArchive.History(m.UserId).Count()).First();
        Detail(person);
        WaitFor(()=>sheet.GetVisualDescendants().OfType<Image>().Any(i=>i.Name=="MemberPortrait" && i.Source!=null));
        SettleImages();
        void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.UpdateLayout();
        }
        var links=sheet.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="ProfileRank").ToArray();
        if (links.Length>0)
        {
            Click(links[^1]);
            Button? Find(string name)=>root.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>b.Name==name);
            WaitFor(()=>Find("RankTarget")?.Tag?.ToString()==person.UserId);
            SettleImages();
            snapshot.Render(root);
            snapshot.Save(Path.Combine(path,"Rank.png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Click(Find("RankTarget")!);
            WaitFor(()=>Find("RankProfile")!=null);
            Click(Find("RankProfile")!);
            WaitFor(()=>sheet.GetVisualDescendants().OfType<TextBlock>().Any(b=>b.Name=="MemberName" && b.Text==person.Name));
            SettleImages();
            File.WriteAllText(Path.Combine(path,"navigation.txt"),"PASS Public member profile → historical result → highlighted entry → same profile");
        }
    }

    internal void CheckWideMembers(Action<bool, string> check, Action layout, Action<string> save)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("Isolated profile required");
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
        }
        static Point Center(Control item, Control relativeTo) =>
            item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), relativeTo)!.Value;

        layout();
        var tiles = cards.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("memberTile"))
            .OrderBy(b => Center(b, cards).Y).ThenBy(b => Center(b, cards).X).Take(8).ToArray();
        check(cards.Bounds.Width is >= 2506 and <= 2510 && tiles.Length == 8 &&
            Center(tiles[^1], cards).X > cards.Bounds.Width * .89 &&
            Center(tiles[1], cards).X - Center(tiles[0], cards).X is >= 290 and <= 305 &&
            Center(tiles[0], cards).Y == Center(tiles[^1], cards).Y &&
            search.Bounds.Width >= 415 && filterButton.Bounds.Width >= 80 &&
            Math.Abs(Center(search, sheet).Y - Center(groups[0], sheet).Y) <= 2,
            "Wide member layout aligns controls on one line and spreads short team rows across the directory");
        check(TeamColumns(14, 13, false) == 8 && TeamColumns(18, 13, false) == 9 &&
            TeamColumns(32, 13, false) == 11 && TeamColumns(1, 13, false) == 8 &&
            TeamColumns(18, 10, false) == 10 && TeamColumns(18, 18, true) == 18,
            "Team grids balance wide rows without creating giant single-result buttons or adding a virtual row");
        check(columns == 20 && TeamColumns(8, columns, false) == 8 &&
            Enumerable.Range(14, 17).All(n =>
            {
                int span = TeamColumns(n, columns, false);
                return n <= columns ? span == n : Math.Abs(n - 2 * span) <= 1;
            }), "Maximized member rows spread eight portraits evenly and balance rosters from 14 to 30 people");
        Click(groups[^1]);
        Click(filterButton);
        check(visible.Length == 80 && sections.Length == 10 && sections.All(s => s.Title.Contains("48")) &&
            filters.IsEffectivelyVisible && cards.GetRealizedContainers().Count() < cards.ItemCount,
            "Wide all-member directory keeps filters accessible, groups named, and offscreen rows virtualized");
        save("People-library-wide");
        Click(filterButton);
        var toggle = birthdayHost.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BirthdayToggle");
        Click(toggle);
        var wall = birthdayHost.GetVisualDescendants().OfType<WrapPanel>().Single();
        check(wall.Children.Count > 0 && wall.Children.All(c => c.Bounds.Width >= 174 &&
            c.Bounds.Right <= wall.Bounds.Width + 1) && cards.Bounds.Height > 700,
            "Expanded birthday wall uses evenly spaced columns and leaves the member grid visible");
        save("People-birthdays-wide");
        Click(toggle);
        Click(statistics);
        var layer = sheet.Children[1];
        var charts = layer.GetVisualDescendants().OfType<StackPanel>().Where(x => x.Classes.Contains("memberChart")).ToArray();
        check(sheet.IsOpen && charts.Length == 4 && charts.All(c => c.Bounds.Width >= 275) &&
            Center(charts[0], sheet).X < Center(charts[2], sheet).X,
            "Wide statistics sheet shows four readable breakdowns in two columns");
        save("People-stats-wide");
        var scopePicker = layer.GetVisualDescendants().OfType<ComboBox>().First();
        check(Center(scopePicker, sheet).Y < 130 &&
            scopePicker.SelectedItem?.ToString() == Text("全部团体", "All groups"),
            "Statistics scope stays directly below the header and is distinct from the chart selection");
        scopePicker.SelectedIndex = 2;
        layout();
        check(layer.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "32"),
            "Changing the statistics group recomputes the summary without changing the underlying directory");
        sheet.Close();
        Click(groups[0]);
    }

    internal void CheckMembers(Action<bool, string> check, Action layout, Action<string> save)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("Isolated profile required");
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
        }
        check(Group == "SNH48" && sections.Length == 4 && visible.Length == 32 &&
            cards.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Lin Wanqing") &&
            sections[0].Title == "TEAM SII" && sections[0].Color.Color != sections[1].Color.Color,
            "Group tab shows separate team sections, matching colors and pinyin");
        var tileFace=cards.GetVisualDescendants().OfType<MemberSpotlight>().First();
        var start=tileFace.Bounds;
        for(int cycle=0;cycle<6;cycle++) tileFace.Highlight(cycle%2==0);
        tileFace.Highlight(true);
        layout();
        var highlighted=tileFace.Bounds;
        tileFace.Highlight(false);
        layout();
        check(start==highlighted && start==tileFace.Bounds && start.Width>0,
            "Repeated member hover and exit keep the card hit area fixed");
        Click(groups[1]);
        check(Group == "GNZ48" && sections.Length == 3 && visible.All(c => c.Person.Group == Group),
            "Switching to GNZ48 selects its active roster");
        search.Text = "linwan qing";
        Filter();
        layout();
        check(visible.Length == 1 && visible[0].Person.Name == "林晚晴" && sections[0].Title.Contains("SNH48"),
            "Pinyin search looks across groups and shows the matching group in the heading");
        search.Clear();
        Filter();
        layout();
        check(Group == "GNZ48" && visible.Length == 24, "Clearing the search restores the selected group");
        Click(groups[^1]);
        check(visible.Length == 80 && cards.GetRealizedContainers().Count() < cards.ItemCount,
            "All members uses virtualized team rows");
        Click(groups[0]);
        string[] original = sections.Select(s => s.Title).ToArray();
        Click(sorts[1]);
        check(original.SequenceEqual(sections.Select(s => s.Title)) &&
            sections[0].Entries[0].Person.Pinyin == "Lin Cheng", "Sorting by pinyin only reorders members within each team");
        Click(sorts[4]);
        check(currentSort == 4 && original.SequenceEqual(sections.Select(s => s.Title)), "Rank sorting preserves team order");
        Click(sorts[0]);
        int normal = columns;
        Click(densities[1]);
        check(columns > normal && compact && File.Exists(DensityFile), "Compact layout places more portraits per row and persists");
        save("People-compact");
        Click(densities[0]);
        check(columns == normal && !compact && !File.Exists(DensityFile), "Comfortable grid restores its original column count");
        var toggle = birthdayHost.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BirthdayToggle");
        Click(toggle);
        check(birthdayHost.GetVisualDescendants().OfType<WrapPanel>().Any(w => w.Children.Count > 0),
            "Birthday wall expands into clickable entries");
        var monthCards=birthdayHost.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="MonthCard").ToArray();
        var prefix=DateTime.Today.ToString("MM-",System.Globalization.CultureInfo.InvariantCulture);
        check(monthCards.Length>0 && monthCards.All(b=>b.Tag is string s && s.StartsWith(prefix,StringComparison.Ordinal)),
            "Greeting cards only show birthdays in the current month");
        Click(monthCards[0]);
        check(sheet.IsOpen && sheet.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="MemberName"),
            "Monthly greeting card opens the member profile");
        if(monthCards.Length>1)
        {
            Click(sheet.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="NextMember"));
            var next=sheet.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="MemberName");
            check(monthCards[1].GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==next.Text),
                "Next member inside a greeting follows the current month wall");
        }
        sheet.Close();
        layout();
        save("People-birthdays");
        Click(toggle);
        var firstName=sections[0].Entries[0].Person;
        Detail(firstName);
        layout();
        Button ProfileButton(string name)=>sheet.GetVisualDescendants().OfType<Button>().Single(b=>b.Name==name);
        string? CurrentName()=>sheet.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="MemberName").Text;
        Click(ProfileButton("NextMember"));
        check(CurrentName()==sections[0].Entries[1].Person.Name,"A member card follows the on-screen order");
        Click(ProfileButton("PreviousMember"));
        check(CurrentName()==firstName.Name && !ProfileButton("PreviousMember").IsEnabled,"The first profile disables previous navigation");
        sheet.Close();
        layout();
        var adjuncts = MemberDirectory.Merge(JsonElement.Parse("""
            {"groupInfo":[{"groupName":"SNH","groupId":10},{"groupName":"GNZ","groupId":12}],
             "teamInfo":[{"teamId":1,"teamName":"Team SII","teamColor":"8FD3F6","seineTeamBadge":"crest.png"},
                         {"teamId":5,"teamName":"Team G","teamColor":"6C9AE0"}],
             "starInfo":[{"realName":"示例","userId":700001,"teamId":5,"groupId":12,"status":1}],
             "starAdjunctInfo":[{"userId":700001,"teamId":1,"groupId":10,"status":1}]}
            """), default);
        var placements = MemberFilter.Cards(adjuncts);
        check(placements is [{ Adjunct: true, Role.Badge:"crest.png", Role.Group:"SNH48", Role.Color:"8FD3F6",
                Person.TeamColor:"6C9AE0" }, { Adjunct:false }] && adjuncts.Count == 1,
            "Active secondary assignments share the original profile and ring but carry their own team badge and section");
        var winner = ElectionArchive.Years[^1].Members.Single(e => e.Rank == 1);
        var person = new Member { Name = winner.Name, UserId = winner.UserId.ToString(), Status = 1 };
        var sample = MemberFilter.Cards([new Member { Name = "示例", Status = 1 }, person]);
        var ranked = MemberFilter.Sort(sample, 4);
        var tile = MemberButton(ranked[0], false, Skin.Accent);
        var plain = MemberButton(ranked[1], false, Skin.Accent);
        check(ranked[0].Person == person && AutomationProperties.GetName(tile)!.EndsWith("#1") &&
            !AutomationProperties.GetName(plain)!.Contains('#'), "Election results use exact IDs, with no ranks for unknown accounts");
        var last = ElectionArchive.Years.Reverse().SelectMany(y => y.Members.Select(m => (m, y.Year)))
            .DistinctBy(p => p.m.UserId).First(p => p.Year < ElectionArchive.Years[^1].Year && p.m.UserId > 0);
        var former = new Member { Name = last.m.Name, UserId = last.m.UserId.ToString() };
        var official = new Member { Name = winner.Name, UserId = person.UserId, WebsiteRank = 4 };
        check(ElectionArchive.Result(former) == (last.m.Rank, last.Year) && ElectionArchive.Result(official) == (4, 0),
            "Every member keeps their last published election result, while website ranks take precedence without an inferred year");
    }
}
