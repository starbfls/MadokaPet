using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MadokaDesktop
{
    static class Json
    {
        public static JavaScriptSerializer Codec { get { return new JavaScriptSerializer { MaxJsonLength = 4194304 }; } }
        public static Dictionary<string, object> Map(object value) { return value as Dictionary<string, object>; }
        public static object Get(object value, string key)
        {
            var map = Map(value);
            object found;
            return map != null && map.TryGetValue(key, out found) ? found : null;
        }
        public static string Str(object value) { return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture); }
        public static double? Number(object value)
        {
            double number;
            return value != null && double.TryParse(Str(value), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && !double.IsNaN(number) && !double.IsInfinity(number) ? (double?)number : null;
        }
        public static object Read(string value) { return Codec.DeserializeObject(value); }
    }

    sealed class QuotaWindow
    {
        public string Name;
        public double Used;
        public double Remaining { get { return Math.Max(0, 100 - Used); } }
        public long? Reset;
        public string ResetLabel
        {
            get
            {
                if (!Reset.HasValue) return "恢复时间暂未提供";
                try
                {
                    var local = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Reset.Value).ToLocalTime();
                    return local <= DateTime.Now ? "已到恢复时间 · 请刷新确认" : "恢复于 " + local.ToString("MM-dd HH:mm");
                }
                catch { return "恢复时间暂未提供"; }
            }
        }
    }

    sealed class UsageSnapshot
    {
        public readonly List<QuotaWindow> Windows = new List<QuotaWindow>();
        public DateTime FetchedAt;
        public string Plan = "";
        public string CreditBalance = "";
        public bool UnlimitedCredits;
        public double MinimumRemaining { get { return Windows.Count == 0 ? 100 : Windows.Min(w => w.Remaining); } }
        public bool Stale
        {
            get
            {
                if (DateTime.UtcNow - FetchedAt.ToUniversalTime() > TimeSpan.FromMinutes(3)) return true;
                var now = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                return Windows.Any(w => w.Reset.HasValue && w.Reset.Value <= now);
            }
        }
        public static UsageSnapshot Parse(object result)
        {
            var snapshot = new UsageSnapshot { FetchedAt = DateTime.Now };
            var byId = Json.Map(Json.Get(result, "rateLimitsByLimitId"));
            if (byId != null && byId.Count > 0)
            {
                foreach (var entry in byId.OrderBy(e => e.Key == "codex" ? "" : e.Key))
                    snapshot.AddBucket(entry.Value, entry.Key, byId.Count > 1);
            }
            else snapshot.AddBucket(Json.Get(result, "rateLimits"), "codex", false);
            return snapshot;
        }
        void AddBucket(object bucket, string id, bool multiple)
        {
            if (bucket == null) return;
            var name = Json.Str(Json.Get(bucket, "limitName"));
            if (name.Length == 0) name = id == "codex" ? "Codex" : id;
            if (Plan.Length == 0) Plan = Json.Str(Json.Get(bucket, "planType"));
            var credits = Json.Get(bucket, "credits");
            if (credits != null && CreditBalance.Length == 0)
            {
                CreditBalance = Json.Str(Json.Get(credits, "balance"));
                UnlimitedCredits = object.Equals(Json.Get(credits, "unlimited"), true);
            }
            foreach (var slot in new[] { "primary", "secondary" })
            {
                var raw = Json.Get(bucket, slot);
                var used = Json.Number(Json.Get(raw, "usedPercent"));
                if (!used.HasValue || used.Value < 0) continue;
                var duration = Json.Number(Json.Get(raw, "windowDurationMins"));
                var label = duration.HasValue && duration > 0 ? Duration(duration.Value) : (slot == "primary" ? "主要额度" : "次要额度");
                var reset = Json.Number(Json.Get(raw, "resetsAt"));
                Windows.Add(new QuotaWindow { Name = (multiple ? name + " · " : "") + label,
                    Used = used.Value, Reset = reset.HasValue && reset.Value > 0 && reset.Value < 253402300799 ? (long?)reset.Value : null });
            }
        }
        public static string Duration(double minutes)
        {
            if (minutes == 10080) return "每周额度";
            if (minutes == 43200) return "30 天额度";
            if (minutes >= 1440 && minutes % 1440 == 0) return (minutes / 1440).ToString("0.#") + " 天额度";
            if (minutes >= 60 && minutes % 60 == 0) return (minutes / 60).ToString("0.#") + " 小时额度";
            return minutes.ToString("0.#") + " 分钟额度";
        }
    }

    sealed class UsageUnavailable : Exception
    {
        public UsageUnavailable(string message) : base(message) { }
    }

    sealed class UsageClient
    {
        readonly string explicitPath;
        readonly object processLock = new object();
        Process active;
        public UsageClient(string path = null) { explicitPath = path; }
        public static string LocateCodex()
        {
            var custom = Environment.GetEnvironmentVariable("MADOKA_CODEX_PATH");
            if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom) && Path.GetExtension(custom).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return custom;
            var candidates = new List<string>();
            foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                foreach (var item in (Environment.GetEnvironmentVariable("PATH", scope) ?? "").Split(';'))
                {
                    try { candidates.Add(Path.Combine(Environment.ExpandEnvironmentVariables(item.Trim(' ', '"')), "codex.exe")); } catch { }
                }
            var bundled = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
            if (Directory.Exists(bundled))
                candidates.AddRange(Directory.GetDirectories(bundled).OrderByDescending(Directory.GetLastWriteTimeUtc).Select(p => Path.Combine(p, "codex.exe")));
            var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe");
            candidates.Add(npm);
            return candidates.FirstOrDefault(File.Exists);
        }
        public void Stop()
        {
            lock (processLock)
            {
                try { if (active != null && !active.HasExited) active.Kill(); } catch { }
            }
        }
        public async Task<UsageSnapshot> ReadAsync()
        {
            var path = explicitPath ?? LocateCodex();
            if (path == null) throw new UsageUnavailable("没有找到本机 Codex。请安装并登录 Codex；也可设置 MADOKA_CODEX_PATH 指向 codex.exe。");
            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo(path, "app-server --stdio") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory };
                try
                {
                    process.Start();
                    lock (processLock) active = process;
                    // Drain without storing or printing logs, which could contain account information.
                    process.ErrorDataReceived += delegate { };
                    process.BeginErrorReadLine();
                    var deadline = DateTime.UtcNow.AddSeconds(25);
                    await Send(process, new { id = 1, method = "initialize", @params = new {
                    clientInfo = new { name = "madoka_desktop_pet", title = "Madoka Desktop Pet", version = "1.1.0" } } }).ConfigureAwait(false);
                    await Response(process, 1, deadline).ConfigureAwait(false);
                    await Send(process, new { method = "initialized", @params = new { } }).ConfigureAwait(false);
                    await Send(process, new { id = 2, method = "account/rateLimits/read" }).ConfigureAwait(false);
                    return UsageSnapshot.Parse(await Response(process, 2, deadline).ConfigureAwait(false));
                }
                catch (UsageUnavailable) { throw; }
                catch { throw new UsageUnavailable("暂时无法连接 Codex。请确认 Codex 已登录、网络正常，再点刷新。"); }
                finally
                {
                    lock (processLock) if (ReferenceEquals(active, process)) active = null;
                    try { process.StandardInput.Close(); } catch { }
                    try { if (!process.HasExited) { process.Kill(); process.WaitForExit(2000); } } catch { }
                }
            }
        }
        static async Task Send(Process process, object message)
        {
            await process.StandardInput.WriteLineAsync(Json.Codec.Serialize(message)).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        static async Task<object> Response(Process process, int id, DateTime deadline)
        {
            while (true)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) throw new UsageUnavailable("读取额度超时。请检查网络后再刷新。");
                var read = process.StandardOutput.ReadLineAsync();
                if (await Task.WhenAny(read, Task.Delay(left)).ConfigureAwait(false) != read)
                    throw new UsageUnavailable("读取额度超时。请检查网络后再刷新。");
                var line = await read.ConfigureAwait(false);
                if (line == null) throw new UsageUnavailable("Codex 连接已结束。请确认 Codex 能正常启动并已登录。");
                object message;
                try { message = Json.Read(line); } catch { continue; }
                var responseId = Json.Get(message, "id");
                if (Json.Str(responseId) == id.ToString(CultureInfo.InvariantCulture))
                {
                    if (Json.Get(message, "error") != null)
                        throw new UsageUnavailable("Codex 尚未返回额度。请确认已用 ChatGPT 账号登录，API Key 登录不提供订阅额度。");
                    return Json.Get(message, "result");
                }
                // No auth refresh or permission action is ever performed by this read-only client.
                if (responseId != null && Json.Get(message, "method") != null)
                    await Send(process, new { id = responseId, error = new { code = -32601, message = "Read-only client does not support server requests" } }).ConfigureAwait(false);
            }
        }
    }

    sealed class PetTheme
    {
        readonly Dictionary<string, Brush> colors = new Dictionary<string, Brush>();
        public PetTheme(object values)
        {
            foreach (var key in new[] { "ink", "muted", "accent", "accentSoft", "surface", "border", "bubble", "bubbleBorder", "speech", "card", "track", "preview" })
            {
                var color = Json.Str(Json.Get(values, key));
                if (color.Length == 0) throw new InvalidDataException("Missing theme color: " + key);
                var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color); brush.Freeze(); colors.Add(key, brush);
            }
        }
        public Brush this[string key] { get { return colors[key]; } }
    }

    sealed class PetCharacter
    {
        public string Id;
        public string Name;
        public string ShortName;
        public string Costume;
        public string ImageResource;
        public string IdleResource;
        public string DialogueResource;
        public PetTheme Theme;
        public string Label { get { return Name + " · " + Costume; } }
        public Int32Rect SourceCrop { get { var loaded = Image; return imageCrop; } }
        BitmapSource image;
        Int32Rect imageCrop;
        int originalWidth, originalHeight;
        IdleAnimation idle;
        bool idleLoaded;
        public IdleAnimation Idle
        {
            get { if (!idleLoaded) { idle = string.IsNullOrEmpty(IdleResource) ? null : IdleAnimation.Load(IdleResource, this); idleLoaded = true; } return idle; }
        }
        public BitmapSource Image
        {
            get
            {
                if (image == null)
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ImageResource))
                    {
                        var source = new BitmapImage(); source.BeginInit(); source.CacheOption = BitmapCacheOption.OnLoad;
                        source.StreamSource = stream; source.EndInit(); source.Freeze();
                        // Fit the visible figure rather than the generator's differing canvas margins.
                        // This changes display bounds only; the generated PNG remains untouched.
                        var rgba = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                        var pixels = new byte[rgba.PixelWidth * rgba.PixelHeight * 4]; rgba.CopyPixels(pixels, rgba.PixelWidth * 4, 0);
                        int left = rgba.PixelWidth, top = rgba.PixelHeight, right = -1, bottom = -1;
                        for (int y = 0; y < rgba.PixelHeight; y++) for (int x = 0; x < rgba.PixelWidth; x++)
                            if (pixels[(y * rgba.PixelWidth + x) * 4 + 3] >= 24)
                            { left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x); bottom = Math.Max(bottom, y); }
                        if (right < left) throw new InvalidDataException("Empty portrait: " + ImageResource);
                        left = Math.Max(0, left - 12); top = Math.Max(0, top - 12);
                        right = Math.Min(rgba.PixelWidth - 1, right + 12); bottom = Math.Min(rgba.PixelHeight - 1, bottom + 12);
                        originalWidth = source.PixelWidth; originalHeight = source.PixelHeight;
                        imageCrop = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
                        image = new CroppedBitmap(source, imageCrop); image.Freeze();
                    }
                }
                return image;
            }
        }
        public BitmapSource RegisteredFrame(string resource)
        {
            var baseImage = Image;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                var source = new BitmapImage(); source.BeginInit(); source.CacheOption = BitmapCacheOption.OnLoad;
                source.StreamSource = stream; source.EndInit(); source.Freeze();
                if (source.PixelWidth != originalWidth || source.PixelHeight != originalHeight) throw new InvalidDataException("Idle frame canvas mismatch.");
                // Every animation frame uses exactly the base crop, never its own visible bounds.
                var frame = new CroppedBitmap(source, imageCrop); frame.Freeze(); return frame;
            }
        }
    }

    static class CharacterCatalog
    {
        public static readonly PetCharacter[] All = Load();
        static PetCharacter[] Load()
        {
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("characters.json"), Encoding.UTF8))
            {
                return ((IEnumerable)Json.Get(Json.Read(reader.ReadToEnd()), "characters")).Cast<object>().Select(raw => new PetCharacter {
                    Id = Json.Str(Json.Get(raw, "id")), Name = Json.Str(Json.Get(raw, "name")), ShortName = Json.Str(Json.Get(raw, "shortName")),
                    Costume = Json.Str(Json.Get(raw, "costume")), ImageResource = Json.Str(Json.Get(raw, "image")),
                    IdleResource = Json.Str(Json.Get(raw, "idleAnimation")),
                    DialogueResource = Json.Str(Json.Get(raw, "dialogues")), Theme = new PetTheme(Json.Get(raw, "theme")) }).ToArray();
            }
        }
        public static PetCharacter Get(string id) { return All.FirstOrDefault(p => p.Id == id) ?? All.First(p => p.Id == "madoka"); }
    }

    sealed class DialogueBook
    {
        readonly Dictionary<string, object> data;
        readonly Random random = new Random();
        string last = "";
        public DialogueBook(string resource = "dialogues.madoka.json")
        {
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource), Encoding.UTF8))
                data = Json.Map(Json.Read(reader.ReadToEnd()));
        }
        public string Next(string category)
        {
            object values;
            if (!data.TryGetValue(category, out values)) values = data["idle"];
            var lines = ((IEnumerable)values).Cast<object>().Select(Json.Str).Where(s => s != last).ToArray();
            if (lines.Length == 0) lines = ((IEnumerable)values).Cast<object>().Select(Json.Str).ToArray();
            return last = lines[random.Next(lines.Length)];
        }
        public double NextDelay() { return random.Next(55, 111); }
        public int Count { get { return data.Where(e => e.Value is object[]).Sum(e => ((object[])e.Value).Length); } }
    }

    sealed class PetState
    {
        public string CharacterId = "madoka";
        public double Left = double.NaN;
        public double Top = double.NaN;
        public double Scale = 1;
        public bool Paused;
        public bool Topmost = true;
        public bool Animate = true;
        public bool VoiceEnabled;
        public double VoiceVolume = .5;
        public double VoiceRestoreVolume = .5;
        readonly string statePath;
        public PetState(string path = null) { statePath = path ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.json"); }
        public static PetState Parse(object data, string path = null)
        {
            var state = new PetState(path);
            state.CharacterId = CharacterCatalog.Get(Json.Str(Json.Get(data, "characterId"))).Id;
            state.Left = Json.Number(Json.Get(data, "left")) ?? double.NaN;
            state.Top = Json.Number(Json.Get(data, "top")) ?? double.NaN;
            state.Scale = Math.Max(.7, Math.Min(1.5, Json.Number(Json.Get(data, "scale")) ?? 1));
            state.Paused = object.Equals(Json.Get(data, "paused"), true);
            state.Topmost = !object.Equals(Json.Get(data, "topmost"), false);
            state.Animate = !object.Equals(Json.Get(data, "animate"), false);
            state.VoiceEnabled = object.Equals(Json.Get(data, "voiceEnabled"), true);
            state.VoiceVolume = Math.Max(0, Math.Min(1, Json.Number(Json.Get(data, "voiceVolume")) ?? .5));
            state.VoiceRestoreVolume = state.VoiceVolume > 0 ? state.VoiceVolume :
                Math.Max(.01, Math.Min(1, Json.Number(Json.Get(data, "voiceRestoreVolume")) ?? .5));
            return state;
        }
        public static PetState Load(string path = null)
        {
            var state = new PetState(path);
            try
            {
                return Parse(Json.Read(File.ReadAllText(state.statePath, Encoding.UTF8)), path);
            }
            catch { }
            return state;
        }
        public void Save()
        {
            try { File.WriteAllText(statePath, Json.Codec.Serialize(new { characterId = CharacterId, left = Left, top = Top, scale = Scale, paused = Paused, topmost = Topmost, animate = Animate, voiceEnabled = VoiceEnabled, voiceVolume = VoiceVolume, voiceRestoreVolume = VoiceRestoreVolume }), new UTF8Encoding(false)); } catch { }
        }
    }

    sealed partial class PetWindow : Window
    {
        DialogueBook dialogues;
        PetCharacter character;
        readonly UsageClient client = new UsageClient();
        readonly PetState state;
        readonly DispatcherTimer talkTimer = new DispatcherTimer();
        readonly DispatcherTimer hideTimer = new DispatcherTimer();
        readonly DispatcherTimer refreshTimer = new DispatcherTimer();
        readonly DispatcherTimer idleTimer = new DispatcherTimer();
        readonly DispatcherTimer voiceSettingsTimer = new DispatcherTimer();
        readonly Stopwatch idleClock = new Stopwatch();
        readonly ScaleTransform idleBreath = new ScaleTransform(1, 1);
        IdleTimeline idleTimeline;
        HairSwayRenderer hairRenderer;
        readonly Dictionary<string, HairSwayRenderer> hairRenderers = new Dictionary<string, HairSwayRenderer>();
        int idleFrame;
        Action<int> idleFrameObserver;
        readonly Image figure = new Image();
        readonly Border bubble = new Border();
        readonly TextBlock bubbleText = new TextBlock();
        readonly TranslateTransform breathing = new TranslateTransform();
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly VoicePlayback voice = new VoicePlayback();
        VoicePack voicePack;
        readonly ScaleTransform scaleTransform = new ScaleTransform(1, 1);
        Window panel;
        StackPanel panelCards;
        TextBlock panelStatus;
        TextBlock panelLine;
        Button refreshButton;
        Slider voiceVolumeSlider;
        TextBlock voiceVolumeLabel;
        Button voiceMuteButton;
        bool syncingVoiceVolume;
        readonly bool localVolumeCheck;
        readonly Dictionary<string, Button> characterButtons = new Dictionary<string, Button>();
        bool trayReady;
        UsageSnapshot snapshot;
        string fetchError;
        bool fetching;
        bool closed;
        bool dragged;
        bool preview;
        Point press;
        PetTheme Theme { get { return character.Theme; } }
        Brush Ink { get { return Theme["ink"]; } }
        Brush Muted { get { return Theme["muted"]; } }
        Brush Accent { get { return Theme["accent"]; } }
        public static Brush Brush(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        static TextBlock Text(string text, double size, Brush color)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        }
        public PetWindow(bool forPreview = false, string smokeDirectory = null, bool volumeSmokeOnly = false, bool chatSmokeOnly = false, bool idleSmokeOnly = false)
        {
            preview = forPreview;
            localVolumeCheck = volumeSmokeOnly || chatSmokeOnly || idleSmokeOnly;
            chatRootOverride = chatSmokeOnly ? Path.GetFullPath(smokeDirectory) : null;
            state = PetState.Load(forPreview ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "qa", "preview-state.json") :
                (smokeDirectory == null ? null : Path.Combine(smokeDirectory, "smoke-state.json")));
            character = CharacterCatalog.Get(state.CharacterId);
            dialogues = new DialogueBook(character.DialogueResource);
            voicePack = new VoicePack(AppDomain.CurrentDomain.BaseDirectory, character.Id);
            Title = character.Name + " · 桌宠";
            Width = 290; Height = 370;
            AllowsTransparency = true; WindowStyle = WindowStyle.None; Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = state.Topmost;
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            var stage = new Grid { Width = 290, Height = 370, LayoutTransform = scaleTransform };
            Content = stage;
            figure.Width = 224; figure.Height = 254;
            figure.VerticalAlignment = VerticalAlignment.Bottom; figure.HorizontalAlignment = HorizontalAlignment.Center;
            figure.Margin = new Thickness(0, 0, 0, 9);
            figure.Stretch = Stretch.Uniform;
            figure.Source = character.Image; Icon = character.Image;
            figure.ToolTip = "单击查看额度 · 拖动换位置 · 右键打开菜单";
            var motion = new TransformGroup(); motion.Children.Add(idleBreath); motion.Children.Add(breathing);
            figure.Cursor = Cursors.Hand; figure.RenderTransform = motion; figure.RenderTransformOrigin = new Point(.5, 1);
            RenderOptions.SetBitmapScalingMode(figure, BitmapScalingMode.HighQuality);
            stage.Children.Add(figure);
            bubble.Background = Theme["bubble"]; bubble.BorderBrush = Theme["bubbleBorder"]; bubble.BorderThickness = new Thickness(1);
            bubble.CornerRadius = new CornerRadius(17, 17, 4, 17); bubble.Padding = new Thickness(16, 12, 16, 12);
            bubble.HorizontalAlignment = HorizontalAlignment.Center; bubble.VerticalAlignment = VerticalAlignment.Top;
            bubble.Width = 258; bubble.Margin = new Thickness(0, 5, 0, 0); bubble.Visibility = Visibility.Hidden;
            bubbleText.FontSize = 13; bubbleText.LineHeight = 21; bubbleText.TextWrapping = TextWrapping.Wrap; bubbleText.Foreground = Ink;
            bubble.Child = bubbleText; stage.Children.Add(bubble);
            figure.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                press = PointToScreen(e.GetPosition(this)); dragged = false; figure.CaptureMouse(); e.Handled = true;
            };
            figure.MouseMove += delegate(object sender, MouseEventArgs e) {
                if (!figure.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                var now = PointToScreen(e.GetPosition(this));
                if (Math.Abs(now.X - press.X) + Math.Abs(now.Y - press.Y) < 5) return;
                figure.ReleaseMouseCapture(); dragged = true;
                HidePanel();
                try { DragMove(); } catch { }
                ClampToScreen(); SaveState(); Say("drag");
            };
            figure.MouseLeftButtonUp += delegate {
                figure.ReleaseMouseCapture();
                if (!dragged) TogglePanel();
            };
            bubble.MouseLeftButtonUp += delegate { bubble.Visibility = Visibility.Hidden; voice.Stop(); };
            ContextMenu = BuildMenu();
            Loaded += delegate {
                if (preview) return;
                if (idleSmokeOnly) { SetScale(1); RestorePosition(); RunRinzeIdleSmoke(smokeDirectory); return; }
                if (chatSmokeOnly) { SetScale(1); RestorePosition(); OpenPanel(false); RunChatSmoke(smokeDirectory); return; }
                if (volumeSmokeOnly) { SetScale(1); RestorePosition(); OpenPanel(false); RunVolumeSmoke(smokeDirectory); return; }
                SetScale(state.Scale); RestorePosition(); SetupTray(); StartBreathing();
                talkTimer.Interval = TimeSpan.FromSeconds(dialogues.NextDelay());
                talkTimer.Start(); refreshTimer.Start(); Say("startup");
                RefreshUsage(false);
                if (smokeDirectory != null) RunSmoke(smokeDirectory);
            };
            LocationChanged += delegate { if (panel != null && panel.IsVisible) PositionPanel(); };
            talkTimer.Tick += delegate {
                talkTimer.Interval = TimeSpan.FromSeconds(dialogues.NextDelay());
                if (!state.Paused && (panel == null || !panel.IsVisible)) Say(AmbientCategory());
            };
            hideTimer.Interval = TimeSpan.FromSeconds(9);
            hideTimer.Tick += delegate { bubble.Visibility = Visibility.Hidden; hideTimer.Stop(); };
            refreshTimer.Interval = TimeSpan.FromSeconds(60);
            refreshTimer.Tick += delegate { RefreshUsage(false); };
            idleTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / 30);
            idleTimer.Tick += delegate { if (idleTimeline != null) ApplyIdlePose(idleTimeline.Sample(idleClock.Elapsed.TotalSeconds)); };
            voiceSettingsTimer.Interval = TimeSpan.FromMilliseconds(350);
            voiceSettingsTimer.Tick += delegate { voiceSettingsTimer.Stop(); SaveState(); };
            if (!preview) SystemParameters.StaticPropertyChanged += MotionSettingsChanged;
            Closed += delegate {
                closed = true; DisposeChat(); SaveState(); talkTimer.Stop(); hideTimer.Stop(); refreshTimer.Stop(); idleTimer.Stop(); voiceSettingsTimer.Stop(); idleClock.Stop(); client.Stop(); voice.Dispose();
                hairRenderer = null; hairRenderers.Clear();
                SystemParameters.StaticPropertyChanged -= MotionSettingsChanged;
                if (panel != null) panel.Close(); tray.Visible = false; tray.Dispose();
            };
        }
        void SwitchCharacter(string id)
        {
            var next = CharacterCatalog.Get(id);
            if (next.Id == character.Id) return;
            if (chatPanel != null) { chatPanel.Dispose(); chatPanel = null; }
            // Load every resource first so a failed load cannot leave a mixed character/theme.
            var nextImage = next.Image;
            var nextIdle = next.Idle;
            var nextDialogue = new DialogueBook(next.DialogueResource);
            voice.Stop();
            character = next; dialogues = nextDialogue; state.CharacterId = next.Id;
            voicePack = new VoicePack(AppDomain.CurrentDomain.BaseDirectory, character.Id);
            figure.Source = nextImage; Icon = nextImage; Title = next.Name + " · 桌宠";
            StartBreathing();
            hideTimer.Stop(); bubble.Visibility = Visibility.Hidden; bubbleText.Text = "";
            bubble.Background = Theme["bubble"]; bubble.BorderBrush = Theme["bubbleBorder"]; bubbleText.Foreground = Ink;
            ContextMenu = BuildMenu();
            if (trayReady) SetupTray();
            if (panel != null)
            {
                BuildPanelContent();
                SetPanelDialogue("startup"); RenderUsage();
                panel.UpdateLayout(); PositionPanel();
            }
            // A switch keeps the usage request, snapshot, location and other preferences intact.
            talkTimer.Interval = TimeSpan.FromSeconds(dialogues.NextDelay());
            if (!preview) { SaveState(); if (panel == null || !panel.IsVisible) Say("startup"); }
        }
        void StartBreathing()
        {
            idleTimer.Stop(); idleClock.Reset(); idleTimeline = null; hairRenderer = null; idleFrame = 0;
            breathing.BeginAnimation(TranslateTransform.YProperty, null); breathing.Y = 0;
            idleBreath.ScaleX = idleBreath.ScaleY = 1; figure.Source = character.Image;
            if (preview || !state.Animate || !SystemParameters.ClientAreaAnimation || closed) return;
            if (character.Idle != null)
            {
                if (character.Idle.Hair != null && !hairRenderers.TryGetValue(character.Id, out hairRenderer))
                {
                    hairRenderer = new HairSwayRenderer(character, character.Idle); hairRenderers.Add(character.Id, hairRenderer);
                }
                idleTimeline = new IdleTimeline(character.Idle); idleClock.Start(); idleTimer.Start(); return;
            }
            var animation = new DoubleAnimation(0, -2.5, TimeSpan.FromSeconds(2.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            breathing.BeginAnimation(TranslateTransform.YProperty, animation);
        }
        void ApplyIdlePose(IdlePose pose)
        {
            var animation = character.Idle;
            if (animation == null) return;
            var next = hairRenderer == null ? animation.Frames[pose.Frame] : hairRenderer.Render(pose.Frame, pose.HairPhase);
            if (figure.Source != next) figure.Source = next;
            idleFrame = pose.Frame;
            if (idleFrameObserver != null) idleFrameObserver(pose.Frame);
            idleBreath.ScaleX = pose.ScaleX; idleBreath.ScaleY = pose.ScaleY;
        }
        void SetIdleMotion(bool enabled) { state.Animate = enabled; StartBreathing(); SaveState(); }
        void MotionSettingsChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "ClientAreaAnimation" && !closed) Dispatcher.BeginInvoke(new Action(StartBreathing));
        }
        void Say(string category)
        {
            if (state.Paused || ChatVisible) return;
            bubbleText.Text = dialogues.Next(category); bubble.Visibility = Visibility.Visible; bubble.Opacity = 0;
            bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            hideTimer.Stop(); hideTimer.Interval = TimeSpan.FromSeconds(9); hideTimer.Start();
            PlayVoice(bubbleText.Text, true);
        }
        void PlayVoice(string caption, bool inBubble)
        {
            voice.Stop();
            if (preview || !state.VoiceEnabled || closed) return;
            voice.Play(voicePack.AudioFor(caption), state.VoiceVolume, seconds => {
                if (!inBubble || bubbleText.Text != caption || bubble.Visibility != Visibility.Visible) return;
                hideTimer.Stop(); hideTimer.Interval = TimeSpan.FromSeconds(Math.Max(9, seconds + .7)); hideTimer.Start();
            });
        }
        void SetPanelDialogue(string category)
        {
            if (panelLine == null || ChatVisible) return;
            panelLine.Text = dialogues.Next(category); PlayVoice(panelLine.Text, false);
        }
        void SetVoiceEnabled(bool enabled) { state.VoiceEnabled = enabled; if (!enabled) voice.Stop(); UpdateVoiceVolumeControls(); SaveState(); }
        void SetVoiceVolume(double value)
        {
            state.VoiceVolume = Math.Round(Math.Max(0, Math.Min(1, value)), 2);
            if (state.VoiceVolume > 0) state.VoiceRestoreVolume = state.VoiceVolume;
            voice.SetVolume(state.VoiceVolume);
            UpdateVoiceVolumeControls();
            // Apply every change immediately; save only after dragging settles.
            if (!preview) { voiceSettingsTimer.Stop(); voiceSettingsTimer.Start(); }
        }
        void ToggleVoiceMute()
        {
            if (!state.VoiceEnabled)
            {
                SetVoiceEnabled(true);
                if (state.VoiceVolume == 0) SetVoiceVolume(state.VoiceRestoreVolume);
                return;
            }
            SetVoiceVolume(state.VoiceVolume > 0 ? 0 : state.VoiceRestoreVolume);
        }
        void UpdateVoiceVolumeControls()
        {
            if (voiceVolumeSlider == null) return;
            syncingVoiceVolume = true;
            try
            {
                voiceVolumeSlider.Value = state.VoiceVolume * 100;
                voiceVolumeLabel.Text = state.VoiceEnabled ? (state.VoiceVolume * 100).ToString("0") + "%" : "已关闭";
                voiceMuteButton.Content = state.VoiceEnabled && state.VoiceVolume > 0 ? "\uE767" : "\uE74F";
                var action = !state.VoiceEnabled ? "开启语音" : state.VoiceVolume > 0 ? "静音" : "取消静音";
                voiceMuteButton.ToolTip = action + " · 仅影响桌宠语音";
                System.Windows.Automation.AutomationProperties.SetName(voiceMuteButton, action);
            }
            finally { syncingVoiceVolume = false; }
        }
        void OpenVoiceVolume()
        {
            OpenPanel(false);
            voiceVolumeSlider.BringIntoView(); voiceVolumeSlider.Focus();
        }
        void PreviewVoice()
        {
            voicePack = new VoicePack(AppDomain.CurrentDomain.BaseDirectory, character.Id);
            var line = voicePack.FirstAvailable;
            if (line == null)
            {
                MessageBox.Show(this, "这个角色还没有可播放的语音。\n音频准备好后，放入对应角色的语音包即可。", "语音尚未准备好", MessageBoxButton.OK, MessageBoxImage.Information); return;
            }
            SetVoiceEnabled(true); bubbleText.Text = line.Caption; bubble.Visibility = Visibility.Visible; bubble.Opacity = 1;
            hideTimer.Stop(); hideTimer.Interval = TimeSpan.FromSeconds(9); hideTimer.Start(); PlayVoice(line.Caption, true);
        }
        string AmbientCategory()
        {
            if (snapshot != null && fetchError == null && !snapshot.Stale)
            {
                if (snapshot.MinimumRemaining <= 0) return "empty";
                if (snapshot.MinimumRemaining <= 15) return "low";
            }
            return DateTime.Now.Hour >= 23 || DateTime.Now.Hour < 5 ? "night" : "idle";
        }
        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu { FontFamily = FontFamily, Background = Theme["surface"], Foreground = Ink, BorderBrush = Theme["border"] };
            Action<string, Action> add = (label, action) => { var item = new MenuItem { Header = label }; item.Click += delegate { action(); }; menu.Items.Add(item); };
            var characters = new MenuItem { Header = "切换角色" };
            foreach (var profile in CharacterCatalog.All)
            {
                var selected = profile;
                var option = new MenuItem { Header = profile.Label, IsCheckable = true, IsChecked = profile.Id == character.Id };
                option.Click += delegate { SwitchCharacter(selected.Id); }; characters.Items.Add(option);
            }
            menu.Items.Add(characters); menu.Items.Add(new Separator());
            add("查看用量", delegate { OpenPanel(); });
            add("换一句台词", delegate { Say(AmbientCategory()); });
            var pause = new MenuItem { Header = "暂停随机台词", IsCheckable = true, IsChecked = state.Paused };
            pause.Click += delegate { SetPaused(pause.IsChecked); }; menu.Items.Add(pause);
            var motion = new MenuItem { Header = "暂停待机动画", IsCheckable = true, IsChecked = !state.Animate };
            motion.Click += delegate { SetIdleMotion(!motion.IsChecked); }; menu.Items.Add(motion);
            var voiceOption = new MenuItem { Header = "启用日语语音", IsCheckable = true, IsChecked = state.VoiceEnabled };
            voiceOption.Click += delegate { SetVoiceEnabled(voiceOption.IsChecked); }; menu.Items.Add(voiceOption);
            var volume = new MenuItem { Header = "语音音量" };
            var openVolume = new MenuItem { Header = "打开音量滑块…" };
            openVolume.Click += delegate { OpenVoiceVolume(); }; volume.Items.Add(openVolume); volume.Items.Add(new Separator());
            foreach (var level in new[] { 0.0, .25, .5, .75, 1.0 })
            {
                var selected = level; var item = new MenuItem { Header = (level * 100).ToString("0") + "%", IsCheckable = true };
                item.Click += delegate { SetVoiceVolume(selected); }; volume.Items.Add(item);
                volume.SubmenuOpened += delegate { item.IsChecked = Math.Abs(state.VoiceVolume - selected) < .001; };
            }
            menu.Items.Add(volume); add("试听角色语音", PreviewVoice);
            var pinned = new MenuItem { Header = "始终置顶", IsCheckable = true, IsChecked = state.Topmost };
            pinned.Click += delegate { Topmost = state.Topmost = pinned.IsChecked; if (panel != null) panel.Topmost = Topmost; SaveState(); }; menu.Items.Add(pinned);
            var sizes = new MenuItem { Header = "人物大小" };
            foreach (var size in new[] { .8, 1, 1.2, 1.5 })
            {
                var current = size;
                var option = new MenuItem { Header = (size * 100).ToString("0") + "%" };
                option.Click += delegate { SetScale(current); ClampToScreen(); SaveState(); }; sizes.Items.Add(option);
            }
            menu.Items.Add(sizes); add("移回屏幕右下角", delegate { DefaultPosition(); SaveState(); });
            menu.Items.Add(new Separator()); add("退出" + character.ShortName, delegate { Close(); });
            menu.Opened += delegate { pause.IsChecked = state.Paused; motion.IsChecked = !state.Animate; pinned.IsChecked = Topmost; voiceOption.IsChecked = state.VoiceEnabled; };
            return menu;
        }
        void SetupTray()
        {
            tray.Icon = System.Drawing.SystemIcons.Application;
            tray.Text = character.Name + " · 单击人物查看 Codex 额度";
            var menu = new Forms.ContextMenuStrip { BackColor = System.Drawing.ColorTranslator.FromHtml(Theme["surface"].ToString()),
                ForeColor = System.Drawing.ColorTranslator.FromHtml(Ink.ToString()) };
            menu.Items.Add("显示" + character.ShortName, null, delegate { Show(); Activate(); ClampToScreen(); });
            var characters = new Forms.ToolStripMenuItem("切换角色");
            foreach (var profile in CharacterCatalog.All)
            {
                var selected = profile;
                var option = new Forms.ToolStripMenuItem(profile.Label) { Checked = profile.Id == character.Id };
                option.Click += delegate { SwitchCharacter(selected.Id); }; characters.DropDownItems.Add(option);
            }
            menu.Items.Add(characters);
            menu.Items.Add("查看用量", null, delegate { OpenPanel(); });
            var pause = new Forms.ToolStripMenuItem("暂停随机台词") { CheckOnClick = true, Checked = state.Paused };
            pause.Click += delegate { SetPaused(pause.Checked); }; menu.Items.Add(pause);
            var motion = new Forms.ToolStripMenuItem("暂停待机动画") { CheckOnClick = true, Checked = !state.Animate };
            motion.Click += delegate { SetIdleMotion(!motion.Checked); }; menu.Items.Add(motion);
            var voiceOption = new Forms.ToolStripMenuItem("启用日语语音") { CheckOnClick = true, Checked = state.VoiceEnabled };
            voiceOption.Click += delegate { SetVoiceEnabled(voiceOption.Checked); }; menu.Items.Add(voiceOption);
            menu.Items.Add("试听角色语音", null, delegate { PreviewVoice(); });
            menu.Items.Add("语音音量…", null, delegate { OpenVoiceVolume(); });
            menu.Opening += delegate { pause.Checked = state.Paused; motion.Checked = !state.Animate; voiceOption.Checked = state.VoiceEnabled; };
            menu.Items.Add("退出", null, delegate { Close(); });
            var previous = tray.ContextMenuStrip; tray.ContextMenuStrip = menu;
            if (previous != null) previous.Dispose();
            if (!trayReady) { tray.DoubleClick += delegate { OpenPanel(); }; trayReady = true; }
            tray.Visible = true;
        }
        void SetPaused(bool paused)
        {
            state.Paused = paused;
            if (paused) { bubble.Visibility = Visibility.Hidden; hideTimer.Stop(); voice.Stop(); }
            SaveState();
        }
        void SetScale(double scale)
        {
            state.Scale = scale; Width = 290 * scale; Height = 370 * scale; scaleTransform.ScaleX = scale; scaleTransform.ScaleY = scale;
            if (panel != null && panel.IsVisible) PositionPanel();
        }
        void RestorePosition()
        {
            if (double.IsNaN(state.Left) || double.IsNaN(state.Top)) DefaultPosition();
            else { Left = state.Left; Top = state.Top; ClampToScreen(); }
        }
        Rect CurrentWorkArea()
        {
            if (!IsLoaded) return SystemParameters.WorkArea;
            // Forms monitor bounds are physical pixels; WPF uses device-independent units.
            var source = PresentationSource.FromVisual(this);
            if (source == null || source.CompositionTarget == null) return SystemParameters.WorkArea;
            var at = PointToScreen(new Point(Width / 2, Height / 2));
            var bounds = Forms.Screen.FromPoint(new System.Drawing.Point((int)at.X, (int)at.Y)).WorkingArea;
            var transform = source.CompositionTarget.TransformFromDevice;
            var origin = transform.Transform(new Point(bounds.Left, bounds.Top));
            var extent = transform.Transform(new Point(bounds.Right, bounds.Bottom));
            return new Rect(origin, extent);
        }
        void DefaultPosition()
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width - 28; Top = area.Bottom - Height - 16;
        }
        void ClampToScreen()
        {
            var area = CurrentWorkArea();
            Left = Math.Max(area.Left, Math.Min(area.Right - Width, Left));
            Top = Math.Max(area.Top, Math.Min(area.Bottom - Height, Top));
        }
        void SaveState() { if (preview) return; state.Left = Left; state.Top = Top; state.Save(); }
        void TogglePanel() { if (panel != null && panel.IsVisible) HidePanel(); else OpenPanel(); }
        void OpenPanel() { OpenPanel(true); }
        void OpenPanel(bool speak)
        {
            if (panel == null) CreatePanel();
            bubble.Visibility = Visibility.Hidden;
            if (speak && !chatMode) SetPanelDialogue(fetchError == null ? "click" : "error");
            else panelLine.Text = dialogues.Next(fetchError == null ? "click" : "error");
            RenderUsage(); PositionPanel(); panel.Show(); panel.Activate();
            if (!localVolumeCheck && !fetching && (snapshot == null || fetchError != null || DateTime.Now - snapshot.FetchedAt > TimeSpan.FromSeconds(15))) RefreshUsage(false);
        }
        Button MakeButton(string label, bool primary = false)
        {
            var template = (ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
                "<Border x:Name='frame' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' CornerRadius='8' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>" +
                "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
                "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='Opacity' Value='0.84'/></Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='frame' Property='Opacity' Value='0.45'/></Trigger>" +
                "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='frame' Property='BorderThickness' Value='1'/><Setter TargetName='frame' Property='BorderBrush' Value='{DynamicResource {x:Static SystemColors.ControlTextBrushKey}}'/></Trigger>" +
                "</ControlTemplate.Triggers></ControlTemplate>");
            return new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Cursor = Cursors.Hand, Template = template,
                FontSize = 12, Foreground = primary ? Brushes.White : Accent, Background = primary ? Accent : Theme["accentSoft"],
                BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 8, 0) };
        }
        void CreatePanel()
        {
            panel = new Window { Title = character.ShortName + " · Codex 用量", Width = 354, Height = Math.Min(680, CurrentWorkArea().Height - 24), SizeToContent = SizeToContent.Manual,
                MaxHeight = Math.Max(320, CurrentWorkArea().Height - 24), WindowStyle = WindowStyle.None,
                AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = Topmost, FontFamily = FontFamily };
            if (!preview) panel.Owner = this;
            panel.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { HidePanel(); e.Handled = true; } };
            panel.SizeChanged += delegate { if (panel.IsVisible) PositionPanel(); };
            BuildPanelContent();
        }
        void BuildPanelContent()
        {
            panel.Title = character.ShortName + " · Codex 用量";
            var shell = new Border { Background = Theme["surface"], BorderBrush = Theme["border"], BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(20), Padding = new Thickness(21, 18, 21, 18) };
            panel.Content = shell;
            var layout = new Grid(); shell.Child = layout;
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var stack = new StackPanel(); layout.Children.Add(stack);
            var header = new DockPanel();
            var close = MakeButton("×"); close.FontSize = 18; close.Padding = new Thickness(8, 0, 8, 0); close.Margin = new Thickness(0);
            close.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(close, Dock.Right); close.Click += delegate { HidePanel(); }; header.Children.Add(close);
            var heading = new StackPanel();
            panelEyebrow = Text("CODEX  /  WORK", 10, Accent); panelEyebrow.FontWeight = FontWeights.SemiBold; heading.Children.Add(panelEyebrow);
            var title = Text(character.Name, 23, Ink); title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(0, 3, 0, 0); heading.Children.Add(title);
            heading.Children.Add(Text(character.Costume, 10.5, Muted));
            header.Children.Add(heading); stack.Children.Add(header);
            var pickerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 13, 0, 0) };
            var pickerLabel = Text("角色", 11, Muted); pickerLabel.VerticalAlignment = VerticalAlignment.Center; pickerLabel.Margin = new Thickness(0, 0, 10, 0);
            pickerRow.Children.Add(pickerLabel); characterButtons.Clear();
            foreach (var profile in CharacterCatalog.All)
            {
                var selected = profile;
                var option = MakeButton(profile.ShortName, profile.Id == character.Id); option.MinWidth = 73; option.ToolTip = profile.Label;
                System.Windows.Automation.AutomationProperties.SetName(option, "切换为" + profile.Name);
                option.Click += delegate { SwitchCharacter(selected.Id); };
                characterButtons.Add(profile.Id, option); pickerRow.Children.Add(option);
            }
            stack.Children.Add(pickerRow);
            stack.Children.Add(BuildPanelTabs());
            var views = new Grid(); Grid.SetRow(views, 1); layout.Children.Add(views);
            usageView = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            views.Children.Add(usageView); stack = new StackPanel(); usageView.Content = stack;
            var speech = new Border { Background = Theme["speech"], CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 12, 0, 14) };
            panelLine = Text(dialogues.Next("click"), 12, Ink); speech.Child = panelLine; stack.Children.Add(speech);
            panelCards = new StackPanel(); stack.Children.Add(panelCards);
            panelStatus = Text("正在读取额度…", 10.5, Muted); panelStatus.Margin = new Thickness(0, 5, 0, 12); stack.Children.Add(panelStatus);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            refreshButton = MakeButton("刷新额度", true); refreshButton.Click += delegate { RefreshUsage(true); }; buttons.Children.Add(refreshButton);
            var say = MakeButton("说点什么"); say.Click += delegate { SetPanelDialogue(AmbientCategory()); }; buttons.Children.Add(say);
            stack.Children.Add(buttons);
            chatPanel = BuildChatPanel(); views.Children.Add(chatPanel);
            var footer = new StackPanel(); Grid.SetRow(footer, 2); layout.Children.Add(footer);
            footer.Children.Add(BuildVoiceVolumeControl());
            var note = Text("非官方同人 · 日语语音 / 中文字幕", 10, Muted); note.Margin = new Thickness(0, 10, 0, 0); footer.Children.Add(note);
            ApplyPanelMode();
        }
        Border BuildVoiceVolumeControl()
        {
            var card = new Border { Background = Theme["card"], CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 12, 0, 0) };
            var content = new StackPanel(); card.Child = content;
            var heading = new DockPanel();
            voiceVolumeLabel = Text("", 11, Ink); voiceVolumeLabel.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(voiceVolumeLabel, Dock.Right); heading.Children.Add(voiceVolumeLabel);
            heading.Children.Add(Text("语音音量", 11, Muted)); content.Children.Add(heading);
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) }; content.Children.Add(row);
            voiceMuteButton = MakeButton(""); voiceMuteButton.Width = 30; voiceMuteButton.Height = 28;
            voiceMuteButton.Padding = new Thickness(0); voiceMuteButton.FontSize = 15;
            voiceMuteButton.FontFamily = new FontFamily("Segoe MDL2 Assets");
            voiceMuteButton.Click += delegate { ToggleVoiceMute(); };
            DockPanel.SetDock(voiceMuteButton, Dock.Left); row.Children.Add(voiceMuteButton);
            var listen = MakeButton("试听"); listen.FontSize = 11; listen.Height = 28;
            listen.Padding = new Thickness(8, 0, 8, 0); listen.Margin = new Thickness(8, 0, 0, 0);
            listen.IsEnabled = voicePack.FirstAvailable != null;
            listen.ToolTip = listen.IsEnabled ? "试听当前角色语音" : "当前角色还没有可用的语音文件";
            listen.Click += delegate { PreviewVoice(); };
            DockPanel.SetDock(listen, Dock.Right); row.Children.Add(listen);
            voiceVolumeSlider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1,
                IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 10,
                VerticalAlignment = VerticalAlignment.Center, Height = 28, Foreground = Accent, Background = Theme["track"],
                ToolTip = "只调节桌宠语音，不改变系统音量；方向键微调，滚轮每次调节 2%" };
            System.Windows.Automation.AutomationProperties.SetName(voiceVolumeSlider, character.ShortName + "语音音量");
            voiceVolumeSlider.Template = (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>
  <Border x:Name='focus' CornerRadius='6' BorderThickness='1' BorderBrush='Transparent' Padding='1'>
    <Track x:Name='PART_Track' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
      <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type Slider}}}'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='{Binding Background, RelativeSource={RelativeSource AncestorType={x:Type Slider}}}'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
      <Track.Thumb><Thumb Width='20'><Thumb.Template><ControlTemplate TargetType='Thumb'><Grid Background='Transparent'><Ellipse Width='13' Height='13' Stroke='White' StrokeThickness='2' Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type Slider}}}'/></Grid></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
    </Track>
  </Border>
  <ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='focus' Property='BorderBrush' Value='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'/></Trigger></ControlTemplate.Triggers>
