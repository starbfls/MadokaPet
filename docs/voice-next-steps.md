# 円香：日语语音＋中文字幕

> 本文保留音频准备、训练和预生成语音包的开发记录。当前实时聊天及模型自动启动步骤见 [聊天设置](chat-setup.md)。

本阶段采用 GPT-SoVITS 本地推理，先用参考录音试听；效果不足时再考虑微调。桌宠播放提前生成的 WAV，不需要模型常驻。

## 你现在做的事

1. 准备你有权用于声音克隆的円香日语录音。先找 3–6 段完整、清晰的日常台词，总计约 30–60 秒；不是越长越好。
2. 先放原始文件到 `D:\AI\MadokaVoice\input`。不要反复转码，不要预先把所有语音拼成一个文件；能保留原文件就保留。
3. 尽量选择无配乐、无明显音效、只有円香说话的录音。可以分别准备平静、稍冷淡、稍柔和的语气；没有这些分类也没关系。
4. 有日语字幕或原文时放同名 UTF-8 `.txt`；内容必须与那段实际说出的话一致。暂时没有文字也可先交素材，之后转写校对。
5. 素材准备好后告诉我所在文件夹。第一轮先选一段参考，生成少量试听；你比较自然程度和人设，再决定下一轮。

现在无需注册账号、购买 API、租 GPU 或下载他人训练好的円香模型。软件环境、公开底模和音频处理由我处理。公开模型下载当前不需要登录。

如果将来改用 Fish Audio 云端，再由你注册并管理账号、声音使用许可和付费额度；不要把 API 密钥提交到 GitHub。Fish 云端不是当前本地方案的必要组成。

## 本地目录

所有大型环境、模型、下载、缓存和处理临时目录都指向 D 盘：

```text
D:\AI\MadokaVoice\
  GPT-SoVITS\         官方源码、底模、FFmpeg
  environment\        独立 Python 环境与 GPU 依赖
  python\             Python 解释器
  bin\                安装工具
  cache\              模型及工具缓存
  temp\               处理临时目录
  input\              你放入的原始录音
  references\         后续筛选的参考音频与准确转写
  output\             试听候选
  models-installed.json  模型版本、大小、SHA-256
  tts-madoka.yaml      V2Pro GPU 推理配置
```

安装时检查到显卡为 RTX 4050 Laptop（约 6GB 显存），D 盘安装前约有 13GB 空间。本阶段仅下载一套推理资源；没有预先下载大型日语转写模型、所有版本底模或训练专用权重。后续需要微调时再评估剩余空间，不承诺固定训练耗时或效果。

Windows 环境使用独立 Python 3.10、PyTorch 2.6 / CUDA 12.4。日语组件使用提供 Windows 预编译包的 `pyopenjtalk-plus`；中文分词的可选 C 扩展替换为普通 `jieba` 接口，避免另外安装大型 C++ 编译器。官方源码版本及这些兼容处理会记录在本机安装说明中。模型加载检查不会绕过依赖的版本保护。

训练 WebUI 的 Gradio 固定为 `4.44.1`，`gradio-client` 为其配套的 `1.3.0`，`huggingface-hub<1`。旧 Gradio 3.36.1 与新 client 2.7.1 混用会产生 `No module named gradio_client.serializing`。同时固定 `fastapi==0.115.2`、`starlette==0.40.0`，避免较新 Starlette 的模板接口与旧 Gradio 不兼容，导致首页 HTTP 500。`tools/repair-voice-webui.ps1` 修复这组依赖并更新 D 盘的版本清单；安装脚本也已固定配套版本。

在 VS Code 的 PowerShell 终端启动训练界面：

```powershell
Set-Location 'D:\AI\MadokaVoice'
.\Start-Training-WebUI.cmd
```

浏览器打开 `http://127.0.0.1:9874`，保持终端运行。启动器设置 `GSV_SKIP_G2PW_DOWNLOAD=1`，明确跳过日语训练用不到的中文 G2PW 下载；没有创建假模型目录。缓存和临时目录仍在 D 盘。以后需要中文时应移除该选项并安装真实 G2PW 模型。

