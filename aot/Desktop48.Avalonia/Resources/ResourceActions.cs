using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desktop48.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    // Set only inside the isolated UI probe. ResourceRecycle independently enforces this.
    private Func<string, bool>? simulatedRecycle;

    private static Button OpenDirectory(SavedMedia file)
    {
        var open = Tool(Glyph.FolderOpen, Ui.L("打开目录"), () =>
        {
            if (StartupProbe.Active) return;
            try
            {
                if (Path.GetDirectoryName(file.FileName) is { } folder && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                    return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            AppState.Notify(T("无法打开此文件夹，请检查目录和权限。","Cannot open this folder. Check its location and permissions."));
        }, true);
        open.Name = "ResourceOpenFolder";
        return open;
    }

    private Button DeleteButton(SavedMedia file, bool details = false)
    {
        string title = T("删除文件","Delete file");
        var button = Tool(Glyph.Delete,title,() => ConfirmDelete(file),details);
        button.Name = details ? "ResourceDeleteDetails" : "ResourceDelete";
        AutomationProperties.SetName(button,$"{title}  {Path.GetFileName(file.FileName)}");
        if (details) button.Content = Row("Auto,Auto",Symbol(Glyph.Delete,17,Skin.Risk),Label(title,13,Skin.Risk,true));
        else
        {
            button.Content = Symbol(Glyph.Delete,17,Skin.Risk);
            button.Padding = new Thickness(5);
            button.BorderThickness = new Thickness(0);
        }
        return button;
    }

    private async void ConfirmDelete(SavedMedia file)
    {
        if (!attached || preview != null || !shown.Contains(file)) return;
        var name = Paragraph(Path.GetFileName(file.FileName));
        name.FontWeight = FontWeight.SemiBold;
        name.FontSize = 16;
        var path = new SelectableTextBlock
        {
            Name = "ResourceDeletePath", Text = file.FileName, TextWrapping = TextWrapping.Wrap,
            FontSize = 13, Foreground = Muted, LineHeight = 22
        };
        var message = Paragraph(T("正在检查文件…","Checking file…"),Muted);
        message.Name = "ResourceDeleteMessage";
        var cancel = ActionButton(Ui.L("取消"),() => sheet.Close());
        cancel.Name = "ResourceDeleteCancel";
        var confirm = ActionButton("",() => {});
        confirm.Name = "ResourceDeleteConfirm";
        confirm.IsEnabled = false;
        string action = T("移至回收站","Move to Recycle Bin");
        confirm.Content = Row("Auto,Auto",Symbol(Glyph.Delete,17,Skin.Risk),Label(action,13,Skin.Risk,true));
        AutomationProperties.SetName(confirm,action);
        var icon = new Border
        {
            Width = 78, Height = 64, ClipToBounds = true, CornerRadius = new CornerRadius(8), Background = Skin.Soft,
            Child = Symbol(file.Kind switch
                { FileKind.Photo => Glyph.Image, FileKind.Video => Glyph.VideoClip, _ => Glyph.MusicNote2 },25)
        };
        var fileInfo = Row("Auto,*",icon,Column(name,Label($"{file.Size}   ·   {file.Date:yyyy-MM-dd HH:mm:ss}",13,Muted)));
        fileInfo.ColumnSpacing = 14;
        fileInfo.Margin = new Thickness(0,10,0,0);
        var content = Column(fileInfo,path,OpenDirectory(file),new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0,6) },
            message,Row("*,Auto",cancel,confirm));
        content.Spacing = 14;
        content.VerticalAlignment = VerticalAlignment.Top;
        sheet.Show(T("删除这个文件？","Delete this file?"),content);
        cancel.Focus();

        void Error(string explanation)
        {
            message.Foreground = Skin.Risk;
            message.Text = explanation;
            confirm.IsEnabled = false;
            cancel.Content = T("关闭","Close");
            cancel.IsEnabled = true;
        }
        if (recycling || savingMember)
        {
            Error(T("上一项操作尚未结束，请稍后再试。","A change is in progress. Please try again shortly."));
            return;
        }

        // A fast metadata lookup can finish before the ScrollViewer has realized its content.
        // Populate this panel even then. Only a live, attached confirmation may start recycling.
        RecycleTarget? target;
        try
        {
            target = await Task.Run(() => ResourceRecycle.Inspect(file)).WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (TimeoutException)
        {
            Error(T("磁盘响应超时，未删除文件。请检查磁盘连接或占用情况后重试。",
                "Disk inspection timed out. Nothing was deleted. Check the drive and retry."));
            return;
        }
        if (!attached) return;
        if (target == null)
        {
            Error(T("无法安全回收此文件。仅支持本机 NTFS 固定盘上的普通文件。请检查文件是否已移动、被占用、只读或位于链接目录。",
                "Cannot safely recycle this file. Only regular files on a local fixed NTFS drive are supported. Check for moved, locked, read-only or linked files."));
            return;
        }
        if (file.Kind == FileKind.Photo) icon.Child = LocalPhotos.Thumbnail(file.FileName);
        message.Text = T("仅将上方这一个文件移至 Windows 回收站。可在回收站还原。若系统无法回收，操作将停止。",
            "Only this file will move to the Windows Recycle Bin, where it can be restored. If recycling is unavailable, the operation will stop.");
        if (file.HasComments)
            message.Text+=T("关联的弹幕档案无法从回收站还原，如需保留请先导出。",
                " Saved comments cannot be restored from the Recycle Bin. Export them first if needed.");
        message.Foreground = Ink;
        confirm.IsEnabled = true;
        confirm.Click += async (_,_) =>
        {
            if (!confirm.IsEnabled || !attached || !content.IsAttachedToVisualTree() || recycling || savingMember) return;
            recycling = true;
            confirm.IsEnabled = cancel.IsEnabled = false;
            message.Text = T("正在移至回收站…","Moving to Recycle Bin…");
            scan?.Cancel();
            RecycleResult result;
            try { result = await ResourceRecycle.RunAsync(target,simulatedRecycle); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { result = RecycleResult.Failed; }
            finally { recycling = false; }

            bool here = attached && content.IsAttachedToVisualTree();
            if (result is RecycleResult.Recycled or RecycleResult.IndexError)
            {
                MediaHub.ForgetFile(file.FileName);
                if (here) sheet.Close();
                if (attached)
                {
                    int anchor = FirstVisible();
                    catalog = catalog.Where(f => f.FileName != file.FileName).ToArray();
                    Filter(anchor);
                    stats.Text = T("已移至回收站","Moved to Recycle Bin") + "   ·   " + stats.Text;
                }
                if (result == RecycleResult.IndexError && !StartupProbe.Active)
                    AppState.Notify(T("文件已移至回收站，但分类记录未能更新，请检查本地数据目录权限。",
                        "The file was recycled. Its group record could not be updated. Check the app data folder permissions."));
            }
            else
            {
                string explanation = result == RecycleResult.Changed
                    ? T("文件已更改、移走或被占用，操作已取消。请刷新后重新确认。",
                        "The file changed, moved or is in use. The operation was cancelled. Refresh and confirm again.")
                    : T("Windows 未确认回收成功。请检查回收站、权限，或先关闭正在使用该文件的程序。不会尝试永久删除。",
                        "Windows could not confirm recycling. Check the Recycle Bin, permissions or apps using the file. No permanent delete will be attempted.");
                if (here) Error(explanation);
                else if (!StartupProbe.Active) AppState.Notify(explanation);
            }
            // Account for replacements and concurrent downloads, even after navigating away.
            if (attached) Refresh();
        };
    }
}
