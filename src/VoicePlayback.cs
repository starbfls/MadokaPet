using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace MadokaDesktop
{
    sealed class VoiceLine
    {
        public string Id, Caption, Speech, Audio;
    }

    sealed class VoicePack
    {
        readonly string directory;
        public readonly List<VoiceLine> Lines = new List<VoiceLine>();
        public VoicePack(string root, string character)
        {
            directory = Path.GetFullPath(Path.Combine(root, "voices", character));
            try
            {
                var data = Json.Read(File.ReadAllText(Path.Combine(directory, "manifest.json"), Encoding.UTF8));
                if (Json.Str(Json.Get(data, "characterId")) != character) return;
                var records = Json.Get(data, "lines") as IEnumerable;
                if (records == null) return;
                foreach (var row in records)
                {
                    var line = new VoiceLine { Id = Json.Str(Json.Get(row, "id")), Caption = Json.Str(Json.Get(row, "displayText")),
                        Speech = Json.Str(Json.Get(row, "speechText")), Audio = Json.Str(Json.Get(row, "audio")) };
                    if (!string.IsNullOrWhiteSpace(line.Caption) && !string.IsNullOrWhiteSpace(line.Id) && SafePath(line.Audio) != null) Lines.Add(line);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        public string SafePath(string audio)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(audio) || Path.IsPathRooted(audio)) return null;
                var path = Path.GetFullPath(Path.Combine(directory, audio));
                if (!path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
                return new[] { ".wav", ".mp3" }.Contains(Path.GetExtension(path).ToLowerInvariant()) ? path : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }
        public string AudioFor(string caption)
        {
            var line = Lines.FirstOrDefault(l => l.Caption == caption);
            var path = line == null ? null : SafePath(line.Audio);
            return path != null && File.Exists(path) ? path : null;
        }
        public VoiceLine FirstAvailable { get { return Lines.FirstOrDefault(l => AudioFor(l.Caption) != null); } }
    }

    // Playback only: generation and model processes are separate, optional tools.
    sealed class VoicePlayback : IDisposable
    {
        MediaPlayer player;
        TaskCompletionSource<bool> completion;
        public bool IsActive { get { return player != null; } }
        public double? CurrentVolume { get { return player == null ? (double?)null : player.Volume; } }
        public void Stop() { Finish(false); }
        void Finish(bool completed)
        {
            var waiting = completion; completion = null;
            var old = player; player = null;
            if (old != null) { old.Stop(); old.Close(); }
            // Completion may immediately start the next cached sentence. Clear the old player first.
            if (waiting != null) waiting.TrySetResult(completed);
        }
        public bool Play(string path, double volume, Action<double> opened = null)
        {
            Stop();
            if (path == null || !File.Exists(path)) return false;
            try
            {
                var next = new MediaPlayer(); player = next;
                next.Volume = Math.Max(0, Math.Min(1, volume));
                next.MediaOpened += delegate {
                    if (!ReferenceEquals(player, next)) return;
                    if (opened != null && next.NaturalDuration.HasTimeSpan) opened(next.NaturalDuration.TimeSpan.TotalSeconds);
                };
                next.MediaEnded += delegate { if (ReferenceEquals(player, next)) Finish(true); };
                next.MediaFailed += delegate { if (ReferenceEquals(player, next)) Stop(); };
                next.Open(new Uri(Path.GetFullPath(path))); next.Play(); return true;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is InvalidOperationException || ex is ArgumentException || ex is NotSupportedException)) throw;
                Stop(); return false;
            }
        }
        public void SetVolume(double volume) { if (player != null) player.Volume = Math.Max(0, Math.Min(1, volume)); }
        public async Task<bool> PlayAsync(string path, double volume, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Play(path, volume)) return false;
            var waiting = new TaskCompletionSource<bool>(); completion = waiting;
            var dispatcher = player.Dispatcher;
            using (cancel.Register(() => dispatcher.BeginInvoke(new Action(() => { if (ReferenceEquals(completion, waiting)) Stop(); }))))
                return await waiting.Task;
        }
        public void Dispose() { Stop(); }
    }

    static class VoiceTests
    {
        public static void Run(Action<bool, string> require, string directory)
        {
            var root = Path.Combine(directory, "voice-fixture"); var target = Path.Combine(root, "voices", "madoka"); Directory.CreateDirectory(target);
            var manifest = new { characterId = "madoka", lines = new[] {
                new { id = "one", displayText = "中文", speechText = "日本語", audio = "one.wav" },
                new { id = "bad", displayText = "越界", speechText = "", audio = "../outside.wav" } } };
            File.WriteAllText(Path.Combine(target, "manifest.json"), Json.Codec.Serialize(manifest));
            File.WriteAllBytes(Path.Combine(target, "one.wav"), new byte[] { 0 });
            var pack = new VoicePack(root, "madoka");
            require(pack.Lines.Count == 1 && pack.AudioFor("中文") != null, "voice maps exact Chinese caption to audio");
            require(pack.AudioFor("missing") == null && pack.SafePath("../outside.wav") == null && pack.SafePath("https://example.com/a.wav") == null, "missing and unsafe audio paths rejected");
            require(new VoicePack(root, "rinze").Lines.Count == 0, "voice packs stay with character");
            require(pack.FirstAvailable != null && pack.FirstAvailable.Speech == "日本語", "Japanese speech and Chinese caption stored separately");
            File.Delete(Path.Combine(target, "one.wav"));
            require(pack.FirstAvailable == null, "missing audio keeps text-only fallback");
            var old = PetState.Parse(Json.Read("{}"));
            require(!old.VoiceEnabled && old.VoiceVolume == .5, "old preferences start voice disabled at moderate volume");
            var statePath = Path.Combine(directory, "voice-state-test.json");
            var saved = PetState.Parse(Json.Read("{\"voiceEnabled\":true,\"voiceVolume\":0.25}"), statePath); saved.Save();
            var restored = PetState.Load(statePath);
            require(restored.VoiceEnabled && restored.VoiceVolume == .25, "voice settings persist");
            require(PetState.Parse(Json.Read("{\"voiceVolume\":5}")).VoiceVolume == 1, "volume clamped");
            require(restored.VoiceRestoreVolume == .25, "existing nonzero volume becomes unmute level");
            var muted = PetState.Parse(Json.Read("{\"voiceVolume\":0,\"voiceRestoreVolume\":0.37}"), statePath); muted.Save();
            require(PetState.Load(statePath).VoiceRestoreVolume == .37, "unmute level survives restart while muted");
        }
        public static string SilentWave(string directory)
        {
            Directory.CreateDirectory(directory);
            var wavePath = Path.Combine(directory, "silent-playback-test.wav");
            using (var writer = new BinaryWriter(File.Create(wavePath)))
            {
                int samples = 11025; int bytes = samples * 2;
                writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + bytes); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(44100); writer.Write(88200);
                writer.Write((short)2); writer.Write((short)16); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(bytes); writer.Write(new byte[bytes]);
            }
            return wavePath;
        }
        public static int Smoke(string directory)
        {
            var wavePath = SilentWave(directory);
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            bool ok = false;
            application.Dispatcher.BeginInvoke(new Action(async delegate {
                try
                {
                    using (var playback = new VoicePlayback())
                    {
                        bool opened = false;
                        bool started = playback.Play(wavePath, 0, seconds => { opened = seconds > .2 && seconds < .3; });
                        var deadline = DateTime.UtcNow.AddSeconds(10);
                        while ((!opened || playback.IsActive) && DateTime.UtcNow < deadline) await Task.Delay(20);
                        bool ended = opened && !playback.IsActive;
                        playback.Play(wavePath, 0); playback.Stop(); bool stopped = !playback.IsActive;
                        bool missing = !playback.Play(Path.Combine(directory, "not-present.wav"), 0);
                        bool firstQueued = await playback.PlayAsync(wavePath, 0, CancellationToken.None);
                        bool secondQueued = await playback.PlayAsync(wavePath, 0, CancellationToken.None);
                        bool sequential = firstQueued && secondQueued && !playback.IsActive;
                        using (var cancel = new CancellationTokenSource())
                        {
                            var pending = playback.PlayAsync(wavePath, 0, cancel.Token); cancel.Cancel();
                            stopped = stopped && !await pending && !playback.IsActive;
                        }
                        ok = started && opened && ended && stopped && missing && sequential;
                        File.WriteAllText(Path.Combine(directory, "voice-playback-smoke.json"), Json.Codec.Serialize(new { ok = ok,
                            silentWaveDecoded = opened, playbackEnded = ended, stopWorks = stopped, missingFileHandled = missing,
                            consecutiveCachedSentencesComplete = sequential }));
                    }
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(directory, "voice-playback-smoke.json"), Json.Codec.Serialize(new { ok = false, error = ex.Message })); }
                finally { application.Shutdown(); }
            }));
            application.Run(); return ok ? 0 : 1;
        }
    }
}
