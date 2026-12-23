# 玩家槽视觉测试

在 Windows 上运行 `dotnet test tests/Cylearun.Visual.Tests -c Release`。解决方案级的 `dotnet test` 也会执行这些检查。需要 .NET 6 Windows Desktop 运行时和项目使用的 .NET SDK。无需安装 Photoshop 或游戏。

独立的 WPF 工具加载启动器的主题、字体、图片和真实的 `PlayerSlotRow`，以中文和 100% 字号离线排版。它不打开主窗口，不读写个人设置。玩家名称取自设计稿，电脑沿用传统遭遇战的难度选项。

普通测试用 Verify.MSTest 比较 `Snapshots/*.verified.json`。仅按可见部件的 `AutomationProperties.AutomationId` 记录变换后的位置和尺寸。换颜色、字体或贴图且布局不变时，JSON 保持不变。资源测试单独检查可见图片可解码，且主题声明的三种随包字体能从包内加载。

调用方可以写 `<controls:PlayerSlotRow Width="540"/>`。行高按比例自动计算，同时指定宽高时按比例居中。测试覆盖 400、540、1024 三档宽度和 400 × 200 的父容器，将各部件坐标换算回设计尺寸后对照同一份布局。遭遇战的行距和添加按钮随整列一起缩放。设计依据见 [ADR 0006](../../docs/adr/0006-component-layout-snapshots.md)。

## 对照设计稿

《自定义游戏.psd》画布为 2070×1230。以“玩家信息”组头像框左上角 (136, 142) 为组件原点，尺寸包含发光留白。

| 图层 | 左上角相对坐标 | 宽 × 高 |
| --- | --- | --- |
| 头像框 | 0, 0 | 123 × 121 |
| 名片 | 101, 6 | 295 × 110 |
| 阵营 | 388, 6 | 295 × 110 |
| 队伍信息 | 307, 8 | 34 × 55 |
| 段位框 | 347, 18 | 89 × 88 |

头像框比名片和阵营框上方多 6 个单位、下方多 5 个单位。独立坐标断言保护这个高度差，即使误更新快照也能发现回退。电脑的战斗风格和难度选择框占用相同区域。

核对电脑槽 PNG 时，参考「玩家信息 拷贝 / 选项栏 / 随机战斗风格」文字层。它和「冷酷的电脑」都指定汉仪综艺体简（`HYk1gj`）。选框文字经图层变换后为 123.8866 × 0.168788 ≈ 20.91，WPF 取 21，填色为 `#9B9A9A`。传统模式在此显示「难度 · 冷酷」。普通 JSON 快照不记录这些美术属性。

## 查看和更新快照

1. 布局变化时，查看同目录里的 `*.received.json`。对照 PSD 和 Git 差异，确认设计确实发生变更后，手动替换相应的 `*.verified.json`。测试不会自动接受变更。
2. 美术专项运行 `dotnet test tests/Cylearun.Visual.Tests -c Release --environment CYLEARUN_VERIFY_PNG=1`。它额外以 96 DPI 软件渲染，并对照 `Snapshots/*.approved.png` 和 `bin/Release/net6.0/Actual/*.png`。尺寸变化直接失败。比较预乘透明度后的颜色和透明度，任一通道偏差超过 12 计为变化，变化像素超过 0.1% 时失败。洋红色标记差异。普通测试不会刷新实际 PNG。
3. 使用启动器的 `--verify-screenshots` 另查 16∶9、超宽屏与共用组件的突袭房间。只替换已核对的文件。以下在仓库根目录运行，按变更类型选择对应命令。

```powershell
$visual = 'tests/Cylearun.Visual.Tests'
# 仅在确认新的空位布局后执行
Copy-Item -LiteralPath "$visual/Snapshots/PlayerSlotRow.Empty.received.json" -Destination "$visual/Snapshots/PlayerSlotRow.Empty.verified.json"
# 仅在审阅美术专项产物后执行
Copy-Item -LiteralPath "$visual/bin/Release/net6.0/Actual/PlayerSlotRow.Empty.png" -Destination "$visual/Snapshots/PlayerSlotRow.Empty.approved.png"
dotnet test $visual -c Release --environment CYLEARUN_VERIFY_PNG=1
```

新增组件时，在 `tools/Cylearun.Render` 传入固定数据。不要用机器上的用户名、时间、网络响应或本地游戏目录生成基准。
