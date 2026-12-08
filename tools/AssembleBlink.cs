using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Deterministic registration/compositing only. Eyelid artwork is supplied by ImageGen.
static class AssembleBlink
{
    static Int32Rect[] EyeRegions;
    static BitmapSource Read(string path)
    {
        using (var stream = File.OpenRead(path))
        {
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0); converted.Freeze(); return converted;
        }
    }
    static byte[] Pixels(BitmapSource source)
    {
        var bytes = new byte[source.PixelWidth * source.PixelHeight * 4]; source.CopyPixels(bytes, source.PixelWidth * 4, 0); return bytes;
    }
    static bool InEye(int x, int y)
    {
        foreach (var r in EyeRegions) if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height) return true;
        return false;
    }
    static string Hash(string path)
    {
        using (var stream = File.OpenRead(path)) using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var root = Path.GetFullPath(args[0]);
            string character = args.Length > 1 ? args[1] : "madoka";
            if (character != "madoka" && character != "rinze") throw new ArgumentException("Unknown character.");
            var codec = new JavaScriptSerializer();
            var data = (Dictionary<string, object>)codec.DeserializeObject(File.ReadAllText(Path.Combine(root, "assets", character + "-idle.json")));
            EyeRegions = ((IEnumerable)data["eyeRegions"]).Cast<Dictionary<string, object>>().Select(r =>
                new Int32Rect(Convert.ToInt32(r["x"]), Convert.ToInt32(r["y"]), Convert.ToInt32(r["width"]), Convert.ToInt32(r["height"]))).ToArray();
            var originalPath = Path.Combine(root, "assets", character + ".png");
            var before = Hash(originalPath);
            var original = Read(originalPath); var originalPixels = Pixels(original);
            var reports = new List<object>();
            foreach (var state in new[] { "half", "closed" })
            {
                var inputPath = Path.Combine(root, "artwork", character + "-idle", state + "-source.png");
                var source = Read(inputPath);
                if (source.PixelWidth != original.PixelWidth || source.PixelHeight != original.PixelHeight)
                    throw new InvalidDataException("Blink source canvas does not match base: " + state);
                var edited = Pixels(source); var output = (byte[])originalPixels.Clone();
                foreach (var rect in EyeRegions)
                    for (int y = rect.Y; y < rect.Y + rect.Height; y++) for (int x = rect.X; x < rect.X + rect.Width; x++)
                    {
                        int i = (y * original.PixelWidth + x) * 4;
                        var edge = Math.Min(Math.Min(x - rect.X, rect.X + rect.Width - 1 - x), Math.Min(y - rect.Y, rect.Y + rect.Height - 1 - y));
                        double weight = Math.Min(1, edge / 8.0);
                        for (int c = 0; c < 3; c++) output[i + c] = (byte)Math.Round(originalPixels[i + c] * (1 - weight) + edited[i + c] * weight);
                        // Retain base alpha everywhere, including lashes and hair intersections.
                    }
                var outputPath = Path.Combine(root, "assets", character + "-blink-" + state + ".png");
                var bitmap = BitmapSource.Create(original.PixelWidth, original.PixelHeight, 96, 96, PixelFormats.Bgra32, null, output, original.PixelWidth * 4);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(outputPath)) encoder.Save(stream);
                var decoded = Pixels(Read(outputPath)); int outside = 0, alpha = 0, changed = 0;
                for (int y = 0; y < original.PixelHeight; y++) for (int x = 0; x < original.PixelWidth; x++)
                {
                    int i = (y * original.PixelWidth + x) * 4;
                    if (decoded[i + 3] != originalPixels[i + 3]) alpha++;
                    bool different = decoded[i] != originalPixels[i] || decoded[i + 1] != originalPixels[i + 1] || decoded[i + 2] != originalPixels[i + 2];
                    if (different) { changed++; if (!InEye(x, y) && originalPixels[i + 3] > 0) outside++; }
                }
                if (outside != 0 || alpha != 0 || changed == 0) throw new InvalidDataException("Blink registration check failed: " + state);
                reports.Add(new { state = state, width = original.PixelWidth, height = original.PixelHeight, changedPixels = changed,
                    visibleChangesOutsideEyes = outside, changedAlphaPixels = alpha, sha256 = Hash(outputPath) });
            }
            if (before != Hash(originalPath)) throw new InvalidDataException("Base image changed.");
            Directory.CreateDirectory(Path.Combine(root, "qa"));
            File.WriteAllText(Path.Combine(root, "qa", character == "madoka" ? "idle-assets.json" : character + "-idle-assets.json"), codec.Serialize(new {
                ok = true, originalSha256 = before, baseUnchanged = true, featherPixels = 8,
                eyeRegions = EyeRegions.Select(r => new { x = r.X, y = r.Y, width = r.Width, height = r.Height }).ToArray(), frames = reports }));
            Console.WriteLine("Blink frames assembled; base artwork and alpha preserved."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
