# 仓库文件取舍

本次检查以本地记录的 `origin/main`（`22c5397`，`Rinze version added`）为基准；检查时 `main` 与它没有提交差异，尚未联网刷新远端状态。

## 建议随功能一起提交

| 文件或目录 | 原因 |
| --- | --- |
| `.gitignore`、`README.md`、`build.ps1`、`characters.json`、`.env.example` | 忽略规则、使用说明、编译入口、角色资源及不含 Key 的配置示例。 |
| `src/ChatPanel.cs`、`src/ChatServices.cs`、`src/PetChat.cs`、`src/ChatChecks.cs`、`tools/test-chat-local.py` | 聊天界面、API 与本地语音服务、面板切换及隔离检查。 |
| `madoka.md`、`rinze.md` | 运行时读取并在编译时嵌入的聊天人设，需要随功能保留。 |
| `docs/usage.md`、`docs/chat-setup.md`、`docs/appearance.md`、`docs/architecture.md` | 从 README 拆出的操作、配置、外观与开发说明。 |
| `src/MadokaPet.cs`、`src/HairSway.cs`、`src/IdleAnimation.cs`、`src/VoicePlayback.cs` | 待机动画和语音播放实现，需要一起提交。 |
| `assets/madoka-blink-half.png`、`assets/madoka-blink-closed.png`、`assets/madoka-idle.json` | 编译时嵌入的运行资源；缺少它们会影响重建。 |
| `assets/rinze.png`、`assets/rinze-blink-half.png`、`assets/rinze-blink-closed.png`、`assets/rinze-idle.json` | 凛世当前默认开衫立绘、独立眨眼和局部晃动参数。 |
| `src/RinzeIdleChecks.cs`、`artwork/rinze-idle/`、`previews/rinze-idle.gif`、`previews/rinze-idle-contact.png` | 凛世动画检查、图像生成来源与文档预览。 |
| `artwork/rinze-snow-magic/` | 旧版素材归档，不是运行中的服装切换资源。 |
| `artwork/madoka-idle/` | 眨眼原始生成图与提示词，约 3.09 MiB；`tools/AssembleBlink.cs` 从这里重建最终素材。 |
| `previews/` | README 使用的动画 GIF 与动作对照图，属于文档素材；测试原始帧仍留在 `qa/`。 |
| `voices/README.md`、`voices/madoka/manifest.json`、`dialogues.madoka.json`、`dialogues.madoka.ja.json`、`dialogues.rinze.json`、`dialogues.rinze.ja.json` | 语音安装说明、字幕映射与两位角色逐条对应的中日文台词；不包含音频或模型。 |
| `voices/madoka/direction.json` | 配音方向和试听反馈，可随语音开发资料保留。 |
| `tools/AssembleBlink.cs`、`tools/build-idle-assets.ps1`、`tools/encode-idle-preview.py` | README 提到的素材重建和预览工具。 |
| 其余通用语音脚本 | 安装、下载、启动、生成、检查、切片及导入工具，可以随语音功能提交。部分默认使用 `D:\AI\MadokaVoice`，运行前应检查路径和依赖。 |

`artwork/` 和 `previews/` 虽然是生成得到的文件，但前者用于重建，后者用于展示，因此不按临时产物忽略。

## 可选的开发资料

- `docs/voice-next-steps.md`、`docs/voice-preview-notes.md`：包含本机环境、实验过程与试听记录。可以保留作开发记录；对外发布前建议整理其中的本机路径及旧阶段状态。README 已引用前者，若决定不提交，应同时修改引用。
- `tools/clean-reference-candidates.py`、`tools/shortlist-reference-audio.py`、`tools/make-ourstream-preview.py`、`tools/refine-ourstream-preview.py`、`tools/review-ourstream-preview.py`、`tools/finalize-madoka1-drafts.py`、`tools/transcribe-madoka1-remaining.py`：针对特定实验或批次的脚本，写死了工作目录或素材名。它们仍可提交作实验记录；若要作为通用工具维护，应先把路径和批次参数化。

上述资料没有因“不参与运行”而被隐藏，提交时可以单独选择。

## 留在本机，已由 `.gitignore` 排除

| 文件或目录 | 原因 |
| --- | --- |
| `state.json` | 本人的角色、位置、音量等运行偏好。 |
| `.env`、`data/chat-history/`、`cache/`、`logs/` | API Key、个人聊天记录、动态语音缓存和本机服务日志。 |
| `MadokaPet.exe`、其他 EXE、PDB、`bin/`、`obj/`、发布压缩包 | 编译或打包产物。需要提供下载时另发 Release。 |
| `qa/` | 自检、原始预览帧、截图、日志及真实额度数据；检查时共 873 个文件，约 66.71 MiB。 |
| `voices/` 下的音频、`*.generated.json` | 当前安装的配音及逐句生成记录；已有 53 个 WAV 和对应记录，音频与模型单独管理。 |
| `voices/madoka/generation-settings.json` | 当前安装语音包的生成记录，包含本机参考音频绝对路径与模型哈希；不是运行所需配置。 |
| `voices/` 下的 `references/`、`revisions/`、`input/`、`output/` | 原始录音、参考、旧版本与实验输出。 |
| `*.ckpt`、`*.pth`、`*.pt`、`*.safetensors`、`*.onnx` | 下载或训练出的模型权重。 |
| `tools/__pycache__/`、虚拟环境、日志、临时文件、`.env` 等 | 缓存、本机环境与凭据；`.env.example` 等示例文件仍允许提交。 |
| `tools/confirm-madoka1-transcripts.py` | 一次性校对脚本，依赖个人截图、剪贴板临时文件和指定批次，当前不适合放入公共仓库。 |

实际语音环境位于仓库外的 `D:\AI\MadokaVoice`，本来就不会被本仓库的 `git add` 收入；忽略模型权重是为了防止以后误复制进仓库。

## 提交前的文档整理

`voices/README.md`、项目 README 与语音说明已统一台词文件名。当前円香 53 条台词及配音，凛世 55 条日文稿。旧语音说明仍保留早期实验记录；实时聊天配置以 `docs/chat-setup.md` 为准。

`.gitignore` 不会删除本机文件，也不会自动移除已跟踪文件。本次检查没有发现已跟踪文件被新规则误排除，未执行暂存、提交或推送。
