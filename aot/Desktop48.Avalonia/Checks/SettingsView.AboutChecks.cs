using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Desktop48;

public sealed partial class SettingsView
{
    internal void CheckAbout(Action<bool, string> check, Action layout, Action<string> save)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        T Named<T>(string name) where T : Control =>
            this.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        void Click(string name)
        {
            Named<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
        }
        var home = Named<ComboBox>("StartupPage");
        var before = (home.SelectedIndex, AppState.Settings.Home);
        check(Named<ScrollViewer>("AboutScroll").Content == null &&
            Named<Border>("ActiveModeBadge").Child is TextBlock badge && badge.Text == "Native AOT",
            "Settings labels the runtime and defers the About page until requested");
        Click("AboutTab");
        var about = Named<ScrollViewer>("AboutScroll");
        save("About");
        check(about.IsEffectivelyVisible && !Named<ScrollViewer>("PreferencesScroll").IsVisible &&
            AppVersion.Length > 0 && about.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "v" + AppVersion),
            "About shows the running version");
        var titles = about.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text).ToArray();
        check(!about.GetVisualDescendants().OfType<Button>().Any(b => b.Tag is Uri) &&
            new[] { "ADesktop48","FzxmSummer/Desktop48.app","mirtu-ko/Desktop48.app","Jarvay/desktop48","yk1z/yaya_msg","48archive" }
                .All(s=>titles.Contains(s)) && titles.Any(t=>t?.Contains(SourceRevision[..8])==true),
            "Offline project tiles retain all credits and source revision without web links");
        check(about.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Text("参考项目致谢", "Project credits")) &&
            about.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("LGPL-2.1-or-later") == true) &&
            Named<Button>("BundledNotices").IsVisible, "Localized project credits and component notices are available offline");
        var sites=Named<Grid>("AboutSites");
        check(sites.Children.Count==9 && sites.GetVisualDescendants().OfType<Image>().Count(t=>t.Source!=null)==3 &&
            sites.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count(t=>t.Data!=null)==4,
            "Nine local About tiles include three embedded logos and four original SVG paths");
        Click("AboutSummary");
        check(!sites.IsEffectivelyVisible,"About folds all details");
        Click("AboutSummary");
        check(sites.IsEffectivelyVisible,"About restores the same cards without reloading");
        about.ScrollToEnd();
        save("About-licenses");
        Click("ShowOriginalLicense");
        var original = Named<SelectableTextBlock>("OriginalLicense");
        check(original.IsEffectivelyVisible && original.Text?.Contains("Copyright (c) 2026 Zack") == true &&
            original.Text.Contains("Permission is hereby granted") && original.Text.Contains("THE SOFTWARE IS PROVIDED"),
            "The complete bundled original MIT notice opens inside Settings");
        save("About-MIT");
        Click("ShowOriginalLicense");
        about.ScrollToHome();
        Click("PreferencesTab");
        check(!about.IsVisible && !original.IsVisible && Named<ScrollViewer>("PreferencesScroll").IsEffectivelyVisible &&
            home == Named<ComboBox>("StartupPage") && before == (home.SelectedIndex, AppState.Settings.Home),
            "Returning from About keeps the settings controls and startup preference intact");
    }
}
