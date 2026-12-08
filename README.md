# 偶像桌宠：円香 & 凛世

Windows 独立悬浮桌宠。樋口円香的和风服装与酒红主题，杜野凛世的浅蓝开衫、企鹅挎包与淡蓝主题，可以随时切换。

<p align="center"><img src="assets/madoka.png" alt="樋口円香" height="260">&nbsp;&nbsp;<img src="assets/rinze.png" alt="杜野凛世 浅蓝开衫" height="260"></p>

透明人物、安静的待机动作、日语语音与中文字幕；单击人物打开面板，查看 Codex / Work 额度，或切到短信式聊天。聊天与用量共用同一块面板，人物在旁边陪着你。

![円香待机动画](previews/madoka-idle.gif)
![凛世待机动画](previews/rinze-idle.gif)

## 开始使用

双击 **MadokaPet.exe** 或 **Start.cmd**。拖动人物移动，右键打开菜单，单击打开 / 收起面板；“円香 / 凛世”切换角色和主题，下方滑块独立调节桌宠音量。

实时聊天：在程序旁的 `.env` 填入 `DEEPSEEK_API_KEY`，保存后进入“聊天”。本机已配置 D 盘的 GPT-SoVITS，开启声音后自动生成円香的日语语音。凛世目前支持文字聊天。完整步骤见 [聊天设置](docs/chat-setup.md)。

基本桌宠和已有语音播放不需要 API Key；额度显示需要本机 Codex 已登录。实时聊天单独使用 API，语音环境不随 EXE 自动分发。

## 使用与开发说明

- [功能与操作](docs/usage.md)：菜单、音量、额度来源、台词及现成语音包。
- [聊天设置](docs/chat-setup.md)：DeepSeek Key、人设、本地语音和常见问题。
- [外观与动画](docs/appearance.md)：眨眼、呼吸、发梢和裙摆。
- [结构与开发](docs/architecture.md)：文件职责、编译和验证。
- [语音开发记录](docs/voice-next-steps.md) · [凛世角色创作说明](docs/rinze-character-notes.md)

非官方同人工具。预设台词及 AI 聊天不是官方剧情或官方翻译，与万代南梦宫、OpenAI 没有隶属关系。
