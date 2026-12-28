using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private void ExportSheet(SavedMedia[] items)
    {
        if (items.Length==0) return;
        var count=items.Count(x=>x.HasComments);
        var copy=new CheckBox { Content=T("复制原文件","Copy original files"),IsChecked=true };
        var folders=new CheckBox { Content=T("按成员 / 日期分目录","Group by member / date"),IsChecked=true };
        var manifest=new CheckBox { Content=T("文件清单  ·  CSV","File list  ·  CSV") };
        var format=new ComboBox { Name="ExportFormat",HorizontalAlignment=HorizontalAlignment.Stretch,
            ItemsSource=new[]{T("不导出弹幕","No comments"),T("SRT   ·   时间轴字幕","SRT   ·   Subtitles"),
                T("ASS   ·   飘屏弹幕","ASS   ·   Scrolling comments"),T("TXT   ·   带时间的文本","TXT   ·   Timed text"),
                T("JSON   ·   毫秒与正文","JSON   ·   Milliseconds and text")},SelectedIndex=0,IsEnabled=count>0 };
        var description=Paragraph(count==0 ?
            T("所选文件没有弹幕记录。可在设置中开启「随视频保存弹幕」，用于之后的下载和录制。",
              "No saved comments. Enable comment archiving in Settings for future downloads and recordings.") :
            T($"{count} 个文件有弹幕。仅需弹幕时，取消勾选「复制原文件」。",
              $"{count} with saved comments. Uncheck Copy original files for comments only."),Muted);
        var options=Column(copy,folders,manifest);
        if (items.Any(i=>i.Kind!=FileKind.Photo))
        {
            options.Children.Add(Label(T("弹幕格式","Comment format"),14,Ink,true));
            if (count>0) options.Children.Add(format);
            options.Children.Add(description);
        }
        options.Spacing=8;
        var hint=Paragraph(T("将在目标位置新建文件夹，保留原文件。同名文件自动编号。",
            "Creates a new folder. Duplicate names are numbered. Originals stay in place."),Muted);
        var start=Tool(Glyph.FolderOpen,T("选择位置并导出","Choose folder and export"),()=>{},true,true);
        start.Name="ExportStart";
        var progress=new ProgressBar { Minimum=0,Maximum=100,IsVisible=false,Height=5 };
        var status=Paragraph("",Muted);
        CancellationTokenSource? running=null;
        string? resultFolder=null;
        var stop=ActionButton(T("取消导出","Cancel export"),()=>running?.Cancel());
        var open=Tool(Glyph.FolderOpen,T("打开导出目录","Open export folder"),()=>
        {
            if (resultFolder!=null) AppState.OpenFolder(resultFolder);
        },true);
        stop.IsVisible=open.IsVisible=false;
        var form=Column(Label(T($"{items.Length} 个文件","Files · "+items.Length)+"   ·   "+TotalSize(items),15,Ink,true),
            options,hint,start,progress,status,stop,open);
        form.Spacing=13;
        form.DetachedFromVisualTree+=(_,_)=>running?.Cancel();
        start.Click+=async (_,_) =>
        {
            if (StartupProbe.Active || running!=null || TopLevel.GetTopLevel(this) is not { } top) return;
            var settings=new ExportOptions(copy.IsChecked==true,folders.IsChecked==true,manifest.IsChecked==true,
                (CommentFormat)Math.Max(format.SelectedIndex,0));
            if (!settings.Media && !settings.Manifest && settings.Comments==CommentFormat.None)
            { status.Text=T("请选择原文件、弹幕或清单。","Select files, comments or a manifest."); return; }
            using var job=running=new CancellationTokenSource();
            options.IsEnabled=start.IsEnabled=open.IsVisible=false;
            status.Text="";
            try
            {
                var pickedFolders=await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    { Title=T("选择导出目录","Export to"),AllowMultiple=false });
                if (pickedFolders.Count==0) return;
                using var folder=pickedFolders[0];
                if (!form.IsAttachedToVisualTree() || job.IsCancellationRequested) return;
                if (folder.TryGetLocalPath() is not { } path || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]))
                { status.Text=T("请选择本地或映射盘目录。","Choose a local or mapped folder."); return; }
                progress.Value=0;
                progress.IsVisible=stop.IsVisible=true;
                status.Text=T("导出中，关闭面板将停止。已完成的文件会保留。","Exporting. Closing stops the export and keeps completed files.");
                var report=new Progress<double>(value=>{ if (running==job) progress.Value=value; });
                var result=await Task.Run(()=>ResourceExport.Run(items,path,settings,report,job.Token));
                resultFolder=result.Folder;
                open.IsVisible=true;
                status.Text=T($"已导出 {result.Media} 个原文件、{result.Comments} 份弹幕","Exported {result.Media} originals and {result.Comments} comment files")
                    +(settings.Manifest ? T("及 CSV 清单"," and CSV manifest") : "")
                    +(result.Skipped>0 ? T($"。{result.Skipped} 项没有弹幕",$". No comments for {result.Skipped}") : "")
                    +(result.Errors>0 ? T($"。{result.Errors} 项出错，请检查源文件或磁盘空间。",$". {result.Errors} failed. Check files and free space.") : "");
            }
            catch (OperationCanceledException) { status.Text=T("导出已停止，已完成的文件已保留。","Stopped. Completed files were kept."); }
            catch (Exception e) when (e is not OutOfMemoryException)
            { status.Text=T("导出失败，请检查目录权限和剩余空间。","Check folder permissions and free space."); }
            finally
            {
                running=null;
                options.IsEnabled=start.IsEnabled=true;
                stop.IsVisible=progress.IsVisible=false;
            }
        };
        sheet.Show(T("导出资源","Export files"),form);
    }
}
