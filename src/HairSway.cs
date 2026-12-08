using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MadokaDesktop
{
    sealed class HairSwaySettings
    {
        public double Period, Amplitude;
        public int PhaseCount;
        public Int32Rect[] Regions;
        public Int32Rect[] ProtectedRegions;
        public static HairSwaySettings Parse(object data)
        {
            if (data == null) return null;
            var settings = new HairSwaySettings {
                Period = Json.Number(Json.Get(data, "periodSeconds")) ?? 0,
                Amplitude = Json.Number(Json.Get(data, "amplitudeSourcePixels")) ?? 0,
                PhaseCount = (int)(Json.Number(Json.Get(data, "phaseCount")) ?? 0),
                Regions = IdleAnimation.Rectangles(Json.Get(data, "regions")),
                ProtectedRegions = IdleAnimation.Rectangles(Json.Get(data, "protectedRegions")) };
            if (settings.Period < 4 || settings.Period > 12 || settings.Amplitude <= 0 || settings.Amplitude > 24 ||
                settings.PhaseCount < 16 || settings.PhaseCount > 64 || settings.Regions.Length != 2 ||
                settings.Regions.Any(r => r.Width <= 0 || r.Height <= 0)) throw new InvalidDataException("Invalid quiet hair motion settings.");
            return settings;
        }
    }

    sealed class SkirtSwaySettings
    {
        public double Amplitude;
        public Int32Rect Region;
        public static SkirtSwaySettings Parse(object data)
        {
            if (data == null) return null;
            var region = Json.Get(data, "region");
            var settings = new SkirtSwaySettings {
                Amplitude = Json.Number(Json.Get(data, "amplitudeSourcePixels")) ?? 0,
                Region = new Int32Rect((int)(Json.Number(Json.Get(region, "x")) ?? 0), (int)(Json.Number(Json.Get(region, "y")) ?? 0),
                    (int)(Json.Number(Json.Get(region, "width")) ?? 0), (int)(Json.Number(Json.Get(region, "height")) ?? 0)) };
            if (settings.Amplitude <= 0 || settings.Amplitude > 16 || settings.Region.Width <= 0 || settings.Region.Height <= 0)
                throw new InvalidDataException("Invalid quiet skirt motion settings.");
            return settings;
        }
    }

    // Runtime deformation of existing pixels in rooted hair and skirt patches.
    // Cache small phase patches rather than full portrait frames; blend premultiplied alpha at playback.
    sealed class HairSwayRenderer
    {
        sealed class Patch
        {
            public Int32Rect Local;
            public byte[][] Phases;
            public byte[] Blend;
        }
        readonly IdleAnimation animation;
        readonly HairSwaySettings settings;
        readonly BitmapSource[] originals;
        readonly byte[] fullPixels;
        readonly Patch[] patches;
        readonly WriteableBitmap output;
        int currentFrame = -1;
        public BitmapSource Output { get { return output; } }
        public long CacheBytes { get { return patches.Sum(p => p.Phases.Sum(bytes => (long)bytes.Length) + p.Blend.Length) + fullPixels.Length; } }
        public HairSwayRenderer(PetCharacter character, IdleAnimation data)
        {
            animation = data; settings = data.Hair;
            if (settings == null) throw new InvalidDataException("Missing hair settings.");
            originals = animation.Frames.Select(f => {
                var converted = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0); converted.Freeze(); return (BitmapSource)converted;
            }).ToArray();
            int width = originals[0].PixelWidth, height = originals[0].PixelHeight;
            fullPixels = new byte[width * height * 4]; originals[0].CopyPixels(fullPixels, width * 4, 0);
            output = new WriteableBitmap(originals[0]);
            var crop = character.SourceCrop;
            var regions = settings.Regions.AsEnumerable();
            if (animation.Skirt != null) regions = regions.Concat(new[] { animation.Skirt.Region });
            patches = regions.Select((region, side) => BuildPatch(region, crop, side, width, height)).ToArray();
        }
        static double Smooth(double value) { value = Math.Max(0, Math.Min(1, value)); return value * value * (3 - 2 * value); }
        Patch BuildPatch(Int32Rect region, Int32Rect crop, int side, int width, int height)
        {
            int x0 = Math.Max(region.X, crop.X), y0 = Math.Max(region.Y, crop.Y);
            int x1 = Math.Min(region.X + region.Width, crop.X + crop.Width), y1 = Math.Min(region.Y + region.Height, crop.Y + crop.Height);
            if (x1 <= x0 || y1 <= y0) throw new InvalidDataException("Hair region is outside the portrait.");
            var patch = new Patch { Local = new Int32Rect(x0 - crop.X, y0 - crop.Y, x1 - x0, y1 - y0), Phases = new byte[settings.PhaseCount][] };
            patch.Blend = new byte[patch.Local.Width * patch.Local.Height * 4];
            for (int phase = 0; phase < settings.PhaseCount; phase++)
            {
                var pixels = new byte[patch.Blend.Length]; double angle = 2 * Math.PI * phase / settings.PhaseCount;
                // Different response on each side, with both returning to rest at the loop boundary.
                bool skirt = side >= settings.Regions.Length;
                double wave = side == 0 ? Math.Sin(angle) : skirt ? .8 * Math.Sin(angle) - .2 * Math.Sin(2 * angle) : .85 * Math.Sin(angle) - .15 * Math.Sin(2 * angle);
                for (int y = 0; y < patch.Local.Height; y++) for (int x = 0; x < patch.Local.Width; x++)
                {
                    int globalX = x + x0, globalY = y + y0;
                    double root = Smooth((globalY - region.Y) / (region.Height * .5));
                    double end = Smooth((region.Y + region.Height - 1 - globalY) / (region.Height * .25));
                    double left = Smooth((globalX - region.X) / 32.0), right = Smooth((region.X + region.Width - 1 - globalX) / 36.0);
                    double weight = root * end * left * right;
                    foreach (var protectedRegion in settings.ProtectedRegions)
                    {
                        const double feather = 12;
                        double protection = Smooth((globalX - protectedRegion.X + feather) / feather) *
                            Smooth((protectedRegion.X + protectedRegion.Width + feather - globalX) / feather) *
                            Smooth((globalY - protectedRegion.Y + feather) / feather) *
                            Smooth((protectedRegion.Y + protectedRegion.Height + feather - globalY) / feather);
                        weight *= 1 - protection;
                    }
                    if (skirt)
                    {
                        // Pin the upper fabric, hand, exposed legs and boots. The outer folds can drift.
                        double legs = Smooth((globalX - 425) / 15.0) * Smooth((650 - globalX) / 15.0) * Smooth((globalY - 1080) / 25.0);
                        double hand = Smooth((globalX - 650) / 25.0) * (1 - Smooth((globalY - 1015) / 25.0));
                        weight *= (1 - legs) * (1 - hand);
                    }
                    if (x == 0 || y == 0 || x == patch.Local.Width - 1 || y == patch.Local.Height - 1) weight = 0;
                    double dx = (skirt ? animation.Skirt.Amplitude : settings.Amplitude) * wave * weight;
                    double dy = (skirt ? -.07 : -.12) * dx * root;
                    int localX = x + patch.Local.X, localY = y + patch.Local.Y;
                    int destination = (y * patch.Local.Width + x) * 4;
                    if (Math.Abs(dx) + Math.Abs(dy) < .000001)
                        Buffer.BlockCopy(fullPixels, (localY * width + localX) * 4, pixels, destination, 4);
                    else Sample(localX - dx, localY - dy, width, height, pixels, destination);
                }
                patch.Phases[phase] = pixels;
            }
            return patch;
        }
        void Sample(double x, double y, int width, int height, byte[] destination, int offset)
        {
            x = Math.Max(0, Math.Min(width - 1, x)); y = Math.Max(0, Math.Min(height - 1, y));
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
            double fx = x - x0, fy = y - y0;
            int a = (y0 * width + x0) * 4, b = (y0 * width + x1) * 4, c = (y1 * width + x0) * 4, d = (y1 * width + x1) * 4;
            double wa = (1 - fx) * (1 - fy), wb = fx * (1 - fy), wc = (1 - fx) * fy, wd = fx * fy;
            double alpha = fullPixels[a + 3] * wa + fullPixels[b + 3] * wb + fullPixels[c + 3] * wc + fullPixels[d + 3] * wd;
            destination[offset + 3] = (byte)Math.Round(alpha);
            for (int channel = 0; channel < 3; channel++) destination[offset + channel] = alpha < .0001 ? (byte)0 : (byte)Math.Round(
                (fullPixels[a + channel] * fullPixels[a + 3] * wa + fullPixels[b + channel] * fullPixels[b + 3] * wb +
                 fullPixels[c + channel] * fullPixels[c + 3] * wc + fullPixels[d + channel] * fullPixels[d + 3] * wd) / alpha);
        }
        public BitmapSource Render(int frame, double phase)
        {
            if (frame != currentFrame)
            {
                originals[frame].CopyPixels(fullPixels, output.PixelWidth * 4, 0);
                output.WritePixels(new Int32Rect(0, 0, output.PixelWidth, output.PixelHeight), fullPixels, output.PixelWidth * 4, 0);
                currentFrame = frame;
            }
            phase = phase - Math.Floor(phase);
            double index = phase * settings.PhaseCount; int first = (int)index, second = (first + 1) % settings.PhaseCount;
            double mix = index - first;
            foreach (var patch in patches)
            {
                var a = patch.Phases[first]; var b = patch.Phases[second];
                if (mix < .000001) output.WritePixels(patch.Local, a, patch.Local.Width * 4, 0);
                else
                {
                    for (int i = 0; i < a.Length; i += 4)
                    {
                        double aa = a[i + 3] * (1 - mix), ab = b[i + 3] * mix, alpha = aa + ab;
                        patch.Blend[i + 3] = (byte)Math.Round(alpha);
                        for (int c = 0; c < 3; c++) patch.Blend[i + c] = alpha < .0001 ? (byte)0 : (byte)Math.Round((a[i + c] * aa + b[i + c] * ab) / alpha);
                    }
                    output.WritePixels(patch.Local, patch.Blend, patch.Local.Width * 4, 0);
                }
            }
            return output;
        }
    }

    static class HairSwayTests
    {
        public static byte[] Pixels(BitmapSource image)
        {
            var bytes = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(bytes, image.PixelWidth * 4, 0); return bytes;
        }
        public static void Run(Action<bool, string> require, string directory)
        {
            var profile = CharacterCatalog.Get("madoka"); var animation = profile.Idle; var settings = animation.Hair;
            require(settings != null && settings.Regions.Length == 2, "two localized hair regions");
            require(settings.Amplitude * 254 / profile.Image.PixelHeight > 2.5 && settings.Amplitude * 254 / profile.Image.PixelHeight < 3.5, "visible but quiet hair movement at native size");
            require(animation.Skirt != null && animation.Skirt.Amplitude * 254 / profile.Image.PixelHeight < 2.5, "smaller skirt movement at native size");
            var clock = Stopwatch.StartNew(); var renderer = new HairSwayRenderer(profile, animation); clock.Stop();
            double constructionMs = clock.Elapsed.TotalMilliseconds;
            var original = Pixels(new FormatConvertedBitmap(profile.Image, PixelFormats.Bgra32, null, 0));
            require(original.SequenceEqual(Pixels(renderer.Render(0, 0))), "hair cycle starts at exact original pixels");
            var right = Pixels(renderer.Render(0, .25)); var left = Pixels(renderer.Render(0, .75));
            require(!right.SequenceEqual(original) && !right.SequenceEqual(left), "hair moves in both directions");
            int outside = 0, face = 0, borders = 0, changed = 0, skirtChanged = 0; var crop = profile.SourceCrop;
            int width = renderer.Output.PixelWidth;
            foreach (var pixels in new[] { right, left })
                for (int y = 0; y < renderer.Output.PixelHeight; y++) for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    bool different = pixels[i] != original[i] || pixels[i + 1] != original[i + 1] || pixels[i + 2] != original[i + 2] || pixels[i + 3] != original[i + 3];
                    if (!different) continue;
                    changed++; int gx = x + crop.X, gy = y + crop.Y;
                    var skirtRegion = animation.Skirt.Region;
                    bool inSkirt = gx >= skirtRegion.X && gx < skirtRegion.X + skirtRegion.Width && gy >= skirtRegion.Y && gy < skirtRegion.Y + skirtRegion.Height;
                    if (!settings.Regions.Any(r => gx >= r.X && gx < r.X + r.Width && gy >= r.Y && gy < r.Y + r.Height) && !inSkirt) outside++;
                    if (inSkirt) skirtChanged++;
                    if ((gx >= 309 && gx < 770 && gy >= 350 && gy < 735) || gy < 400 ||
                        (gy >= 735 && gy < 960) || (gx >= 440 && gx < 635 && gy >= 1105) || (gx >= 675 && gy >= 960 && gy <= 1015)) face++;
                    if (x == 0 || y == 0 || x == width - 1 || y == renderer.Output.PixelHeight - 1) borders++;
                }
            require(changed > 100 && outside == 0, "changes confined to outer hair and skirt");
            require(skirtChanged > 100, "skirt folds sway along with hair");
            require(face == 0, "face, hat, hairpins, hands, upper body, legs and boots stay fixed");
            require(borders == 0, "hair movement stays inside transparent padding");
            require(original.SequenceEqual(Pixels(renderer.Render(0, 1))), "hair loop closes at exact rest");
            var closed = Pixels(new FormatConvertedBitmap(animation.Frames[2], PixelFormats.Bgra32, null, 0));
            require(closed.SequenceEqual(Pixels(renderer.Render(2, 0))), "blink frame and hair rest combine without residue");
            var resting = animation.PoseAt(2, 2, false);
            require(resting.HairPhase == 0 && resting.Frame == 0, "paused animation has no hair movement");
            require(renderer.CacheBytes < original.LongLength * 10, "cache holds small patches rather than full portraits per phase");
            clock.Restart();
            for (int i = 0; i < 60; i++) renderer.Render(0, i / 60.0);
            clock.Stop();
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "hair-quality.json"), Json.Codec.Serialize(new {
                ok = true, changedPixels = changed, changedSkirtPixels = skirtChanged, changedOutsideMotionRegions = outside, changedProtectedPixels = face, changedCanvasEdgePixels = borders,
                cacheBytes = renderer.CacheBytes, constructionMs = constructionMs, averageRenderMs = clock.Elapsed.TotalMilliseconds / 60,
                maximumHairDisplacementAtNativeSize = settings.Amplitude * 254 / profile.Image.PixelHeight,
                maximumSkirtDisplacementAtNativeSize = animation.Skirt.Amplitude * 254 / profile.Image.PixelHeight }));
        }
    }
}
