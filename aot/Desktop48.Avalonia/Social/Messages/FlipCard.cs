using System.ComponentModel;
using System.Text.Json;
using Avalonia.Media;

namespace Desktop48.Social;

internal enum FlipStatus { Sent, Waiting, Answered, Withdrawn, Expired, Refunded, Declined }

// Direct-message history guarantees question/answer types, but not a status or a question ID.
// Keep only explicit evidence. Neither the message text nor its age describes a payment or reply.
internal sealed class FlipCard(string questionId, bool isAnswer, FlipStatus status = FlipStatus.Sent)
{
    internal string QuestionId { get; private set; } = questionId;
    internal bool IsAnswer { get; } = isAnswer;
    internal FlipStatus Status { get; private set; } = status;

    internal static FlipCard? Parse(string kind, JsonElement item, JsonElement content)
    {
        if (kind is not ("FLIPCARD_QUESTION" or "FLIPCARD_ANSWER")) return null;
        var id = content.Str("questionId");
        if (id.Length == 0) id = item.Str("questionId");
        if (id.Length is 0 or > 19 || id[0] == '0' || !id.All(char.IsAsciiDigit) || !long.TryParse(id, out _)) id = "";
        // Ignore numeric enums and transport status codes. They have no documented Q&A mapping.
        var state = ExplicitState(content) ?? ExplicitState(item, questionOnly: true) ?? FlipStatus.Sent;
        return new FlipCard(id, kind == "FLIPCARD_ANSWER", state);
    }

    private static FlipStatus? ExplicitState(JsonElement source, bool questionOnly = false)
    {
        static bool Flag(JsonElement value, string key) => value.At(key) switch
        {
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.String } field => string.Equals(field.GetString(), "true", StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        if (Flag(source, "isRefunded") || Flag(source, "refunded")) return FlipStatus.Refunded;
        if (Flag(source, "isWithdrawn") || Flag(source, "withdrawn") || Flag(source, "isRecalled") ||
            Flag(source, "recalled") || Flag(source, "isRevoked")) return FlipStatus.Withdrawn;
        if (Flag(source, "isExpired") || Flag(source, "expired")) return FlipStatus.Expired;
        if (Flag(source, "isDeclined") || Flag(source, "isRejected")) return FlipStatus.Declined;
        if (Flag(source, "isAnswered") || Flag(source, "answered") || Flag(source, "hasAnswer") ||
            Flag(source, "isReplied")) return FlipStatus.Answered;
        var status = State("questionStatusName") ?? State("questionStatus") ?? State("answerStatus");
        return questionOnly ? status : status ?? State("statusText") ?? State("statusName") ?? State("status");

        FlipStatus? State(string key) => source.At(key).Str().Trim().ToUpperInvariant() switch
        {
            "WITHDRAWN" or "RECALLED" or "REVOKED" or "已撤回" or "已撤销" => FlipStatus.Withdrawn,
            "ANSWERED" or "REPLIED" or "已回答" or "已回复" or "已翻牌" => FlipStatus.Answered,
            "EXPIRED" or "已过期" => FlipStatus.Expired,
            "REFUNDED" or "已退款" => FlipStatus.Refunded,
            "REJECTED" or "DECLINED" or "已拒绝" => FlipStatus.Declined,
            "WAITING" or "PENDING" or "WAITING_FOR_ANSWER" or "待回答" or "待翻牌" or "待回复" => FlipStatus.Waiting,
            _ => null
        };
    }

    internal void Update(FlipCard? latest, HashSet<string> answers)
    {
        if (latest is { IsAnswer:false } && (QuestionId.Length == 0 || latest.QuestionId.Length == 0 ||
                                             latest.QuestionId == QuestionId))
        {
            if (QuestionId.Length == 0) QuestionId = latest.QuestionId;
            if (latest.Status != FlipStatus.Sent && (latest.Status != FlipStatus.Waiting || Status == FlipStatus.Sent))
                Status = latest.Status;
        }
        if (Status is FlipStatus.Sent or FlipStatus.Waiting && QuestionId.Length > 0 && answers.Contains(QuestionId))
            Status = FlipStatus.Answered;
    }
}

internal sealed partial class RoomLine : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool HasStatus => Message.Flip is { IsAnswer:false };
    public string StatusText => !HasStatus ? "" : Ui.L(Message.Flip!.Status switch
    {
        FlipStatus.Waiting => "待回答",
        FlipStatus.Answered => "已回答",
        FlipStatus.Withdrawn => "已撤回",
        FlipStatus.Expired => "已过期",
        FlipStatus.Refunded => "已退款",
        FlipStatus.Declined => "已拒绝",
        _ => "已提问"
    });
    public string StatusTip => !HasStatus ? "" : Message.Flip!.Status switch
    {
        FlipStatus.Sent => Ui.L("会话中已有这条提问，暂无可确认的处理状态。"),
        FlipStatus.Answered => Ui.L("服务端已标记回答，或会话中有相同问题编号的回答。"),
        _ => Ui.L("翻牌状态来自会话记录。")
    };
    public IBrush StatusBrush => Message.Flip?.Status switch
    {
        FlipStatus.Answered or FlipStatus.Refunded => Skin.SelectedInk,
        FlipStatus.Expired or FlipStatus.Declined => Skin.Risk,
        FlipStatus.Waiting => Skin.Accent,
        _ => Skin.Muted
    };

    // The refresh page can contain a changed question already present in the deduplicated feed.
    // Look for answers across loaded pages, within this conversation only.
    internal static void SyncQuestionStatuses(IEnumerable<RoomLine> rows, IReadOnlyList<ChatMessage>? page = null)
    {
        Dictionary<string, FlipCard>? latest = null;
        if (page != null)
            foreach (var item in page)
                if (item.Flip is { IsAnswer:false } card && !item.Id.Contains(':'))
                    (latest ??= new(StringComparer.Ordinal))[item.Id] = card;
        HashSet<string> answers = new(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.Message.Flip is { IsAnswer:true, QuestionId.Length: > 0, Status: not FlipStatus.Withdrawn } answer)
                answers.Add(answer.QuestionId);
        foreach (var row in rows)
        {
            if (row.Message.Flip is not { IsAnswer:false } question) continue;
            var before = question.Status;
            question.Update(latest?.GetValueOrDefault(row.Message.Id), answers);
            if (before == question.Status) continue;
            row.PropertyChanged?.Invoke(row, new(nameof(StatusText)));
            row.PropertyChanged?.Invoke(row, new(nameof(StatusTip)));
            row.PropertyChanged?.Invoke(row, new(nameof(StatusBrush)));
        }
    }
}
