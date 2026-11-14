using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MadokaDesktop
{
    sealed class ChatPanel : Grid, IDisposable
    {
        readonly string root;
        readonly PetCharacter character;
        readonly ChatSession session;
        readonly LocalTtsService tts;
        readonly Func<bool> voiceEnabled;
        readonly Func<string, CancellationToken, Task<bool>> play;
        readonly Action stopVoice;
        readonly ChatApiClient api = new ChatApiClient();
        readonly StackPanel messages = new StackPanel();
        readonly ScrollViewer scroll;
        readonly TextBox input;
        readonly TextBlock status;
        readonly Button stop;
        CancellationTokenSource pending;
        int version;
        bool disposed;
        public bool IsBusy { get; private set; }
        public int MessageCount { get { return session.Messages.Count; } }
        public int PairCount { get { return session.Messages.Sum(m => m.Sentences.Count); } }
        public string StatusText { get { return status.Text; } }
        Brush Ink { get { return character.Theme["ink"]; } }
        Brush Muted { get { return character.Theme["muted"]; } }
        Brush Accent { get { return character.Theme["accent"]; } }
        static TextBlock Label(string text, double size, Brush color)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.55 };
        }
        Button Button(string text, bool primary = false)
        {
            var button = new Button { Content = text, FontSize = 10.5, Padding = new Thickness(8, 5, 8, 5), Cursor = Cursors.Hand,
                Background = primary ? Accent : character.Theme["accentSoft"], Foreground = primary ? Brushes.White : Ink,
                BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 5, 0) };
            button.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Border CornerRadius='9' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter Property='Opacity' Value='0.82'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
            return button;
        }
        public ChatPanel(string root, PetCharacter character, ChatSession session, LocalTtsService tts,
            Func<bool> voiceEnabled, Func<string, CancellationToken, Task<bool>> play, Action stopVoice)
        {
            this.root = root; this.character = character; this.session = session; this.tts = tts;
            this.voiceEnabled = voiceEnabled; this.play = play; this.stopVoice = stopVoice;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var settings = Button("设置"); settings.ToolTip = "打开 .env 配置；保存后下次发送即生效";
            settings.Click += delegate {
                try
                {
                    string env = Path.Combine(root, ".env");
                    if (!File.Exists(env)) File.Copy(Path.Combine(root, ".env.example"), env);
                    Process.Start(new ProcessStartInfo("notepad.exe", "\"" + env + "\"") { UseShellExecute = true });
                }
                catch { SetStatus("请用编辑器打开程序旁的 .env。"); }
            };
            var fresh = Button("新对话"); fresh.ToolTip = "旧记录保存在本机归档中";
            fresh.Click += delegate { Cancel(); try { session.NewConversation(); Render(); SetStatus("新的对话，从这里开始。"); } catch { SetStatus("暂时无法保存记录，请检查文件夹写入权限。"); } };
            stop = Button("停止"); stop.IsEnabled = false; stop.Margin = new Thickness(0);
            stop.Click += delegate { Cancel(); };
            actions.Children.Add(settings); actions.Children.Add(fresh); actions.Children.Add(stop);
            DockPanel.SetDock(actions, Dock.Right); toolbar.Children.Add(actions);
            toolbar.Children.Add(Label("日语 · 中文字幕", 10, Muted)); Children.Add(toolbar);
            scroll = new ScrollViewer { Content = messages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8, 10, 8, 4) };
            var scrollStyle = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar));
            scrollStyle.Setters.Add(new Setter(WidthProperty, 5.0));
            scrollStyle.Setters.Add(new Setter(MinWidthProperty, 0.0));
            scrollStyle.Setters.Add(new Setter(Control.BackgroundProperty, character.Theme["border"]));
            scrollStyle.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
  <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' ViewportSize='{TemplateBinding ViewportSize}' Value='{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
    <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
    <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
    <Track.Thumb><Thumb MinHeight='22'><Thumb.Template><ControlTemplate TargetType='Thumb'><Border CornerRadius='2' Background='{Binding Background, RelativeSource={RelativeSource AncestorType={x:Type ScrollBar}}}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
  </Track>
</ControlTemplate>")));
            scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), scrollStyle);
            scroll.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollViewer'>
  <Grid>
    <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
    <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' CanContentScroll='{TemplateBinding CanContentScroll}' Margin='{TemplateBinding Padding}'/>
    <ScrollBar x:Name='PART_VerticalScrollBar' Grid.Column='1' Width='5' MinWidth='0' Orientation='Vertical' Minimum='0' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Value='{Binding VerticalOffset, RelativeSource={RelativeSource TemplatedParent}, Mode=OneWay}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
  </Grid>