</ControlTemplate>");
            voiceVolumeSlider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e) {
                if (syncingVoiceVolume) return;
                if (e.NewValue > 0 && !state.VoiceEnabled) SetVoiceEnabled(true);
                SetVoiceVolume(e.NewValue / 100);
            };
            voiceVolumeSlider.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e) {
                voiceVolumeSlider.Value += e.Delta > 0 ? 2 : -2; e.Handled = true;
            };
            row.Children.Add(voiceVolumeSlider); UpdateVoiceVolumeControls();
            return card;
        }
        void PositionPanel()
        {
            if (panel == null) return;
            var area = CurrentWorkArea();
            var height = panel.ActualHeight > 1 ? panel.ActualHeight : 500;
            var left = Left - panel.Width - 8;
            if (left < area.Left + 8) left = Left + Width + 8;
            panel.Left = Math.Max(area.Left + 8, Math.Min(area.Right - panel.Width - 8, left));
            panel.Top = Math.Max(area.Top + 8, Math.Min(area.Bottom - height - 8, Top + Height - height));
        }
        void RenderUsage()
        {
            if (panelCards == null) return;
            panelCards.Children.Clear();
            refreshButton.IsEnabled = !fetching; refreshButton.Content = fetching ? "读取中…" : "刷新额度";
            if (snapshot == null)
            {
                var missing = new Border { Background = Theme["card"], CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 8) };
                var text = new StackPanel(); missing.Child = text;
                text.Children.Add(Text(fetching ? "正在查看你的额度" : "暂时无法获取额度", 15, Ink));
                var hint = Text(fetching ? "稍等一下。" : (fetchError ?? "点刷新额度重试。"), 12, Muted); hint.Margin = new Thickness(0, 8, 0, 0); text.Children.Add(hint);
                panelCards.Children.Add(missing); panelStatus.Text = "来源：本机 Codex 已登录账号";
                return;
            }
            bool outdated = fetchError != null || snapshot.Stale;
            if (outdated)
            {
                var warning = Text(fetchError != null ? "本次刷新失败 · 以下是上次成功读取的数据" : "上次数据已过期 · 请刷新确认", 11, Accent);
                warning.Margin = new Thickness(0, 0, 0, 10); panelCards.Children.Add(warning);
            }
            foreach (var quota in snapshot.Windows)
            {
                var card = new Border { Background = Theme["card"], CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 9) };
                var content = new StackPanel(); card.Child = content;
                content.Children.Add(Text(quota.Name, 12, Muted));
                var line = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
                var used = Text("已用 " + quota.Used.ToString("0.#") + "%", 12, Muted); used.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(used, Dock.Right); line.Children.Add(used);
                var remaining = Text("剩余 " + quota.Remaining.ToString("0.#") + "%", 23, quota.Remaining <= 15 ? Accent : Ink); remaining.FontWeight = FontWeights.SemiBold;
                line.Children.Add(remaining); content.Children.Add(line);
                var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = Math.Min(100, quota.Used), Height = 5, Foreground = Accent,
                    Background = Theme["track"], BorderThickness = new Thickness(0), ToolTip = "进度条表示已用比例" };
                content.Children.Add(bar);
                var reset = Text(quota.ResetLabel, 10.5, Muted); reset.Margin = new Thickness(0, 7, 0, 0); content.Children.Add(reset);
                panelCards.Children.Add(card);
            }
            if (snapshot.Windows.Count == 0) panelCards.Children.Add(Text("账号未提供额度百分比。", 13, Muted));
            if (snapshot.UnlimitedCredits || snapshot.CreditBalance.Length > 0)
            {
                panelCards.Children.Add(Text(snapshot.UnlimitedCredits ? "额外点数：不限量" : "额外点数余额：" + snapshot.CreditBalance, 12, Ink));
            }
            panelStatus.Text = (outdated ? "上次成功：" : "更新于 ") + snapshot.FetchedAt.ToString("MM-dd HH:mm:ss") +
                (snapshot.Plan.Length > 0 ? " · " + snapshot.Plan : "") + "\n来源：本机 Codex · 每 60 秒刷新\n显示额度比例，非 token 数或可发消息数。";
            if (fetchError != null) panelStatus.Text += "\n" + fetchError;
            PositionPanel();
        }
        async void RefreshUsage(bool requested)
        {
            if (fetching || closed) return;
            fetching = true; RenderUsage();
            try
            {
                var result = await Task.Run(() => client.ReadAsync());
                if (closed) return;
                snapshot = result; fetchError = null;
                if (requested && panelLine != null) SetPanelDialogue("refresh");
            }
            catch (UsageUnavailable ex) { if (!closed) fetchError = ex.Message; }
            catch { if (!closed) fetchError = "暂时无法读取额度，请稍后刷新。"; }
            finally { fetching = false; if (!closed) RenderUsage(); }
        }
        public void RenderPreview(string directory)
        {
            Directory.CreateDirectory(directory);
            SetScale(1);
            var stage = (Grid)Content; Content = null;
            foreach (var profile in CharacterCatalog.All)
            {
                SwitchCharacter(profile.Id);
                bubbleText.Text = dialogues.Next("startup"); bubble.Visibility = Visibility.Visible; bubble.Opacity = 1;
                stage.Background = Theme["preview"];
                stage.Measure(new Size(290, 370)); stage.Arrange(new Rect(0, 0, 290, 370)); stage.UpdateLayout();
                var petPath = Path.Combine(directory, "pet-" + profile.Id + "-preview.png");
                SaveVisual(stage, 290, 370, petPath);
                if (panel == null) CreatePanel(); else BuildPanelContent();
                snapshot = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":32,\"windowDurationMins\":300,\"resetsAt\":null},\"secondary\":{\"usedPercent\":58,\"windowDurationMins\":10080,\"resetsAt\":null}}}"));
                panelLine.Text = "预览示例 · 数字为演示数据"; RenderUsage();
                panelStatus.Text = "布局预览 · 演示数据，非账号真实用量\n实际运行时从本机 Codex 读取。";
                var root = (FrameworkElement)panel.Content; panel.Content = null;
                root.Measure(new Size(354, panel.Height)); var height = Math.Ceiling(panel.Height);
                root.Arrange(new Rect(0, 0, 354, height)); root.UpdateLayout();
                var panelPath = Path.Combine(directory, "usage-" + profile.Id + "-preview.png");
                SaveVisual(root, 354, (int)height, panelPath);
                if (profile.Id == "madoka")
                {
                    File.Copy(petPath, Path.Combine(directory, "pet-preview.png"), true);
                    File.Copy(panelPath, Path.Combine(directory, "usage-preview.png"), true);
                }
            }
        }
        public void RenderIdlePreview(string directory, string characterId = "madoka")
        {
            Directory.CreateDirectory(directory);
            SwitchCharacter(characterId); SetScale(1);
            var originalStage = (Grid)Content; Content = null; originalStage.Children.Remove(figure);
            var stage = new Grid { Width = 250, Height = 282, Background = Theme["preview"] };
            stage.Children.Add(figure);
            stage.Measure(new Size(250, 282)); stage.Arrange(new Rect(0, 0, 250, 282)); stage.UpdateLayout();
            var framesDirectory = Path.Combine(directory, character.Id + "-idle-frames"); Directory.CreateDirectory(framesDirectory);
            var animation = character.Idle;
            hairRenderer = animation.Hair == null ? null : new HairSwayRenderer(character, animation);
            const int count = 240; const double fps = 25;
            for (int i = 0; i < count; i++)
            {
                double seconds = i / fps;
                var pose = animation.PoseAt(seconds, seconds < 8 ? 4.6 : 9.0, true);
                ApplyIdlePose(pose); stage.UpdateLayout();
                SaveVisual(stage, 250, 282, Path.Combine(framesDirectory, "frame-" + i.ToString("0000") + ".png"));
            }
            // Exact runtime frames shown at normal size and as a face close-up for registration QA.
            var visual = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Theme["preview"], null, new Rect(0, 0, 750, 440));
                var crop = character.SourceCrop;
                for (int i = 0; i < 3; i++)
                {
                    var label = new[] { "Open", "Half", "Closed" }[i];
                    dc.DrawText(new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 13, Ink, 1.0), new Point(i * 250 + 14, 9));
                    var image = animation.Frames[i];
                    double scale = Math.Min(224.0 / image.PixelWidth, 254.0 / image.PixelHeight);
                    dc.DrawImage(image, new Rect(i * 250 + (250 - image.PixelWidth * scale) / 2, 286 - image.PixelHeight * scale, image.PixelWidth * scale, image.PixelHeight * scale));
                    var eyes = animation.EyeRegions;
                    int faceX = Math.Max(crop.X, eyes.Min(r => r.X) - 24), faceY = Math.Max(crop.Y, eyes.Min(r => r.Y) - 30);
                    int faceRight = Math.Min(crop.X + crop.Width, eyes.Max(r => r.X + r.Width) + 24);
                    int faceBottom = Math.Min(crop.Y + crop.Height, eyes.Max(r => r.Y + r.Height) + 35);
                    var face = new CroppedBitmap(image, new Int32Rect(faceX - crop.X, faceY - crop.Y, faceRight - faceX, faceBottom - faceY));
                    dc.DrawImage(face, new Rect(i * 250 + 7, 301, 236, 133));
                }
            }
            SaveVisual(visual, 750, 440, Path.Combine(directory, character.Id + "-idle-contact.png"));
            if (hairRenderer != null)
            {
                var hairVisual = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(hairVisual, BitmapScalingMode.HighQuality);
                using (var dc = hairVisual.RenderOpen())
                {
                    dc.DrawRectangle(Theme["preview"], null, new Rect(0, 0, 900, 610));
                    var crop = character.SourceCrop;
                    for (int i = 0; i < 3; i++)
                    {
                        double phase = new[] { .75, 0, .25 }[i];
                        var source = hairRenderer.Render(0, phase);
                        var bytes = new byte[source.PixelWidth * source.PixelHeight * 4]; source.CopyPixels(bytes, source.PixelWidth * 4, 0);
                        var snapshotImage = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, bytes, source.PixelWidth * 4);
                        snapshotImage.Freeze();
                        dc.DrawText(new FormattedText(new[] { "Sway left", "Rest", "Sway right" }[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface("Segoe UI"), 13, Ink, 1.0), new Point(i * 300 + 14, 9));
                        double scale = Math.Min(224.0 / source.PixelWidth, 254.0 / source.PixelHeight);
                        dc.DrawImage(snapshotImage, new Rect(i * 300 + (300 - source.PixelWidth * scale) / 2, 286 - source.PixelHeight * scale, source.PixelWidth * scale, source.PixelHeight * scale));
                        int hairTop = Math.Max(crop.Y, animation.Hair.Regions.Min(r => r.Y) - 15);
                        int hairBottom = Math.Min(crop.Y + crop.Height, animation.Hair.Regions.Max(r => r.Y + r.Height) + 15);
                        var head = new CroppedBitmap(snapshotImage, new Int32Rect(0, hairTop - crop.Y, snapshotImage.PixelWidth, hairBottom - hairTop));
                        dc.DrawImage(head, new Rect(i * 300 + 6, 305, 288, 111));
                        if (animation.Skirt != null)
                        {
                            var region = animation.Skirt.Region;
                            var skirt = new CroppedBitmap(snapshotImage, new Int32Rect(region.X - crop.X, region.Y - crop.Y, region.Width, region.Height));
                            dc.DrawImage(skirt, new Rect(i * 300 + 6, 435, 288, 158));
                        }
                    }
                }
                SaveVisual(hairVisual, 900, 610, Path.Combine(directory, character.Id + "-hair-contact.png"));
            }
            foreach (var still in new[] { 0, 30, 90, 116, 118, 120 })
                File.Copy(Path.Combine(framesDirectory, "frame-" + still.ToString("0000") + ".png"), Path.Combine(directory, character.Id + "-idle-still-" + still + ".png"), true);
            File.WriteAllText(Path.Combine(directory, character.Id == "madoka" ? "idle-preview-timing.json" : character.Id + "-idle-preview-timing.json"), Json.Codec.Serialize(new {
                fps = fps, frames = count, durationSeconds = count / fps, blinkStarts = new[] { 4.6, 9.0 },
                blinkDurationSeconds = animation.BlinkDuration, maximumVerticalMotionAtNativeSize = 254 * animation.ScaleY,
                maximumHorizontalExpansionAtNativeSize = 224 * animation.ScaleX, feetAnchored = true,
                maximumHairDisplacementAtNativeSize = animation.Hair == null ? 0 : animation.Hair.Amplitude * 254 / character.Image.PixelHeight,
                maximumSkirtDisplacementAtNativeSize = animation.Skirt == null ? 0 : animation.Skirt.Amplitude * 254 / character.Image.PixelHeight,
                hairCacheBytes = hairRenderer == null ? 0 : hairRenderer.CacheBytes,
                note = "Rendered using the same frames and pose evaluator as the desktop pet; fixed blink times for repeatable preview." }), Encoding.UTF8);
        }
        async void RunVolumeSmoke(string directory)
        {
            Directory.CreateDirectory(directory);
            try
            {
                SetVoiceEnabled(true);
                voiceVolumeSlider.Value = 37;
                bool sliderMapped = state.VoiceVolume == .37 && voiceVolumeLabel.Text == "37%";
                voiceVolumeSlider.Focus();
                voiceVolumeSlider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(voiceVolumeSlider), Environment.TickCount, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent });
                bool keyboardWorks = state.VoiceVolume == .38;
                voiceVolumeSlider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                bool wheelWorks = state.VoiceVolume == .40;
                var wavePath = VoiceTests.SilentWave(directory);
                voice.Play(wavePath, state.VoiceVolume);
                voiceVolumeSlider.Value = 12;
                bool liveVolume = voice.IsActive && voice.CurrentVolume == .12;
                voiceMuteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool muted = state.VoiceVolume == 0 && voice.CurrentVolume == 0;
                voiceMuteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool restored = state.VoiceVolume == .12 && voice.CurrentVolume == .12;
                voiceVolumeSlider.Value = 37;
                await Task.Delay(500);
                var saved = PetState.Load(Path.Combine(directory, "smoke-state.json"));
                bool persisted = saved.VoiceVolume == .37 && saved.VoiceRestoreVolume == .37 && saved.VoiceEnabled;
                var volumeMenu = ContextMenu.Items.OfType<MenuItem>().First(item => item.Header.ToString() == "语音音量");
                volumeMenu.Items.OfType<MenuItem>().First(item => item.Header.ToString() == "75%").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                bool presetSync = voiceVolumeSlider.Value == 75 && voiceVolumeLabel.Text == "75%";
                SetVoiceEnabled(false);
                SwitchCharacter("rinze");
                bool themeSync = voiceVolumeSlider.Value == 75 && voiceVolumeSlider.Foreground.ToString() == Accent.ToString();
                SwitchCharacter("madoka");
                voiceMuteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool enableWorks = state.VoiceEnabled && state.VoiceVolume == .75;
                voiceVolumeSlider.Value = 37;
                panel.UpdateLayout();
                SaveVisual((Visual)panel.Content, (int)Math.Ceiling(panel.Width), (int)Math.Ceiling(panel.ActualHeight), Path.Combine(directory, "volume-control-madoka.png"));
                var report = new { ok = sliderMapped && keyboardWorks && wheelWorks && liveVolume && muted && restored && persisted && presetSync && themeSync && enableWorks,
                    sliderPercentMapsToPlayer = sliderMapped, arrowKeyAdjustsOnePercent = keyboardWorks, wheelAdjustsTwoPercent = wheelWorks,
                    activePlaybackVolumeUpdated = liveVolume, muteWorks = muted, unmuteRestoresPreviousLevel = restored,
                    settingsPersist = persisted, menuPresetSyncsSlider = presetSync, characterThemePreservesVolume = themeSync,
                    speakerButtonEnablesVoice = enableWorks, usedSilentWave = true, quotaQueried = false };
                File.WriteAllText(Path.Combine(directory, "volume-control-smoke.json"), Json.Codec.Serialize(report), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(directory, "volume-control-smoke.json"), Json.Codec.Serialize(new { ok = false, error = ex.ToString() }), Encoding.UTF8);
            }
            finally { Close(); }
        }
        async void RunSmoke(string directory)
        {
            string smokeStep = "open";
            try
            {
                Directory.CreateDirectory(directory);
                OpenPanel();
                // Automated controls are driven below; avoid capturing the user's desktop clicks.
                IsHitTestVisible = false; panel.IsHitTestVisible = false;
                var originalPanel = panel;
                smokeStep = "picker";
                // Exercise the real selector while the async fetch is still in flight.
                characterButtons["rinze"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool switchedWhileFetching = character.Id == "rinze" && figure.Source == character.Image &&
                    panel.Title.Contains("凛世") && bubble.Background.ToString() == Theme["bubble"].ToString();
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (fetching && DateTime.UtcNow < deadline) await Task.Delay(200);
                await Task.Delay(500);
                smokeStep = "context switch";
                var usageBefore = snapshot;
                var positionBefore = new Point(Left, Top);
                var characterMenu = (MenuItem)ContextMenu.Items[0];
                var madokaOption = characterMenu.Items.Cast<MenuItem>().First(m => m.Header.ToString().StartsWith("樋口円香"));
                madokaOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                bool switchedBack = character.Id == "madoka" && ReferenceEquals(panel, originalPanel) &&
                    figure.Source == CharacterCatalog.Get("madoka").Image && bubbleText.Text.Length == 0;
                bool nativeBlink = !state.Animate || !SystemParameters.ClientAreaAnimation;
                bool nativeHairSway = !state.Animate || !SystemParameters.ClientAreaAnimation;
                bool nativeSkirtSway = nativeHairSway;
                var hairCacheBefore = hairRenderer;
                smokeStep = "native motion: " + character.Id;
                if (state.Animate && SystemParameters.ClientAreaAnimation)
                {
                    bool sawHalf = false, sawClosed = false, returnedOpen = false;
                    idleFrameObserver = frame => { if (frame == 1) sawHalf = true; if (frame == 2) sawClosed = true; if (sawHalf && sawClosed && frame == 0) returnedOpen = true; };
                    var hairBefore = HairSwayTests.Pixels(hairRenderer.Output);
                    await Task.Delay(1200);
                    var hairAfter = HairSwayTests.Pixels(hairRenderer.Output);
                    nativeHairSway = !hairBefore.SequenceEqual(hairAfter) && ReferenceEquals(hairCacheBefore, hairRenderer);
                    var skirt = character.Idle.Skirt.Region; var crop = character.SourceCrop;
                    int stride = hairRenderer.Output.PixelWidth * 4;
                    nativeSkirtSway = false;
                    for (int y = skirt.Y - crop.Y; y < skirt.Y + skirt.Height - crop.Y; y++)
                        for (int x = skirt.X - crop.X; x < skirt.X + skirt.Width - crop.X; x++)
                        {
                            int p = y * stride + x * 4;
                            if (hairBefore[p] != hairAfter[p] || hairBefore[p + 1] != hairAfter[p + 1] || hairBefore[p + 2] != hairAfter[p + 2] || hairBefore[p + 3] != hairAfter[p + 3]) nativeSkirtSway = true;
                        }
                    var blinkDeadline = idleClock.Elapsed.TotalSeconds + 20;
                    while (idleClock.Elapsed.TotalSeconds < blinkDeadline)
                    {
                        if (returnedOpen) break;
                        await Task.Delay(25);
                    }
                    idleFrameObserver = null;
                    nativeBlink = returnedOpen;
                }
                var silentWave = VoiceTests.SilentWave(directory);
                var pausedBeforeVoice = state.Paused;
                voice.Play(silentWave, 0); SetPaused(true);
                bool voiceStoppedOnPause = !voice.IsActive; SetPaused(pausedBeforeVoice);
                var enabledBeforeVoice = state.VoiceEnabled;
                voice.Play(silentWave, 0); SetVoiceEnabled(false);
                bool voiceSwitchStops = !voice.IsActive; SetVoiceEnabled(enabledBeforeVoice);
                var animateBefore = state.Animate;
                smokeStep = "motion pause";
                SetIdleMotion(false);
                bool motionPause = !idleTimer.IsEnabled && idleTimeline == null && hairRenderer == null && idleBreath.ScaleX == 1 && idleBreath.ScaleY == 1 && figure.Source == character.Image;
                SetIdleMotion(animateBefore);
                var trayCharacters = (Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items[1];
                smokeStep = "tray switch";
                var rinzeOption = trayCharacters.DropDownItems.Cast<Forms.ToolStripMenuItem>().First(m => m.Text.StartsWith("杜野凛世"));
                voice.Play(silentWave, 0);
                rinzeOption.PerformClick();
                bool voiceStoppedOnCharacterSwitch = !voice.IsActive;
                bool traySwitchWorks = character.Id == "rinze" && tray.Text.StartsWith("杜野凛世");
                bool animationStoppedOnSwitch = state.Animate && SystemParameters.ClientAreaAnimation ?
                    idleTimeline != null && idleTimer.IsEnabled && ReferenceEquals(hairRenderer, hairRenderers["rinze"]) && !ReferenceEquals(hairRenderer, hairCacheBefore) :
                    idleTimeline == null && hairRenderer == null && !idleTimer.IsEnabled && idleBreath.ScaleY == 1 && figure.Source == character.Image;
                bool preservedUsage = ReferenceEquals(usageBefore, snapshot);
                bool preservedPosition = Math.Abs(Left - positionBefore.X) < .1 && Math.Abs(Top - positionBefore.Y) < .1;
                bool persisted = PetState.Load(Path.Combine(directory, "smoke-state.json")).CharacterId == "rinze";
                var pauseBefore = state.Paused;
                smokeStep = "pause and scale";
                SetPaused(true);
                bool pausedCorrectly = bubble.Visibility == Visibility.Hidden;
                SetPaused(pauseBefore);
                var scaleBefore = state.Scale;
                SetScale(1.2);
                bool scaledCorrectly = Math.Abs(Width - 348) < .1;
                SetScale(scaleBefore);
                bool ownershipCorrect = ReferenceEquals(panel.Owner, this) && IsVisible && panel.IsVisible;
                smokeStep = "report: " + panel.IsVisible;
                panel.UpdateLayout();
                SaveVisual((Visual)panel.Content, (int)Math.Ceiling(panel.Width), (int)Math.Ceiling(panel.ActualHeight), Path.Combine(directory, "usage-live.png"));
                var report = new { ok = ownershipCorrect && pausedCorrectly && scaledCorrectly && snapshot != null && fetchError == null &&
                        switchedWhileFetching && switchedBack && traySwitchWorks && preservedUsage && preservedPosition && persisted &&
                        nativeBlink && nativeHairSway && nativeSkirtSway && motionPause && animationStoppedOnSwitch && voiceStoppedOnPause && voiceSwitchStops && voiceStoppedOnCharacterSwitch,
                    petVisible = IsVisible, panelVisible = panel.IsVisible, panelOwnership = ownershipCorrect,
                    pauseWorks = pausedCorrectly, scaleWorks = scaledCorrectly, quotaLoaded = snapshot != null,
                    characterPickerWorks = switchedWhileFetching, rightClickSwitchWorks = switchedBack, traySwitchWorks = traySwitchWorks,
                    usagePreserved = preservedUsage, positionPreserved = preservedPosition, selectionSaved = persisted,
                    nativeBlinkPlayed = nativeBlink, motionPauseWorks = motionPause, animationStoppedOnSwitch = animationStoppedOnSwitch,
                    nativeHairSwayPlayed = nativeHairSway, nativeSkirtSwayPlayed = nativeSkirtSway, hairCacheReused = hairCacheBefore == null || ReferenceEquals(hairCacheBefore, hairRenderers["madoka"]),
                    systemAnimationEnabled = SystemParameters.ClientAreaAnimation,
                    voiceStoppedOnPause = voiceStoppedOnPause, voiceToggleStopsPlayback = voiceSwitchStops, voiceStoppedOnCharacterSwitch = voiceStoppedOnCharacterSwitch,
                    error = fetchError, timestamp = DateTime.Now.ToString("o") };
                File.WriteAllText(Path.Combine(directory, "ui-smoke.json"), Json.Codec.Serialize(report), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(directory, "ui-smoke.json"), Json.Codec.Serialize(new { ok = false, step = smokeStep, errorType = ex.GetType().Name, message = ex.ToString() }), Encoding.UTF8);
            }
            finally { Close(); }
        }
        static void SaveVisual(Visual visual, int width, int height, string path)
        {
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                if (args.Length > 0 && args[0] == "--voice-smoke") return VoiceTests.Smoke(args.Length > 1 ? args[1] : "qa");
                if (args.Length > 0 && args[0] == "--chat-test") return ChatChecks.Run(args[1]);
                if (args.Length > 0 && args[0] == "--tts-check") return ChatChecks.RealTts(args[1]);
                if (args.Length > 0 && args[0] == "--self-test")
                {
                    SelfTest.Run(args.Length > 1 ? args[1] : "self-test.txt"); return 0;
                }
                if (args.Length > 0 && args[0] == "--probe")
                {
                    var path = args.Length > 1 ? args[1] : "usage-check.json";
                    try
                    {
                        var data = new UsageClient().ReadAsync().GetAwaiter().GetResult();
                        File.WriteAllText(path, Json.Codec.Serialize(new { ok = true, fetchedAt = data.FetchedAt.ToString("o"),
                            windows = data.Windows.Select(q => new { name = q.Name, usedPercent = q.Used, remainingPercent = q.Remaining, reset = q.Reset }).ToArray(),
                            creditsAvailable = data.CreditBalance.Length > 0 || data.UnlimitedCredits }), Encoding.UTF8); return 0;
                    }
                    catch (Exception ex) { File.WriteAllText(path, Json.Codec.Serialize(new { ok = false, message = ex.Message }), Encoding.UTF8); return 2; }
                }
                var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                if (args.Length > 0 && args[0] == "--rinze-idle-smoke")
                {
                    string directory = Path.GetFullPath(args.Length > 1 ? args[1] : "qa/rinze-idle-window");
                    Directory.CreateDirectory(directory);
                    application.Run(new PetWindow(false, directory, false, false, true));
                    return object.Equals(Json.Get(Json.Read(File.ReadAllText(Path.Combine(directory, "rinze-idle-smoke.json"), Encoding.UTF8)), "ok"), true) ? 0 : 1;
                }
                if (args.Length > 0 && args[0] == "--chat-smoke")
                {
                    string directory = Path.GetFullPath(args[1]);
                    application.Run(new PetWindow(false, directory, false, true));
                    return object.Equals(Json.Get(Json.Read(File.ReadAllText(Path.Combine(directory, "chat-ui-smoke.json"), Encoding.UTF8)), "ok"), true) ? 0 : 1;
                }
                if (args.Length > 0 && args[0] == "--chat-preview")
                {
                    new PetWindow(true).RenderChatPreview(args.Length > 1 ? args[1] : "qa"); return 0;
                }
                if (args.Length > 0 && args[0] == "--volume-smoke")
                {
                    var directory = Path.GetFullPath(args.Length > 1 ? args[1] : "qa/volume-control");
                    Directory.CreateDirectory(directory);
                    application.Run(new PetWindow(false, directory, true));
                    return object.Equals(Json.Get(Json.Read(File.ReadAllText(Path.Combine(directory, "volume-control-smoke.json"), Encoding.UTF8)), "ok"), true) ? 0 : 1;
                }
                if (args.Length > 0 && args[0] == "--preview")
                {
                    new PetWindow(true).RenderPreview(args.Length > 1 ? args[1] : "qa"); return 0;
                }
                if (args.Length > 0 && args[0] == "--idle-preview")
                {
                    new PetWindow(true).RenderIdlePreview(args.Length > 1 ? args[1] : "qa", args.Length > 2 ? args[2] : "madoka"); return 0;
                }
                bool created;
                using (var mutex = new Mutex(true, args.Length > 0 && args[0] == "--smoke" ? "Local\\MadokaDesktopPet_Smoke" : "Local\\MadokaDesktopPet_1", out created))
                {
                    if (!created) return 0;
                    application.Run(new PetWindow(false, args.Length > 1 && args[0] == "--smoke" ? args[1] : null));
                }
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-error.log"), ex.ToString(), Encoding.UTF8); } catch { }
                if (args.Length == 0) MessageBox.Show("桌宠暂时没能启动。请查看程序旁的 startup-error.log。", "桌宠");
                return 1;
            }
        }
    }

    static class SelfTest
    {
        static int checks;
        static void Require(bool condition, string message) { if (!condition) throw new Exception("Test failed: " + message); checks++; }
        public static void Run(string output)
        {
            var single = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":25,\"windowDurationMins\":300,\"resetsAt\":2000000000},\"secondary\":{\"usedPercent\":90,\"windowDurationMins\":10080}}}"));
            Require(single.Windows.Count == 2, "both windows");
            Require(single.Windows[0].Remaining == 75 && single.Windows[1].Remaining == 10, "remaining is complement of used");
            Require(single.Windows[0].Name == "5 小时额度" && single.Windows[1].Name == "每周额度", "duration from returned value");
            Require(single.Windows[0].Reset.HasValue && !single.Windows[1].Reset.HasValue, "nullable reset");
            var multi = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":99}},\"rateLimitsByLimitId\":{\"codex\":{\"primary\":{\"usedPercent\":20,\"windowDurationMins\":60}},\"other\":{\"limitName\":\"Other\",\"secondary\":{\"usedPercent\":50}}}}"));
            Require(multi.Windows.Count == 2 && multi.Windows[0].Used == 20, "prefer map and avoid duplicate legacy bucket");
            Require(multi.Windows[0].Name.Contains("Codex") && multi.Windows[1].Name.Contains("Other"), "multiple buckets labeled");
            var absent = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":null},\"secondary\":null}}"));
            Require(absent.Windows.Count == 0, "missing data never becomes zero");
            Require(UsageSnapshot.Parse(Json.Read("{}" )).Windows.Count == 0, "empty response");
            var over = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":105}}}"));
            Require(over.Windows[0].Used == 105 && over.Windows[0].Remaining == 0, "overage without inventing negative remaining");
            single.FetchedAt = DateTime.Now.AddMinutes(-4); Require(single.Stale, "old data stale");
            var reset = UsageSnapshot.Parse(Json.Read("{\"rateLimits\":{\"primary\":{\"usedPercent\":40,\"resetsAt\":1000}}}"));
            Require(reset.Stale && reset.Windows[0].Used == 40, "expired reset doesn't silently invent fresh quota");
            Require(CharacterCatalog.All.Length == 2 && CharacterCatalog.All.Select(p => p.Id).Distinct().Count() == 2, "unique character identities");
            Require(CharacterCatalog.Get("unknown").Id == "madoka", "unknown character fallback");
            Require(CharacterCatalog.Get("rinze").Name == "杜野凛世", "Rinze identity");
            Require(CharacterCatalog.Get("madoka").Theme["accent"].ToString() != CharacterCatalog.Get("rinze").Theme["accent"].ToString(), "different character palettes");
            var legacy = PetState.Parse(Json.Read("{\"left\":940,\"top\":401.6,\"scale\":1.2,\"paused\":true,\"topmost\":false}"));
            Require(legacy.CharacterId == "madoka" && legacy.Left == 940 && legacy.Scale == 1.2 && legacy.Paused && !legacy.Topmost, "legacy preferences preserved");
            var unknown = PetState.Parse(Json.Read("{\"characterId\":\"removed-character\",\"left\":20}"));
            Require(unknown.CharacterId == "madoka" && unknown.Left == 20, "unknown saved selection keeps other settings");
            var stateTestPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)), "state-character-test.json");
            Directory.CreateDirectory(Path.GetDirectoryName(stateTestPath));
            var saved = PetState.Parse(Json.Read("{\"characterId\":\"rinze\",\"left\":100,\"top\":200,\"scale\":1.2,\"paused\":true,\"topmost\":false}"), stateTestPath);
            saved.Save(); var restored = PetState.Load(stateTestPath);
            Require(restored.CharacterId == "rinze" && restored.Left == 100 && restored.Top == 200 && restored.Scale == 1.2 && restored.Paused && !restored.Topmost, "selected character survives save/restart");
            foreach (var profile in CharacterCatalog.All)
            {
                var dialogues = new DialogueBook(profile.DialogueResource); Require(dialogues.Count >= 40, "original dialogue pool: " + profile.Id);
                foreach (var category in new[] { "idle", "click", "low", "empty", "night", "error", "drag", "refresh", "startup" })
                {
                    string previous = "";
                    for (int i = 0; i < 20; i++)
                    {
                        var line = dialogues.Next(category);
                        Require(line.Length > 0 && line != previous && line.Length < 85, "readable, nonrepeating dialogue: " + profile.Id + "/" + category);
                        Require(!line.Contains(profile.Id == "madoka" ? "凛世" : "円香"), "dialogue stays with its character");
                        previous = line;
                    }
                }
                var image = profile.Image;
                Require(image.PixelWidth > 100 && image.PixelHeight > 100, "embedded character asset: " + profile.Id);
                Require(ReferenceEquals(image, profile.Image), "portrait cached between switches");
                var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4]; converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
                int transparent = 0, opaque = 0;
                for (int i = 3; i < pixels.Length; i += 4) { if (pixels[i] == 0) transparent++; if (pixels[i] > 200) opaque++; }
                Require(transparent > image.PixelWidth * image.PixelHeight / 5 && opaque > 10000, "real transparent background and visible figure: " + profile.Id);
            }
            IdleAnimationTests.Run(Require);
            HairSwayTests.Run(Require, Path.GetDirectoryName(Path.GetFullPath(output)));
            RinzeIdleTests.Run(Require, Path.GetDirectoryName(Path.GetFullPath(output)));
            VoiceTests.Run(Require, Path.GetDirectoryName(Path.GetFullPath(output)));
            var parent = Path.GetDirectoryName(Path.GetFullPath(output)); Directory.CreateDirectory(parent);
            File.WriteAllText(output, "PASS: " + checks + " assertions\nQuota parsing, character switching, dialogue pools, legacy preferences, idle frame registration/alpha, blink timing, restrained breath and animation pause persistence.\n", Encoding.UTF8);
        }
    }
}
