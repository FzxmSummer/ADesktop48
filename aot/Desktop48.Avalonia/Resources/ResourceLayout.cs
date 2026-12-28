using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private static string TotalSize(SavedMedia[] items) => SizeLabel(items.Sum(f=>f.Bytes));

    private static string SizeLabel(long bytes)
    {
        return bytes switch
        {
            >= 1073741824 => $"{bytes/1073741824d:N2} GB",
            >= 1048576 => $"{bytes/1048576d:N1} MB",
            _ => $"{Math.Ceiling(bytes/1024d):N0} KB"
        };
    }

    private void UpdateTypes()
    {
        for (int i=0;i<types.Count;i++)
        {
            bool active = (int)kind == i;
            var (button,count)=types[i];
            button.Background = active ? Soft : Brushes.Transparent;
            count.Foreground = active ? Accent : Muted;
            button.Classes.Set("active",active);
        }
        changeView.Content = Symbol(ListMode ? Glyph.Grid : Glyph.List,19);
        string hint=ListMode ? T("切换到网格","Grid view") : T("切换到列表","List view");
        AutomationProperties.SetName(changeView,hint);
        ToolTip.SetTip(changeView,hint);
    }

    private void ToggleView()
    {
        int first = FirstVisible();
        lists[(int)kind] = !ListMode;
        UpdateTypes();
        Regroup(true,first);
        if(motion) Entrance.Animate(files,0,8,0,180,.46f);
    }

    private Control FileLine(SavedMedia file)
    {
        bool photo = file.Kind==FileKind.Photo;
        bool video=file.Kind==FileKind.Video;
        var art = new Border { Width=video ? 88 : 58, Height=video ? 54 : 46, CornerRadius=new CornerRadius(10), ClipToBounds=true,
            Background=Soft, Child=photo ? LocalPhotos.Thumbnail(file.FileName) :
                video ? LocalPhotos.Thumbnail(file.FileName,file) : Symbol(Glyph.MusicNote2,23,Accent,true) };
        var format = Path.GetExtension(file.FileName).TrimStart('.').ToUpperInvariant();
        var title = Column(Label(file.Title,14,Ink,true),Label($"{CommentTag(file)}{file.Category}   ·   {format}   ·   {file.Size}",12,Muted));
        var action = Row("Auto,*,Auto,Auto",art,title,Label($"{file.Date:yyyy-MM-dd  HH:mm}",12,Muted),
            Symbol(photo ? Glyph.Image : Glyph.Play,18,Accent,true));
        action.ColumnSpacing=14;
        var open=Tile(action,()=>Open(file));
        open.Name="OpenResource";
        BindDetails(open,file);
        open.Padding=new Thickness(7);
        open.BorderThickness=default;
        ToolTip.SetTip(open,file.FileName);
        AutomationProperties.SetName(open,(photo ? T("预览","Preview") : Ui.L("播放"))+" "+file.Title);
        var details = Tool(Glyph.MoreHorizontal,T("文件详情与分类","Details and group"),()=>Details(file));
        details.Name="ResourceDetails";
        details.BorderThickness=default;
        var row = Selecting ? Row("*,Auto",open,Tick(file)) : Row("*,Auto,Auto",open,details,DeleteButton(file));
        row.ColumnSpacing=3;
        return new Border { Child=row, BorderThickness=new Thickness(0,0,0,1), BorderBrush=DividerBrush,
            Padding=new Thickness(0,0,ScrollInset,4) };
    }
}
