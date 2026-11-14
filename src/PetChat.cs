using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MadokaDesktop
{
    sealed partial class PetWindow
    {
        ChatPanel chatPanel;
        ScrollViewer usageView;
        Button usageTab, chatTab;
        TextBlock panelEyebrow;
        bool chatMode;
        readonly Dictionary<string, ChatSession> chatSessions = new Dictionary<string, ChatSession>();
        readonly LocalTtsService chatTts = new LocalTtsService();
        string chatRootOverride;
        bool ChatVisible { get { return chatMode && panel != null && panel.IsVisible; } }
        Grid BuildPanelTabs()
        {
            var tabs = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            tabs.ColumnDefinitions.Add(new ColumnDefinition()); tabs.ColumnDefinitions.Add(new ColumnDefinition());
            usageTab = MakeButton("用量"); usageTab.Margin = new Thickness(0, 0, 4, 0);
            chatTab = MakeButton("聊天"); chatTab.Margin = new Thickness(4, 0, 0, 0); Grid.SetColumn(chatTab, 1);
            usageTab.Click += delegate { SetPanelMode(false); }; chatTab.Click += delegate { SetPanelMode(true); };
            tabs.Children.Add(usageTab); tabs.Children.Add(chatTab); return tabs;
        }
        ChatPanel BuildChatPanel()
        {
            if (chatPanel != null) chatPanel.Dispose();
            string root = chatRootOverride ?? AppDomain.CurrentDomain.BaseDirectory;
            string historyRoot = preview || localVolumeCheck ? Path.Combine(root, "qa", "chat-preview-state") : root;
            ChatSession session;
            if (!chatSessions.TryGetValue(character.Id, out session))
            {
                session = new ChatSession(historyRoot, character.Id); chatSessions.Add(character.Id, session);
            }
            return new ChatPanel(root, character, session, chatTts, () => state.VoiceEnabled && state.VoiceVolume > 0,
                (file, cancel) => voice.PlayAsync(file, state.VoiceVolume, cancel), () => voice.Stop());
        }
        void ApplyPanelMode()
        {
            if (usageView == null || chatPanel == null) return;
            usageView.Visibility = chatMode ? Visibility.Collapsed : Visibility.Visible;
            chatPanel.Visibility = chatMode ? Visibility.Visible : Visibility.Collapsed;
            usageTab.Background = chatMode ? Theme["accentSoft"] : Accent; usageTab.Foreground = chatMode ? Ink : Brushes.White;
            chatTab.Background = chatMode ? Accent : Theme["accentSoft"]; chatTab.Foreground = chatMode ? Brushes.White : Ink;
            panel.Title = character.ShortName + (chatMode ? " · 聊天" : " · Codex 用量");
            panelEyebrow.Text = chatMode ? (character.Id == "rinze" ? "RINZE  /  CHAT" : "MADOKA  /  CHAT") : "CODEX  /  WORK";
        }
        void SetPanelMode(bool chat)
        {
            if (chatMode == chat) return;
            if (chatPanel != null) chatPanel.Cancel();
            voice.Stop(); chatMode = chat; ApplyPanelMode();
            if (chatMode) { bubble.Visibility = Visibility.Hidden; hideTimer.Stop(); chatPanel.FocusInput(); }
            PositionPanel();
        }
        void HidePanel()
        {
            if (chatPanel != null) chatPanel.Cancel();
            if (panel != null) panel.Hide();
        }
        void DisposeChat()
        {
            if (chatPanel != null) chatPanel.Dispose(); chatTts.Dispose();
        }
        public void RenderChatPreview(string directory)
        {
            Directory.CreateDirectory(directory); if (panel == null) CreatePanel();
            SetPanelMode(true); chatPanel.AddPreviewMessages();
            var visual = (FrameworkElement)panel.Content;
            visual.Measure(new Size(panel.Width, panel.Height)); visual.Arrange(new Rect(0, 0, panel.Width, panel.Height)); visual.UpdateLayout();
            SaveVisual(visual, (int)panel.Width, (int)panel.Height, Path.Combine(directory, "chat-madoka-preview.png"));
        }
        async void RunChatSmoke(string directory)
        {
            try
            {
                double width = panel.ActualWidth, height = panel.ActualHeight;
                var petPosition = new Point(Left, Top);
                SetPanelMode(true); SetVoiceEnabled(true);
                await chatPanel.SendTextAsync("今天终于忙完了，陪我聊一会吧。");
                bool replied = chatPanel.MessageCount == 2 && chatPanel.PairCount == 2 && !chatPanel.IsBusy;
                panel.UpdateLayout();
                SaveVisual((Visual)panel.Content, (int)panel.Width, (int)panel.Height, Path.Combine(directory, "chat-live.png"));
                bool sameSize = panel.ActualWidth == width && panel.ActualHeight == height;
                bool samePetPosition = Left == petPosition.X && Top == petPosition.Y;
                var panelRect = new Rect(panel.Left, panel.Top, panel.ActualWidth, panel.ActualHeight);
                bool noOverlap = !panelRect.IntersectsWith(new Rect(Left, Top, Width, Height));
                SetPanelMode(false); bool usageReturned = usageView.IsVisible && !chatPanel.IsVisible;
                SetPanelMode(true); bool historyPreserved = chatPanel.MessageCount == 2;
                var canceled = chatPanel.SendTextAsync("取消测试"); await Task.Delay(120); chatPanel.Cancel(); await canceled; await Task.Delay(200);
                bool cancelWorks = !chatPanel.IsBusy && chatPanel.PairCount == 2;
                await chatPanel.SendTextAsync("限流测试");
                bool handledError = !chatPanel.IsBusy && chatPanel.StatusText.Contains("频繁");
                await chatPanel.SendTextAsync("中途截断测试"); await Task.Delay(800);
                bool truncatedStopsVoice = !chatPanel.IsBusy && !voice.IsActive && chatPanel.StatusText.Contains("截断") && chatPanel.PairCount == 3;
                int madokaMessages = chatPanel.MessageCount;
                SwitchCharacter("rinze"); bool separateHistory = chatPanel.MessageCount == 0;
                await chatPanel.SendTextAsync("凛世测试"); panel.UpdateLayout();
                bool rinzeWorks = separateHistory && chatPanel.PairCount == 2 && chatMode && chatTab.Background == Accent && panelEyebrow.Text.Contains("RINZE");
                SaveVisual((Visual)panel.Content, (int)panel.Width, (int)panel.Height, Path.Combine(directory, "chat-rinze.png"));
                SwitchCharacter("madoka"); bool restoredHistory = chatPanel.MessageCount == madokaMessages && chatPanel.PairCount == 3;
                HidePanel(); bool closes = !panel.IsVisible && !chatPanel.IsBusy;
                var report = new { ok = replied && sameSize && samePetPosition && noOverlap && usageReturned && historyPreserved && cancelWorks && handledError && truncatedStopsVoice && rinzeWorks && restoredHistory && closes,
                    bilingualReplyReceived = replied, samePanelDimensions = sameSize, petPositionUnchanged = samePetPosition,
                    chatDoesNotCoverPet = noOverlap, usageSwitchWorks = usageReturned, historySurvivesViewSwitch = historyPreserved,
                    cancellationDropsLateReplies = cancelWorks, apiErrorHandled = handledError, closeStopsChat = closes,
                    truncatedReplyCancelsPendingVoice = truncatedStopsVoice,
                    rinzePersonaAndThemeSwitch = rinzeWorks, characterHistoryIsolation = restoredHistory,
                    panelWidth = width, panelHeight = height, quotaQueried = false, usedRealApiKey = false };
                File.WriteAllText(Path.Combine(directory, "chat-ui-smoke.json"), Json.Codec.Serialize(report), System.Text.Encoding.UTF8);
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(directory, "chat-ui-smoke.json"), Json.Codec.Serialize(new { ok = false, error = ex.ToString() }), System.Text.Encoding.UTF8); }
            finally { Close(); }
        }
    }
}
