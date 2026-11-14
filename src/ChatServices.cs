using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MadokaDesktop
{
    sealed class ChatSettings
    {
        public string Root, ApiKey, Model, VoiceRoot, GptPath, SovitsPath, ReferencePath, ReferenceTextPath;
        public Uri ApiBase, TtsBase;
        public bool JsonMode, TtsEnabled, TtsAutoStart;
        public int TimeoutSeconds = 90;
        public static Dictionary<string, string> ParseEnv(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("export ")) line = line.Substring(7).TrimStart();
                int equals = line.IndexOf('='); if (equals <= 0) continue;
                string key = line.Substring(0, equals).Trim(), value = line.Substring(equals + 1).Trim();
                if (value.Length >= 2 && ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    value = value.Substring(1, value.Length - 2);
                else { int comment = value.IndexOf(" #", StringComparison.Ordinal); if (comment >= 0) value = value.Substring(0, comment).TrimEnd(); }
                result[key] = value;
            }
            return result;
        }
        public static ChatSettings Load(string root)
        {
            string file = Path.Combine(root, ".env");
            var values = ParseEnv(File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : "");
            return FromValues(root, values);
        }
        public static ChatSettings FromValues(string root, Dictionary<string, string> values)
        {
            Func<string, string, string> get = (key, fallback) => {
                string value;
                if (values.TryGetValue(key, out value)) return value;
                return Environment.GetEnvironmentVariable(key) ?? fallback;
            };
            var s = new ChatSettings(); s.Root = root;
            s.ApiKey = get("DEEPSEEK_API_KEY", "").Trim();
            if (s.ApiKey.Length == 0) s.ApiKey = get("CHAT_API_KEY", "").Trim();
            s.Model = get("CHAT_MODEL", "deepseek-flash").Trim();
            s.ApiBase = new Uri(get("CHAT_API_BASE_URL", "https://api.deepseek.com").TrimEnd('/') + "/");
            if (s.ApiBase.Scheme != "https" && !(s.ApiBase.Scheme == "http" && s.ApiBase.IsLoopback))
                throw new InvalidOperationException("聊天 API 地址需要使用 HTTPS。");
            if (!string.IsNullOrEmpty(s.ApiBase.UserInfo)) throw new InvalidOperationException("API 地址请不要包含用户名或密码。");
            s.JsonMode = get("CHAT_JSON_MODE", "true").Equals("true", StringComparison.OrdinalIgnoreCase);
            s.VoiceRoot = Path.GetFullPath(get("TTS_ROOT", @"D:\AI\MadokaVoice"));
            s.TtsBase = new Uri(get("TTS_BASE_URL", "http://127.0.0.1:9881").TrimEnd('/') + "/");
            if (!s.TtsBase.IsLoopback || s.TtsBase.Scheme != "http") throw new InvalidOperationException("语音服务地址需要是本机 HTTP 地址。");
            s.TtsEnabled = get("TTS_ENABLED", "true").Equals("true", StringComparison.OrdinalIgnoreCase);
            s.TtsAutoStart = get("TTS_AUTOSTART", "true").Equals("true", StringComparison.OrdinalIgnoreCase);
            string repo = Path.Combine(s.VoiceRoot, "GPT-SoVITS");
            string combinedGpt = Path.Combine(repo, @"GPT_weights_v2Pro\madoka1_4_v1-e4.ckpt");
            string combinedSovits = Path.Combine(repo, @"SoVITS_weights_v2Pro\madoka1_4_v1_e4_s352.pth");
            s.GptPath = Path.GetFullPath(get("TTS_GPT_PATH", File.Exists(combinedGpt) && File.Exists(combinedSovits) ? combinedGpt : Path.Combine(repo, @"GPT_weights_v2Pro\xxx-e4.ckpt")));
            s.SovitsPath = Path.GetFullPath(get("TTS_SOVITS_PATH", File.Exists(combinedGpt) && File.Exists(combinedSovits) ? combinedSovits : Path.Combine(repo, @"SoVITS_weights_v2Pro\xxx_e4_s368.pth")));
            s.ReferencePath = Path.GetFullPath(get("TTS_REFERENCE", Path.Combine(s.VoiceRoot, @"references\ourstream-support.wav")));
            s.ReferenceTextPath = Path.GetFullPath(get("TTS_REFERENCE_TEXT", Path.Combine(s.VoiceRoot, @"references\ourstream-support.txt")));
            int timeout; if (int.TryParse(get("CHAT_TIMEOUT_SECONDS", "90"), out timeout)) s.TimeoutSeconds = Math.Max(10, Math.Min(180, timeout));
            return s;
        }
        public string DisplayName { get { return ApiBase.Host.Contains("deepseek") ? "DeepSeek" : "AI"; } }
    }

    sealed class ChatSentence
    {
        public string Ja, Zh, AudioPath;
        public ChatSentence(string ja, string zh) { Ja = ja; Zh = zh; }
    }
    sealed class ChatMessage
    {
        public string Role, Text;
        public List<ChatSentence> Sentences = new List<ChatSentence>();
        public DateTime Time = DateTime.Now;
    }
    sealed class ChatSession
    {
        public readonly List<ChatMessage> Messages = new List<ChatMessage>();
        readonly string path;
        public ChatSession(string root, string character)
        {
            path = Path.Combine(root, "data", "chat-history", character + ".json");
            try
            {
                var rows = Json.Get(Json.Read(File.ReadAllText(path, Encoding.UTF8)), "messages") as IEnumerable;
                if (rows == null) return;
                foreach (var raw in rows)
                {
                    var m = new ChatMessage { Role = Json.Str(Json.Get(raw, "role")), Text = Json.Str(Json.Get(raw, "text")) };
                    if (m.Role != "user" && m.Role != "assistant") continue;
                    if (m.Text.Length > 4000) continue;
                    DateTime time; if (DateTime.TryParse(Json.Str(Json.Get(raw, "time")), out time)) m.Time = time;
                    var pairs = Json.Get(raw, "sentences") as IEnumerable;
                    if (pairs != null) foreach (var pair in pairs)
                    {
                        string ja = Json.Str(Json.Get(pair, "ja")), zh = Json.Str(Json.Get(pair, "zh"));
                        if (ja.Length > 0 && ja.Length <= 500 && zh.Length > 0 && zh.Length <= 800) m.Sentences.Add(new ChatSentence(ja, zh));
                    }
                    if (m.Role == "user" || m.Sentences.Count > 0) Messages.Add(m);
                }
                if (Messages.Count > 40) Messages.RemoveRange(0, Messages.Count - 40);
            }
            catch { }
        }
        public void Save()
        {
            try
            {
                if (Messages.Count > 40) Messages.RemoveRange(0, Messages.Count - 40);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var data = new { messages = Messages.Select(m => new { role = m.Role, text = m.Text, time = m.Time.ToString("o"),
                    sentences = m.Sentences.Select(s => new { ja = s.Ja, zh = s.Zh }).ToArray() }).ToArray() };
                File.WriteAllText(path + ".tmp", Json.Codec.Serialize(data), new UTF8Encoding(false));
                File.Copy(path + ".tmp", path, true); File.Delete(path + ".tmp");
            }
            catch { }
        }
        public void NewConversation()
        {
            if (File.Exists(path))
            {
                string archive = Path.Combine(Path.GetDirectoryName(path), "archive"); Directory.CreateDirectory(archive);
                File.Copy(path, Path.Combine(archive, Path.GetFileNameWithoutExtension(path) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json"), false);
            }
            Messages.Clear(); Save();
        }
    }

    static class ChatProtocol
    {
        // Only emit a complete object containing both languages. Partial strings never become captions or TTS input.
        public static List<ChatSentence> CompleteSentences(string text)
        {
            var output = new List<ChatSentence>(); var stack = new Stack<int>();
            bool quoted = false, escaped = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted) { if (escaped) escaped = false; else if (c == '\\') escaped = true; else if (c == '"') quoted = false; continue; }
                if (c == '"') { quoted = true; continue; }
                if (c == '{') stack.Push(i);
                else if (c == '}' && stack.Count > 0)
                {
                    int begin = stack.Pop();
                    try
                    {
                        var obj = Json.Read(text.Substring(begin, i - begin + 1));
                        string ja = Json.Str(Json.Get(obj, "ja")).Trim(), zh = Json.Str(Json.Get(obj, "zh")).Trim();
                        if (ja.Length == 0 || zh.Length == 0) continue;
                        if (ja.Length > 300 || zh.Length > 500 || output.Count >= 3) throw new InvalidOperationException("回复太长，请换一个更短的问题再试。");
                        output.Add(new ChatSentence(ja, zh));
                    }
                    catch (ArgumentException) { }
                }
            }
            return output;
        }
        public static string Persona(string root, string character)
        {
            string filename = character == "rinze" ? "rinze.md" : "madoka.md";
            string path = Path.Combine(root, filename);
            string persona;
            if (File.Exists(path)) persona = File.ReadAllText(path, Encoding.UTF8);
            else using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(filename))
            {
                if (stream == null) throw new InvalidOperationException("找不到角色设定文件：" + filename);
                using (var reader = new StreamReader(stream, Encoding.UTF8)) persona = reader.ReadToEnd();
            }
            return persona + "\n\n【桌宠聊天输出约定】\n当前本地时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") +
                "。对方可以用中文或日文输入。保持上述角色设定，日常聊天每次回复1至3个短句，不替对方认定心理状态，不编造原作剧情。" +
                "必须只返回有效 JSON，格式为 {\"sentences\":[{\"ja\":\"日文台词\",\"zh\":\"这句台词的对应中文字幕\"}]}。" +
                "每个对象只包含一句完整的日文和对应中文。ja只放实际要朗读的日文，不含动作描写、括号旁白、Markdown或中文；zh忠实对应这一句。" +
                "即使拒绝请求或不确定，也用此格式给出简短回复。不要输出思维过程或解释此格式。";
        }
    }

    sealed class ChatApiClient
    {
        public async Task<int> GenerateAsync(ChatSettings settings, string character, IEnumerable<ChatMessage> history,
            string text, Action<ChatSentence> sentenceReady, CancellationToken cancel)
        {
            if (settings.ApiKey.Length == 0 || settings.ApiKey.Contains("在这里") || settings.ApiKey.Contains("your_"))
                throw new InvalidOperationException("请先在程序旁的 .env 中填写 DEEPSEEK_API_KEY，再发送消息。");
            var messages = new List<object> { new { role = "system", content = ChatProtocol.Persona(settings.Root, character) } };
            foreach (var m in history.Where(m => m.Role == "user" || m.Sentences.Count > 0).TakeLastCompat(16))
                messages.Add(new { role = m.Role, content = m.Role == "user" ? m.Text : Json.Codec.Serialize(new { sentences = m.Sentences.Select(s => new { ja = s.Ja, zh = s.Zh }).ToArray() }) });
            messages.Add(new { role = "user", content = text });
            var body = new Dictionary<string, object> { { "model", settings.Model }, { "messages", messages }, { "stream", true },
                { "stream_options", new { include_usage = true } }, { "temperature", .8 } };
            body[settings.ApiBase.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase) ? "max_completion_tokens" : "max_tokens"] = 900;
            if (settings.JsonMode) body["response_format"] = new { type = "json_object" };
            if (settings.ApiBase.Host.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase)) body["thinking"] = new { type = "disabled" };
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds)); http.Timeout = Timeout.InfiniteTimeSpan;
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.ApiBase, "chat/completions"));
                request.Content = new StringContent(Json.Codec.Serialize(body), Encoding.UTF8, "application/json");
                try
                {
                    using (request)
                    using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            int code = (int)response.StatusCode;
                            throw new InvalidOperationException(code == 401 || code == 403 ? "API 验证失败，请检查 .env 的 Key 和接口地址。" :
                                code == 402 ? "API 余额不足，请到服务平台检查额度。" : code == 429 ? "请求太频繁或额度受限，请稍后再试。" :
                                "聊天请求失败（HTTP " + code + "），请检查模型配置或稍后重试。");
                        }
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var registration = timeout.Token.Register(() => stream.Dispose()))
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            var content = new StringBuilder(); int emitted = 0, tokens = 0; bool ended = false; string finish = "";
                            while (!ended)
                            {
                                timeout.Token.ThrowIfCancellationRequested();
                                string line = await reader.ReadLineAsync().ConfigureAwait(false); if (line == null) break;
                                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                                string data = line.Substring(5).Trim(); if (data.Length == 0) continue;
                                if (data == "[DONE]") { ended = true; break; }
                                var chunk = Json.Read(data);
                                if (Json.Get(chunk, "error") != null) throw new InvalidOperationException("AI 服务中断了回复，请重试。");
                                var usage = Json.Get(chunk, "usage"); if (usage != null) tokens = (int)(Json.Number(Json.Get(usage, "total_tokens")) ?? 0);
                                var choices = Json.Get(chunk, "choices") as IEnumerable; if (choices == null) continue;
                                foreach (var choice in choices)
                                {
                                    var delta = Json.Get(choice, "delta");
                                    if (Json.Str(Json.Get(delta, "refusal")).Length > 0) throw new InvalidOperationException("这次请求未能得到可显示的回复，请换个说法。");
                                    content.Append(Json.Str(Json.Get(delta, "content")));
                                    string reason = Json.Str(Json.Get(choice, "finish_reason")); if (reason.Length > 0) finish = reason;
                                }
                                if (content.Length > 12000) throw new InvalidOperationException("回复超出长度限制，请换一个短问题。");
                                var complete = ChatProtocol.CompleteSentences(content.ToString());
                                while (emitted < complete.Count) { timeout.Token.ThrowIfCancellationRequested(); sentenceReady(complete[emitted++]); }
                            }
                            timeout.Token.ThrowIfCancellationRequested();
                            if (finish == "length") throw new InvalidOperationException("回复被长度限制截断，已显示的内容保留，请换个短问题。");
                            if (finish != "stop" || emitted == 0) throw new InvalidOperationException("回复格式不完整；请重试，或检查所选模型是否支持 JSON 输出。");
                            // Validate the final JSON as well as the complete objects emitted during streaming.
                            string final = content.ToString().Trim();
                            if (final.StartsWith("```")) final = final.Substring(final.IndexOf('\n') + 1).TrimEnd('`', '\r', '\n', ' ');
                            var parsed = Json.Get(Json.Read(final), "sentences") as IEnumerable;
                            if (parsed == null) throw new InvalidOperationException("回复没有包含成对的日文和中文字幕。");
                            int count = 0;
                            foreach (var pair in parsed)
                            {
                                if (Json.Str(Json.Get(pair, "ja")).Trim().Length == 0 || Json.Str(Json.Get(pair, "zh")).Trim().Length == 0)
                                    throw new InvalidOperationException("回复中的部分句子缺少日文或中文字幕，请重试。");
                                count++;
                            }
                            if (count != emitted) throw new InvalidOperationException("回复格式不完整，请重试。");
                            return tokens;
                        }
                    }
                }
                catch (OperationCanceledException) { if (cancel.IsCancellationRequested) throw; throw new InvalidOperationException("等待回复超时，请稍后重试。"); }
                catch (Exception)
                {
                    if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
                    if (timeout.IsCancellationRequested) throw new InvalidOperationException("等待回复超时，请稍后重试。");
                    throw;
                }
            }
        }
    }
    static class ChatEnumerable
    {
        public static IEnumerable<T> TakeLastCompat<T>(this IEnumerable<T> values, int count) { var list = values.ToList(); return list.Skip(Math.Max(0, list.Count - count)); }
    }

    sealed class LocalTtsService : IDisposable
    {
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        Process owned;
        string prepared;
        bool disposed;
        readonly object logLock = new object();
        readonly object processLock = new object();
        static HttpClient Client() { return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(150) }; }
        async Task<bool> Available(ChatSettings s, CancellationToken cancel)
        {
            using (var http = Client()) using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(1200);
                try
                {
                    var response = await http.GetAsync(new Uri(s.TtsBase, "openapi.json"), limit.Token).ConfigureAwait(false);
                    using (response) { if (!response.IsSuccessStatusCode) return false; string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false); return json.Contains("/tts") && json.Contains("/set_gpt_weights"); }
                }
                catch (OperationCanceledException) { cancel.ThrowIfCancellationRequested(); return false; }
                catch (HttpRequestException) { return false; }
            }
        }
        public async Task<string> SynthesizeAsync(ChatSettings s, string character, string text, Action<string> status, CancellationToken cancel)
        {
            if (!s.TtsEnabled || character != "madoka") return null;
            string signature = s.TtsBase + "|" + FileStamp(s.GptPath) + "|" + FileStamp(s.SovitsPath) + "|" + FileStamp(s.ReferencePath) + "|" + FileStamp(s.ReferenceTextPath);
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature + "|" + text))).Replace("-", "").ToLowerInvariant();
            string cache = Path.Combine(s.Root, "cache", "chat-audio", character); Directory.CreateDirectory(cache);
            string output = Path.Combine(cache, hash + ".wav");
            if (File.Exists(output) && new FileInfo(output).Length > 44) return output;
            await gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                if (disposed) throw new OperationCanceledException(cancel);
                if (!await Available(s, cancel).ConfigureAwait(false))
                {
                    if (!s.TtsAutoStart) throw new InvalidOperationException("语音服务未启动；文字回复已保留。");
                    lock (processLock) { if (disposed) throw new OperationCanceledException(cancel); if (owned == null || owned.HasExited) Start(s); }
                    var worker = owned;
                    status("首次加载语音模型，请稍等…");
                    var deadline = DateTime.UtcNow.AddSeconds(120);
                    bool ready = false;
                    while (DateTime.UtcNow < deadline)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (worker.HasExited) throw new InvalidOperationException("语音服务未能启动，请查看 logs/chat-tts.log；文字回复已保留。");
                        if (await Available(s, cancel).ConfigureAwait(false)) { ready = true; break; }
                        await Task.Delay(400, cancel).ConfigureAwait(false);
                    }
                    if (!ready) throw new InvalidOperationException("语音模型加载超时；文字回复已保留，可稍后重播。");
                    prepared = signature; // This owned service loaded exactly these weights from its generated config.
                }
                using (var http = Client())
                {
                    if (prepared != signature)
                    {
                        status("正在准备円香的声音…");
                        foreach (var pair in new[] { new[] { "set_gpt_weights", s.GptPath }, new[] { "set_sovits_weights", s.SovitsPath } })
                        {
                            using (var response = await http.GetAsync(new Uri(s.TtsBase, pair[0] + "?weights_path=" + Uri.EscapeDataString(pair[1])), cancel).ConfigureAwait(false))
                                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("语音模型加载失败；文字回复已保留。");
                        }
                        prepared = signature;
                    }
                    status("正在生成语音…");
                    var payload = new { text = text, text_lang = "all_ja", ref_audio_path = s.ReferencePath,
                        prompt_text = File.ReadAllText(s.ReferenceTextPath, Encoding.UTF8).Trim(), prompt_lang = "all_ja",
                        speed_factor = 1.0, media_type = "wav", streaming_mode = false, text_split_method = "cut0",
                        batch_size = 1, parallel_infer = false, seed = 42, use_cuda_graph = false, use_flash_attention = false };
                    using (var content = new StringContent(Json.Codec.Serialize(payload), Encoding.UTF8, "application/json"))
                    using (var response = await http.PostAsync(new Uri(s.TtsBase, "tts"), content, cancel).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("本地语音合成失败；文字回复已保留，可稍后重播。");
                        byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false); cancel.ThrowIfCancellationRequested();
                        if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
                            throw new InvalidOperationException("语音服务返回了无效音频；文字回复已保留。");
                        File.WriteAllBytes(output + ".partial", bytes); File.Copy(output + ".partial", output, true); File.Delete(output + ".partial");
                    }
                }
                return output;
            }
            finally { gate.Release(); }
        }
        static string FileStamp(string path)
        {
            var file = new FileInfo(path); if (!file.Exists) throw new InvalidOperationException("缺少本地语音模型或参考文件，请检查 .env 的 TTS 路径。");
            return file.FullName + ":" + file.Length + ":" + file.LastWriteTimeUtc.Ticks;
        }
        void Start(ChatSettings s)
        {
            string repo = Path.Combine(s.VoiceRoot, "GPT-SoVITS"), python = Path.Combine(s.VoiceRoot, @"environment\Scripts\python.exe");
            if (!File.Exists(python) || !File.Exists(Path.Combine(repo, "api_v2.py"))) throw new InvalidOperationException("未找到 MadokaVoice 环境，请检查 TTS_ROOT。");
            string configDir = Path.Combine(s.Root, "cache", "chat"); Directory.CreateDirectory(configDir);
            string config = Path.Combine(configDir, "tts-config.json");
            File.WriteAllText(config, Json.Codec.Serialize(new { custom = new { device = "cuda", is_half = true, version = "v2Pro",
                t2s_weights_path = s.GptPath, vits_weights_path = s.SovitsPath,
                bert_base_path = Path.Combine(repo, @"GPT_SoVITS\pretrained_models\chinese-roberta-wwm-ext-large"),
                cnhuhbert_base_path = Path.Combine(repo, @"GPT_SoVITS\pretrained_models\chinese-hubert-base") } }), new UTF8Encoding(false));
            var start = new ProcessStartInfo(python, "-u api_v2.py -a 127.0.0.1 -p " + s.TtsBase.Port + " -c \"" + config + "\"")
            { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (var pair in new Dictionary<string, string> { {"HF_HOME",@"cache\huggingface"},{"TORCH_HOME",@"cache\torch"},
                {"MODELSCOPE_CACHE",@"cache\modelscope"},{"NLTK_DATA",@"cache\nltk"},{"TEMP","temp"},{"TMP","temp"} })
                start.EnvironmentVariables[pair.Key] = Path.Combine(s.VoiceRoot, pair.Value);
            start.EnvironmentVariables["HF_HUB_OFFLINE"] = "1"; start.EnvironmentVariables["TRANSFORMERS_OFFLINE"] = "1";
            start.EnvironmentVariables["PYTHONUTF8"] = "1"; start.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
            start.EnvironmentVariables["PATH"] = repo + ";" + start.EnvironmentVariables["PATH"];
            string logs = Path.Combine(s.Root, "logs"); Directory.CreateDirectory(logs);
            DataReceivedEventHandler log = (sender, e) => { if (e.Data != null) lock (logLock) { try { File.AppendAllText(Path.Combine(logs, "chat-tts.log"), e.Data + Environment.NewLine, Encoding.UTF8); } catch { } } };
            owned = new Process { StartInfo = start }; owned.OutputDataReceived += log; owned.ErrorDataReceived += log;
            owned.Start(); owned.BeginOutputReadLine(); owned.BeginErrorReadLine();
        }
        public void Dispose()
        {
            lock (processLock)
            {
                disposed = true;
                if (owned != null) { try { if (!owned.HasExited) owned.Kill(); } catch { } owned.Dispose(); owned = null; }
            }
        }
    }
}
