using System.Diagnostics;
using System.Text;
using Avalonia.Controls;

namespace Desktop48;

internal static class Sigua
{
    internal sealed class RuntimeMissing() : InvalidOperationException(
        "丝瓜网页授权需要 WebView2。也可使用验证码、密码或 Token 登录。");
    // OAuth codes travel only through a private, inherited pipe. No URI, token or password in argv.
    internal static async Task<string> AuthorizeAsync(Window owner, CancellationToken ct)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Cancel(object? sender, EventArgs args) => life.Cancel();
        owner.Closed += Cancel;
        using var helper = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Desktop48.Sigua.exe"))
            {
                UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.Unicode,
                Arguments = "--authorize"
            }
        };
        try
        {
            life.CancelAfter(TimeSpan.FromMinutes(5));
            life.Token.ThrowIfCancellationRequested();
            if (!helper.Start()) throw new InvalidOperationException("无法打开丝瓜授权页。");
            try
            {
                var code = await helper.StandardOutput.ReadToEndAsync(life.Token);
                await helper.WaitForExitAsync(life.Token);
                return helper.ExitCode switch
                {
                    0 when ValidCode(code) => code,
                    1 => throw new OperationCanceledException("已取消丝瓜登录。"),
                    2 => throw new RuntimeMissing(),
                    _ => throw new InvalidOperationException("丝瓜授权未完成，请检查网络后重试。")
                };
            }
            finally
            {
                if (!helper.HasExited)
                {
                    if (!helper.CloseMainWindow() || !helper.WaitForExit(200)) helper.Kill();
                }
            }
        }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException("无法启动授权组件，请确认已完整解压程序。", e); }
        finally { owner.Closed -= Cancel; }
    }

    internal static bool ValidCode(string code) => code.Length is > 0 and <= 1024 && !code.Any(char.IsControl) && !code.Any(char.IsWhiteSpace);
}
