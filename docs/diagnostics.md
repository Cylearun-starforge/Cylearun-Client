# 导出《虚幻》启动器故障日志

## 给玩家

1. 启动器异常退出后，重新打开启动器。若首页出现提醒，点击「导出故障日志」。选「稍后再说」可以关闭提醒。平时也可以从「游戏设置」右上角导出。
2. 在「故障日志」中核对最近异常的类型和本机时间。下方预览显示将要保存的全部记录。点「保存为文本」，在本机选择一个可写的文件夹，用新文件名保存 `.txt`。已有文件不会被覆盖。打开窗口后新增的记录需关闭再打开才能看到。
3. **发送前请核对全文。** 日志可能包含你和队友的昵称、房间频道、中继名称、路径片段和异常消息。若有不愿分享的内容，请在另存的副本里删去，或只描述现象。愿意提供时，请按[联测指南](playtest.md)通过约定的联系方式手动发给程序员，附上出错的本地时间、操作和现象。无需发送密码、聊天记录、配置文件或整个游戏目录。

日志只保存在本机。启动器不会自动上传，也没有内置反馈渠道。

### 如果启动器打不开

用发生故障时的 Windows 账户，打开与启动器同目录的独立故障日志工具 `Client\Cylearun.Support.exe`，按上面的第 2、3 步操作。若拿到的是压缩包，请先完整解压。工具只读取本机日志，不启动游戏或启动器，也不会清除下次启动时的崩溃提醒。

如果也打不开工具，按 `Win + R`，输入 `%LOCALAPPDATA%\CylearunLauncher\Logs` 并回车。用记事本打开 `current.log`。如果需要较早的记录，可以查看 `previous.log`。直接打开文件时不会经过导出筛选，请只复制检查过的相关记录。

如果没有日志，仍可以说明出错时间、操作步骤和现象。断电、强制结束进程、部分原生崩溃或目录不可写都可能导致记录缺失。遇到此类情况，首页可能没有提醒。

## 记录内容与保留范围

每行以 UTC 时间（末尾为 `Z`）、客户端版本和事件开头。新版记录还标明格式 `v=2` 和渠道 `channel`。同一次启动尝试的记录通过本机 `session` 串联。两台电脑分别分配编号，核对联机故障时请对照时间、房间和地图。

| 阶段 | 可能出现的内容 |
| --- | --- |
| 请求启动 | 本体类型 `engine`、版本 `engineVersion`、对局类型 `match`、地图名或公开代号 `map`、`mapId`、模式 `mode`、参战昵称 `players` |
| 联机 | 房间频道 `room`、中继名称 `tunnel`、协议 `protocol`（V2 或 V3）和延迟 `pingMs` |
| 启动成功 | 地图 SHA-1 `mapSha1` 与规则摘要 `ruleHash` 的前 8 位十六进制字符 |
| 退局与回房 | 退出帧 `exitFrame`、耗时 `durationMs`、引擎完成标志 `SawCompletion`、关闭期静默标记 `silentC0000005`、对局结果 `result`、回房状态 `return` |
| 故障 | 客户端异常类别 `error`、错误码 `hresult`、代码位置 `location` 和脱敏后的消息 `message`。游戏崩溃时，`crash` 可包含指令地址、模块名和偏移量 |

写入时和生成导出预览时都会检查文本字段，移除能识别的房间密码（含 IRC 入房和设密命令中的口令）等凭据，将已知游戏目录前缀替换为 `<GAME>`，将 Windows 用户目录等个人路径前缀替换为 `<USER>`。其他路径、文件名或消息中的个人信息仍可能保留，过长的文本会截断。报告不附带完整调用栈、原始房间报文、聊天记录、引擎日志、转储、地图或存档。

`current.log` 和 `previous.log` 各限 16 KiB。若当前文件含旧版记录、格式错误的行，或追加记录会超限，下次写入时会自动把 `current.log` 移为 `previous.log`，替换旧归档并新建当前文件。超限归档只保留末尾放得下的完整行。预览依次读取归档和当前文件，保留格式正确的旧版和新版记录，跳过无效行。**另存的内容与这次预览一致**，合计最多 32 KiB。

`crash.pending` 是一次性提醒用的空文件。退出启动器和更新程序后可以删除这些文件。另存的文本由玩家自行保管。

## 给程序员

| 事件 | 含义 |
| --- | --- |
| `LauncherStarted`、`LauncherExited`、`LauncherCrashed` | 启动器启动、退出、捕获到未处理异常 |
| `GameLaunchRequested`、`GameStarted`、`GameLaunchFailed` | 收到启动请求、已启动进程、启动未成功 |
| `GameExited`、`GameCrashed`、`GameOutcomeUnknown` | 正常退局、游戏崩溃、无法确认结果。确认主循环正常结束且仅有关闭期访问冲突时记 `GameExited` 和 `silentC0000005=1`，旧记录中可见 `GameCrashedDuringShutdown` |
| `RoomReturn` | `restored` 已恢复原房间，`left` 已离开，`failed` 回房失败 |
| `HistorySaveFailed` | 保存作战记录失败 |
| `UpdateCheckFailed`、`UpdateDownloadFailed`、`UpdateCancelled` | 检查失败、下载失败、取消或超时 |
| `GameInstallStarted`、`LauncherInstallStarted` | 开始安装游戏本体或启动器 |
| `UpdateInterrupted`、`UpdateResumed` | 检测到安装中断、开始从本机缓存恢复 |
| `UpdateInstalled`、`UpdateInstallFailed`、`UpdateRestartFailed` | 安装完成、安装失败、安装完成但重新启动失败 |

异常后的可选字段如 `Core!0600002A+00000010`，表示第一个可识别的客户端栈帧。用同一次构建的 `Cylearun.Core.dll`、`Cylearun.Launcher.dll`、`Cylearun.Updater.dll` 或 `Cylearun.Support.dll` 查找对应的方法元数据标记和 IL 偏移量。`FFFFFFFF` 表示运行时未提供偏移量。版本号相同的不同构建也可能使用不同的标记。

日志目录或文件带有链接、文件被独占、权限不足或跨进程锁等待超时时，本次写入或读取可能跳过。请退出相关程序后核对目录、权限和文件占用。离线验收可为测试进程设置 `CYLEARUN_DISABLE_LOCAL_LOG=1`，避免读写玩家日志或提醒。

同一次启动器崩溃可能同时经过 WPF 和应用域的异常回调。只记录一次，保留运行时的终止行为。游戏进程异常不会触发启动器崩溃提醒。启用「启动游戏后自动关闭启动器（联机除外）」时，启动器退出后无法继续观察单机对局。判断对局是否可玩仍需遵循 [ADR 0004](adr/0004-cylearun-skirmish-engine-boundary.md)。

玩家版不加载 [ADR 0007](adr/0007-shared-diagnostics-workbench-and-fixed-player-controls.md) 中的调试模块。运行 `--verify-screenshots` 时跳过日志和提醒，不消耗玩家的崩溃标记。
