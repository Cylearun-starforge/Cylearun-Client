# 导出《虚幻》启动器故障日志

## 给玩家

1. 启动器异常退出后，重新打开启动器。若首页出现提醒，点击「导出故障日志」。选「稍后再说」可以关闭提醒。平时也可以从「游戏设置」右上角导出。
2. 在「故障日志」中核对最近异常的类型和本机时间。下方预览显示将要保存的全部记录。点「保存为文本」，在本机选择一个可写的文件夹，用新文件名保存 `.txt`。已有文件不会被覆盖。打开窗口后新增的记录需关闭再打开才能看到。
3. 愿意提供日志时，请通过现有联系方式手动发给编写启动器的程序员，附上出错的本地时间、当时的操作和看到的现象。无需发送密码、聊天记录、配置文件或整个游戏目录。

日志只保存在本机。启动器不会自动上传，也没有内置反馈渠道。

### 如果启动器打不开

用发生故障时的 Windows 账户，打开独立的故障日志工具 `Cylearun.Support.exe`，按上面的第 2、3 步操作。若拿到的是压缩包，请先完整解压。工具只读取本机日志，不启动游戏或启动器，也不会清除下次启动时的崩溃提醒。

如果也打不开工具，按 `Win + R`，输入 `%LOCALAPPDATA%\CylearunLauncher\Logs` 并回车。用记事本打开 `current.log`。如果需要较早的记录，可以查看 `previous.log`。直接打开文件时不会经过导出筛选，请只复制检查过的相关记录。

如果没有日志，仍可以说明出错时间、操作步骤和现象。断电、强制结束进程、部分原生崩溃或目录不可写都可能导致记录缺失。遇到此类情况，首页可能没有提醒。

## 记录内容与保留范围

每行包含 UTC 时间（末尾为 `Z`）、写入记录的启动器或更新程序版本和事件。发生异常时，可能附上预先列出的异常类别、十六进制错误码以及客户端代码位置编号。未列出的异常统一写为 `Exception`。

日志不收集昵称、聊天、密码、房间数据、文件路径、命令行、异常消息或完整调用栈。导出只读取上述两份日志，逐行检查格式和字段，跳过不符合要求的内容。不会收集游戏自己的日志、转储、地图或存档。

每份日志最多 16 KiB。当前文件写满后会替换上一份，预览与导出总计不超过 32 KiB。`crash.pending` 是一次性提醒用的空文件。退出启动器和更新程序后可以删除这些文件。另存的文本由玩家自行保管。

## 给程序员

| 事件 | 含义 |
| --- | --- |
| `LauncherStarted`、`LauncherExited`、`LauncherCrashed` | 启动器启动、退出、捕获到未处理异常 |
| `GameLaunchRequested`、`GameStarted`、`GameLaunchFailed` | 收到启动请求、已启动进程、启动未成功 |
| `GameExited`、`GameCrashed`、`GameCrashedDuringShutdown`、`GameOutcomeUnknown` | 遭遇战退出、游戏崩溃、对局结束后关闭游戏时发生异常、无法确认结果 |
| `HistorySaveFailed` | 保存作战记录失败 |
| `UpdateCheckFailed`、`UpdateDownloadFailed`、`UpdateCancelled` | 检查失败、下载失败、取消或超时 |
| `GameInstallStarted`、`LauncherInstallStarted` | 开始安装游戏本体或启动器 |
| `UpdateInterrupted`、`UpdateResumed` | 检测到安装中断、开始从本机缓存恢复 |
| `UpdateInstalled`、`UpdateInstallFailed`、`UpdateRestartFailed` | 安装完成、安装失败、安装完成但重新启动失败 |

异常后的可选字段如 `Core!0600002A+00000010`，表示第一个可识别的客户端栈帧。用同一次构建的 `Cylearun.Core.dll`、`Cylearun.Launcher.dll` 或 `Cylearun.Updater.dll` 查找对应的方法元数据标记和 IL 偏移量。`FFFFFFFF` 表示运行时未提供偏移量。版本号相同的不同构建也可能使用不同的标记。

日志目录或文件带有链接、文件过大或有非标准行时，写入或轮换可能暂停。请先保留原文件，在退出启动器和更新程序后核对目录，将有问题的文件移走。离线验收可为测试进程设置 `CYLEARUN_DISABLE_LOCAL_LOG=1`，避免读写玩家日志或提醒。

同一次启动器崩溃可能同时经过 WPF 和应用域的异常回调。只记录一次，保留运行时的终止行为。游戏进程异常不会触发启动器崩溃提醒。启用「启动游戏后自动关闭启动器」时，启动器退出后无法继续观察对局。判断对局是否可玩仍需遵循 [ADR 0004](adr/0004-cylearun-skirmish-engine-boundary.md)。

玩家版不加载 [ADR 0002](adr/0002-compile-time-diagnostics-isolation.md) 中的调试模块。运行 `--verify-screenshots` 时跳过日志和提醒，不消耗玩家的崩溃标记。
