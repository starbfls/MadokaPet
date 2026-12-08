# 结构与开发

## 运行结构

Windows 桌宠使用 .NET Framework 4.8 / WPF，编译器为系统自带 C# 编译器，源码保持 C# 5 兼容。人物、台词和主题随 EXE 嵌入，已有语音包则从程序旁读取。实时文字聊天使用 HTTPS API；实时日语语音复用独立的 MadokaVoice Python 环境，两套程序不需要合并目录。

```mermaid
flowchart LR
    U[打字或选择话题] --> W[WPF 聊天面板]
    P[madoka.md / rinze.md] --> W
    W -->|人设、最近历史、当前输入| A[DeepSeek API]
    A -->|流式 JSON| B[完整日文与中文字幕]
    B --> W
    B -->|日文| T[本机 GPT-SoVITS]
    T --> C[WAV 缓存与音量播放]
```

用量与聊天共享同一个 354×680 的面板窗口，较矮工作区会限制高度；顶部切换内容，底部共用独立音量控制。面板通常放在人物左侧，左边空间不足时放在右侧。进入聊天会收起人物台词气泡，人物窗口仍独立显示。

## 主要文件

| 文件 | 责任 |
| --- | --- |
| `src/MadokaPet.cs` | 程序入口、人物窗口、菜单、用量界面、主题、设置与只读额度查询。 |
| `src/PetChat.cs` | 同一面板的用量 / 聊天切换、角色历史绑定、聊天服务生命周期。 |
| `src/ChatPanel.cs` | 消息气泡、输入、话题、停止、新对话、重播及逐句语音队列。 |
| `src/ChatServices.cs` | `.env`、角色提示词、历史存储、API 流解析、本地 TTS 启动及缓存。 |
| `src/ChatChecks.cs` | 使用隔离配置的聊天协议及本地 TTS 检查。 |
| `src/VoicePlayback.cs` | 既有语音包映射与共用 MediaPlayer，音量及可等待 / 取消的播放。 |
| `src/IdleAnimation.cs`、`src/HairSway.cs` | 眨眼、呼吸、发梢与裙摆动作。 |
| `src/RinzeIdleChecks.cs` | 凛世局部动作保护、实际窗口眨眼、暂停和角色切换检查。 |
| `characters.json` | 两个角色的图片、台词、动作资源、显示名称及主题色。 |
| `madoka.md`、`rinze.md` | 实时聊天人设，外部文件优先，内嵌版本兜底。 |
| `dialogues.*.json` | 预设随机台词及对应日文稿，与 AI 聊天记录分开。 |

## 回复与语音

API 使用 Chat Completions 的 SSE 流。提示词要求输出 `{"sentences":[{"ja":"日文","zh":"中文"}]}`。仅在一组日文和中文字符串均完整时显示并排队生成语音；最终还校验 JSON、结束原因及字幕完整性。语音按句依次生成、播放，不等待整条文字全部结束才开始准备。

每次新请求使用新的取消标记和请求序号。停止、关闭、切页或换角色会终止接收与当前播放，过期回调不再更新界面。服务端已经开始的 GPU 运算可能继续到当前任务结束；结果不再播放。网络或语音错误保留已收到的文字。

TTS 默认地址是 `127.0.0.1:9881`，与原来的训练 / 推理 WebUI 端口分开。启动时在 `cache/chat/tts-config.json` 写入所选权重路径，并用 D 盘的 Python 加载；本机服务不接收云端 API Key。仅关闭桌宠自己创建的服务进程。运行中切换权重会请求本地的权重切换接口；API 地址需要保持本机 HTTP。

语音缓存键包含台词、服务地址、模型及参考文件路径、大小和修改时间。换模型或参考文件后不会继续复用同一缓存。历史记录不写入缓存音频路径，重播时重新查找或生成。

## 文件保存与分发

