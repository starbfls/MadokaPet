using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MadokaDesktop
{
    static class ChatChecks
    {
        static void Check(bool condition, string name) { if (!condition) throw new Exception("Chat check failed: " + name); }
        public static int Run(string root)
        {
            try { RunAsync(Path.GetFullPath(root)).GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { File.WriteAllText(Path.Combine(root, "chat-test-error.txt"), ex.ToString()); return 1; }
        }
        static async Task RunAsync(string root)
        {
            var env = ChatSettings.ParseEnv("# comment\nexport KEY='sample'\nPATH=D:\\new\\test\nBLANK=\nQUOTED=\"with space\"\nTAIL=value # note\n");
            Check(env["KEY"] == "sample" && env["PATH"] == @"D:\new\test" && env["BLANK"] == "" && env["QUOTED"] == "with space" && env["TAIL"] == "value", "dotenv syntax");
            string json = "{\"sentences\":[{\"ja\":\"……こんにちは。\\\"引用\\\"と{括弧}。\",\"zh\":\"……你好。\"},{\"ja\":\"少し休んだらどうですか。\",\"zh\":\"稍微休息一下怎么样。\"}]}";
            int previous = 0;
            for (int i = 0; i <= json.Length; i++)
            {
                var pairs = ChatProtocol.CompleteSentences(json.Substring(0, i));
                Check(pairs.Count >= previous && pairs.Count <= 2, "partial JSON never duplicates or emits unfinished pairs"); previous = pairs.Count;
            }
            Check(previous == 2 && ChatProtocol.CompleteSentences("{\"sentences\":[{\"ja\":\"日本語\"}").Count == 0, "bilingual pairing required");
            Check(ChatProtocol.Persona(root, "madoka").Contains("浅倉") && ChatProtocol.Persona(root, "madoka").Contains("sentences"), "Madoka persona and output contract");
            var settings = ChatSettings.Load(root); var client = new ChatApiClient(); var received = new List<ChatSentence>();
            int usage = await client.GenerateAsync(settings, "madoka", new ChatMessage[0], "正常测试", s => received.Add(s), CancellationToken.None);
            Check(received.Count == 2 && usage == 123, "streamed response and usage");
            using (var cancel = new CancellationTokenSource(120))
            {
                bool canceled = false;
                try { await client.GenerateAsync(settings, "madoka", new ChatMessage[0], "取消测试", s => { throw new Exception("Late sentence after cancellation"); }, cancel.Token); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "request cancellation");
            }
            bool rejected = false;
            try { await client.GenerateAsync(settings, "madoka", new ChatMessage[0], "格式测试", s => { }, CancellationToken.None); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "malformed model output rejected");
            bool missingSubtitle = false;
            try { await client.GenerateAsync(settings, "madoka", new ChatMessage[0], "部分字幕缺失测试", s => { }, CancellationToken.None); }
            catch (InvalidOperationException) { missingSubtitle = true; }
            Check(missingSubtitle, "partially missing subtitles rejected");
            bool rateLimited = false;
            try { await client.GenerateAsync(settings, "madoka", new ChatMessage[0], "限流测试", s => { }, CancellationToken.None); }
            catch (InvalidOperationException ex) { rateLimited = ex.Message.Contains("频繁"); }
            Check(rateLimited, "friendly error");
            var session = new ChatSession(root, "madoka"); session.NewConversation();
            var reply = new ChatMessage { Role = "assistant", Text = "" }; reply.Sentences.AddRange(received); session.Messages.Add(reply); session.Save();
            Check(new ChatSession(root, "madoka").Messages.Single().Sentences.Count == 2, "local history round trip");
            Check(new ChatSession(root, "rinze").Messages.Count == 0, "character history isolation");
            using (var tts = new LocalTtsService())
            {
                string file = await tts.SynthesizeAsync(settings, "madoka", "保存して。それから、寝てください。", s => { }, CancellationToken.None);
                Check(File.Exists(file) && File.ReadAllBytes(file).Length > 44, "local TTS request");
                string cached = await tts.SynthesizeAsync(settings, "madoka", "保存して。それから、寝てください。", s => { }, CancellationToken.None);
                Check(file == cached, "audio cache");
            }
            File.WriteAllText(Path.Combine(root, "chat-contract-check.json"), Json.Codec.Serialize(new { ok = true, dotenv = true,
                streamedBilingualPairs = true, escapedStrings = true, cancellation = true, errorHandling = true, history = true, tts = true,
                usedRealApiKey = false }), Encoding.UTF8);
        }
        public static int RealTts(string root)
        {
            root = Path.GetFullPath(root); Directory.CreateDirectory(root);
            try
            {
                var values = new Dictionary<string, string> { { "TTS_BASE_URL", "http://127.0.0.1:9882" }, { "TTS_AUTOSTART", "true" }, { "TTS_ENABLED", "true" } };
                var settings = ChatSettings.FromValues(root, values);
                using (var service = new LocalTtsService())
                {
                    string file = service.SynthesizeAsync(settings, "madoka", "保存して。それから、寝てください。", s => { }, CancellationToken.None).GetAwaiter().GetResult();
                    File.WriteAllText(Path.Combine(root, "real-tts-check.json"), Json.Codec.Serialize(new { ok = File.Exists(file),
                        file = file, gpt = Path.GetFileName(settings.GptPath), sovits = Path.GetFileName(settings.SovitsPath), bytes = new FileInfo(file).Length }), Encoding.UTF8);
                }
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(root, "real-tts-check.json"), Json.Codec.Serialize(new { ok = false, error = ex.ToString() }), Encoding.UTF8); return 1; }
        }
    }
}