</ControlTemplate>");
            var chatBackground = new Border { Background = character.Theme["card"], CornerRadius = new CornerRadius(12), Child = scroll };
            SetRow(chatBackground, 1); Children.Add(chatBackground);
            var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; SetRow(bottom, 2); Children.Add(bottom);
            var topics = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
            foreach (var topic in new[] { "今天聊点什么", "有点累了", "聊聊你的练习" })
            {
                string prompt = topic;
                var chip = Button(topic); chip.FontSize = 10; chip.Padding = new Thickness(7, 5, 7, 5);
                chip.Click += async delegate { await SendTextAsync(prompt); }; topics.Children.Add(chip);
            }
            bottom.Children.Add(topics);
            var composer = new Grid(); composer.ColumnDefinitions.Add(new ColumnDefinition()); composer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(53) });
            var inputShell = new Border { CornerRadius = new CornerRadius(10), Background = character.Theme["surface"],
                BorderBrush = character.Theme["border"], BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 7, 0) };
            var inputGrid = new Grid(); inputShell.Child = inputGrid;
            input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 2000, MinHeight = 43, MaxHeight = 72,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(9, 7, 9, 7), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink, FontSize = 12 };
            var placeholder = Label("输入消息…", 12, Muted); placeholder.Margin = new Thickness(10, 11, 0, 0); placeholder.IsHitTestVisible = false;
            input.TextChanged += delegate { placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; };
            input.KeyDown += async delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; await SendTextAsync(input.Text); } };
            input.ToolTip = "Enter 发送 · Shift+Enter 换行";
            System.Windows.Automation.AutomationProperties.SetName(input, "聊天消息");
            inputGrid.Children.Add(input); inputGrid.Children.Add(placeholder); composer.Children.Add(inputShell);
            var send = Button("发送", true); send.Margin = new Thickness(0); send.Click += async delegate { await SendTextAsync(input.Text); };
            SetColumn(send, 1); composer.Children.Add(send); bottom.Children.Add(composer);
            status = Label("输入消息，或选一个话题。", 10, Muted); status.Margin = new Thickness(0, 5, 0, 0); status.MaxHeight = 34;
            SetRow(status, 3); Children.Add(status);
            Render();
        }
        void SetStatus(string text) { if (!disposed) { status.Text = text; status.ToolTip = text; } }
        void Render()
        {
            messages.Children.Clear();
            if (session.Messages.Count == 0)
            {
                var welcome = new StackPanel { Margin = new Thickness(12, 35, 12, 20), HorizontalAlignment = HorizontalAlignment.Center };
                var title = Label("与" + character.ShortName + "聊一会", 17, Ink); title.FontWeight = FontWeights.SemiBold;
                title.TextAlignment = TextAlignment.Center; welcome.Children.Add(title);
                var hint = Label("从一句问候开始。\n日文回复，会附上对应的中文。", 11, Muted); hint.TextAlignment = TextAlignment.Center; hint.Margin = new Thickness(0, 8, 0, 0);
                welcome.Children.Add(hint); messages.Children.Add(welcome);
            }
            foreach (var m in session.Messages)
            {
                bool user = m.Role == "user";
                var content = new StackPanel();
                if (user) content.Children.Add(Label(m.Text, 12, Brushes.White));
                else foreach (var s in m.Sentences)
                {
                    var ja = Label(s.Ja, 13, Ink); content.Children.Add(ja);
                    var zh = Label(s.Zh, 11, Muted); zh.Margin = new Thickness(0, 4, 0, 7); content.Children.Add(zh);
                }
                var bubble = new Border { Background = user ? Accent : character.Theme["surface"],
                    CornerRadius = user ? new CornerRadius(12, 3, 12, 12) : new CornerRadius(3, 12, 12, 12),
                    Padding = new Thickness(10, 8, 10, 8), MaxWidth = 235, Child = content,
                    HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left };
                var line = new StackPanel { Margin = user ? new Thickness(32, 0, 0, 10) : new Thickness(0, 0, 14, 10) };
                var name = Label((user ? "你" : character.ShortName) + "  " + m.Time.ToString("HH:mm"), 9, Muted);
                name.HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left; name.Margin = new Thickness(2, 0, 2, 3);
                line.Children.Add(name); line.Children.Add(bubble);
                if (!user && m.Sentences.Count > 0)
                {
                    var replay = Button("重播"); replay.FontSize = 10; replay.Padding = new Thickness(6, 3, 6, 3);
                    replay.HorizontalAlignment = HorizontalAlignment.Left; replay.Margin = new Thickness(0, 3, 0, 0);
                    var message = m; replay.Click += async delegate { await ReplayAsync(message); }; line.Children.Add(replay);
                }
                messages.Children.Add(line);
            }
            Dispatcher.BeginInvoke(new Action(() => { if (!disposed) scroll.ScrollToEnd(); }), DispatcherPriority.Background);
        }
        public void FocusInput() { input.Focus(); }
        public void Cancel()
        {
            version++;
            if (pending != null) { pending.Cancel(); pending.Dispose(); pending = null; }
            stopVoice(); IsBusy = false; stop.IsEnabled = false; session.Save(); SetStatus("已停止。可以继续输入。");
        }
        public async Task SendTextAsync(string text)
        {
            text = (text ?? "").Trim(); if (text.Length == 0 || disposed) return;
            if (text.Length > 2000) { SetStatus("消息太长，请分开说。"); return; }
            Cancel(); var request = new CancellationTokenSource(); pending = request; int current = version;
            ChatSettings settings;
            try { settings = ChatSettings.Load(root); if (settings.ApiKey.Length == 0) throw new InvalidOperationException("先点“设置”，在 .env 填入 DEEPSEEK_API_KEY。"); }
            catch (Exception ex) { SetStatus(ex is InvalidOperationException ? ex.Message : "配置读取失败，请检查 .env 的地址与路径。"); return; }
            var history = session.Messages.ToArray();
            session.Messages.Add(new ChatMessage { Role = "user", Text = text }); input.Clear(); session.Save(); Render();
            IsBusy = true; stop.IsEnabled = true; SetStatus(character.ShortName + "正在回复…");
            var assistant = new ChatMessage { Role = "assistant", Text = "" };
            Task speech = Task.FromResult(0); string voiceFailure = null;
            try
            {
                int tokens = await api.GenerateAsync(settings, character.Id, history, text, sentence => {
                    Dispatcher.Invoke(new Action(() => {
                        if (disposed || current != version || request.IsCancellationRequested) return;
                        if (assistant.Sentences.Count == 0) session.Messages.Add(assistant);
                        assistant.Sentences.Add(sentence); session.Save(); Render();
                        speech = SpeakQueuedAsync(speech, settings, sentence, request.Token, current, message => voiceFailure = message);
                    }));
                }, request.Token);
                await speech;
                if (current == version && !disposed)
                    SetStatus(voiceFailure ?? ("已回复" + (tokens > 0 ? " · 本次 " + tokens + " tokens" : "") + (!voiceEnabled() ? " · 语音已关闭" : "")));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (current == version && !disposed)
                {
                    // A broken stream must also stop speech already queued from its complete sentences.
                    request.Cancel(); stopVoice();
                    SetStatus(ex is InvalidOperationException ? ex.Message : ex is HttpRequestException ? "暂时连不上 AI 服务，请检查网络或接口地址。" : "回复未能完成，请稍后再试。");
                }
            }
            finally
            {
                if (current == version && !disposed) { IsBusy = false; stop.IsEnabled = false; session.Save(); }
            }
        }
        async Task SpeakQueuedAsync(Task previous, ChatSettings settings, ChatSentence sentence, CancellationToken cancel, int current, Action<string> failed)
        {
            try
            {
                await previous; cancel.ThrowIfCancellationRequested();
                if (!voiceEnabled() || !settings.TtsEnabled || character.Id != "madoka") return;
                string file = await tts.SynthesizeAsync(settings, character.Id, sentence.Ja, message => Dispatcher.BeginInvoke(new Action(() => {
                    if (current == version && !disposed && !cancel.IsCancellationRequested) SetStatus(message);
                })), cancel);
                cancel.ThrowIfCancellationRequested(); sentence.AudioPath = file;
                if (current == version && voiceEnabled() && file != null) { SetStatus("正在说话…"); await play(file, cancel); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (current == version && !disposed && !cancel.IsCancellationRequested) failed(ex is InvalidOperationException ? ex.Message : "语音暂时不可用；文字已保留，可稍后重播。"); }
        }
        async Task ReplayAsync(ChatMessage message)
        {
            if (!voiceEnabled()) { SetStatus("语音已关闭，请点击下方喇叭开启。"); return; }
            if (character.Id != "madoka") { SetStatus("当前角色还没有配置聊天语音。"); return; }
            Cancel(); var request = new CancellationTokenSource(); pending = request; int current = version;
            IsBusy = true; stop.IsEnabled = true;
            try
            {
                var settings = ChatSettings.Load(root);
                foreach (var s in message.Sentences)
                {
                    request.Token.ThrowIfCancellationRequested();
                    string path = s.AudioPath;
                    if (path == null || !File.Exists(path)) path = await tts.SynthesizeAsync(settings, character.Id, s.Ja,
                        text => Dispatcher.BeginInvoke(new Action(() => { if (current == version) SetStatus(text); })), request.Token);
                    request.Token.ThrowIfCancellationRequested(); s.AudioPath = path;
                    if (path != null && voiceEnabled()) { SetStatus("正在重播…"); await play(path, request.Token); }
                }
                if (current == version) SetStatus("已重播。");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (current == version) SetStatus(ex is InvalidOperationException ? ex.Message : "语音暂时不可用，请稍后再试。"); }
            finally { if (current == version && !disposed) { IsBusy = false; stop.IsEnabled = false; } }
        }
        public void AddPreviewMessages()
        {
            session.Messages.Clear();
            session.Messages.Add(new ChatMessage { Role = "user", Text = "今天终于忙完了，陪我聊一会吧。" });
            var reply = new ChatMessage { Role = "assistant", Text = "" };
            reply.Sentences.Add(new ChatSentence("……そうですか。少しは、休んだらどうですか。", "……这样啊。稍微休息一下怎么样。"));
            reply.Sentences.Add(new ChatSentence("話くらいなら、聞きますけど。", "只是听你说说的话，倒也可以。"));
            session.Messages.Add(reply); Render(); SetStatus("界面示例 · 未调用 AI");
        }
        public void Dispose() { if (disposed) return; Cancel(); disposed = true; }
    }
}