- `.env`：仅本机 Key 与配置，不嵌入、不提交；`.env.example` 可以提交。
- `state.json`：角色、位置、大小、置顶、台词 / 动画 / 语音开关和音量偏好。
- `data/chat-history/`：每位角色最多 40 条最近消息；请求最多携带最近 16 条，新对话将原记录归档。
- `cache/`、`logs/`、`qa/`：语音、日志和检查结果，仅保留本机。
- `voices/`：已有台词语音包。音频与模型单独管理，源码仓库只保留说明和映射。

基本桌宠可单独复制 EXE 到可写目录运行；使用已有配音时一并复制 `voices/`。使用聊天时还需配置 `.env`；建议附上 `.env.example` 和两份角色文件，便于修改。实时语音依赖本机 MadokaVoice 安装，复制 EXE 不会自动复制训练环境或模型。

## 编译

修改嵌入的配置、台词、PNG 或源码后重建。外部人设和 `.env` 在发送时读取，修改后不必重新编译。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

正式 EXE 正在运行时，可以先编译另一个文件名用于检查：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -OutputName MadokaPet-chat-next.exe
```

验证完成并退出旧版后，再替换正式文件。不要覆盖正在运行的 EXE。

## 检查入口

```powershell
.\MadokaPet.exe --self-test .\qa\self-test.txt
.\MadokaPet.exe --preview .\qa
.\MadokaPet.exe --chat-preview .\qa
.\MadokaPet.exe --idle-preview .\qa
.\MadokaPet.exe --idle-preview .\qa\rinze-idle rinze
.\MadokaPet.exe --rinze-idle-smoke .\qa\rinze-idle-window
```

`--self-test` 检查资源、设置兼容、额度解析、语音映射及动画。`--preview` 渲染两套人物与用量面板，额度标注为演示数据；`--chat-preview` 渲染聊天示例，不调用 AI。`--idle-preview` 固定眨眼时间，渲染 9.6 秒的动画及对照图。开发时可用 `python tools/encode-idle-preview.py qa` 编码 GIF，这一步需要 Pillow。

凛世预览使用第三个参数 `rinze`，编码命令为 `python tools/encode-idle-preview.py qa\rinze-idle rinze`。`--rinze-idle-smoke` 在隔离设置的实际窗口中检查眨眼、辫子晃动、暂停和两位角色动画切换，不查询额度、不调用 AI 或语音生成。

`--volume-smoke qa\volume-check` 检查真实窗口中的音量控制、静音及恢复；`--voice-smoke qa\voice-check` 检查静音测试 WAV 的实际解码和结束回调。自动化执行 GUI 程序时，使用 `Start-Process -Wait -WindowStyle Hidden` 等待结束。

```powershell
D:\AI\MadokaVoice\environment\Scripts\python.exe tools\test-chat-local.py
```

该脚本运行 `MadokaPet-chat-next.exe`，使用独立 `.env` 与本机假 AI / TTS 检查逐句字幕、转义字符、取消、格式错误、限流、历史隔离、语音缓存及实际 WPF 界面。不会读取真实 `.env`、消耗 API 余额或查询真实额度。`--chat-test`、`--chat-smoke` 是它调用的内部检查入口。

`--tts-check qa\chat-real-tts` 使用已有 D 盘模型在隔离端口 9882 合成一句日语，写入报告后关闭自己启动的服务；会占用 GPU，不调用云端 AI。

`--probe qa\live-usage.json` 查询真实的只读额度，保存额度字段，不保存凭据；`--smoke qa` 另会短暂显示窗口、检查角色切换及真实动画。预览和窗口测试使用独立设置，不修改实际角色、位置或音量。真实额度与截图属于个人检查产物，不公开提交。

## 动画素材重建

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-idle-assets.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-idle-assets.ps1 -Character rinze
```

此步骤使用对应 `artwork/*-idle/` 中已生成的眼睛像素，按 `assets/*-idle.json` 中的 `eyeRegions` 重新组装素材并验证对齐，不调用图像生成。替换基础立绘后需要重新制作与对齐眨眼帧。动画参数、素材位置和动作边界见 [外观与动画](appearance.md)。
