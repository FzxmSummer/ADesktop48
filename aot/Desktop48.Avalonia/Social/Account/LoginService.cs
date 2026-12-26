using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

internal static class LoginService
{
    internal sealed record LinkedAccount(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static (string phone, string area) Phone(string phone, string area)
    {
        area = area.Trim().TrimStart('+');
        phone = phone.Trim();
        if (area.Length is < 1 or > 4 || !area.All(char.IsAsciiDigit))
            throw new ArgumentException("请输入正确的国家或地区代码。");
        if (phone.Length is < 4 or > 15 || !phone.All(char.IsAsciiDigit) || area == "86" && phone.Length != 11)
            throw new ArgumentException(area == "86" ? "请输入 11 位手机号。" : "请输入正确的手机号。");
        return (phone, area);
    }

    internal static async Task<JsonElement> SendSmsAsync(string phone, string area, string? answer, CancellationToken ct)
    {
        (phone, area) = Phone(phone, area);
        var payload = new JsonObject { ["mobile"] = phone, ["area"] = area };
        if (answer != null)
        {
            if (string.IsNullOrWhiteSpace(answer)) throw new ArgumentException("请先回答验证问题。");
            payload["answer"] = answer.Trim();
        }
        else
        {
            payload["businessCode"] = 1;
            payload["intelligenceToken"] = "";
        }
        try { await Pocket.PostAsync("/user/api/v2/sms/send_sms", payload, ct, ""); }
        catch (PocketException ex) when (ex.Status == 2001)
        {
            int from = ex.Message.IndexOf('{'), to = ex.Message.LastIndexOf('}');
            if (from >= 0 && from < to)
            {
                try
                {
                    var challenge = JsonElement.Parse(ex.Message[from..(to + 1)]);
                    if (challenge.Str("question").Length > 0) return challenge;
                }
                catch (JsonException) { }
            }
            throw;
        }
        return default;
    }

    internal static async Task SignInAsync(int mode, string mobile, string area, string secret,
        bool remember, CancellationToken ct)
    {
        secret = secret.Trim();
        string token;
        if (mode == 2)
        {
            token = secret;
            if (token.Length == 0 || token.Any(char.IsControl))
                throw new ArgumentException("请输入有效的口袋48 Token。");
        }
        else
        {
            (mobile, area) = Phone(mobile, mode == 0 ? area : "86");
            var payload = new JsonObject { ["deviceToken"] = "" };
            if (mode == 0)
            {
                if (secret.Length == 0) throw new ArgumentException("请输入验证码。");
                payload["loginType"] = "MOBILE_SMS_CODE";
                payload["mobileCodeLogin"] = new JsonObject { ["mobile"] = mobile, ["area"] = area, ["code"] = secret };
            }
            else
            {
                if (secret.Length == 0) throw new ArgumentException("请输入密码。");
                payload["loginType"] = "MOBILE_PWD";
                payload["loginMobile"] = new JsonObject { ["mobile"] = mobile, ["pwd"] = Account.PasswordPayload(secret) };
                payload["intelligenceToken"] = "";
            }
            var response = await Pocket.PostAsync("/user/api/v2/login/app/app_login", payload, ct, "");
            token = response.Str("token");
            if (token.Length == 0) throw new InvalidOperationException("登录响应中缺少凭据，请重试。");
        }
        var profile = await Account.ProfileAsync(token, ct);
        ct.ThrowIfCancellationRequested();
        Account.Activate(token, profile, remember);
    }

    internal static async Task<(string Summary, LinkedAccount[] Options)> ProfileAsync(CancellationToken ct)
    {
        string token = Account.Token;
        var profile = await Account.ProfileAsync(token, ct);
        ct.ThrowIfCancellationRequested();
        if (token != Account.Token) throw new InvalidOperationException("账号已切换，请刷新后重试。");
        var user = Account.UserRecord(profile);
        var id = user.Str("userId", "id");
        var name = user.Str("nickname", "nickName", "userName");
        if (name.Length > 0 && name != Account.Name) Account.Activate(token, profile, Account.Remembered);
        var summary = string.Join("  ·  ", new[] { id, user.Str("signature", "sign") }.Where(x => x.Length > 0));
        var info = user.At("bigSmallInfo");
        var options = info.At("smallUserInfo").Items().Prepend(info.At("bigUserInfo"))
            .Select(x => new LinkedAccount(x.Str("userId", "id"), x.Str("nickname", "nickName", "userName")))
            .Where(x => x.Id.Length > 0 && x.Id != id)
            .DistinctBy(x => x.Id).ToArray();
        return (summary, options);
    }

    internal static async Task SwitchAsync(LinkedAccount? target, CancellationToken ct)
    {
        if (target == null) throw new ArgumentException("请先选择要切换的账号。");
        var token = Account.Token;
        var data = await Pocket.PostAsync("/user/api/v1/bigsmall/switch/user",
            new JsonObject { ["toUserId"] = Account.ApiId(target.Id), ["token"] = token }, ct, token);
        ct.ThrowIfCancellationRequested();
        var user = Account.UserRecord(data);
        var next = user.Str("token");
        if (Account.Token != token || user.Str("userId", "id") != target.Id || next.Length == 0)
            throw new InvalidOperationException("账号切换未得到确认，请刷新后重试。");
        Account.Activate(next, data, Account.Remembered);
    }

    internal static async Task<string> CheckInAsync(CancellationToken ct)
    {
        var data = await Pocket.PostAsync("/user/api/v1/checkin", new JsonObject(), ct);
        ct.ThrowIfCancellationRequested();
        return $"签到成功，连续 {data.Num("days")} 天。经验 +{data.Num("addExp")}，鸡腿 +{data.Num("addMoney")}。";
    }
}
