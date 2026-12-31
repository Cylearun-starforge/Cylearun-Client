# AGENTS.md 怎么写，什么时候值得请 reviewer

2026-12-24 核对。标有提交号的链接用于复查当时的版本，`main` 链接会随项目更新。

**按职责分工仍有实际用途。** [Codex 官方示例](https://learn.chatgpt.com/docs/agent-configuration/subagents#example-1-pr-review)让三个子代理分别追踪调用路径、查找行为回归和测试缺口、核实外部 API。值得借鉴的是每个代理要回答的问题和交付的证据。这些样例能说明角色分工仍在使用，无法证明每次改动都增加一轮审查会提高质量。

## 开源项目把哪些信息写进仓库

- **Microsoft PowerToys** 的[根文件](https://github.com/microsoft/PowerToys/blob/main/AGENTS.md)很适合 Windows 客户端参考。它列出模块、设置界面、安装器的位置，说明去哪找对应测试，并把安装器列为需要仔细审查的区域。具体测试命令与本仓库不同。
- **.NET Roslyn** 的[根文件](https://github.com/dotnet/roslyn/blob/main/AGENTS.md)只有约 20 行，引导读者查共享约定、按需加载知识库，再按编译器、IDE、Razor 选择局部说明。若团队用多个工具，维护一份权威规则并从其他入口链接过去，能减少重复和漂移。
- **Astral uv** 的[根文件](https://github.com/astral-sh/uv/blob/main/AGENTS.md)给出了具体测试约定。先看已有用例是否覆盖，独立场景各用自己的快照，过滤不稳定输出时要保留被测行为。对本仓库，可把“何时看 JSON，何时看像素”写进测试入口，具体更新步骤留给[视觉测试说明](../../tests/Cylearun.Visual.Tests/README.md)。
- **OpenAI Codex** 在[提交 1813127](https://github.com/openai/codex/commit/18131270fe82ef947830840eb5d6923d4b82609f) 中删除了根目录的 `AGENTS.md`。[终端输入区的局部文件](https://github.com/openai/codex/blob/91475bb8c5fd85e22f067ccdb87a7eb2efc74432/codex-rs/tui/src/bottom_pane/AGENTS.md)仍要求修改粘贴或输入状态机时同步模块文档，特别核对回车、换行和禁用批量粘贴时的行为。[官方加载说明](https://learn.chatgpt.com/docs/agent-configuration/agents-md)写明，本地 Codex 启动时从项目根目录读到当前工作目录，更靠近工作目录的规则优先。
- **Microsoft Playwright** 的[根文件](https://github.com/microsoft/playwright/blob/fc76d166768430e7303e7580ba1dfdf9b0fb06a0/AGENTS.md#L35-L99)直接解决开发中的选择题。只需要页面和服务器的测试放进 `tests/page/`，涉及浏览器上下文的放进 `tests/library/`。新增改变状态的操作要另写用例，只追加断言时可以扩展原用例。提交 PR 前要先构建再跑完整检查。
- **Matt Pocock 的 skills** 在[根文件](https://github.com/mattpocock/skills/blob/688f28b1fffc493a91d0d92f4a41ec1a8a853194/AGENTS.md)规定目录分类、插件清单和文档同步，并要求派出子代理的技能明确指定全新上下文。具体分工留给各个技能，例如 [research](https://github.com/mattpocock/skills/blob/688f28b1fffc493a91d0d92f4a41ec1a8a853194/skills/engineering/research/SKILL.md) 要后台代理查一手资料，交回逐项注明来源的 Markdown。

### 自动生成的内容值得保留多少

Gloaguen 等人的[《Evaluating AGENTS.md》实验](https://arxiv.org/html/2602.11988v3)比较了 SWE-bench 和 CTXbench 上的任务。在这些实验中，加入仓库上下文文件没有普遍提高成功率，平均推理成本增加超过 20%。研究未专门评估 Matt 的模板、WPF 项目或独立审查者。我的建议是保留能改变具体决策的规则，例如“不能开启主窗口透明渲染”，删减代理从项目目录就能轻易读出的信息。

## pstack 还配审查者吗

这里以 Cursor 仓库里 poteto 的 [pstack](https://github.com/cursor/plugins/tree/main/pstack) 为准。它把职责放在不同环节。

| 场景 | 谁负责 | 可以核实的行为 |
| --- | --- | --- |
| [常规功能](https://github.com/cursor/plugins/blob/main/pstack/skills/poteto-mode/playbooks/feature.md) | 主代理 | 负责设计、审查和验证，委派具体实现。 |
| [独立找错](https://github.com/cursor/plugins/blob/main/pstack/skills/interrogate/SKILL.md) | 多个通用子代理 | 每份报告都要有能运行的复现。主代理复跑后去重，允许零发现。 |
| [审查注释](https://github.com/cursor/plugins/blob/main/pstack/agents/comment-sicko.md) | 有名字的专用代理 | 只检查注释及其暴露的表达问题，给出具体位置和理由。 |

它还有[按职责配置模型和推理预算的技能](https://github.com/cursor/plugins/blob/main/pstack/skills/setup-pstack/SKILL.md)。因此，搜索名叫 `reviewer` 的文件只能回答是否预定义了这个名字。判断项目怎样做审查，还要找谁发起、谁提供证据、谁复核。以上是当前流程，不能据此推断历史版本是否取消过某个角色。

另一个项目 [gstack 的审查政策](https://github.com/garrytan/gstack/blob/main/docs/review-policy.md)还区分了“应当记录”和“必须阻止发布”。对本项目，若能复现单机启动误用上一局地图的问题，就值得在发布前拦截。样式偏差能单独追踪，优先级取决于当次版本验收目标。

## Codex 和 Matt 的审查怎么启动

按 [Codex 子代理文档](https://learn.chatgpt.com/docs/agent-configuration/subagents)，本地客户端可以按用户、项目指令或技能的明确要求委派任务。一次性的分工可以直接写在请求里。反复使用的审查职责可以存入 `.codex/agents/reviewer.toml`，写清适用场景、检查范围和禁止修改文件等要求。没有单独指定模型和推理强度时，子代理默认沿用主代理的设置。并行适合独立的查证任务，同时编辑同一片代码会增加协调成本。

[Codex CLI 的 `/review`](https://learn.chatgpt.com/docs/codex/cli) 可以检查未提交改动、单个提交或相对于基准分支的差异，保持工作树不变。[审查提示词](https://github.com/openai/codex/blob/91475bb8c5fd85e22f067ccdb87a7eb2efc74432/codex-rs/prompts/templates/review/rubric.md)要求指出本次变更新引入、影响明确且可修复的问题，说明触发条件，允许没有发现。

[GitHub 上的 Codex 审查](https://learn.chatgpt.com/docs/third-party/github)需要连接仓库，通过 PR 评论 `@codex review` 或自动审查设置触发。`AGENTS.md` 的 `## Code Review Rules` 可以说明要查哪些项目特有的风险。单写这一节不会开启自动审查，也不能代替测试或合并审批。

[Matt 的 code-review 技能](https://github.com/mattpocock/skills/blob/688f28b1fffc493a91d0d92f4a41ec1a8a853194/skills/engineering/code-review/SKILL.md)先确定比较基准和需求来源，再让两个子代理在各自的新上下文中并行检查。一个对照仓库规范，区分明确违规和主观建议。另一个逐条引用需求，查遗漏、越界和误实现。确认没有规格时跳过后者。两份报告分别呈现，方便看出实现是否符合规范却偏离需求。

## 在 Cylearun-Client 中的应用

[根文件的委派和审查规则](../../AGENTS.md#delegation-and-review)按任务决定分工。子代理优先使用独立上下文，主代理说明职责、可修改的文件和所需证据，并复核结果。游戏启动文件、房间协议兼容性和发布打包等高风险改动需要独立审查。

以玩家槽字体为例，独立查 PSD 图层和检查 WPF 实际绘出的字形可以并行。一个人改样式并核对截图即可。原来的 PNG 记录了错误的字体，布局 JSON 也完全可以通过。要验证设计还原度，必须把 PSD 当成独立依据。快照只证明这次输出是否和上次一致。详见 [ADR 0006](../adr/0006-component-layout-snapshots.md)。

例如改动诊断入口后，可请 reviewer 沿项目引用和资源打包路径核对 [ADR 0007](../adr/0007-shared-diagnostics-workbench-and-fixed-player-controls.md)。即使玩家看不到入口，Release 包仍可能带上诊断程序集。要求报告具体文件、行号、触发条件和可验证的影响，并明确区分已检查的代码与尚未验证的发布产物。主代理再检查实际发布目录。如果检查可以稳定地写成自动化测试，就把它放进持续集成流程，让审查者集中判断新改动是否绕过了已有检查。
