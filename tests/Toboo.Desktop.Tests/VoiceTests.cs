using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Toboo.Desktop.Controls;
using Toboo.Desktop.Services;
using Toboo.Desktop.ViewModels;
using Toboo.Desktop.Views;
using Xunit;

namespace Toboo.Desktop.Tests;

public sealed partial class VoiceTests
{
    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(980, 700)]
    public async Task CloudSettingsRenderWithoutExposingTheSavedKey(int width, int height)
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        using var voice = new VoiceViewModel(chat, new Speech(), new Microphone(), CloudOptions(), new CloudSpeech());
        using var tracking = new MainViewModel();
        var window = new MainWindow(tracking, chat, voice) { Width = width, Height = height };
        try
        {
            window.Show(); window.Shell.PageIndex = 1;
            var devices = window.FindControl<DevicesView>("DevicesView")!;
            var expander = devices.FindControl<Expander>("ModuleRecognitionExpander")!;
            expander.IsExpanded = true;
            await Task.Delay(50);
            expander.BringIntoView();
            await Task.Delay(50);
            var key = devices.FindControl<TextBox>("SpeechApiKeyBox")!;
            Assert.Equal('●', key.PasswordChar);
            Assert.Equal("", key.Text ?? "");
            Assert.True(voice.HasCloudKey);
            using var screenshot = window.CaptureRenderedFrame(); Assert.NotNull(screenshot);
            var folder = Path.Combine(Workspace(), "artifacts", "voice-preview-033"); Directory.CreateDirectory(folder);
            screenshot.Save(Path.Combine(folder, $"cloud-settings-{width}.png"));
        }
        finally { window.Close(); }
    }
    private sealed class CloudSpeech : IDeepSeekSpeech
    {
        public readonly TaskCompletionSource<string> Transcript = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<string> Correction = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Transcriptions, Corrections;
        public bool IgnoreCancellation;
        public Task<string> TranscribeAsync(byte[] pcm, string key, CancellationToken cancellation)
        {
            Transcriptions++; Assert.Equal("fixture-key", key);
            return IgnoreCancellation ? Transcript.Task : Transcript.Task.WaitAsync(cancellation);
        }
        public Task<string> CorrectAsync(string text, string key, CancellationToken cancellation)
        { Corrections++; return Correction.Task.WaitAsync(cancellation); }
    }
    private static SpeechRecognitionStore CloudOptions(bool review = true)
    {
        var store = new SpeechRecognitionStore(Path.Combine(Path.GetTempPath(), "toboo-cloud-voice", Guid.NewGuid().ToString("N"), "voice.local.json"),
            value => value.Select(v => (byte)(v ^ 0x5a)).ToArray(), value => value.Select(v => (byte)(v ^ 0x5a)).ToArray());
        store.Save(1, true, review, "fixture-key");
        return store;
    }

    [AvaloniaFact]
    public void FailedKeyRemovalDisablesCloudAndAnOrdinarySaveRetriesRemoval()
    {
        var directory = Directory.CreateTempSubdirectory("toboo-key-test-");
        var file = Path.Combine(directory.FullName, "voice.local.json");
        try
        {
            var store = new SpeechRecognitionStore(file, bytes => bytes, bytes => bytes);
            store.Save(1, true, true, "fixture-key", correctWakeText: true);
            using var chat = Chat(new TobooChatTests.FakeClient());
            using var voice = new VoiceViewModel(chat, new Speech(), recognitionStore: store, cloudSpeech: new CloudSpeech());
            File.Delete(file);
            Directory.CreateDirectory(file); // A directory cannot be atomically replaced with a settings file.
            voice.ClearSpeechKeyCommand.Execute(null);
            Assert.Contains("请重试", voice.VoiceSettingsStatus);
            Assert.False(voice.HasCloudKey);
            Assert.False(voice.CorrectWakeTranscript);
            Assert.True(voice.CanClearSpeechKey);
            Directory.Delete(file);
            voice.SaveRecognitionSettingsCommand.Execute(null);
            Assert.False(voice.HasCloudKey);
            Assert.False(voice.CanClearSpeechKey);
            Assert.Null(store.Current.ProtectedKey);
            Assert.False(store.Current.CorrectWakeText);
        }
        finally
        {
            if (Directory.Exists(file)) Directory.Delete(file);
            else File.Delete(file);
            directory.Delete();
        }
    }
    [AvaloniaTheory]
    [InlineData("今天心晴不错", "今天心情不错", "今天心情不错")]
    [InlineData("不要打开摄像机跟随", "打开摄像机跟随", "不要打开摄像机跟随")]
    [InlineData("水平转动5度", "水平转动50度", "水平转动5度")]
    public async Task CloudRecognitionKeepsOriginalAndReviewableCorrectionWithoutHardwareCommands(string original, string corrected, string expected)
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech { Capabilities = new(false, true, "无系统识别", "朗读", false, "无本地模型") };
        var cloud = new CloudSpeech();
        using var voice = new VoiceViewModel(chat, speech, new Microphone(), CloudOptions(), cloud);
        var commands = 0;
        voice.LocalCommandHandler = (_, _) => { commands++; return Task.FromResult<string?>(null); };
        await chat.ConnectAsync(); await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        Assert.True(voice.CanRecord); // Cloud mode does not depend on SAPI or local Whisper CPU support.
        var recording = voice.BeginListeningAsync(); voice.FinishListening();
        cloud.Transcript.SetResult(original); cloud.Correction.SetResult(corrected);
        await recording;
        Assert.Equal(original, voice.OriginalTranscript);
        Assert.Equal(expected, voice.CorrectedTranscript);
        Assert.Equal(expected, chat.Draft);
        Assert.Equal(0, client.Sends);
        Assert.Equal(0, commands);
        Assert.Equal(0, speech.PcmCalls);
        Assert.False(chat.VoiceInputActive);
    }
    [AvaloniaTheory]
    [InlineData("打开摄像机跟水", "打开摄像机跟随")]
    [InlineData("开始跟读", "开始跟随")]
    [InlineData("打开跟随吗？", "打开跟随")]
    public async Task CorrectionCannotStartTrackingEvenWithReviewDisabled(string original, string corrected)
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var cloud = new CloudSpeech();
        using var voice = new VoiceViewModel(chat, new Speech(), new Microphone(), CloudOptions(review: false), cloud);
        var commands = 0;
        voice.LocalCommandHandler = (_, _) => { commands++; return Task.FromResult<string?>(null); };
        await chat.ConnectAsync(); await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        var recording = voice.BeginListeningAsync(); voice.FinishListening();
        cloud.Transcript.SetResult(original); cloud.Correction.SetResult(corrected);
        await recording;
        Assert.Equal(0, commands);
        Assert.Equal(0, client.Sends);
        Assert.Equal(original, voice.OriginalTranscript);
        Assert.NotEqual(corrected, chat.Draft);
    }
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidCorrectionKeepsTheSuccessfulTranscriptionForReview(bool connected)
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var cloud = new CloudSpeech();
        using var voice = new VoiceViewModel(chat, new Speech(), new Microphone(), CloudOptions(review: false), cloud);
        voice.LocalCommandHandler = (_, _) => throw new InvalidOperationException("Unexpected command.");
        if (connected) await chat.ConnectAsync();
        await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        var recording = voice.BeginListeningAsync(); voice.FinishListening();
        cloud.Transcript.SetResult("能提醒我三点出门吗？");
        cloud.Correction.SetException(new InvalidDataException("incomplete"));
        await recording;
        Assert.Equal("能提醒我三点出门吗？", chat.Draft);
        Assert.Contains("核对", voice.Status);
        Assert.Equal(0, client.Sends);
        Assert.Equal(1, cloud.Corrections);
    }
    [AvaloniaFact]
    public async Task CancelledCloudRecognitionCannotFillDraftOrTriggerCommands()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var cloud = new CloudSpeech { IgnoreCancellation = true };
        using var voice = new VoiceViewModel(chat, new Speech(), new Microphone(), CloudOptions(), cloud);
        var commands = 0;
        voice.LocalCommandHandler = (_, _) => { commands++; return Task.FromResult<string?>("started"); };
        await chat.ConnectAsync(); await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        var recording = voice.BeginListeningAsync(); voice.FinishListening();
        await Until(() => cloud.Transcriptions == 1);
        voice.Stop(); cloud.Transcript.SetResult("打开摄像机跟随");
        await recording;
        Assert.Equal(0, commands); Assert.Equal(0, client.Sends);
        Assert.Equal("", chat.Draft); Assert.Equal("", voice.OriginalTranscript);
        Assert.Equal(0, cloud.Corrections);
    }
    [AvaloniaFact]
    public async Task CloudInputRemainsAvailableWhenWindowsSpeechComponentsCannotInitialize()
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        using var voice = new VoiceViewModel(chat, new Speech { FailInspection = true }, new Microphone(), CloudOptions(), new CloudSpeech());
        voice.LocalCommandHandler = (_, _) => Task.FromResult<string?>(null);
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        await voice.InitializeAsync();
        Assert.True(voice.CanRecord);
        Assert.Contains("DeepSeek", voice.InputDescription);
        Assert.False(voice.CanSpeak);
    }
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task LocalVoiceCommandWorksWithoutHarnessAndKeepsChatDraftUntouched(int source)
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech, new Microphone());
        var commands = 0;
        voice.LocalCommandHandler = (text, cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            Assert.Equal("打开摄像机跟随。", text);
            commands++;
            return Task.FromResult<string?>("正在开启摄像机跟随。");
        };
        await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = source;
        voice.MicrophonePort = "COM-test";
        Assert.False(chat.IsConnected);
        Assert.True(voice.CanRecord);
        var recording = voice.BeginListeningAsync();
        voice.FinishListening();
        speech.Transcript.SetResult("打开摄像机跟随。");
        await recording;
        Assert.Equal(1, commands);
        Assert.Equal(0, client.Sends);
        Assert.Equal("", chat.Draft);
        Assert.Contains("正在开启", voice.Status);
        Assert.False(voice.IsListening);
    }

    [AvaloniaFact]
    public async Task CancelledRecognitionCannotTriggerALocalHardwareCommand()
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        var speech = new Speech { IgnoreCancellation = true };
        using var voice = NewVoice(chat, speech);
        var commands = 0;
        voice.LocalCommandHandler = (_, _) => { commands++; return Task.FromResult<string?>("started"); };
        await voice.InitializeAsync();
        var recording = voice.BeginListeningAsync();
        voice.FinishListening();
        voice.Stop();
        speech.Transcript.SetResult("打开摄像机跟随");
        await recording;
        Assert.Equal(0, commands);
        Assert.Equal("", chat.Draft);
    }

    [AvaloniaFact]
    public async Task UnmatchedOfflineSpeechLeavesTheCommandButtonAvailableForRetry()
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        voice.LocalCommandHandler = (_, _) => Task.FromResult<string?>(null);
        await voice.InitializeAsync();
        var recording = voice.BeginListeningAsync();
        voice.FinishListening();
        speech.Transcript.SetResult("你好");
        await recording;
        Assert.Equal("", chat.Draft);
        Assert.True(voice.CanRecord);
        Assert.Contains("未匹配", voice.Status);
    }

    private sealed class Speech : ISpeechService
    {
        public SpeechCapabilities Capabilities = new(true, true, "中文识别", "中文朗读", true, "ICS43432 · 本地中文识别");
        public TaskCompletionSource<string> Transcript = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Playback = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Spoken = [];
        public int Listens, Finishes, PcmCalls;
        public bool IgnoreCancellation;
        public bool FailInspection;
        public Action<bool>? Playing;
        public Action? Word;
        public Action<double>? InputLevel;
        public Task<SpeechCapabilities> InspectAsync(CancellationToken cancellation) => FailInspection
            ? Task.FromException<SpeechCapabilities>(new InvalidOperationException("fixture speech failure")) : Task.FromResult(Capabilities);
        public Task<string> ListenAsync(Action started, CancellationToken cancellation, Action<double>? level = null)
        {
            Listens++; InputLevel = level; started();
            return IgnoreCancellation ? Transcript.Task : Transcript.Task.WaitAsync(cancellation);
        }
        public void FinishListening() => Finishes++;
        public Task<string> RecognizePcmAsync(byte[] pcm, CancellationToken cancellation)
        {
            PcmCalls++; return Transcript.Task.WaitAsync(cancellation);
        }
        public async Task SpeakAsync(string text, Action<bool> playing, Action word, CancellationToken cancellation)
        {
            Spoken.Add(text); Playing = playing; Word = word; playing(true); word();
            try { await Playback.Task.WaitAsync(cancellation); }
            finally { playing(false); }
        }
    }

    private static VoiceViewModel NewVoice(ChatViewModel chat, ISpeechService speech, IMicrophoneCapture? microphone = null,
        IVoiceWakeService? wakeSpeech = null) => new(chat, speech, microphone,
            new SpeechRecognitionStore(Path.Combine(Path.GetTempPath(), "toboo-voice-options", Guid.NewGuid().ToString("N"), "voice.local.json")), wakeSpeech: wakeSpeech);

    private static ChatViewModel Chat(TobooChatTests.FakeClient client) => new(client,
        new(Path.Combine(Path.GetTempPath(), "toboo-voice-tests", Guid.NewGuid().ToString("N"), "client.json")));

    private sealed class Microphone : IMicrophoneCapture
    {
        private readonly TaskCompletionSource<byte[]> data = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<byte[]> RecordAsync(string port, Action started, Action<double> level, CancellationToken cancellation)
        {
            started(); level(0.5); return data.Task.WaitAsync(cancellation);
        }
        public void Finish()
        {
            var pcm = new byte[6400];
            for (var i = 0; i < pcm.Length; i += 4) pcm[i] = 100;
            data.SetResult(pcm);
        }
    }

    [AvaloniaFact]
    public async Task ModuleRecognitionDoesNotRequireAWindowsDictationLanguagePack()
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        var speech = new Speech { Capabilities = new(false, true, "未安装系统识别", "中文朗读", true, "Whisper 本地中文识别") };
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        Assert.False(voice.CanListen);
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        Assert.True(voice.CanRecord);
        Assert.Contains("Whisper", voice.InputDescription);
        voice.MicrophoneSourceIndex = 0;
        Assert.False(voice.CanRecord);
    }

    [AvaloniaFact]
    public async Task MissingModuleModelDoesNotDisableComputerMicrophone()
    {
        using var chat = Chat(new TobooChatTests.FakeClient());
        var speech = new Speech { Capabilities = new(true, true, "中文识别", "中文朗读", false, "缺少识别模型") };
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        Assert.True(voice.CanRecord);
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        Assert.False(voice.CanRecord);
        Assert.Contains("缺少识别模型", voice.RecordHint);
    }

    [AvaloniaFact]
    public async Task ModuleRecordingUsesPcmRecognitionAndTheExistingChatSend()
    {
        var client = new TobooChatTests.FakeClient { StreamReply = true };
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech, new Microphone());
        await chat.ConnectAsync(); await voice.InitializeAsync();
        voice.MicrophoneSourceIndex = 1; voice.MicrophonePort = "COM-test";
        var recording = voice.BeginListeningAsync();
        Assert.True(voice.IsListening);
        await Until(() => voice.ShowInputMeter && voice.InputMeterLevel == 50);
        voice.FinishListening();
        speech.Transcript.SetResult("这是模块采音");
        await recording;
        Assert.Equal(0, speech.Listens);
        Assert.Equal(1, speech.PcmCalls);
        Assert.Equal("这是模块采音", client.Turns.Single().Text);
        Assert.False(voice.ShowInputMeter);
        Assert.Equal(0, voice.InputMeterLevel);
    }

    [AvaloniaFact]
    public async Task HoldReleaseSendsOnceAndReadsOnlyTheNewCompletedReply()
    {
        var client = new TobooChatTests.FakeClient { StreamReply = true };
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        var recording = voice.BeginListeningAsync();
        Assert.True(voice.IsListening && chat.VoiceInputActive);
        Assert.False(chat.CanChoose); Assert.False(chat.CanEditDraft);
        Assert.Empty(client.Turns);
        voice.FinishListening(); voice.FinishListening();
        Assert.Equal(1, speech.Finishes);
        speech.Transcript.SetResult("今天心情很好");
        await recording;
        Assert.Equal(1, client.Sends);
        Assert.Equal("今天心情很好", client.Turns[0].Text);
        Assert.False(chat.VoiceInputActive);
        Assert.Empty(speech.Spoken);

        client.Turns[0] = client.Turns[0] with { Reply = "真替你高兴。", State = "completed" };
        await chat.RefreshAsync();
        await Until(() => voice.IsSpeaking);
        Assert.Equal(["真替你高兴。"], speech.Spoken);
        Assert.Equal(LcdRole.Responding, voice.CaptureLcdRole());
        await chat.RefreshAsync(); await chat.RefreshAsync(reset: true);
        Assert.Single(speech.Spoken);
        speech.Playback.SetResult();
        await Until(() => !voice.CanStop);
        Assert.Equal(LcdRole.Happy, voice.CaptureLcdRole());
    }

    [AvaloniaFact]
    public async Task CancelOrCloseDiscardsALateRecognitionResult()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech { IgnoreCancellation = true };
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        var recording = voice.BeginListeningAsync();
        voice.Dispose();
        speech.Transcript.SetResult("迟到的识别");
        await recording;
        Assert.Equal(0, client.Sends);
        Assert.Equal("", chat.Draft);
        Assert.False(chat.VoiceInputActive);
    }

    [AvaloniaFact]
    public async Task EmptyRecognitionAndExistingDraftNeverSendAnUnintendedMessage()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        chat.Draft = "还没编辑好";
        await voice.BeginListeningAsync();
        Assert.Equal(0, speech.Listens);
        Assert.Equal("还没编辑好", chat.Draft);
        chat.Draft = "";
        var recording = voice.BeginListeningAsync();
        voice.FinishListening(); speech.Transcript.SetResult(" ");
        await recording;
        Assert.Equal(0, client.Sends);
        Assert.Contains("没有听清", voice.Status);
        Assert.True(voice.CanRecord);
    }

    [AvaloniaFact]
    public async Task StartingTheNextUtteranceInterruptsPlaybackBeforeOpeningTheMicrophone()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        chat.Draft = "你好"; await chat.SendAsync();
        await Until(() => voice.IsSpeaking);
        var recording = voice.BeginListeningAsync();
        await Until(() => speech.Listens == 1);
        Assert.False(voice.IsSpeaking);
        voice.Stop();
        await recording;
        Assert.Equal(1, client.Sends);
        speech.Playing?.Invoke(true); speech.Word?.Invoke();
        Dispatcher.UIThread.RunJobs();
        Assert.False(voice.IsSpeaking);
    }

    [AvaloniaFact]
    public async Task DisablingReadingOrChangingConversationStopsPlaybackAndPreferencesSurvive()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        chat.Draft = "你好"; await chat.SendAsync();
        await Until(() => voice.IsSpeaking);
        chat.ReadReplies = false;
        await Until(() => !voice.CanStop);
        Assert.Null(voice.CaptureLcdRole());
        Assert.Null(chat.CaptureLcdRole(animateTextReply: false));
        chat.NewChatCommand.Execute(null);
        Assert.False(voice.IsSpeaking);
        chat.Draft = "再试一次"; await chat.SendAsync();
        Assert.Single(speech.Spoken);
    }

    [AvaloniaFact]
    public async Task MissingLanguageComponentsLeaveTypingAvailable()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        using var voice = NewVoice(chat, new Speech { Capabilities = new(false, false, "请安装中文组件", "请安装中文声音", false, "缺少识别模型") });
        await chat.ConnectAsync(); await voice.InitializeAsync();
        Assert.False(voice.CanRecord); Assert.False(voice.CanSpeak);
        chat.Draft = "仍然可以打字";
        Assert.True(chat.CanSend);
        Assert.Contains("中文组件", voice.Status);
    }

    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(980, 700)]
    public async Task PointerHoldAndReleaseUsesTheVisibleVoiceButton(int width, int height)
    {
        var client = new TobooChatTests.FakeClient { StreamReply = true };
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        using var tracking = new MainViewModel();
        var window = new MainWindow(tracking, chat, voice) { Width = width, Height = height };
        try
        {
            window.Show();
            await chat.ConnectAsync(); await voice.InitializeAsync(); await Task.Delay(40);
            var home = window.FindControl<CompanionHomeView>("HomeView")!;
            var button = home.FindControl<Button>("VoiceHoldButton")!;
            var input = home.FindControl<TextBox>("ConversationInput")!;
            var strip = home.FindControl<Control>("ComposerVoiceStrip")!;
            var waveform = home.FindControl<InputWaveform>("ComposerWaveform")!;
            var cancel = home.FindControl<Button>("ComposerVoiceCancelButton")!;
            Assert.True(button.IsEffectivelyEnabled);
            Assert.True(input.IsEffectivelyVisible);
            Assert.False(strip.IsEffectivelyVisible);
            Assert.False(waveform.IsEffectivelyVisible);
            Assert.False(cancel.IsEffectivelyVisible);
            var directory = Path.Combine(Workspace(), "artifacts", "voice-preview");
            Directory.CreateDirectory(directory);
            using (var bitmap = window.CaptureRenderedFrame())
            {
                Assert.NotNull(bitmap);
                bitmap.Save(Path.Combine(directory, $"typing-{width}.png"));
            }
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            await Until(() => voice.IsListening && strip.IsEffectivelyVisible);
            await Until(() => tracking.Lcd.PreviewRole == LcdRole.Attentive);
            Assert.Same(button, home.FindControl<Button>("VoiceHoldButton"));
            Assert.True(button.IsEffectivelyVisible);
            Assert.True(button.IsEffectivelyEnabled);
            Assert.False(input.IsEffectivelyVisible);
            Assert.True(cancel.IsEffectivelyVisible);
            speech.InputLevel!(0.5);
            await Until(() => waveform.IsEffectivelyVisible && waveform.Level == 50);
            speech.InputLevel!(0.75);
            await Until(() => waveform.Level == 75);
            foreach (var level in new[] { 0.45, 0.80, 0.25, 0.60, 0.85, 0.35 })
            {
                speech.InputLevel!(level);
                await Task.Delay(115);
            }
            using (var bitmap = window.CaptureRenderedFrame())
            {
                Assert.NotNull(bitmap);
                bitmap.Save(Path.Combine(directory, $"listening-{width}.png"));
            }
            window.MouseUp(center, MouseButton.Left);
            Assert.Equal(1, speech.Finishes);
            Assert.True(voice.IsFinishing);
            speech.InputLevel!(1);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, voice.InputMeterLevel);
            Assert.Equal(0, waveform.Level);
            speech.Transcript.SetResult("测试语音按钮");
            await Until(() => client.Sends == 1 && input.IsEffectivelyVisible);
            Assert.False(strip.IsEffectivelyVisible);
            Assert.False(chat.VoiceInputActive);
            Assert.Equal("测试语音按钮", client.Turns[0].Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WakeComposerKeepsTypingVisibleAndStopReturnsToStandby()
    {
        var client = new TobooChatTests.FakeClient();
        using var chat = Chat(client);
        var wake = new WakeSpeech();
        using var voice = NewVoice(chat, new Speech(), wakeSpeech: wake);
        using var tracking = new MainViewModel();
        var window = new MainWindow(tracking, chat, voice) { Width = 980, Height = 700 };
        try
        {
            window.Show();
            await chat.ConnectAsync();
            await voice.InitializeAsync();
            var home = window.FindControl<CompanionHomeView>("HomeView")!;
            var input = home.FindControl<TextBox>("ConversationInput")!;
            var strip = home.FindControl<Control>("ComposerVoiceStrip")!;
            var cancel = home.FindControl<Button>("StopVoiceButton")!;
            var standby = home.FindControl<Control>("VoiceStandbyMeter")!;
            voice.ToggleWakeCommand.Execute(null);
            await Until(() => wake.Waits.Count == 1 && standby.IsEffectivelyVisible);
            Assert.True(input.IsEffectivelyVisible);
            Assert.False(strip.IsEffectivelyVisible);

            wake.Waits[0].Result.SetResult("");
            await Until(() => wake.Captures.Count == 1 && cancel.IsEffectivelyVisible && cancel.Bounds.Width > 0);
            Assert.True(input.IsEffectivelyVisible);
            Assert.True(standby.IsEffectivelyVisible);
            Assert.False(strip.IsEffectivelyVisible);
            var center = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            await Until(() => wake.Waits.Count == 2 && input.IsEffectivelyVisible);
            Assert.True(wake.Captures[0].Cancellation.IsCancellationRequested);
            Assert.Empty(chat.Draft);

            wake.Waits[1].Result.SetResult("");
            await Until(() => wake.Captures.Count == 2);
            wake.Captures[1].Recognizing!();
            wake.Captures[1].Result.SetResult("请讲一个故事");
            await Until(() => client.Sends == 1);
            Assert.Equal("请讲一个故事", client.Turns[0].Text);
            Assert.Empty(input.Text ?? "");
            Assert.False(strip.IsEffectivelyVisible);
            Assert.True(input.IsEffectivelyEnabled);
        }
        finally
        {
            await voice.CloseWakeAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReadReplyPreferenceSurvivesRestartAndOlderSettingsDefaultToReading()
    {
        var path = Path.Combine(Path.GetTempPath(), "toboo-voice-tests", Guid.NewGuid().ToString("N"), "client.json");
        using (var first = new ChatViewModel(new TobooChatTests.FakeClient(), new(path)))
        {
            await first.ConnectAsync(); first.ReadReplies = false;
        }
        using var restored = new ChatViewModel(new TobooChatTests.FakeClient(), new(path));
        await restored.ConnectAsync();
        Assert.False(restored.ReadReplies);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ChatClientState>("{}")!.ReadReplies);
    }

    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(980, 700)]
    public async Task ModuleSelectorRendersAtBothWidthsWithoutOpeningHardware(int width, int height)
    {
        using var tracking = new MainViewModel();
        using var chat = Chat(new TobooChatTests.FakeClient());
        using var voice = NewVoice(chat, new Speech());
        var window = new MainWindow(tracking, chat, voice) { Width = width, Height = height };
        try
        {
            window.Show(); window.Shell.PageIndex = 1;
            var view = window.FindControl<DevicesView>("DevicesView")!;
            view.FindControl<ComboBox>("MicrophoneSourceSelector")!.SelectedIndex = 1;
            await Task.Delay(30);
            Assert.True(window.Shell.Voice.IsI2sMicrophone);
            Assert.True(view.FindControl<ComboBox>("MicrophonePortSelector")!.IsEffectivelyVisible);
            Assert.Null(window.Shell.Voice.MicrophonePort);
            Assert.False(tracking.Servo.Ready);
            view.FindControl<ScrollViewer>("DeviceScroll")!.ScrollToEnd();
            using var bitmap = window.CaptureRenderedFrame();
            var directory = Path.Combine(Workspace(), "artifacts", "voice-preview");
            Directory.CreateDirectory(directory);
            bitmap!.Save(Path.Combine(directory, $"module-{width}.png"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CancelledGenerationNeverStartsReadingPartialText()
    {
        var client = new TobooChatTests.FakeClient { StreamReply = true };
        using var chat = Chat(client);
        var speech = new Speech();
        using var voice = NewVoice(chat, speech);
        await chat.ConnectAsync(); await voice.InitializeAsync();
        chat.Draft = "测试停止"; await chat.SendAsync();
        client.Turns[0] = client.Turns[0] with { Reply = "尚未完成", State = "cancelled" };
        await chat.RefreshAsync();
        Assert.Empty(speech.Spoken);
        Assert.False(voice.IsSpeaking);
    }

    [Theory]
    [InlineData("## 你好\n**朋友**，\n[看这里](https://example.com)", "你好 朋友， 看这里")]
    [InlineData("说明\n```cs\nsecretCode();\n```\n结束", "说明 结束")]
    public void SpeechUsesReadableText(string source, string expected) => Assert.Equal(expected, VoiceViewModel.ReadableText(source));

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private static string Workspace()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Toboo.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
