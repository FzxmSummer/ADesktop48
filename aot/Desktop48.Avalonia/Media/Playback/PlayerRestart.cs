namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private async Task<Uri?> RenewStreamAsync(CancellationToken token)
    {
        if (Source.RenewAddress == null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try { return await Source.RenewAddress(timeout.Token).WaitAsync(timeout.Token); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static string ReconnectingText(long target) => Appearance.English
        ? $"Reconnecting at {Format(target)}…" : $"正在重新连接到 {Format(target)}…";

    private async Task RestartPlayer(bool renew = false)
    {
        Loading(_jump is { } pending
            ? ReconnectingText(pending.Target)
            : Ui.L("正在重新连接…"));
        _ticker.Stop();
        CloseLayer();
        _busy = true;
        using var restarting = _opening = new CancellationTokenSource();
        try
        {
            var token = restarting.Token;
            var release = ReleasePlayer();
            // Refresh only this broadcast, in parallel with native teardown.
            // A quality toggle doesn't require another detail request.
            var address = renew ? await RenewStreamAsync(token) : null;
            if (_closed || token.IsCancellationRequested) return;
            if (address != null && address != Source.Address)
            {
                Source = Source with { Address = address };
                ShowQualityMode();
            }
            if (!release.IsCompleted && (_jump != null || Source.Live || Source.HasQualityModes))
            {
                await Task.WhenAny(release,Task.Delay(900,token));
                if (_closed || token.IsCancellationRequested) return;
                if (!release.IsCompleted && Video.ReplaceStalledSurface(release))
                    _release = release = Task.CompletedTask;
            }
            await release.WaitAsync(TimeSpan.FromSeconds(5),token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) Finished(Ui.L("播放失败，请检查网络或刷新播放地址。"), true);
            return;
        }
        finally { _opening = null; _busy = false; }
        if (!_closed) await InitializePlayer();
    }
}
