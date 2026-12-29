# 《虚幻》自建 CnCNet 联机与账号接入

2026-12-29 UTC · 调研基线 `55e1ab4d`、[YR 9.5.4](https://github.com/CnCNet/cncnet-yr-client-package/releases/tag/yr-9.5.4) 所用的 XNA 3.0.1-rc.2、Rowtag 4.2.0 / 4.2.1 和 CnCNet Ladder API。本次在 `main` 接入联机、中继和 IRC 登录。

**可以自建。建议保留现有 R2 房间，用独立 HTTPS 服务管理账号、称号和战绩。** R2 是本项目的房间协议，建房、准备和开局消息都由启动器生成。[CnCNet 中继](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/README.md#L1-L27)负责转发战斗数据，账号与胜负判定需要单独实现。需要自主选路时可部署自己的节点，需要独立运营、强制账号认证或封闭测试时再切换大厅。

**启动器已经可以接入自建大厅。** 只需要自管中继时，也可以保留公共 IRC。称号授予、跨端身份、比赛结算和云端统计仍为后续方案。八人房压缩快照会省略称号，单靠房间广播无法保证资料完整。

| 目标 | 最小方案 | 可以做到什么 |
| --- | --- | --- |
| 保留现有公共大厅，增加个人资料 | 沿用现有 IRC 和中继，增加自有账号 API 与数据库 | 登录、个人主页、佩戴称号、个人云记录。未验证房间身份时，其他人看不到认证称号，战报只作个人记录 |
| 自主选路或改善某地区延迟 | 增加自管 V3 节点与所有参战端都能读到的中继目录 | 保留公共大厅。节点是否改善延迟要用两端实测，客机目录缺少对应节点时无法通过准备检查 |
| 独立运营《虚幻》 | 私有 IRC、独立目录、V3 中继和同一套账号 API | 可自行管理频道、身份、称号和战绩。公共网络与私有网络的房间互不可见 |
| 赛季、排位与赛事 | 预登记比赛、匹配、战报复核、申诉和赛季规则 | 可评估移植官方天梯后端。单靠中继流量或本机胜负不能确认排名 |

## 启动器如何接入自建大厅

**没有配置文件时保持原公共网络。** 测试组在每台机器的 `settings.toml` 旁新建 UTF-8 的 `cncnet.toml`，然后重启启动器。该文件仅控制联机大厅与中继，新闻、更新、游戏目录和本机历史沿用各自的设置。

[读取顺序](../src/Cylearun.Core/Services/SettingsService.cs)如下。启动器通常使用同级 `userdata\`。安装目录不可写时先查 `%LOCALAPPDATA%\CylearunLauncher\cncnet.toml`，该文件缺失时仍会查安装目录的 `userdata\cncnet.toml`。选中的文件为空、不可读、键名错误或地址不合法时，联机大厅会提示错误并停止连接。恢复默认网络时，移走生效的配置文件，并确认没有随包配置继续生效。

### 单节点内测

把下方示例域名和内网地址替换成你们的地址。各客户端使用相同的 IRC 和中继，账号分别填写。只有一台 V3 中继时无需部署目录服务。

```toml
irc = "ircs://irc.example.org:6697"
account = "Alice"
tunnel = "10.20.0.5:50001"
```

- `irc` 必须写协议、DNS 主机名或 IPv4、端口。`ircs://` 使用 TLS，按 Windows 的信任库验证证书和主机名。只有访客可以显式使用明文 `irc://`，明文连接不适合发送敏感信息。
- `account` 可省略。访客进入大厅自动连接。填写时需先在自建 IRC 上开通账号并启用 [SASL PLAIN](https://ircv3.net/specs/extensions/sasl-3.1)。启动器仅允许在指定的独立 TLS 主机上使用账号。不要填写 `password`，也不要把凭据放进 URL。
- 进入「联机大厅」，核对登录框里的主机、端口和账号后输入密码。密码只用于本次连接。等待登录时可点「暂不登录」取消。取消、账号掉线或被注销后，点「刷新/重连」重新输入密码。访客沿用自动重连。房间密码、游戏昵称和 IRC 账号分别设置。
- `tunnel` 指向普通 V3 节点，直接用 UDP 测速。优先填内网或公网 IPv4，避免八人房因重复发送长域名而超出 IRC 单行限制。Rowtag 默认拒收源地址为 `127.0.0.1` 的包，单机搭建时请留意该限制。

### 多节点目录

把 `tunnel` 换成 `master_list`。两个字段必须且只能有一个。目录为 [CnCNet 分号分隔文本](#最小私服试点)，可列 V2、V3。使用不带登录信息、查询参数和片段的 HTTPS 直达地址。

```toml
irc = "ircs://irc.example.org:6697"
master_list = "https://network.example.org/master-list"
```

如使用公共大厅和自管中继，可把 `irc` 写成 `"irc://irc.cncnet.org:6667"`，省略 `account`。这会固定使用所填主机和端口。双方目录均需包含所选节点。私服配置不自动尝试默认公共服务器。中继目录缓存以 IRC 主机、端口、TLS 模式和目录 URL 区分，下载失败时只读同一网络的缓存。固定节点不读写目录缓存。

### 首次验收

1. 双方升级到同一版启动器和同一版本体，检查界面上的大厅标识、悬停显示的服务器、昵称以及中继地址和延迟。若看不到房间，先核对 IRC 网络和 CY / LC 版本。
2. 房主创建房间，客机加入并准备，确认锁房、开局、返回房间、换图、重新准备、再开一局。记录两边实际收到的游戏状态。V2 的 ICMP 回退成功、V3 测速成功和 IRC 开局成功，都不能单独证明游戏能双向收包。
3. 在内测网络分别检查错误密码、没有受信任证书、缺少节点和目录断网。不要在日志、截图或反馈中包含密码、认证载荷、证书私钥或数据库。

## 本次实现和验证

[启动器](../src/Cylearun.Launcher/ViewModels/MainViewModel.Network.cs)保留原来的公共入口、新增可选的网络配置和密码框。房主和客机继续使用原有房间消息，未添加称号、战绩或排位服务。

- **IRC 登录。** [IRC 客户端](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)和 [SASL 交互](../src/Cylearun.Core/Net/CnCNet/IrcSaslLogin.cs)处理能力协商、PLAIN 分块、昵称冲突和服务端确认。登录成功后显示本机账号，支持带 IRCv3 标签的消息、扩展 JOIN 与 NICK。改名保留席位并撤销旧准备。认证消息和房间密钥不写入原始 IRC 诊断事件。
- **V3 中继。** [房间协调器](../src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs)给持续在房的玩家分配非零、互异的 32 位路由编号。换图再战保留编号和[外部 UDP 连接](../src/Cylearun.Core/Net/CnCNet/V3TunnelConnection.cs)，每局创建独立的[本机游戏桥](../src/Cylearun.Core/Net/CnCNet/V3LocalTunnelBridge.cs)。注册和保活报文为小端 8 字节 `(本机编号, 0)`。桥在等待游戏首次发包期间最多暂存 64 包、合计 64 KiB，有效期 15 秒。局间丢弃入包，游戏进行中退出 IRC 不会抢先关闭已交给引擎的桥。
- **V2 中继。** [分配和测速](../src/Cylearun.Core/Net/CnCNet/CnCNetTunnelService.cs)使用 50 字节探测并检查 12 字节回显。V2 分配、`STARTV2` 和 `spawn.ini` 对有符号编号保留 16 位原值，例如 `-9237` 对应 `56299`。拒绝 0、越界和归一化后重复的编号。

### 2026-12-29 本机结果

以下测试使用本次 Release 构建的 `Cylearun.Core.dll`。Ergo 只监听回环，TLS 测试证书仅由本次测试客户端信任。Rowtag 使用 .NET 9 实验宿主加载上游转发代码，限制回环监听并关闭对外登记、外部名单与 P2P。正式项目仍为 .NET 6 和 C# 10。

| 组合 | 做法 | 实测结果 |
| --- | --- | --- |
| Ergo 2.19.2 + Rowtag 4.2.1，CY 和 LC | 每个版本一名 TLS 账号玩家和一名 TLS 访客。默认限速，房间目录、建房、加入、准备、锁房、开局、回房、换图再战、踢人和关房。通过本机 UDP 转发器以 `127.0.0.2` 连接上游中继，保留原始报文 | 两种版本各两局，双方启动编号对应。每局 A 先发，B 晚 70 毫秒，两端各收 3/3 包。每个版本共转发 12 包 |
| Rowtag 4.2.0 和 4.2.1，V3 | 8 个客户端共用 `127.0.0.2`，每局重建本机桥，保留外部端口与编号。每人向下一席发送 3 包 | 两版各两局，每局均为 24/24 包，逐个核对来源、顺序和内容，活跃映射均为 8 |
| 同两版，V2 | 正式客户端请求 8 个席位，模拟引擎以大端 16 位编号发送 | 两版各有 2 个高位为 1 的编号，均收齐 8/8 包 |
| WPF 离线渲染及本机 TCP/UDP | 配置缺失、配置错误、私有网络、公共大厅配自管中继，TLS 握手期间取消，延迟中继回包，改名 | 大厅标识、登录时机、选中中继和昵称刷新通过。取消后服务端确认断开，重试时密码框为空。真实 Ergo 的账号验证在 Core 层完成 |

**仍需双机验收。** 这些是合成游戏包和回环实验，没有启动真实引擎或部署公网服务。账号登录依赖目标 Windows 的证书信任和 TLS 支持。旧客户端每局换端口，混用时仍可能无法立即再战。更换公网出口、退房重进或实际切换节点时，旧映射超时和单 IP 容量仍有效。V3 包头没有局号，能排除错误节点、路由、席位和局间旧包，无法识别新局开始后才到达且编号和席位完全相同的上局包。

[私服配置测试](../tests/Cylearun.Core.Tests/CnCNetNetworkProfileTests.cs) · [登录测试](../tests/Cylearun.Core.Tests/IrcLoginTests.cs) · [房间和换图测试](../tests/Cylearun.Core.Tests/RoomMapLobbyTests.Tunnels.cs) · [V2 测试](../tests/Cylearun.Core.Tests/V2TunnelTests.cs) · [V3 测试](../tests/Cylearun.Core.Tests/V3TunnelTests.cs) · [WPF 测试](../tests/Cylearun.Visual.Tests/MultiplayerRoomTests.cs)

## 自建时需要接哪些服务

[官方 YR 配置](https://github.com/CnCNet/cncnet-yr-client-package/blob/62c2efdb6e72e2c8932f6cb049094691bfeeea9c/package/Resources/NetworkDefinitions.ini#L1-L18)分别指定 IRC 聊天网络、中继目录、在线人数和地图库的地址。上游 XNA 在[客户端构造房间广播](https://github.com/CnCNet/xna-cncnet-client/blob/4516f5918a7410c27fae7f55eb3a2a9fa471769b/DXMainClient/DXGUI/Multiplayer/GameLobby/CnCNetGameLobby.cs#L3283-L3345)和[开局命令](https://github.com/CnCNet/xna-cncnet-client/blob/4516f5918a7410c27fae7f55eb3a2a9fa471769b/DXMainClient/DXGUI/Multiplayer/GameLobby/CnCNetGameLobby.cs#L1340-L1362)。因此扩展《虚幻》房间时，通常只需升级双方启动器。中继无需理解称号、阵营或胜负。

```text
两端 WPF 启动器 ── IRC ────── 聊天、房间目录、房间快照、准备和开局
                ├─ HTTPS ─── 中继目录，双方选择同一端点
                └─ HTTPS ─── 自有账号、称号、对局登记与战报 ── 数据库
游戏 A ── 本机 V3 桥 ── UDP 中继 ── 本机 V3 桥 ── 游戏 B
```

**选型依据。** [CnCNet/cncnet-server](https://github.com/CnCNet/cncnet-server) 提供隧道服务。此次选择 [Rowtag/cncnet-server v4.2.1](https://github.com/Rowtag/cncnet-server/releases/tag/v4.2.1) 作为试点候选，同时核对了 [CnCNet 容器构建文件](https://github.com/CnCNet/cncnet-docker-dotnetcore-tunnel/blob/da4d63e98a3ed21bc6ce8fca1913d162dc17619a/Dockerfile#L8-L36)默认使用的 Rowtag v4.2.0。大厅用 [Ergo](https://github.com/ergochat/ergo/releases/tag/v2.19.2) 验证。两项业务都可使用独立接口，沿用现有 UDP 格式。

### 客户端接入点

- **地址与缓存一起切换。** [默认地址](../src/Cylearun.Core/Net/CnCNet/CnCNetProtocol.cs)为 GameSurge、`irc.cncnet.org` 和 `https://cncnet.org/master-list`。[网络配置](../src/Cylearun.Core/Net/CnCNet/CnCNetNetworkProfile.cs)由启动器读取并传给 [IRC 客户端](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)和[中继服务](../src/Cylearun.Core/Net/CnCNet/CnCNetTunnelService.cs)。修改上游 XNA 的 INI 对本启动器不生效。
- **保持现有房间兼容。** 使用 `#cylearun` 聊天、`#cylearun-games` 广播、`#cy-game…` 同步房间。当前 R2 用修订 `C`，`GAME` 严格 15 项。CY 的 `8.37-R2` 与 LC 的 `LC-0.9.01.06-R2` 分房，玩家端不进原版 YR 房间。[协议解析](../src/Cylearun.Core/Net/CnCNet/CnCNetProtocol.cs) · [字段检查](../src/Cylearun.Core/Net/CnCNet/CnCNetProtocol.cs) · [入房限制](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs) · [ADR 0003](adr/0003-cncnet-irc-flood-control-and-channel-topology.md)
- **称号和战绩单独查询。** 不给 `GAME` 追加第 16 项，不扩大 `CYMP` / `LCMP`。若要同步会影响战局的新规则，先让双方协商版本。旧端无法表达新规则时，在准备前提示升级。用八人房、长昵称和中文图名测试，按加上服务器前缀后的实际字节数验收。保留[单行限制](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)、[发送限速](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)及[地图、规则、中继预检](../src/Cylearun.Core/Services/RoomReadinessProbe.cs#L5-L26)。
- **混用公共与自管节点需安排测速。** 客户端默认只测[排序靠前的 24 个节点](../src/Cylearun.Core/Net/CnCNet/CnCNetTunnelService.cs)，[自动选择](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs)偏向已测通的 V3。合并目录时应保证自管节点也能测到。预检只核对中继端点，不能证明 UDP 可达或容量充足。

### 最小私服试点

1. 在同一测试网络中运行独立 IRC 和一台 V3 中继，客户端可直填固定节点，也可由已有 HTTPS 服务提供静态目录。IRC 应允许 `NOTICE` 中的 CTCP、`NAMES`、[建房模式](../src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs) `+ntkl`、[锁房](../src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs) `±i` 和房主踢人。正式联网前验证 TLS、隐藏用户地址、房间密码与日志脱敏。使用 `ircs://` 时，部署证书的主机名必须匹配客户端配置。
2. Rowtag 4.2.1 [服务端目标为 .NET 10](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/CnCNetServer.csproj#L1-L14)，可以独立部署，不要求调整 WPF 的 .NET 6 和 C# 10。按[配置优先级与开关](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Configuration/AppConfiguration.cs#L20-L118)，只做 V3 的进程可设置 `CNCNET_TUNNELV2__ENABLED=false` 并使用 `--port 50001 --nomaster --nop2p --nostatus`。示例针对独立进程，容器需核实最终启动命令和端口映射。中继只向试点网络开放 UDP 50001。V2 另需 TCP 和 UDP 50000。默认有[对外登记和外部名单](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/appsettings.json#L27-L54)，`--nomaster` 只关登记。要求断公网时还要核对[内置地址](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Configuration/ServiceOptions.cs#L232-L245)和[下载任务](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Security/IpSecurityManager.cs#L264-L285)，限制出站并验证。隐藏目录不等于限制中继访问。
3. 如使用 `master_list`，双方读取同一份分号分隔目录并选择同一 IPv4 端点。下例使用内网假设地址，负载数不会自动刷新。启动器会[过滤带密码和未知版本的节点](../src/Cylearun.Core/Net/CnCNet/CnCNetTunnelService.cs)，建房时[必须选择节点](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs)。未确认有可直接复用的官方目录后端。以后若按负载选路，可相应移除 `--nomaster`，用 `--master` 指定接收地址，自建服务收取[节点心跳](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L805-L852)，按过期时间更新列表。

```text
address;country;countrycode;name;password;clients;maxclients;official;latitude;longitude;version;distance
10.20.0.5:50001;China;CN;CY-Test-V3;0;0;200;0;0;0;3;0
```

**试点要记录的指标。** 按网络和节点分别记录双方 UDP 是否可达、开局及再战是否双向收包、首包延迟、峰值活跃映射和出站流量。以[中继实际转发计数](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L599-L622)核对业务负载，带宽与费用按主机或云服务商的出口计量评估。默认的 200 是中继映射上限，不能当作 200 个房间或 200 个独立在线账号。

**三种“匹配”的作用不同。** 中继的 [Matchmaking 模式](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/README.md#L250-L263)以版本 4 在目录中出现，只交换选路信息。本项目的[快速匹配](../src/Cylearun.Core/Services/QuickMatch.cs#L6-L32)筛选已有公开房间，明确排除排位。官方天梯的[匹配接口](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/routes/api.php#L152-L165)才负责排位请求。另有 [WebSocket 原型](https://github.com/CnCNet/cncnet-websocket-server/blob/3e50253ec7444dd5ed515f1b36032ec7287188be/README.md#L1-L24)，作者标记为未就绪，依赖 Node.js，不建议引入本项目。

## 称号和统计怎样落地

### 从个人资料到房间身份

现有[展示称号](../src/Cylearun.Launcher/Views/GlobalOverlays.xaml#L32-L47)可自由编辑，[联机席位](../src/Cylearun.Launcher/Controls/PlayerSlotRow.xaml#L84-L105)将这块位置留给准备状态。[关注列表](../src/Cylearun.Launcher/ViewModels/MainViewModel.Community.cs#L97-L117)按昵称判断在线，[成就和勋章](../src/Cylearun.Launcher/ViewModels/MainViewModel.Collection.cs#L24-L46)由本机记录计算。保留这些离线能力，在线授予的荣誉单独显示。

1. **先做一个可撤回的内测称号。** 账号服务以稳定的 `playerId` 记录称号定义、授予依据、到期或撤销时间和当前佩戴项。玩家只能佩戴自己有效的 `titleId`。先验证换设备、改名和撤销，称号图文使用自有素材。此阶段无需收集胜负。
2. **再向房间中的其他人展示。** [昵称可能被改写或撞名](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)，不能用昵称、V3 编号或房主声明认领账号。自管 IRC 可评估 [Ergo 外部认证](https://github.com/ergochat/ergo/blob/5ae611e5eee2207f190a3dcee0e969697d4c1531/traditional.yaml#L605-L639)，将服务端确认的账户映射到 `playerId`。避免因旧账号删除、名称重用而继承称号。公共网络若不能验证会话归属，就只显示普通昵称。
3. **独立刷新资料。** 按已验证成员批量查称号，在房间名片或悬停详情显示。以网络、房间实例和成员会话校验返回结果，[席位重建](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs)、换人或重连时丢弃过期响应。资料超时仍允许普通局准备。账号凭据不得进入聊天、房间快照、启动文件或原始协议日志。

**本机确认了服务端能标识玩家。** 独立 .NET 6 测试客户端通过 TLS 连接 Ergo，用临时本地账号完成 [SASL 登录](https://ircv3.net/specs/extensions/sasl-3.1)。观察端请求了 [extended-join](https://ircv3.net/specs/extensions/extended-join) 和 [account-tag](https://ircv3.net/specs/extensions/account-tag)，能在入房及 `NOTICE` 准备消息上认出相同账号。改名后账号保持不变，访客发送同一条 `LCREADY` 时没有账号标签。后加入者能通过 `WHOIS` 的 330 回应查询既有成员。未请求扩展的接收端仍收到无标签的原始 CTCP 正文。

**本机登录与他人身份。** [启动器解析器](../src/Cylearun.Core/Net/CnCNet/CnCNetIrcClient.cs)会跳过 IRCv3 标签后解析来源和命令，登录只确认本机账号。目前没有把其他玩家的 `account-tag` 或 `extended-join` 存为已验证身份，也没有接入单点登录、账号注册或称号数据库。

### 从本机记录到可信战绩

| 数据源 | 可以给出的信息 | 统计边界 |
| --- | --- | --- |
| IRC、房间广告、中继 | 在线连接、可见房间、转发量和可达性 | 将人数、房间数和已确认完赛数分开。上游 [Games Watcher](https://github.com/CnCNet/cncnet-games-watcher/blob/7329b7b0518c353ecd29f5387bfe6b9b32fb82fd/README.md#L1-L9)记录房间，无法判定胜负 |
| 引擎日志、`stats.dmp` | [启动器已打开统计](../src/Cylearun.Core/Ini/SpawnIniBuilder.cs#L202-L213)，[上游 YR 实现](https://github.com/CnCNet/yrpp-spawner/blob/d442aed24d688a38208b3ef3899c64cf0117f835/src/Spawner/Statistics.cpp#L31-L80)可写出统计包。本地用[退局日志](../src/Cylearun.Core/Services/SkirmishLog.cs#L24-L47)、[文件新鲜度](../src/Cylearun.Core/Services/MatchStatistics.cs#L16-L33)及 [NAM/CMP](../src/Cylearun.Core/Services/StatsDump.cs#L8-L73)识别本机结果 | `主动退出`、`完赛` 不能直接算负或平。观战、统计缺失或结果不明确也可能记为完赛。断线标志可能在本地归为失败。需分别采集 LC、CY 的双端样本，再决定能否统计经济、生产和击毁 |
| [records.toml](../src/Cylearun.Core/Services/MatchHistoryService.cs#L5-L55) | 本机最近 100 条记录，含结果、地图、阵营、模式、时长、开始时间 | 混有[仅标记已启动的记录](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs)，缺少账号、双方名册和服务端对局号。不要整表导入排行榜 |

**哪些详细统计值得采样？** 上游 YR 能写出[地图、报告者、联盟和出生点字段](https://github.com/CnCNet/yrpp-spawner/blob/d442aed24d688a38208b3ef3899c64cf0117f835/src/Spawner/Statistics.cpp#L90-L144)。官方后端还读取[单位计数和完成状态](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Services/GameService.php#L183-L263)及[不同步、时长和平均帧率](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Services/GameService.php#L335-L362)。这些是 LC、CY 的候选字段。首批仅在获得同意的测试局保存脱敏样本，核对 `MYID`、`NAMx`、`CMPx`、`DURA`、`OOSY` 和实测结果。引擎侧有[按颜色分配的出场顺序](../src/Cylearun.Core/Ini/SpawnIniBuilder.cs#L285-L330)，不能把 `NAM0` 固定视为房主。两版本要分开核验阵营、单位表和统计口径。

**建议先试非排位 1v1。** 下列接口是拟议的自有协议，不属于 CnCNet。首期可用一个独立的 ASP.NET Core 服务和关系数据库。普通局允许访客参与，仅当双方都完成身份核验并同意上报时，才进入可核对的战绩流程。

| 时机 | 接口草案 | 服务端行为 |
| --- | --- | --- |
| 查看与佩戴 | `POST /v1/profiles/lookup`、`PUT /v1/me/title` | 只返回可公开资料，校验当前账号的授予记录和有效期 |
| 双方准备后 | `POST /v1/matches`、`POST /v1/matches/{id}/confirm` | 服务端分配独立 `matchId`。双方分别确认同一份版本、模式、地图与规则摘要、队伍、观战标识、账号和席位。启动时关联最终引擎别名与房主的[随机 GameID](../src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs)。每次再战新建一场，规则或名单变化则作废上次确认 |
| 各端结束后 | `PUT /v1/matches/{id}/reports/me` | 由登录态确定上报人。每场每人一份，重复请求不重复结算，内容冲突保留证据。只上传必要的结果、原始完成标志、时长与核对字段，默认不上传完整日志和转储 |
| 查询结果 | `GET /v1/matches/{id}` | 双方报告相符且胜负互补才确认普通战绩。单边待补，矛盾待复核，超时、断线、不同步、崩溃、观战及无法判定的对局不自动计分。胜率取胜场数除以已确认的胜负场数，分母为零时不展示百分比，单列未定场次。只对已确认的结果发放战绩称号，撤销结算时能回收 |

**双方怎样拿到同一场比赛？** 房主提交本局已核验的成员，服务端仅向这些账号列出待确认对局。客机可用 `GET /v1/me/pending-matches` 取回 `matchId`，比对所在网络、房间实例、房主、准备轮次和本地名单摘要。找不到唯一匹配时只保留个人记录。这样无需把账号或战绩凭据加进 `GAME`、`STARTV3`。开局后再核对 `GameID` 和最终规则，避免把重复开局合并。

[现有结算对象](../src/Cylearun.Core/Services/MatchConclusion.cs#L3-L15)里的 `SawCompletion` 来自引擎日志，和 `stats.dmp` 的 [CMP 完成标志](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Services/GameResult.php#L5-L18)是两种信号。[主动退出](../src/Cylearun.Core/Services/SkirmishLog.cs#L42-L47)还会跳过统计读取。应在读取本局新文件时保留原始完成标志、别名和缺失原因，历史记录无法还原这些信息。

在[开局交接](../src/Cylearun.Launcher/ViewModels/MainViewModel.MultiplayerMaps.cs#L154-L207)时冻结本局的 `playerId → IRC 昵称 → 席位 → 引擎别名` 对应关系，用 [LaunchResult](../src/Cylearun.Core/Services/YrGameLauncherService.Skirmish.cs#L57-L103) 补齐实际地图和规则摘要。在[本局结算](../src/Cylearun.Launcher/ViewModels/MainViewModel.Skirmish.cs#L115-L168)时保存独立待上报项，按账号隔离重试。普通局服务不可用时保留本机记录，不阻塞释放中继或回房。**双方一致仍无法排除串通。** 正式排位应另有受控匹配、可信证据、异常审查和申诉流程。没有可信结算来源时维持非排位。

### 是否直接部署官方天梯

[官方 Ladder API](https://github.com/CnCNet/cncnet-ladder-api) 有[登录、战报和排名接口](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/routes/api.php#L25-L99)，[生产编排](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/docker-compose.yml#L1-L130)包含应用、MariaDB、Redis、匹配与结算队列、调度器及评级任务。适合将来需要整套排位时单独评估。启动器的[天梯入口](../src/Cylearun.Launcher/ViewModels/MainViewModel.cs)目前仅提示赛季筹备。只做称号和普通战绩，优先上面的轻量服务。

- **不能只改上报 URL。** [官方 YR 包](https://github.com/CnCNet/cncnet-yr-client-package/blob/62c2efdb6e72e2c8932f6cb049094691bfeeea9c/package/Resources/ClientDefinitions.ini#L51-L60)另启 `CnCNetQM.exe`。后端[区分天梯对局号和引擎 GameID](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Services/QuickMatchSpawnService.php#L27-L62)，[接受战报文件](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Controllers/ApiLadderController.php#L68-L86)后依赖[天梯玩家名与匹配名单](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Services/GameService.php#L116-L164)。其[成就逻辑](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Controllers/ApiLadderController.php#L213-L235)仅对指定天梯启用，还依赖[单位和阵营映射](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/cncnet-api/app/Http/Controllers/ApiLadderController.php#L1277-L1352)。尚未确认原版 QM 程序能否切换到自建地址。
- **自建实例与加入官方天梯分开决策。** 官方入驻需按[开通流程](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/New%20Ladder%20Onboarding.md#L1-L24)提交类型、维护人和素材。[中继](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/LICENSE#L1-L5)和[天梯后端](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/LICENSE#L1-L5)仓库均附 GPLv3，复用与分发前需核对许可范围。上游[单独限制徽章与标志的使用](https://github.com/CnCNet/cncnet-ladder-api/blob/b1e615fdb5977890fd073d3f048b91c60fbe3035/API.md#L44-L47)。

## 建议的实施顺序

1. **先验收真实引擎连续两局。** 依[联测指南](playtest.md)用两台不同网络的 Windows 机器，分别测试 LC 和 CY。双方应能看到对方展开基地、生产单位，自然分出胜负后返回原房间，换图立即再开。记录节点版本、源端口变化、两端统计是否一致。
2. **独立测试服按需试点。** 保留公共入口，测试服使用独立地址和缓存。检查内网断外网、目录失效、缺少中继、满员、错误房间密码、掉线与重连。固定 V3 验收通过后再决定是否运营多地节点。
3. **在线能力分批开放。** 按 0.7.0 的规划先完善本机战绩。0.9.0 在线服务先验证账号和非竞技称号，再做 1v1 双端确认与个人战报。覆盖改名、同名换人、称号撤回、重复上报、缺报、争议和赛季切换。遵循[路线图](../ROADMAP.md)和 [0.5.0 规格](https://github.com/Cylearun-starforge/Cylearun-Client/issues/19)，账号与天梯不作为当前公网联测的前置条件。

## 附录　改动前的联机回环实验

以下是 2026-12-28 在基线 `55e1ab4d` 和实验副本上的观测，用于解释方案选择。本次代码的验证结果见[本机结果](#2026-12-29-本机结果)。

### IRC 能承载现有 R2 房间

使用 [Ergo 2.19.2](https://github.com/ergochat/ergo/releases/tag/v2.19.2) 的 [traditional 配置](https://github.com/ergochat/ergo/blob/5ae611e5eee2207f190a3dcee0e969697d4c1531/traditional.yaml#L1-L37)，只监听回环地址，关闭主机名查询和 ident。各客户端都使用本仓库 Release 的 [CnCNetLobbyCoordinator](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs#L126-L155) 和默认发送限速。通过构造参数指定 IRC 地址，HTTP 目录和 UDP 测速使用本机测试数据。未向公共频道发消息。

| 场景 | 观测结果 |
| --- | --- |
| CY、LC 分别接入两端 | 均通过中文聊天、建房、发现、加入、准备、锁房、同步开局、模拟结束后解锁、换图再准备、再次同步、踢人和撤下房间。每个版本两轮的双方 `GameID`、地图、种子均一致 |
| LC 八个 Core 客户端，含一名观战者 | 复用[八人房样例](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/tests/Cylearun.Core.Tests/RoomMapLobbyTests.cs#L1005-L1068)。七名客机收到一致的昵称、阵营和规则，八端拿到相同开局编号。抽查的客机收到的开局 `LCMP` 和 `STARTV3` 分别为 432、396 字节，含服务器前缀和换行 |
| 八个席位都填写称号 | 房主有 8 个非空称号，抽查客机收到 **0 个**。六个较长的 IRC 昵称在引擎配置中变成了 `LCPlayer1` 至 `LCPlayer6` |

房主用 IRC `NOTICE` 携带 CTCP 消息，服务端按频道转发即可。长快照的 Base64 正文超过 400 字符时，R2 改用紧凑名册，保留席位、昵称、阵营、准备状态等，省略战队和称号。常规快照中的称号也是房主提供的文本。[快照写入](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs#L1035-L1086) · [紧凑名册](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/PackedRoster.cs#L7-L40) · [引擎别名](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Ini/SpawnIniBuilder.cs#L286-L330)

### 基线中继的三处兼容问题

下列行为在 Rowtag 4.2.0 和 4.2.1 均复现。表中启动器行为及建议均针对改动前的版本。

| 现象 | 原因与证据 | 建议 |
| --- | --- | --- |
| **V3 快速再战收不到包**。首轮双向收包，换源端口、沿用编号立即各发 3 包，双方均收到 0 包。对照组换新编号后不到 1 秒双向收到数据。原编号在第 61 秒复测也恢复 | [编号只取决于昵称](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetProtocol.cs#L39-L44)，[每局新建桥](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs#L1438-L1455)。[中继按编号绑定源地址和端口](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L507-L549)，旧映射未超过[默认 60 秒](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/appsettings.json#L1-L15)时拒绝切换 | 同房优先试验复用连接。也可由房主给每局每人分配新的非零、互异的 32 位编号，沿用 `STARTV3` 的 ID 字段。客机已有[读取及去重检查](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs#L1410-L1454)。两种方案的边界见下方实验 |
| **V3 注册和保活未生效**。两个桥启动后中继登记数为 0，两方相继发送有效数据后为 2，随后双向可达。另发标准注册包后增加到 3 | [本机桥](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/V3LocalTunnelBridge.cs#L41-L66)每 15 秒发 8 字节 `(自己, 自己)`。[上游注册](https://github.com/CnCNet/xna-cncnet-client/blob/4516f5918a7410c27fae7f55eb3a2a9fa471769b/DXMainClient/Domain/Multiplayer/CnCNet/V3TunnelCommunicator.cs#L292-L347)使用 `(自己, 0)`，中继[检查格式](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3PacketValidation.cs#L43-L78)并[丢弃同号包](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L433-L456) | 按上游格式注册和续期。验证加载时首包、超过超时的静默期及恢复。只修注册仍会遇到上一行的旧映射 |
| **V2 席位分配可能整组被拒，测速也不匹配**。以 4.2.0 为例，HTTP 200 的 `[26866,29563]` 被接受，`[29265,-9237]` 触发 `InvalidDataException`。20 字节 UDP 探测在 800 ms 内无回复，50 字节收到 12 字节响应 | [V2 分配](https://github.com/Rowtag/cncnet-server/blob/57501674ad5d87350957888ab9b8e3e6dec71436/Tunnels/TunnelV2.cs#L319-L369)返回有符号 16 位席位编号，[启动器](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetTunnelService.cs#L106-L150)仅收正数，[客机按 `ushort` 解析](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/CnCNetLobbyCoordinator.cs#L1434-L1440)。[中继测速](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV2.cs#L510-L539)要求 50 字节。客户端回退到 ICMP 可能掩盖 UDP 差异 | 首轮私服只上 V3。V2 单列正负编号、零值、重复值和 2–8 人回归，核对 `STARTV2`、引擎端口字段及 UDP 大端字节。0 不可作[接收方编号](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV2.cs#L614-L625)，不能取绝对值修正负数 |

空闲节点上，[4.2.0](https://github.com/Rowtag/cncnet-server/blob/57501674ad5d87350957888ab9b8e3e6dec71436/Tunnels/TunnelV2.cs#L349-L364) 和 [4.2.1](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV2.cs#L396-L413) 从 −32768 到 32766 不放回抽取编号。按旧版启动器的正数要求，抽取的编号全部可用的概率约为两人 25%、八人 0.39%。这是按源码推算的编号通过率，未计入网络与游戏因素。

### 串联复验与修复方案对比

把 Ergo、Rowtag 4.2.1、两个客户端和两个模拟游戏端口串在一起。目录仍由本机提供固定数据，V3 测速、房间消息和转发都走真实套接字。开局后向各自启动配置中的桥接端口发送带局次标记的数据，每端发 3 包，逐字节核对收到的内容。下表每行都使用同一房间、同一对昵称换图再开，两次开局约相隔 24–30 秒。

| 客户端临时副本 | 首局收包 A / B | 第二局收包 A / B | 两局累计转发 |
| --- | --- | --- | --- |
| LC 原有协议逻辑 | 3 / 2 | 0 / 0 | 5 |
| LC 仅修正注册包 | 3 / 2 | 0 / 0 | 6 |
| LC 修正注册并按局分配新编号 | 3 / 2 | 3 / 2 | 12 |
| CY 修正注册并按局分配新编号 | 3 / 2 | 3 / 2 | 12 |

注册和编号一起调整后，两局均有双向数据。另给 LC 实验的每包加上序号，A 先发，B 在 70 毫秒后首次发包。两局 A 均收到 1、2、3，B 只收到 2、3。B 的[本机桥](https://github.com/Cylearun-starforge/Cylearun-Client/blob/55e1ab4d9226f79b958089501705c72cded6b33a/src/Cylearun.Core/Net/CnCNet/V3LocalTunnelBridge.cs#L75-L98)要等本机游戏首次发包才知道向哪个端口投递。中继转发了全部 12 包，真实引擎能否通过重发完成握手仍需验证。

**多人共用一个出口时，换编号还有容量问题。** 另用同一源 IP、不同端口模拟共享出口，各端向下一席发送三包，按收到至少一包正确数据的席位数统计。采用标准注册、固定席位和同一中继，重开时更换模拟游戏端口。未模拟真实 NAT 设备。

| 两局之间的处理 | 首局 | 立即再战 |
| --- | --- | --- |
| 4 人全部换编号和桥 | 4/4 | 4/4 |
| 8 人全部换编号和桥 | 8/8 | 0/8 |
| 8 人保留编号和桥，对桥调用 `Stop` 再 `Start` | 8/8 | 8/8 |

上游[默认单 IP 上限为 8](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/appsettings.json#L2-L12)。[新编号另占名额](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L551-L586)，[达到上限会拒绝](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Security/IpSecurityManager.cs#L150-L163)，[清理过期映射](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L767-L797)后才释放。测试覆盖了同地址下的顺序重开，未覆盖多人换位或交叉重连。

**采用房间内复用中继连接。** 参考 XNA 的[房间范围编号](https://github.com/CnCNet/xna-cncnet-client/blob/4516f5918a7410c27fae7f55eb3a2a9fa471769b/DXMainClient/Domain/Multiplayer/CnCNet/V3TunnelNegotiationManager.cs#L78-L87)和[独立的桥接生命周期](https://github.com/CnCNet/xna-cncnet-client/blob/4516f5918a7410c27fae7f55eb3a2a9fa471769b/DXMainClient/Domain/Multiplayer/CnCNet/TunnelHandler.cs#L633-L668)。在同房、同成员、同中继时，保留对外 UDP 套接字和路由编号，每局重新绑定本机游戏。WPF 仍会[在游戏结束时释放当局桥](../src/Cylearun.Launcher/ViewModels/MainViewModel.Skirmish.cs)。如要进一步隔离同席位的迟到包，需要双方额外协商局次标记，并保留旧端兼容路径。

### 验证范围

中继实验在 Windows 上用 .NET 9 临时宿主加载两版上游的 V2/V3 源码，将监听限制到回环，关闭对外登记和外部列表下载。按[上游实验方法](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/tests/CnCNetServer.Tests/Lab.cs#L8-L38)选择回环源地址。单独验证时使用本项目 .NET 6 的 `RequestV2PortsAsync` 和两个 `V3LocalTunnelBridge`。串联实验的基线副本仅把测速和桥接的对外源地址绑定到 `127.0.0.2`，因为[中继拒收来自 `127.0.0.1` 的包](https://github.com/Rowtag/cncnet-server/blob/b138ae22ba7f3f61134028c47f9a28b1e31983ea/Tunnels/TunnelV3.cs#L743-L753)。变体只在该副本上调整注册或路由编号。该阶段没有改动仓库产品代码。

没有运行生产镜像、WPF 整合包或真实游戏引擎，没有部署公网服务，也没有验证自有账号服务与赛后上报。上述数据不能外推到所有公共节点或实际游戏。过去的[本机双端引擎记录](0.3.0-multiplayer.md)也不能替代双机公网与自然结算验收。

**基线测试为何没发现这些差异？** 旧版 Release 的 785 项测试均通过，其中桥接测试只检查注册包前四字节，模拟中继固定返回正数编号并回显探测包。新版补充了完整注册报文、带符号席位、50 字节探测和 12 字节回显，以及跨局保留中继端口的回归测试。
