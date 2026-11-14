# 日语语音包与中文字幕

本机已安装円香的 53 条日语配音，包含新增的 4 条深夜语音。円香中日文稿在根目录的 `dialogues.madoka.json`、`dialogues.madoka.ja.json`；凛世的 55 条中日文稿在 `dialogues.rinze.json`、`dialogues.rinze.ja.json`。各分类内按数组顺序逐条对应。语音默认关闭，缺少文件时继续显示中文。

新增 `night_005`–`night_008` 使用旧模型 `GPT_weights_v2Pro/xxx-e4.ckpt` 和 `SoVITS_weights_v2Pro/xxx_e4_s368.pth`，由 `tools/add-madoka-night-voices.py` 单独生成。原有49条音频保留，包括用户更新的 `startup_001.wav` 和 `click_002.wav`。`night_005` 的 `synthesisText` 明确将「行」读作「ぎょう」；`speechText` 保留正常日文写法。新增成品及验证记录位于 `D:\AI\MadokaVoice\output\madoka-night-additions-e4-20261113`。

准备完成后把 WAV 或 MP3 放在 `voices/madoka/` 中，文件名与 `manifest.json` 的 `audio` 一致。程序按 `displayText` 与原台词精确匹配，字幕修改后应一起修改语音清单。`speechText` 是生成稿，不作为字幕显示。

右键人物：启用日语语音、语音音量、试听角色语音。试听会重新读取清单。手动更换清单后，也可重启桌宠重新加载。同一时间只播放一句；关闭语音、暂停台词、切换角色、关闭程序会停止播放。

用量面板底部提供 0–100% 音量滑块、喇叭静音按钮与试听按钮。滑块即时调节当前语音，静音后可恢复上次音量，设置自动保存。右键“语音音量 → 打开音量滑块…”或托盘菜单“语音音量…”也可直接定位。该音量只控制本程序的语音播放，不改变系统音量；不同音频原本的响度差异仍需通过音频响度统一处理。

凛世将来使用独立的 `voices/rinze/manifest.json`，其中 `characterId` 为 `rinze`。没有该语音包时不会播放円香的声音。

生成工具与本地安装说明见 `docs/voice-next-steps.md`。参考录音、模型、音频及本机设置不应默认提交到 GitHub。当前 `.gitignore` 忽略音频，清单和脚本可以提交。
