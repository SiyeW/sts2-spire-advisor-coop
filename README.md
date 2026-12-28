# SpireAdvisorCoop

[中文](#中文) | [English](#english) | [更新记录 / Changelog](CHANGELOG.md)

<div lang="zh-CN">

## 中文

**《杀戮尖塔 2》[SpireAdvisor](https://github.com/YuuLuo/spire-advisor) 的多人联机扩展。**

支持联机时的战斗、卡牌奖励、商店、事件和路线推荐。界面语言跟随 SpireAdvisor 的设置，支持中文和英文。

### 联机使用

- 房主和加入房间的玩家都可以单独使用，队友无需安装本扩展。
- 模型默认从当前玩家的视角给出建议并估算本局的通关概率。关闭［只看自己］后，模型还会考虑队友的状态（实验功能）。
- 游戏内高亮标出推荐的牌、药水、目标和路线。地图上的路线推荐与队友投票分别显示。

### 可选模组兼容

**[Co-op Spectate](https://github.com/Campalans03/CoOp-Spectate-STS2)**

搭配 Co-op Spectate 1.7.0 及其前置模组时，建议面板和高亮随观战视角切换。右侧的队友头像用于切换视角。

- 双方都打开地图时，切换视角会保留地图的滚动位置，方便对比路线建议。
- 队友打开牌组界面时，观战端始终显示该队友自己的牌组，双方可以独立排序和滚动。
- 普通和极速模式均支持商店观战。双方都安装 Co-op Spectate 时，商店随队友的操作打开和关闭。仅观战者安装时，商店显示商品和价格预览。

**随机数预测（Random Foreseer）**

搭配 Co-op Spectate 时，手牌和药水的抽牌预测使用队友的抽牌堆。主画面默认跟随队友悬停的手牌，观战者悬停的手牌优先。观战小窗只跟随观战者的鼠标。

**面板位置**

- **[CoopSolver](https://github.com/SiyeW/sts2-coop-solver)**：建议面板会自动避开 CoopSolver 的战斗求解栏。
- **[RitsuLib](https://github.com/BAKAOLC/STS2-RitsuLib)**：建议面板会自动避开通过 RitsuLib 显示的通知。

手动调整面板位置后，面板停止自动避让。

### 下载与安装

适用于 Windows 版《杀戮尖塔 2》0.115.0（public-beta）。稳定版 0.111.1 下补丁自动停用。切回稳定版前，需在模组列表中禁用 SpireAdvisor 1.9.0，以免原版触发版本错误。

1. 按照[原版说明](https://github.com/YuuLuo/spire-advisor/tree/v1.9.0)安装 [SpireAdvisor 1.9.0](https://github.com/YuuLuo/spire-advisor/releases/tag/v1.9.0)。从 [SpireNet 发布页](https://github.com/YuuLuo/spirenet/releases)下载角色的 `.pt` 权重文件，在游戏中按 F11 进入 SpireAdvisor 设置，打开模型文件夹并放入权重文件。要查看队友的建议，还需安装对应角色的模型。
2. 在 Steam 库中右键点击《杀戮尖塔 2》，选择［管理］→［浏览本地文件］。
3. 从 [Releases](https://github.com/SiyeW/sts2-spire-advisor-coop/releases) 下载完整版 `SpireAdvisorCoop-<版本号>.zip`，解压到游戏目录下的 `mods/`。确认 `SpireAdvisorCoop` 和 `SpireAdvisor` 是两个并列的文件夹。
4. 启动游戏，在模组列表中启用 SpireAdvisor 和 SpireAdvisorCoop。

### 版本区别

完整版和创意工坊版仅需安装其中一个。两版都可以在设置中暂停和恢复推理。

| 功能 | GitHub 完整版 | 创意工坊版 |
| --- | --- | --- |
| 切换观战对象 | 可同时保留多个角色的模型，占用更多内存 | 需要开启自动选模。切换角色时可能需要等待模型加载 |
| 卸载模型 | 使用 SpireAdvisor 自动管理的服务时可用 | 不提供 |

</div>

<div lang="en-US">

## English

**A multiplayer extension for [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) in Slay the Spire 2.**

Adds co-op recommendations for combat, card rewards, shops, events, and map routes. The interface follows SpireAdvisor’s language setting and supports English and Chinese.

### Multiplayer

- Hosts and guests can use the extension independently. Installation by other players is optional.
- By default, the model recommends actions and estimates the chance of completing the run from the current player’s perspective. Turning off **Self only** includes teammates’ states in the evaluation (experimental).
- Highlights indicate suggested cards, potions, targets, and routes. The map shows route recommendations separately from player votes.

### Optional mod integrations

**[Co-op Spectate](https://github.com/Campalans03/CoOp-Spectate-STS2)**

With Co-op Spectate 1.7.0 and its dependencies installed, the panel and highlights follow the player selected via the portraits on the right.

- When both players have the map open, switching views preserves the scroll position and updates the route recommendations.
- The spectator always sees the selected teammate’s own deck. Both players can sort and scroll independently.
- In Standard and Blitz modes, the shop opens and closes with the teammate’s shop when both players have Co-op Spectate. With only the spectator running it, the shop shows a preview of items and prices.

**Random Foreseer**

With Co-op Spectate, card and potion predictions use the spectated player’s draw pile. The main view follows the teammate’s cursor unless the spectator hovers over a card. Mini windows follow only the spectator’s cursor.

**Panel placement**

- **[CoopSolver](https://github.com/SiyeW/sts2-coop-solver)** — The advisor panel moves out of the way of CoopSolver’s combat bar.
- **[RitsuLib](https://github.com/BAKAOLC/STS2-RitsuLib)** — The advisor panel moves to avoid notifications shown through RitsuLib.

Moving the panel manually pauses automatic repositioning.

### Installation

For Slay the Spire 2 v0.115.0 (public-beta) on Windows. The patch stays inactive on stable v0.111.1. Before switching back to stable, disable SpireAdvisor 1.9.0 in the mod list to avoid a version error from the base mod.

1. Install [SpireAdvisor 1.9.0](https://github.com/YuuLuo/spire-advisor/releases/tag/v1.9.0) using its [installation guide](https://github.com/YuuLuo/spire-advisor/tree/v1.9.0). Download the character’s `.pt` weights from [SpireNet releases](https://github.com/YuuLuo/spirenet/releases). Press F11 in game to open SpireAdvisor settings, then open the models folder and place the files there. For spectator advice, install the models for the spectated characters as well.
2. In the Steam library, right-click Slay the Spire 2 and select **Manage → Browse local files**.
3. Download the full edition, `SpireAdvisorCoop-<version>.zip`, from [Releases](https://github.com/SiyeW/sts2-spire-advisor-coop/releases). Extract it into the game’s `mods/` directory. The `SpireAdvisorCoop` and `SpireAdvisor` folders should be side by side.
4. Launch the game and enable SpireAdvisor and SpireAdvisorCoop in the mod list.

### Editions

Install only one edition. Both editions support pausing and resuming inference in settings.

| Feature | Full edition on GitHub | Steam Workshop edition |
| --- | --- | --- |
| Switching players | Can keep several character models loaded at once. Uses more memory. | Enable automatic model selection. Switching characters may take time while the model loads. |
| Unloading models | Available when SpireAdvisor manages the server | Unavailable |

</div>
