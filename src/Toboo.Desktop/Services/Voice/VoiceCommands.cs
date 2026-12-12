namespace Toboo.Desktop.Services;

internal enum VoiceCommand { None, DisableWake, EndConversation, StartFollow, StopFollow }

internal static class VoiceCommands
{
    private static readonly string[] StartVerbs = ["打开", "开启", "启动", "开始", "启用"];
    private static readonly string[] StopVerbs = ["关闭", "关掉", "关了", "关", "停止", "停用", "停掉", "停", "结束", "退出", "暂停"];
    private static readonly string[] PolitePrefixes = ["麻烦你帮我", "麻烦你", "麻烦", "请帮我", "请你", "帮我", "请"];
    private static readonly Dictionary<string, VoiceCommand> Phrases = BuildPhrases();

    internal static VoiceCommand Match(string text)
    {
        var command = Phrases.GetValueOrDefault(CommandText(text));
        return command == VoiceCommand.StartFollow && (text.Contains('？') || text.Contains('?'))
            ? VoiceCommand.None : command;
    }

    internal static bool SupportsCorrection(string original, string corrected, VoiceCommand command)
    {
        // Only an explicit command in the original transcript can start motion.
        if (command is VoiceCommand.StartFollow or VoiceCommand.None) return false;
        var source = CommandText(original);
        var target = CommandText(corrected);
        return StopVerbs.Any(verb => source.StartsWith(verb, StringComparison.Ordinal))
            && TranscriptCorrection.IsConservative(source, target);
    }

    internal static string FollowText(VoiceCommand command) =>
        command == VoiceCommand.StartFollow ? "打开摄像机跟随" : "关闭摄像机跟随";

    private static string CommandText(string text)
    {
        var phrase = string.Concat(text.Where(c => !char.IsWhiteSpace(c))).TrimEnd('。', '！', '？', '.', '!', '?', '，', ',');
        var prefix = PolitePrefixes.FirstOrDefault(prefix => phrase.StartsWith(prefix, StringComparison.Ordinal));
        if (prefix is not null) phrase = phrase[prefix.Length..].TrimStart('，', ',');
        if (phrase.EndsWith('吧')) phrase = phrase[..^1];
        if (phrase.EndsWith("一下", StringComparison.Ordinal)) phrase = phrase[..^2];
        return phrase;
    }

    private static Dictionary<string, VoiceCommand> BuildPhrases()
    {
        var phrases = new Dictionary<string, VoiceCommand>(StringComparer.Ordinal);
        void Add(VoiceCommand command, string[] verbs, string[] subjects)
        {
            foreach (var verb in verbs)
                foreach (var subject in subjects)
                    phrases.Add(verb + subject, command);
        }

        string[] followSubjects = ["跟随", "跟踪", "实物跟随", "人脸跟随", "人脸跟踪", "云台跟随", "云台跟踪",
            "摄像机跟随", "摄像机跟踪", "摄像头跟随", "摄像头跟踪"];
        Add(VoiceCommand.StartFollow, StartVerbs, followSubjects);
        Add(VoiceCommand.StopFollow, StopVerbs, [.. followSubjects, "摄像机跟谁", "摄像机根随", "摄像头跟谁", "摄像头根随"]);
        Add(VoiceCommand.DisableWake, ["关闭", "关掉", "关了", "关", "停用", "停止", "关闭掉"],
            ["语音唤醒", "语音唤醒功能", "唤醒功能", "唤醒监听", "语音监听"]);
        Add(VoiceCommand.DisableWake, ["关闭", "关掉", "关了"], ["语音"]);
        Add(VoiceCommand.EndConversation, ["结束", "停止", "退出", "暂停"], ["语音对话", "语音会话", "语音聊天", "连续对话"]);
        phrases.Add("停止语音", VoiceCommand.EndConversation);
        phrases.Add("回到待机", VoiceCommand.EndConversation);
        return phrases;
    }
}
