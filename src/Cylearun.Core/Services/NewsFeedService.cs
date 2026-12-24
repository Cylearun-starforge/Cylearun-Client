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
            Title = "开始你的第一场遭遇战",
            Subtitle = "选择战区、阵营和出生点",
            ImageAsset = "Home/info/A1.png",
            Body = "在「自定义游戏」里打开「更换地图」，按人数挑一张喜欢的地图。\n\n点击自己的阵营卡片选择阵营，再打开「战场情报」查看地形、选择出生点。\n\n请保留至少一名敌对电脑。如果电脑已经占用你想要的位置，可以先将它的出生点改为随机。"
        },
        new NewsSlideDefinition
        {
            Title = "战场情报与本地突袭演练",
            Subtitle = "查看地形、设施和战术标记",
            ImageAsset = "Home/info/A2.png",
            Body = "「战场情报」中的数字代表出生点。地图附有情报文件时，还能看到开发者留下的标记和战术说明。\n\n在「巅峰活动」选择任务可阅读简报、记下战术，并在指定地图上用传统遭遇战规则与电脑演练。任务脚本和在线组队尚未开放。"
        },
        new NewsSlideDefinition
        {
            Title = "在联机大厅寻找对手",
            Subtitle = "用地图和人数筛选公开房间",
            ImageAsset = "Home/info/A1.png",
            Body = "进入联机大厅后，可以按房间名、房间号或玩家昵称搜索。\n\n快速匹配会在当前搜索结果中寻找符合条件的公开房间，并核对本机地图。如果没有合适的房间，可以放宽筛选条件，或自己创建房间。"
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
