using Tomlyn;

namespace Cylearun.Core.Services;

public sealed class NewsSlideDefinition
{
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string ImageAsset { get; set; } = "Home/info/A1.png";
    public string Body { get; set; } = string.Empty;
}

public sealed class NewsFeedDocument
{
    public List<NewsSlideDefinition> Slides { get; set; } = new();
}

public sealed class NewsFeedService
{
    private static readonly TomlModelOptions TomlOptions = new() { ConvertPropertyName = name => name };
    private readonly HttpClient _http;

    public NewsFeedService(HttpClient? httpClient = null) => _http = httpClient ?? new HttpClient();

    public static IReadOnlyList<NewsSlideDefinition> CreateDefaultSlides() => new[]
    {
        new NewsSlideDefinition
        {
            Title = "虚幻最新内测更新内容一览",
            Subtitle = "点击查阅 v0.5.08 版本更新日志",
            ImageAsset = "Home/info/A1.png",
            Body = "• 全新 WPF 原生客户端已重构完成，全面兼容 Windows 7 SP1 ~ Windows 11。\n• 正式发行版采用纯净免配置架构，自动识别内置 Game 目录，调试能力编译期物理隔离。\n• 重构 CnCNet 联机令牌桶防洪队列与单包压缩同步，彻底解决建房断线问题。"
        },
        new NewsSlideDefinition
        {
            Title = "新纪元阵营平衡性与突袭模式升级",
            Subtitle = "F.U.E / 游骑兵 / 先驱者 / 共和国 / 虫群",
            ImageAsset = "Home/info/A2.png",
            Body = "• 突袭模式支持 6 人协同房间与任务简报视图，可快速配置 AI 队友与队伍分配。\n• 地图卫星情报页支持解析 .map Waypoint 坐标并交互式点选出生点位。\n• 首页资讯跑马灯与多边形按钮已按设计稿还原为像素级命中。"
        },
        new NewsSlideDefinition
        {
            Title = "虚幻专属联机频道 #cylearun 已启用",
            Subtitle = "独立房间广播 · 告别 Excess Flood 断线",
            ImageAsset = "Home/info/A1.png",
            Body = "• 正式版默认连接 #cylearun 虚幻专属大厅，房间列表与聊天频道彻底分离。\n• 支持本地关注名单实时查看好友在线与房间状态，联机更稳定。"
        }
    };

    public static NewsFeedDocument ParseToml(string tomlContent) =>
        Toml.ToModel<NewsFeedDocument>(tomlContent, options: TomlOptions) ?? new NewsFeedDocument();

    public async Task<IReadOnlyList<NewsSlideDefinition>?> FetchLatestAsync(
        IEnumerable<string> urls,
        CancellationToken ct = default)
    {
        foreach (var rawUrl in urls)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) continue;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var req = new HttpRequestMessage(HttpMethod.Get, rawUrl);
                req.Headers.UserAgent.ParseAdd("CylearunLauncher/1.0");
                using var resp = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var text = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var doc = ParseToml(text);
                if (doc.Slides.Count > 0)
                    return doc.Slides;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Silent fallback to next mirror or bundled slides
            }
        }

        return null;
    }
}
