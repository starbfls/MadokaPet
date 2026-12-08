using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MadokaDesktop
{
    static class RinzeIdleTests
    {
        static bool Inside(Int32Rect r, int x, int y) { return x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height; }
        public static void Run(Action<bool, string> require, string directory)
        {
            var profile = CharacterCatalog.Get("rinze"); var animation = profile.Idle;
            require(animation != null && animation.Skirt == null && animation.Hair != null, "Rinze has her own restrained braid animation");
            require(profile.Costume.Contains("开衫"), "Rinze default outfit is the selected cardigan");
            var renderer = new HairSwayRenderer(profile, animation);
            var original = HairSwayTests.Pixels(new FormatConvertedBitmap(profile.Image, PixelFormats.Bgra32, null, 0));
            require(original.SequenceEqual(HairSwayTests.Pixels(renderer.Render(0, 0))), "Rinze braid loop starts at exact base");
            var crop = profile.SourceCrop; int outside = 0, protectedPixels = 0, edge = 0;
            int[] changed = new int[2];
            foreach (double phase in new[] { .25, .75 })
            {
                var moved = HairSwayTests.Pixels(renderer.Render(0, phase));
                for (int y = 0; y < profile.Image.PixelHeight; y++) for (int x = 0; x < profile.Image.PixelWidth; x++)
                {
                    int p = (y * profile.Image.PixelWidth + x) * 4;
                    if (moved[p] == original[p] && moved[p + 1] == original[p + 1] && moved[p + 2] == original[p + 2] && moved[p + 3] == original[p + 3]) continue;
                    int gx = x + crop.X, gy = y + crop.Y;
                    if (!animation.Hair.Regions.Any(r => Inside(r, gx, gy))) outside++;
                    if (animation.Hair.ProtectedRegions.Any(r => Inside(r, gx, gy))) protectedPixels++;
                    for (int side = 0; side < 2; side++) if (Inside(animation.Hair.Regions[side], gx, gy)) changed[side]++;
                    if (x == 0 || y == 0 || x == profile.Image.PixelWidth - 1 || y == profile.Image.PixelHeight - 1) edge++;
                }
            }
            require(changed.All(count => count > 100), "both Rinze braids actually sway");
            require(outside == 0 && protectedPixels == 0, "Rinze face, fish clip, hands, clothes and props stay fixed during braid motion");
            require(edge == 0, "Rinze moving braids stay inside the transparent canvas");
            require(original.SequenceEqual(HairSwayTests.Pixels(renderer.Render(0, 1))), "Rinze braid cycle closes without residue");
            var closed = HairSwayTests.Pixels(new FormatConvertedBitmap(animation.Frames[2], PixelFormats.Bgra32, null, 0));
            require(closed.SequenceEqual(HairSwayTests.Pixels(renderer.Render(2, 0))), "Rinze blink and braid layers combine without residue");
            require(animation.Hair.Amplitude * 254 / profile.Image.PixelHeight < 2 && animation.ScaleY * 254 < .7, "Rinze motion stays small at desktop size");
            File.WriteAllText(Path.Combine(directory, "rinze-idle-quality.json"), Json.Codec.Serialize(new { ok = true,
                leftBraidChangedPixels = changed[0], rightBraidChangedPixels = changed[1], changedOutsideBraids = outside,
                changedProtectedPixels = protectedPixels, changedCanvasEdgePixels = edge, cacheBytes = renderer.CacheBytes }), Encoding.UTF8);
        }
    }

    sealed partial class PetWindow
    {
        async void RunRinzeIdleSmoke(string directory)
        {
            File.AppendAllText(Path.Combine(directory, "idle-smoke-trace.txt"), "Enter " + DateTime.Now.ToString("O") + Environment.NewLine);
            try
            {
                state.VoiceEnabled = false; state.Animate = true; SwitchCharacter("rinze"); StartBreathing();
                var position = new Point(Left, Top); var rinzeRenderer = hairRenderer;
                bool motionAllowed = SystemParameters.ClientAreaAnimation;
                bool blink = !motionAllowed, braid = !motionAllowed;
                if (motionAllowed)
                {
                    bool half = false, closedFrame = false, reopened = false;
                    idleFrameObserver = frame => { if (frame == 1) half = true; if (frame == 2) closedFrame = true; if (half && closedFrame && frame == 0) reopened = true; };
                    var before = HairSwayTests.Pixels(hairRenderer.Output);
                    await Task.Delay(900);
                    braid = !before.SequenceEqual(HairSwayTests.Pixels(hairRenderer.Output));
                    double deadline = idleTimeline.NextBlinkAt + character.Idle.BlinkDuration + 2;
                    while (!reopened && idleClock.Elapsed.TotalSeconds < deadline) await Task.Delay(20);
                    blink = reopened; idleFrameObserver = null;
                }
                SetIdleMotion(false);
                bool paused = idleTimeline == null && hairRenderer == null && !idleTimer.IsEnabled &&
                    figure.Source == character.Image && idleBreath.ScaleX == 1 && idleBreath.ScaleY == 1;
                SetIdleMotion(true); SwitchCharacter("madoka");
                bool switchedToMadoka = character.Idle == CharacterCatalog.Get("madoka").Idle &&
                    (!motionAllowed || (hairRenderer != null && !ReferenceEquals(hairRenderer, rinzeRenderer)));
                SwitchCharacter("rinze");
                var deadlineResume = DateTime.UtcNow.AddSeconds(2);
                while (motionAllowed && DateTime.UtcNow < deadlineResume && figure.Source != hairRenderer.Output) await Task.Delay(30);
                bool resumed = !motionAllowed || (idleTimer.IsEnabled && ReferenceEquals(hairRenderer, rinzeRenderer) && figure.Source == hairRenderer.Output);
                File.AppendAllText(Path.Combine(directory, "idle-smoke-trace.txt"), "Resume: timer=" + idleTimer.IsEnabled + ", cache=" + ReferenceEquals(hairRenderer, rinzeRenderer) + ", source=" + (hairRenderer != null && figure.Source == hairRenderer.Output) + Environment.NewLine);
                bool samePosition = Left == position.X && Top == position.Y;
                File.WriteAllText(Path.Combine(directory, "rinze-idle-smoke.json"), Json.Codec.Serialize(new {
                    ok = blink && braid && paused && switchedToMadoka && resumed && samePosition,
                    nativeBlinkPlayed = blink, nativeBraidMotionPlayed = braid, animationPauseWorks = paused,
                    characterAnimationSwitchWorks = switchedToMadoka, cachedRinzeAnimationResumes = resumed,
                    positionPreserved = samePosition, systemAnimationEnabled = motionAllowed, quotaQueried = false,
                    voiceGenerated = false }), Encoding.UTF8);
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(directory, "rinze-idle-smoke.json"), Json.Codec.Serialize(new { ok = false, error = ex.ToString() }), Encoding.UTF8); }
            finally { Close(); }
        }
    }
}