`tools/check-voice-webui.py` 会启动真实界面，检查 `/`、`/config`、`/info`，随后停止测试进程，不打开浏览器或启动训练。本次三个端点通过，配置有 227 个组件、30 个命名接口。结果保存为 `D:\AI\MadokaVoice\webui-check.json`。

## 当前小样本训练准备

已整理 madoka1 的 23 段用户确认原文，总音频约 104 秒。第 002 段的 `283` 已由用户确认读作 `ツバサ`，仅训练标注做读音替换，原始转写和音频保留。madoka4 尚未确认的 21 段不加入。清单和原文对照记录在：

- `D:\AI\MadokaVoice\training\madoka1_pilot_v1\madoka1.list`
- `D:\AI\MadokaVoice\training\madoka1_pilot_v1\dataset.json`

全部 23 条训练文本通过本地日语读音转换检查。已补齐官方 `v2Pro/s2Dv2Pro.pth`，与已有生成器使用相同的 Hugging Face 仓库提交，下载后核对大小和 LFS SHA-256。更新记录在 `models-installed.json`，原清单备份在 `logs/models-installed-before-training-weight.json`。准备脚本为 `tools/prepare-madoka-pilot.py --tsubasa-confirmed --download-training-weight`，不会提取特征或启动训练。

用户已在 WebUI 以实际实验名 `xxx`、版本 `v2Pro` 完成格式化及两部分各 4 轮训练。`D:\AI\MadokaVoice\GPT-SoVITS\logs\xxx` 下的 23 条文本、语义、32kHz 音频、HuBERT 与说话人特征已核对齐全，张量数值有限。第 4 轮模型为 `GPT_weights_v2Pro/xxx-e4.ckpt` 与 `SoVITS_weights_v2Pro/xxx_e4_s368.pth`。GPT 数据集显示的 92 是上游对 23 条小样本做四次重复采样。

## 已安装的第 4 轮语音包

`tools/build-madoka-e4-pack.py --generate --install` 复用本机 `127.0.0.1:9872` 推理界面，使用上述第 4 轮模型、`ourstream-support.wav` 和对应准确原文，以正常语速 1.0 生成全部 49 条现有円香台词。中文台词在 `dialogues.madoka.json`，对应日文稿在 `dialogues.madoka.ja.json`。凛世对应文件为 `dialogues.rinze.json` 与 `dialogues.rinze.ja.json`；中日文按相同分类和数组顺序逐条对应。WAV 与外部映射已安装到 `D:\web\europe_imas\MadokaPet\voices\madoka`。波形检查包括时长、非静音、有限数值与文件哈希；这不替代用户对语气和自然度的试听。

本机 Whisper small 对 49 条成品做辅助转写。检查发现日语前端把汉字 `五分` 读作 `ごぶ`；配音稿改写为 `5分` 后读作 `ごふん`，仅重生成相应待机台词并保留旧音频在成品目录的 `revisions/` 下，中文字幕不变。辅助识别记录为成品目录下的 `asr-check.json`。`tools/check-installed-voicepack.ps1` 以零音量使用桌宠同类 WPF MediaPlayer 解码已安装语音，结果写入项目 `qa/voice-e4-native.json`；它不改变桌宠设置或启动模型。

成品备份、生成设置、验证结果、安装前清单和两份训练模型快照位于 `D:\AI\MadokaVoice\output\madoka1-e4-20261103`；`Madoka-VoicePack-e4.zip` 内含 `voices/madoka/`，不包含大型模型。安装后重启桌宠，在右键菜单勾选“启用日语语音”，并可使用“试听角色语音”。播放已有 WAV 无需推理界面或模型常驻。

madoka4 的 21 段已于 2026-11-06 完成用户校对，其中 001、002、011、017、018 漏掉的轻声句首已从原音频向前扩展，另存 `segments\madoka1_madoka4_20261103\madoka4_revised_20261106`，旧切片保留。正式原文和修订试听链接见 `annotations\madoka4_确认原文.md`。002「硬硬て」及011「打け」的输入笔误已由用户确认分别修正为「強いて」「だけ」。019按用户要求将后半句写为假名「すべて」，其余确认原初稿。

