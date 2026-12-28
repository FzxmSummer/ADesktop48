using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desktop48.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private void BindDetails(Button open,SavedMedia file)
    {
        if (Selecting) return;
        open.ContextRequested+=(_,e)=> { e.Handled=true; Details(file); };
        open.KeyDown+=(_,e)=>
        {
            if (e.Key==Key.F2 && e.KeyModifiers==KeyModifiers.None)
            { e.Handled=true; Details(file,true); }
        };
    }

    private async void Details(SavedMedia file,bool editName=false)
    {
        if (!attached || !shown.Contains(file) || recycling || savingMember) return;
        string path=file.FileName;
        string ext=Path.GetExtension(path);
        var art=new Border { Width=82,Height=66,CornerRadius=new CornerRadius(10),ClipToBounds=true,Background=Soft,
            Child=file.Kind switch { FileKind.Photo=>LocalPhotos.Thumbnail(path),
                FileKind.Video=>LocalPhotos.Thumbnail(path,file), _=>Symbol(Glyph.MusicNote2,26) } };
        var title=Paragraph(Path.GetFileName(path));
        title.FontWeight=FontWeight.SemiBold;
        title.FontSize=15;
        title.Name="ResourceFileName";
        var subtitle=Label($"{ext[1..].ToUpperInvariant()}   ·   {file.Size}",13,Muted);
        var name=new TextBox { Name="ResourceName",MaxLength=255-ext.Length,Text=Path.GetFileNameWithoutExtension(path) };
        ToolTip.SetTip(name,T("只改文件名，保留扩展名和所在目录。","Keeps the extension and containing folder."));
        var member=new TextBox { Name="ResourceMember",MaxLength=36,Text=file.Member,
            PlaceholderText=T("留空归入未分类","Leave blank for Unsorted") };
        var feedback=Paragraph("",Skin.Risk);
        feedback.Name="ResourceEditMessage";
        feedback.IsVisible=false;
        var rename=Tool(Glyph.Edit,T("重命名","Rename"),()=>{},true);
        rename.Name="ResourceRename";
        var group=Tool(Glyph.Edit,T("归类","Group"),()=>{},true);
        var header=Row("Auto,*,Auto",art,Column(title,subtitle),rename);
        var category=Row("92,*,Auto",Label(T("所属成员","Member"),13,Muted),Label(file.Category,14,Ink,true),group);
        var inputName=Row("*,Auto",name,Label(ext,14,Muted,true));
        var prompt=Label("",14,Ink,true);
        var save=Tool(Glyph.Checkmark,T("保存","Save"),()=>{},true,true);
        save.Name="ResourceEditSave";
        var cancel=ActionButton(Ui.L("取消"),()=>{});
        var editor=Column(prompt,inputName,member,feedback,Row("*,*",cancel,save));
        editor.IsVisible=false;
        editor.Spacing=9;
        var actions=Row("*,*,*",OpenDirectory(file),Tool(Glyph.ArrowExport,T("导出","Export"),()=>ExportSheet([file]),true),
            DeleteButton(file,true));
        var extra=Column();
        extra.Spacing=10;
        static Grid Fact(string label,string value) => Row("92,*",Label(label,13,Muted),Paragraph(value));
        var directory=Label(Path.GetDirectoryName(path) ?? "",13);
        ToolTip.SetTip(directory,path);
        var copy=Tool(Glyph.Copy,T("复制完整路径","Copy full path"),()=>{});
        copy.Click+=async (_,_) =>
        {
            if (StartupProbe.Active || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            try
            {
                await clipboard.SetTextAsync(path);
                copy.Content=Symbol(Glyph.Checkmark);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { AppState.Notify(T("无法复制路径。","Could not copy the path.")); }
        };
        var location=Row("92,*,Auto",Label(T("位置","Location"),13,Muted),directory,copy);
        static Border Divider()=>new() { Height=1,Background=DividerBrush,Margin=new Thickness(0,3) };
        var fields=Column(header,editor,actions,Divider(),category,extra,
            Fact(T("修改时间","Modified"),$"{file.Date:yyyy-MM-dd  HH:mm:ss}"),location);
        fields.Spacing=12;
        fields.VerticalAlignment=VerticalAlignment.Top;
        fields.Margin=new Thickness(0,0,16,0);
        RecycleTarget? identity=null;
        bool ready=false, busy=false;
        using var request=new CancellationTokenSource();
        void Stop(object? sender,VisualTreeAttachmentEventArgs e)=>request.Cancel();
        fields.DetachedFromVisualTree+=Stop;

        void Error(string message) { feedback.Text=message; feedback.IsVisible=true; }
        void Edit(bool naming)
        {
            if (busy) return;
            editor.IsVisible=true;
            inputName.IsVisible=naming;
            member.IsVisible=!naming;
            header.IsVisible=!naming;
            actions.IsVisible=category.IsVisible=feedback.IsVisible=false;
            rename.IsVisible=group.IsVisible=false;
            prompt.Text=naming ? T("重命名文件","Rename file") : T("所属成员","Member");
            save.IsEnabled=!naming || identity!=null;
            if (naming && ready && identity==null) Error(Unavailable());
            var input=naming ? name : member;
            input.Focus();
            input.SelectAll();
        }
        void CloseEditor()
        {
            if (busy) return;
            name.Text=Path.GetFileNameWithoutExtension(path);
            member.Text=file.Member;
            editor.IsVisible=false;
            header.IsVisible=category.IsVisible=actions.IsVisible=rename.IsVisible=group.IsVisible=true;
            (inputName.IsVisible ? rename : group).Focus();
        }
        static string Unavailable()=>T("文件已更改或无法编辑，请检查占用和权限。重命名仅支持本机 NTFS 固定盘上的普通文件。",
            "The file changed or cannot be edited. Check locks and permissions. Renaming requires a regular file on a local fixed NTFS drive.");
        rename.Click+=(_,_)=>Edit(true);
        group.Click+=(_,_)=>Edit(false);
        cancel.Click+=(_,_)=>CloseEditor();
        name.TextChanged+=(_,_)=>{ if (identity!=null && !busy) feedback.IsVisible=false; };
        member.TextChanged+=(_,_)=>{ if (!busy) feedback.IsVisible=false; };
        editor.KeyDown+=(_,e)=>
        {
            if (e.Key!=Key.Enter || e.KeyModifiers!=KeyModifiers.None || !save.IsEnabled) return;
            e.Handled=true;
            Save();
        };
        save.Click+=(_,_)=>Save();
        async void Save()
        {
            if (busy || savingMember || recycling || !save.IsEnabled || !save.IsAttachedToVisualTree()) return;
            bool naming=inputName.IsVisible;
            var text=(naming ? name : member).Text?.Trim() ?? "";
            if (naming && text.EndsWith(ext,StringComparison.OrdinalIgnoreCase) && text!=Path.GetFileNameWithoutExtension(path))
                text=text[..^ext.Length];
            if (text==(naming ? Path.GetFileNameWithoutExtension(path) : file.Member)) { CloseEditor(); return; }
            if (!naming && DownloadIndex.Clean(text)!=text)
            { Error(T("请填写成员名，或留空取消归类。","Enter a member name or leave blank.")); return; }
            if (naming && identity==null) { Error(Unavailable()); return; }
            busy=savingMember=true;
            editor.IsEnabled=false;
            feedback.IsVisible=false;
            try
            {
                if (!naming)
                {
                    if (!await Task.Run(()=>DownloadIndex.RegisterGroup([file],text)==1)) { Error(Unavailable()); return; }
                    if (editor.IsAttachedToVisualTree()) { selection[(int)file.Kind]=text; sheet.Close(); }
                    Refresh();
                    return;
                }
                RecycleTarget? next=null;
                var result=await Task.Run(()=>ResourceRecycle.Rename(identity!,text,out next));
                if (next==null)
                {
                    Error(result switch
                    {
                        RenameStatus.Exists=>T("该名称已被占用，请换一个文件名。","That name is already in use. Choose another."),
                        RenameStatus.Invalid=>T("请输入有效的文件名，不要包含路径或特殊字符。","Enter a valid file name without a path or reserved characters."),
                        _=>Unavailable()
                    });
                    return;
                }
                foreach (var task in MediaHub.Transfers) task.FollowRename(identity!,next);
                bool here=editor.IsAttachedToVisualTree();
                if (here)
                {
                    int index=Array.IndexOf(catalog,file);
                    if (index>=0)
                    {
                        catalog[index]=next.File;
                        Filter(FirstVisible());
                    }
                    sheet.Close();
                    if (shown.Contains(next.File))
                    {
                        savingMember=false;
                        Details(next.File);
                    }
                    else if (!StartupProbe.Active)
                        AppState.Notify(T("已改名，新文件名不匹配当前筛选。","Renamed. The new name is outside the current filter."));
                }
                if (result==RenameStatus.MetadataError && !StartupProbe.Active)
                    AppState.Notify(T("已改名，但本地记录未完全更新，请检查文件详情。","Renamed, but some local records could not be updated."));
                Refresh();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Error(T("无法保存，请检查文件及目录权限。","Unable to save. Check file and folder permissions."));
                Refresh();
            }
            finally { busy=savingMember=false; editor.IsEnabled=true; }
        }

        sheet.Show(T("文件详情","File details"),fields);
        if (editName) Edit(true);
        try
        {
            var ct=request.Token;
            identity=await Task.Run(()=>ResourceRecycle.Inspect(file),ct);
            if (ct.IsCancellationRequested) return;
            ready=true;
            if (editor.IsVisible && inputName.IsVisible)
            {
                save.IsEnabled=identity!=null;
                if (identity==null) Error(Unavailable());
            }
            var info=await Task.Run(()=>ResourceMetadata.ReadAsync(file,ct),ct);
            if (ct.IsCancellationRequested || info==null) return;
            void Add(string label,string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) extra.Children.Add(Fact(label,value));
            }
            Add(T("分辨率","Resolution"),info.Dimensions);
            Add(T("时长","Duration"),info.Duration);
            Add(T("视频","Video"),info.Video);
            Add(T("音频","Audio"),info.Audio);
            Add(T("平均码率","Avg. bitrate"),info.Bitrate);
            if (file.Kind!=FileKind.Photo) Add(T("弹幕","Comments"),file.HasComments ? T("已保存","Saved") : T("未保存","Not saved"));
            Add(T("创建时间","Created"),$"{info.Created:yyyy-MM-dd  HH:mm:ss}");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        finally { fields.DetachedFromVisualTree-=Stop; }
    }
}
