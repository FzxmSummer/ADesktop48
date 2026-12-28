using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Desktop48.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private async void ConfirmBatchDelete()
    {
        if (!attached || !Selecting || sheet.IsOpen || preview!=null || recycling || savingMember) return;
        if (lastQuery!=query.Text) Filter();
        // Freeze just the visible selection. New downloads cannot join an open confirmation.
        var items=SelectedItems();
        if (items.Length==0) return;
        var filesLabel=Label(T($"已选 {items.Length} 个文件",$"{items.Length} selected")+"   ·   "+TotalSize(items),16,Ink,true);
        var list=Column();
        foreach (var file in items.Take(4))
        {
            var name=Label(Path.GetFileName(file.FileName));
            ToolTip.SetTip(name,file.FileName);
            list.Children.Add(Row("*,Auto",name,Label(file.Size,12,Muted)));
        }
        if (items.Length>4) list.Children.Add(Label(T($"另有 {items.Length-4} 个文件",$"{items.Length-4} more files"),13,Muted));
        var notice=Paragraph(T("文件可从 Windows 回收站还原。无法安全回收的文件将跳过。分类记录会一并清理。",
            "Files can be restored from the Windows Recycle Bin. Unavailable files will be skipped. Group records will be cleared."),Muted);
        if (items.Any(x=>x.HasComments))
            notice.Text+=T("关联的弹幕档案无法从回收站还原，如需保留请先导出。",
                " Saved comments cannot be restored from the Recycle Bin. Export them first if needed.");
        var status=Paragraph(T("正在检查文件…","Checking files…"),Muted);
        status.Name="BatchDeleteStatus";
        var bar=new ProgressBar { Minimum=0,Maximum=items.Length,Height=5,IsVisible=false };
        var confirm=Tool(Glyph.Delete,T("移至回收站","Move to Recycle Bin"),()=>{},true);
        confirm.Name="BatchDeleteConfirm";
        confirm.Content=Row("Auto,Auto",Symbol(Glyph.Delete,17,Skin.Risk),Label(T("移至回收站","Move to Recycle Bin"),13,Skin.Risk,true));
        confirm.IsEnabled=false;
        CancellationTokenSource? running=null;
        bool moving=false;
        var cancel=ActionButton(Ui.L("取消"),()=>
        {
            if (!moving) sheet.Close();
            else
            {
                running?.Cancel();
                status.Text=T("正在停止，已回收的文件将保留在回收站。","Stopping. Completed files will remain in the Recycle Bin.");
            }
        });
        cancel.Name="BatchDeleteCancel";
        var form=Column(filesLabel,list,new Border { Height=1,Background=DividerBrush },notice,bar,status,Row("*,Auto",cancel,confirm));
        form.Spacing=14;
        form.Margin=new Thickness(0,0,16,0);
        form.VerticalAlignment=VerticalAlignment.Top;
        form.DetachedFromVisualTree+=(_,_)=>running?.Cancel();
        sheet.Show(T("删除所选文件？","Delete selected files?"),form);
        cancel.Focus();

        var targets=new List<RecycleTarget>(items.Length);
        using (var inspection=running=new CancellationTokenSource())
        {
            var token=inspection.Token;
            IProgress<int> progress=new Progress<int>(n=>
            {
                if (running==inspection) status.Text=T($"正在检查 {n} / {items.Length}",$"Checking {n} / {items.Length}");
            });
            try
            {
                await Task.Run(()=>
                {
                    long next=Environment.TickCount64+200;
                    for (int i=0;i<items.Length;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (ResourceRecycle.Inspect(items[i]) is { } target) targets.Add(target);
                        if (Environment.TickCount64<next) continue;
                        progress.Report(i+1);
                        next=Environment.TickCount64+150;
                    }
                },token).WaitAsync(TimeSpan.FromSeconds(8+items.Length/50),token);
                if (token.IsCancellationRequested || !attached) return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                inspection.Cancel();
                status.Text=T("无法完成检查，未删除文件。请检查磁盘后重试。","Could not check files. Nothing was deleted. Check the drive and retry.");
                cancel.Content=T("关闭","Close");
                return;
            }
            finally { running=null; }
        }
        int skipped=items.Length-targets.Count;
        status.IsVisible=skipped>0;
        status.Text=T($"可回收 {targets.Count} 项，跳过 {skipped} 项。请检查文件占用、权限和磁盘格式。",
            $"{targets.Count} eligible, {skipped} skipped. Check file locks, permissions and disk format.");
        if (targets.Count==0) { cancel.Content=T("关闭","Close"); return; }
        confirm.IsEnabled=true;
        confirm.Click+=async (_,_) =>
        {
            if (!confirm.IsEnabled || !attached || !form.IsAttachedToVisualTree() || recycling || savingMember) return;
            using var job=running=new CancellationTokenSource();
            confirm.IsEnabled=false;
            cancel.Content=T("停止","Stop");
            moving=recycling=true;
            scan?.Cancel();
            UpdateSelection();
            bar.Maximum=targets.Count;
            bar.IsVisible=status.IsVisible=true;
            status.Text=T("正在移至回收站，关闭面板将停止。","Moving to Recycle Bin. Close to stop.");
            var report=new Progress<int>(n=>
            {
                if (running!=job || job.IsCancellationRequested) return;
                bar.Value=n;
                status.Text=T($"正在回收 {n} / {targets.Count}，关闭面板将停止。",$"Moving {n} / {targets.Count}. Close to stop.");
            });
            ResourceRecycle.BatchResult result;
            try { result=await ResourceRecycle.RunBatchAsync(targets,job.Token,report,simulatedRecycle); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                status.Text=T("回收操作中断，请检查回收站。","Interrupted. Check the Recycle Bin.");
                return;
            }
            finally
            {
                running=null;
                moving=recycling=false;
                bar.IsVisible=confirm.IsVisible=false;
                cancel.Content=T("关闭","Close");
                UpdateSelection();
                if (attached) Refresh();
            }
            int count=result.Moved.Count;
            foreach (var transfer in MediaHub.Transfers.Where(t=>t.Result!=null && result.Moved.Contains(t.Result)).ToArray())
                MediaHub.Forget(transfer);
            bool here=attached && form.IsAttachedToVisualTree();
            if (attached && count>0)
            {
                int anchor=FirstVisible();
                catalog=catalog.Where(x=>!result.Moved.Contains(x.FileName)).ToArray();
                Filter(anchor);
                if (here && count==items.Length && Selecting) SelectMode(false);
            }
            if (count==items.Length && result.IndexUpdated)
            {
                if (here) sheet.Close();
                return;
            }
            var summary=T($"已回收 {count} 项，未回收 {items.Length-count} 项。",$"{count} recycled, {items.Length-count} not recycled.");
            if (targets.Count>result.Processed) summary+=T("已停止。"," Stopped.");
            if (result.Processed>count) summary+=T("请检查文件是否更改或被占用。"," Check for changed or locked files.");
            if (!result.IndexUpdated) summary+=T("本地记录更新失败。"," Local records could not be updated.");
            if (here)
            {
                status.Text=summary;
                list.IsVisible=notice.IsVisible=false;
                filesLabel.Text=T("处理结果","Results");
            }
            else if (!StartupProbe.Active) AppState.Notify(summary);
        };
    }
}
