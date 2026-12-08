using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MadokaDesktop
{
    sealed class IdleAnimation
    {
        public readonly BitmapSource[] Frames;
        public readonly Int32Rect[] EyeRegions;
        public readonly HairSwaySettings Hair;
        public readonly SkirtSwaySettings Skirt;
        public readonly double MinimumGap, MaximumGap, Closing, Closed, Opening, BreathPeriod, ScaleY, ScaleX;
        public double BlinkDuration { get { return Closing + Closed + Opening; } }
        IdleAnimation(object data, PetCharacter character)
        {
            var resources = ((IEnumerable)Json.Get(data, "frames")).Cast<object>().Select(Json.Str).ToArray();
            if (resources.Length != 3 || resources[0] != character.ImageResource) throw new InvalidDataException("Idle animation requires open/half/closed frames.");
            Frames = new BitmapSource[3]; Frames[0] = character.Image;
            for (int i = 1; i < Frames.Length; i++) Frames[i] = character.RegisteredFrame(resources[i]);
            EyeRegions = Rectangles(Json.Get(data, "eyeRegions"));
            if (EyeRegions.Length != 2) throw new InvalidDataException("Two registered eye regions are required.");
            MinimumGap = Value(data, "blinkMinimumSeconds"); MaximumGap = Value(data, "blinkMaximumSeconds");
            Closing = Value(data, "closingSeconds"); Closed = Value(data, "closedSeconds"); Opening = Value(data, "openingSeconds");
            BreathPeriod = Value(data, "breathPeriodSeconds"); ScaleY = Value(data, "breathScaleY"); ScaleX = Value(data, "breathScaleX");
            Hair = HairSwaySettings.Parse(Json.Get(data, "hair"));
            Skirt = SkirtSwaySettings.Parse(Json.Get(data, "skirt"));
            if (Skirt != null && Hair == null) throw new InvalidDataException("Skirt motion requires the shared hair timeline.");
            if (MinimumGap < 3 || MaximumGap < MinimumGap || MaximumGap > 30 || BlinkDuration < .1 || BlinkDuration > .5 ||
                Closing <= 0 || Closed <= 0 || Opening <= 0 || BreathPeriod < 3 || ScaleY < 0 || ScaleY > .005 || ScaleX < 0 || ScaleX > .002)
                throw new InvalidDataException("Idle motion settings exceed the quiet animation range.");
        }
        static double Value(object data, string key)
        {
            var value = Json.Number(Json.Get(data, key));
            if (!value.HasValue) throw new InvalidDataException("Missing idle setting: " + key);
            return value.Value;
        }
        public static Int32Rect[] Rectangles(object data)
        {
            if (data == null) return new Int32Rect[0];
            return ((IEnumerable)data).Cast<object>().Select(r => new Int32Rect(
                (int)(Json.Number(Json.Get(r, "x")) ?? 0), (int)(Json.Number(Json.Get(r, "y")) ?? 0),
                (int)(Json.Number(Json.Get(r, "width")) ?? 0), (int)(Json.Number(Json.Get(r, "height")) ?? 0))).ToArray();
        }
        public static IdleAnimation Load(string resource, PetCharacter character)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return new IdleAnimation(Json.Read(reader.ReadToEnd()), character);
        }
        public int FrameDuringBlink(double seconds)
        {
            if (seconds < 0 || seconds >= BlinkDuration) return 0;
            if (seconds < Closing) return 1;
            return seconds < Closing + Closed ? 2 : 1;
        }
        public IdlePose PoseAt(double seconds, double blinkStart, bool enabled)
        {
            if (!enabled) return IdlePose.Rest;
            var breath = (1 - Math.Cos(2 * Math.PI * Math.Max(0, seconds) / BreathPeriod)) * .5;
            return new IdlePose { Frame = FrameDuringBlink(seconds - blinkStart), ScaleX = 1 + breath * ScaleX, ScaleY = 1 + breath * ScaleY,
                HairPhase = Hair == null ? 0 : Math.Max(0, seconds) / Hair.Period };
        }
    }

    struct IdlePose
    {
        public int Frame;
        public double ScaleX, ScaleY, HairPhase;
        public static IdlePose Rest { get { return new IdlePose { Frame = 0, ScaleX = 1, ScaleY = 1 }; } }
    }

    sealed class IdleTimeline
    {
        readonly IdleAnimation animation;
        readonly Random random;
        public double NextBlinkAt { get; private set; }
        public IdleTimeline(IdleAnimation data, Random rng = null)
        {
            animation = data; random = rng ?? new Random(); Restart(0);
        }
        public void Restart(double seconds)
        {
            NextBlinkAt = seconds + animation.MinimumGap + random.NextDouble() * (animation.MaximumGap - animation.MinimumGap);
        }
        public IdlePose Sample(double seconds, bool enabled = true)
        {
            // A stalled UI resumes at rest and schedules a new blink, never catches up in a burst.
            if (seconds >= NextBlinkAt + animation.BlinkDuration) Restart(seconds);
            return animation.PoseAt(seconds, NextBlinkAt, enabled);
        }
    }

    static class IdleAnimationTests
    {
        static byte[] Pixels(BitmapSource image)
        {
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[image.PixelWidth * image.PixelHeight * 4]; converted.CopyPixels(bytes, image.PixelWidth * 4, 0); return bytes;
        }
        public static void Run(Action<bool, string> require)
        {
            RunCharacter(require, "madoka"); RunCharacter(require, "rinze");
            require(!ReferenceEquals(CharacterCatalog.Get("madoka").Idle, CharacterCatalog.Get("rinze").Idle), "each character owns its animation");
        }
        static void RunCharacter(Action<bool, string> require, string id)
        {
            var profile = CharacterCatalog.Get(id); var animation = profile.Idle;
            require(animation != null && animation.Frames.Length == 3, "registered " + id + " blink frames");
            require(ReferenceEquals(animation, profile.Idle) && ReferenceEquals(animation.Frames[0], profile.Image), "animation cached and base is unchanged");
            var original = Pixels(profile.Image); var crop = profile.SourceCrop;
            var regions = animation.EyeRegions;
            foreach (var frame in animation.Frames.Skip(1))
            {
                require(frame.PixelWidth == profile.Image.PixelWidth && frame.PixelHeight == profile.Image.PixelHeight, "shared registration and canvas");
                var pixels = Pixels(frame); int changed = 0, outside = 0, alpha = 0;
                for (int y = 0; y < frame.PixelHeight; y++) for (int x = 0; x < frame.PixelWidth; x++)
                {
                    int i = (y * frame.PixelWidth + x) * 4;
                    if (pixels[i + 3] != original[i + 3]) alpha++;
                    if (pixels[i] != original[i] || pixels[i + 1] != original[i + 1] || pixels[i + 2] != original[i + 2])
                    {
                        changed++;
                        if (original[i + 3] > 0 && !regions.Any(r => x + crop.X >= r.X && x + crop.X < r.X + r.Width && y + crop.Y >= r.Y && y + crop.Y < r.Y + r.Height)) outside++;
                    }
                }
                require(changed > 100 && outside == 0 && alpha == 0, "new artwork confined to eyes; silhouette and other pixels unchanged");
            }
            require(animation.FrameDuringBlink(-.01) == 0 && animation.FrameDuringBlink(0) == 1, "open to half-closed");
            require(animation.FrameDuringBlink(animation.Closing + .001) == 2, "fully closed frame");
            require(animation.FrameDuringBlink(animation.Closing + animation.Closed + .001) == 1, "reopening half frame");
            require(animation.FrameDuringBlink(animation.BlinkDuration + .001) == 0, "returns to base frame");
            require(animation.BlinkDuration >= .18 && animation.BlinkDuration <= .28, "brief natural blink");
            var peak = animation.PoseAt(animation.BreathPeriod / 2, 100, true);
            require(peak.Frame == 0 && (peak.ScaleY - 1) * 254 < 1 && (peak.ScaleX - 1) * 224 < .2, "subpixel quiet breath at native size");
            var disabled = animation.PoseAt(animation.BreathPeriod / 2, animation.BreathPeriod / 2, false);
            require(disabled.Frame == 0 && disabled.ScaleY == 1 && disabled.ScaleX == 1, "disabled motion is exactly static");
            var timeline = new IdleTimeline(animation, new Random(17));
            require(timeline.NextBlinkAt >= animation.MinimumGap && timeline.NextBlinkAt <= animation.MaximumGap, "quiet initial gap");
            var begin = timeline.NextBlinkAt;
            require(timeline.Sample(begin + .01).Frame == 1 && timeline.Sample(begin + animation.Closing + .02).Frame == 2, "playback visits actual transition frames");
            var after = begin + animation.BlinkDuration + .01;
            require(timeline.Sample(after).Frame == 0 && timeline.NextBlinkAt - after >= animation.MinimumGap && timeline.NextBlinkAt - after <= animation.MaximumGap, "blink returns to rest and gap varies within range");
            require(timeline.Sample(1000).Frame == 0 && timeline.NextBlinkAt > 1000, "UI stalls do not cause rapid catchup blinking");
            var beforeLoop = animation.PoseAt(animation.BreathPeriod, 100, true);
            require(Math.Abs(beforeLoop.ScaleY - 1) < .00001, "breathing loop joins at rest");
            var old = PetState.Parse(Json.Read("{\"characterId\":\"madoka\"}"));
            require(old.Animate, "older preferences enable the new idle by default");
            require(!PetState.Parse(Json.Read("{\"animate\":false}")).Animate, "animation pause preference loads");
        }
    }
}
