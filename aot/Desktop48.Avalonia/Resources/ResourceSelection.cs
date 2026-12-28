using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.VisualTree;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private readonly HashSet<string> picked=new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock pickedCount=Label("",13,Accent,true);
    private readonly CheckBox all=new() { Name="ResourceAll",Content=T("全选","All") };
    private readonly Button select,groupFiles,deleteSelected,export;
    private readonly Grid bulk;
    private bool Selecting => bulk.IsVisible;
    private long pickedSize;

    private void SelectMode(bool enabled)
    {
        bulk.IsVisible=enabled;
        select.Content=Row("Auto,Auto",Symbol(enabled ? Glyph.Dismiss : Glyph.CheckmarkCircle),
            Label(enabled ? T("完成","Done") : T("批量选择","Select")));
        AutomationProperties.SetName(select,enabled ? T("完成","Done") : T("批量选择","Select"));
        ToolTip.SetTip(select,enabled ? T("退出选择   Esc","Exit selection   Esc") : T("批量归类、删除或导出   Ctrl+A","Group, delete or export   Ctrl+A"));
        picked.Clear();
        pickedSize=0;
        UpdateSelection();
        Regroup(true,FirstVisible());
    }

    private SavedMedia[] SelectedItems() => shown.Where(x=>picked.Contains(x.FileName)).ToArray();

    private void SelectAll()
    {
        picked.Clear();
        pickedSize=0;
        if (all.IsChecked==true)
            foreach (var file in shown)
            {
                picked.Add(file.FileName);
                pickedSize+=file.Bytes;
            }
        UpdateSelection();
    }

    private void Toggle(SavedMedia item)
    {
        if (!Selecting) return;
        if (picked.Add(item.FileName)) pickedSize+=item.Bytes;
        else { picked.Remove(item.FileName); pickedSize-=item.Bytes; }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        all.IsEnabled=shown.Length!=0 && !recycling;
        all.IsChecked=picked.Count!=0 && picked.Count==shown.Length;
        pickedCount.Text=T($"已选 {picked.Count} 项",$"{picked.Count} selected")+"  ·  "+SizeLabel(pickedSize);
        deleteSelected.IsEnabled=export.IsEnabled=groupFiles.IsEnabled=picked.Count>0 && !recycling;
        foreach (var box in files.GetVisualDescendants().OfType<CheckBox>())
            if (box.Tag is SavedMedia f) box.IsChecked=picked.Contains(f.FileName);
    }

    private CheckBox Tick(SavedMedia file)
    {
        var box=new CheckBox { Name="PickResource",Tag=file,IsChecked=picked.Contains(file.FileName),
            VerticalAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(box,file.Title);
        box.Click+=(_,_)=>Toggle(file);
        return box;
    }

    private static string CommentTag(SavedMedia file) => file.HasComments ? T("弹幕  ·  ","Chat  ·  ") : "";

    private void GroupFiles()
    {
        var items=SelectedItems();
        if (items.Length==0) return;
        var member=new TextBox { Name="BatchMember",MaxLength=36,PlaceholderText=T("留空归入未分类","Leave blank for Unsorted") };
        var feedback=Paragraph("",Muted);
        var save=Tool(Glyph.Checkmark,T("保存归类","Save group"),()=>{},true,true);
        save.Name="SaveBatchGroup";
        save.Click+=async (_,_) =>
        {
            if (savingMember || recycling || !save.IsAttachedToVisualTree()) return;
            var text=member.Text?.Trim() ?? "";
            if (text.Length>0 && DownloadIndex.Clean(text)!=text)
            { feedback.Text=T("请填写成员名，或留空取消归类。","Enter a member name or leave blank."); return; }
            savingMember=true;
            save.IsEnabled=false;
            try
            {
                int count=await Task.Run(()=>DownloadIndex.RegisterGroup(items,text));
                if (save.IsAttachedToVisualTree())
                {
                    if (count==items.Length)
                    {
                        selection[(int)kind]=text;
                        sheet.Close();
                        SelectMode(false);
                    }
                    else feedback.Text=T($"已更新 {count} 项，部分文件无法写入分类。",$"Updated {count}. Some files could not be grouped.");
                }
                if (count>0) DownloadIndex.NotifyChanged();
            }
            finally { savingMember=false; save.IsEnabled=true; }
        };
        var form=Column(Label(T("成员","Member"),14,Ink,true),member,
            Paragraph(T($"将 {items.Length} 个文件归入同一成员。只修改本地分类，文件名和位置保持不变。",
                $"Group {items.Length} files under one member. Files stay in place."),Muted),save,feedback);
        form.Spacing=12;
        sheet.Show(T("批量归类","Group files"),form);
    }
}
