using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed record CollectionItemViewModel(string TabGroup, string Category, string Title, string Description,
    int Count, int Goal = 1)
{
    public bool Unlocked => Count >= Goal;
    public string Status => Unlocked ? "已获得" : "未获得";
    public string Progress => $"{Math.Min(Count, Goal)} / {Goal}";
}

public sealed class LocalProfile
{
    public int RecordCount { get; }
    public int CampaignStarts { get; }
    public int RaidStarts { get; }
    public int SaveStarts { get; }
    public int SkirmishExits { get; }
    public string RecentActivity { get; }
    public IReadOnlyList<CollectionItemViewModel> CollectionItems { get; }
    public string CollectionSummary { get; }

    public LocalProfile(IReadOnlyList<MatchRecordEntry> records)
    {
        RecordCount = records.Count;
        CampaignStarts = records.Count(record => record.Mode == "战役");
        RaidStarts = records.Count(record => record.Mode is "突袭行动" or "突袭演练");
        SaveStarts = records.Count(record => record.Mode == "载入存档");
        SkirmishExits = records.Count(record => record.Mode == "标准对决-传统" && record.Result == "已退出");
        RecentActivity = records.Count == 0 ? "暂无本机作战记录" :
            string.Join("  ·  ", new[] { records[0].Mode, records[0].MapName, records[0].Result }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        // Launch history is bounded. These milestones describe the retained records only.
        CollectionItems = new CollectionItemViewModel[]
        {
            new("成就", "战役", "战役启程", "启动一次战役", CampaignStarts),
            new("成就", "对战", "战场归来", "正常退出一次传统遭遇战", SkirmishExits),
            new("成就", "突袭", "突袭集结", "留下一条突袭记录", RaidStarts),
            new("成就", "其他", "接续作战", "载入一次存档", SaveStarts),
            new("成就勋章", "基础", "先锋徽记", "留下一条本机作战记录", RecordCount),
            new("成就勋章", "剧情", "战役徽记", "启动三次战役", CampaignStarts, 3)
        };
        int achievements = CollectionItems.Count(item => item.TabGroup == "成就" && item.Unlocked);
        int medals = CollectionItems.Count(item => item.TabGroup == "成就勋章" && item.Unlocked);
        CollectionSummary = $"本机成就  {achievements} 项     勋章  {medals} 枚";
    }
}

public sealed partial class MainViewModel
{
    private LocalProfile _profile = new(Array.Empty<MatchRecordEntry>());
    public LocalProfile Profile { get => _profile; private set => SetProperty(ref _profile, value); }

    private string _collectionTab = "成就";
    public string CollectionTab
    {
        get => _collectionTab;
        set
        {
            if (!SetProperty(ref _collectionTab, value)) return;
            _collectionCategory = "全部";
            OnPropertyChanged(nameof(CollectionCategories));
            OnPropertyChanged(nameof(CollectionCategory));
            OnPropertyChanged(nameof(HasCollectionItems));
            ApplyCollectionFilter();
        }
    }

    private bool _hideLockedCollection;
    public bool HideLockedCollection
    {
        get => _hideLockedCollection;
        set { if (SetProperty(ref _hideLockedCollection, value)) ApplyCollectionFilter(); }
    }

    public IReadOnlyList<string> CollectionCategories => Profile.CollectionItems
        .Where(item => item.TabGroup == CollectionTab)
        .Select(item => item.Category).Distinct().Prepend("全部").ToArray();

    private string _collectionCategory = "全部";
    public string CollectionCategory
    {
        get => _collectionCategory;
        set
        {
            if (value != null && SetProperty(ref _collectionCategory, value)) ApplyCollectionFilter();
        }
    }

    public bool HasCollectionItems => Profile.CollectionItems.Any(item => item.TabGroup == CollectionTab);
    public IReadOnlyList<CollectionItemViewModel> FilteredCollectionItems { get; private set; } = Array.Empty<CollectionItemViewModel>();
    public string CollectionEmptyMessage => FilteredCollectionItems.Count > 0 ? "" : CollectionTab switch
    {
        "个性化" => "暂无个性化物品",
        "皮肤" => "暂无皮肤",
        _ => "还没有获得此分类中的项目"
    };

    private void ApplyCollectionFilter()
    {
        FilteredCollectionItems = Profile.CollectionItems.Where(item =>
            item.TabGroup == CollectionTab &&
            (CollectionCategory == "全部" || item.Category == CollectionCategory) &&
            (!HideLockedCollection || item.Unlocked)).ToArray();
        OnPropertyChanged(nameof(FilteredCollectionItems));
        OnPropertyChanged(nameof(CollectionEmptyMessage));
    }
}