`tools/prepare-combined-madoka-dataset.py` 已将 madoka1 的 23 段与 madoka4 的修订 21 段整理为 `D:\AI\MadokaVoice\training\madoka1_4_v1\madoka1_4.list`，共 44 段、约 195.104 秒（包含停顿）。全部训练文本已通过本地日语读音转换，283仍只在训练读音中替换为用户确认的ツバサ。新实验名为 `madoka1_4_v1`，版本保持 `v2Pro`；1A中的音频目录应留空，因为清单已经包含来自两个目录的绝对路径。尚未提取新特征或启动合并训练。后续从官方底模开始作一轮可比较的训练，保留当前实验和已安装语音包。

## 我负责的后续工作

- 检查录音，筛选参考、必要时分离人声并切片，转写日语后校对。
- 用 10 条原创日语配音稿做首次试听，对应中文保持为字幕。
- 依据试听结果调整参考、语速和措辞；需要时再准备微调集。
- 生成、挑选并统一音量，装入桌宠语音包。
- 保持语音开关、音量、暂停、角色切换和缺失文件回退可用。

目前的配音稿见 `voices/madoka/manifest.json`，它们是同人原创，不是官方台词。未提供素材前，不会生成或声称已经获得円香的声音。

## 素材到位后的生成操作

一般由我完成；以下保留给以后复现。

在 PowerShell 中运行项目内的启动脚本，保持语音服务窗口打开：

```powershell
& 'D:\web\europe_imas\MadokaPet\tools\Start-Voice-Service.ps1'
```

脚本只监听本机 `127.0.0.1:9880`，使用 D 盘的 Python、模型和缓存。仅在生成时启动；桌宠播放现有 WAV 时不用启动它。

参考文件整理成 `D:\AI\MadokaVoice\references\calm.wav` 和同名 `.txt` 后，先只生成一条：

```powershell
& 'D:\AI\MadokaVoice\environment\Scripts\python.exe' `
  'D:\web\europe_imas\MadokaPet\tools\generate-voice-pack.py' `
  --manifest 'D:\web\europe_imas\MadokaPet\voices\madoka\manifest.json' `
  --reference 'D:\AI\MadokaVoice\references\calm.wav' `
  --reference-text 'D:\AI\MadokaVoice\references\calm.txt' `
  --id startup_001
```

不传 `--id` 时生成整个清单，第一轮不要直接批量覆盖；默认跳过已有音频，明确传 `--overwrite` 才覆盖。`--dry-run` 只检查输入和列出配音稿，不调用模型。不同语气后续分组生成，不能仅靠 `style` 字段自动赋予情绪。

生成结果写入 `voices/madoka/`。右键桌宠选择“试听角色语音”，试听会启用声音并显示对应中文字幕。也可手动开启“启用日语语音”，调整“语音音量”。当前仅为这 10 条台词准备了配音稿，其他台词先保留文字。

## 开发检查

- `MadokaPet.exe --self-test qa\voice\self-test.txt`：字幕映射、目录安全、角色隔离、缺失文件回退、设置保存与已有应用检查。
- `MadokaPet.exe --voice-smoke qa\voice`：用静音 PCM WAV 检查 Windows 实际解码、播放结束和停止，不冒充角色语音试听。
- `python tools/test-voice-generation.py`：本机模拟 TTS 服务，检查日语请求、参考转写、WAV 保存、跳过已有音频及错误 ID；不上传或克隆声音。

官方来源：[GPT-SoVITS](https://github.com/RVC-Boss/GPT-SoVITS)、[预训练模型](https://huggingface.co/lj1995/GPT-SoVITS)、[官方 API](https://github.com/RVC-Boss/GPT-SoVITS/blob/main/api_v2.py)。安装脚本保留在 `tools/`，实际安装结果以 D 盘检查报告为准。
