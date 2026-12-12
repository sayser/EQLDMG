using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using EQLDamageMeter.Services;

[assembly: InternalsVisibleTo("EQLDamageMeter.Verify")]

namespace EQLDamageMeter.ViewModels;

public sealed class ItemsViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<(IReadOnlyList<string> Titles, string? Error)>> _searchWiki;
    private readonly Func<string, CancellationToken, Task<EqWikiItemStats.FetchResult>> _fetchPage;
    private readonly Func<string, CancellationToken, Task<(EqWikiItemUses.ItemUseInfo Info, string? Error)>> _fetchUses;
    private readonly Func<string, CancellationToken, Task<string?>> _fetchRankEleven;
    private string _searchText = string.Empty;
    private string _statusText = "Search eqlwiki.com for an item or spell, then pick an upgrade tier (+0…+11).";
    private string _selectedTitle = string.Empty;
    private string _baseStats = string.Empty;
    private string _displayStats = string.Empty;
    private string _usesEmptyText = string.Empty;
    private string _upgradeSummary = string.Empty;
    private EqWikiItemStats.PageKind _pageKind = EqWikiItemStats.PageKind.Item;
    private EqWikiSpellPage.SpellInfo? _spell;
    private string? _rankElevenStats;
    private string? _basePageTitle;
    private bool _rankElevenRequested;
    private string? _rankElevenSearchTitle;
    private readonly Dictionary<string, string> _heroicByItem = new(StringComparer.OrdinalIgnoreCase);
    private int _upgradeTier;
    private int _preferredUpgradeTier;
    private bool _isBusy;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _rankElevenCts;
    private CancellationTokenSource? _statusOwner;

    public ItemsViewModel() : this(
        (query, token) => EqWikiItemSearch.SearchAsync(query, cancellationToken: token),
        EqWikiItemStats.FetchAsync, EqWikiItemUses.FetchUsesAsync, EqWikiItemStats.FetchRankElevenItemStatsAsync)
    { }

    internal ItemsViewModel(
        Func<string, CancellationToken, Task<(IReadOnlyList<string> Titles, string? Error)>> searchWiki,
        Func<string, CancellationToken, Task<EqWikiItemStats.FetchResult>> fetchPage,
        Func<string, CancellationToken, Task<(EqWikiItemUses.ItemUseInfo Info, string? Error)>> fetchUses,
        Func<string, CancellationToken, Task<string?>> fetchRankEleven)
    {
        _searchWiki = searchWiki;
        _fetchPage = fetchPage;
        _fetchUses = fetchUses;
        _fetchRankEleven = fetchRankEleven;
    }

    public ObservableCollection<string> SearchResults { get; } = [];
    public ObservableCollection<WikiUseLink> QuestUses { get; } = [];
    public ObservableCollection<WikiUseLink> RecipeUses { get; } = [];

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value) || _searchCts is not { } search) return;
            _searchCts = null;
            search.Cancel();
            SetStatus(search, "Search text changed. Search again to load results.");
            RefreshBusy();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string SelectedTitle
    {
        get => _selectedTitle;
        private set
        {
            if (!SetProperty(ref _selectedTitle, value)) return;
            RaisePropertyChanged(nameof(HasSelection));
            RaisePropertyChanged(nameof(WikiUrl));
        }
    }

    public string BaseStats
    {
        get => _baseStats;
        private set => SetProperty(ref _baseStats, value);
    }

    public string DisplayStats
    {
        get => _displayStats;
        private set => SetProperty(ref _displayStats, value);
    }

    public string UsesEmptyText
    {
        get => _usesEmptyText;
        private set
        {
            if (!SetProperty(ref _usesEmptyText, value)) return;
            RaisePropertyChanged(nameof(HasUseLinks));
            RaisePropertyChanged(nameof(UsesEmptyVisibility));
            RaisePropertyChanged(nameof(QuestUsesVisibility));
            RaisePropertyChanged(nameof(RecipeUsesVisibility));
        }
    }

    public string UpgradeSummary
    {
        get => _upgradeSummary;
        private set => SetProperty(ref _upgradeSummary, value);
    }

    public int UpgradeTier
    {
        get => _upgradeTier;
        set
        {
            _preferredUpgradeTier = Math.Clamp(value, 0, EqWikiItemUpgrade.MaxTier);
            if (SetUpgradeTier(_preferredUpgradeTier)) _ = LoadRankElevenStatsAsync();
        }
    }

    private bool SetUpgradeTier(int tier)
    {
        if (!SetProperty(ref _upgradeTier, tier, nameof(UpgradeTier))) return false;
        RefreshUpgradeSummary();
        RaisePropertyChanged(nameof(SelectedTierChoice));
        RefreshDisplayStats();
        RaiseHeroicProperties();
        return true;
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool HasSelection => !string.IsNullOrWhiteSpace(SelectedTitle);
    public string DetailsHeader => _pageKind == EqWikiItemStats.PageKind.Spell ? "SPELL DETAILS" : "ITEM DETAILS";
    public string StatsHeader => _pageKind == EqWikiItemStats.PageKind.Spell ? "SPELL" : "STATS";
    private bool IsEquipment => _pageKind == EqWikiItemStats.PageKind.Item && EqWikiItemUpgrade.IsEquipment(BaseStats);
    public bool ShowHeroicBonus => IsEquipment && UpgradeTier == EqWikiItemUpgrade.MaxTier;

    public string HeroicTooltipInput
    {
        get => ShowHeroicBonus ? _heroicByItem.GetValueOrDefault(HeroicItemKey, "") : "";
        set
        {
            if (!ShowHeroicBonus) return;
            if (string.IsNullOrWhiteSpace(value)) _heroicByItem.Remove(HeroicItemKey);
            else _heroicByItem[HeroicItemKey] = value;
            RaisePropertyChanged(nameof(HeroicBonusText));
        }
    }

    private string HeroicItemKey => EqWikiItemSearch.NormalizeTitle(_basePageTitle ?? SelectedTitle);

    public string HeroicBonusText
    {
        get
        {
            if (!ShowHeroicBonus) return string.Empty;
            if (!string.IsNullOrWhiteSpace(HeroicTooltipInput))
                return EqWikiItemUpgrade.TryFormatHeroicBonuses(HeroicTooltipInput, out var bonuses)
                    ? $"Amplification (from your tooltip): {bonuses}"
                    : "Enter signed attributes separated by commas, e.g. STR +3, STA +2, INT -1.";
            if (_rankElevenStats is not null)
                return "See the published +11 stats above. If Amplification is not listed, you can enter your tooltip values below.";
            return "Exact Amplification values are not available from the wiki for this item.";
        }
    }
    public bool HasUseLinks => QuestUses.Count > 0 || RecipeUses.Count > 0;
    public Visibility UsesEmptyVisibility => HasUseLinks ? Visibility.Collapsed : Visibility.Visible;
    public Visibility QuestUsesVisibility => QuestUses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecipeUsesVisibility => RecipeUses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string WikiUrl => string.IsNullOrWhiteSpace(SelectedTitle)
        ? EqWikiLinks.BaseUrl
        : EqWikiLinks.ForPage(_basePageTitle ?? SelectedTitle);

    public IReadOnlyList<TierChoice> TierChoices { get; } =
        Enumerable.Range(0, EqWikiItemUpgrade.MaxTier + 1)
            .Select(t => new TierChoice(t, EqWikiItemUpgrade.TierLabel(t)))
            .ToArray();

    public TierChoice? SelectedTierChoice
    {
        get => TierChoices.FirstOrDefault(t => t.Tier == UpgradeTier);
        set
        {
            if (value is null) return;
            UpgradeTier = value.Tier;
            RaisePropertyChanged();
        }
    }

    public async Task SearchAsync()
    {
        _searchCts?.Cancel();
        using var request = new CancellationTokenSource();
        _searchCts = _statusOwner = request;
        var token = request.Token;
        var (query, searchRankEleven) = ParseRankRequest(SearchText);
        _rankElevenSearchTitle = null;
        try
        {
            RefreshBusy();
            SetStatus(request, "Searching wiki…");
            SearchResults.Clear();
            var (titles, error) = await _searchWiki(query, token);
            token.ThrowIfCancellationRequested();
            if (searchRankEleven)
                _rankElevenSearchTitle = titles.FirstOrDefault(title => EqWikiItemSearch.TitlesMatch(query, title));
            foreach (var title in titles)
            {
                token.ThrowIfCancellationRequested();
                SearchResults.Add(title);
            }
            SetStatus(request, error ?? $"{titles.Count} result(s). Select an item or spell to load stats.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_searchCts, request)) _searchCts = null;
            RefreshBusy();
        }
    }

    public async Task SelectResultAsync(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        var (pageTitle, explicitRankEleven) = ParseRankRequest(title);
        if (pageTitle.Length == 0) return;
        var selectedRankEleven = explicitRankEleven || _rankElevenSearchTitle is { } rankedTitle &&
            EqWikiItemSearch.TitlesMatch(pageTitle, rankedTitle);

        // SelectionChanged and double-click can both arrive for the same result.
        if (EqWikiItemSearch.TitlesMatch(pageTitle, SelectedTitle) &&
            (_loadCts is not null || _spell is not null || BaseStats.Length > 0))
        {
            if (selectedRankEleven && SetUpgradeTier(EqWikiItemUpgrade.MaxTier))
                await LoadRankElevenStatsAsync();
            return;
        }

        _loadCts?.Cancel();
        _rankElevenCts?.Cancel();
        _rankElevenCts = null;
        using var request = new CancellationTokenSource();
        _loadCts = _statusOwner = request;
        var token = request.Token;

        _spell = null;
        _rankElevenStats = null;
        _basePageTitle = null;
        _rankElevenRequested = false;
        _pageKind = EqWikiItemStats.PageKind.Item;
        Task? rankLoad = null;
        try
        {
            BaseStats = string.Empty;
            DisplayStats = string.Empty;
            SelectedTitle = pageTitle;
            SetUpgradeTier(selectedRankEleven ? EqWikiItemUpgrade.MaxTier : _preferredUpgradeTier);
            RaiseKindChanged();
            RefreshUpgradeSummary();
            ClearUses();
            RefreshBusy();
            SetStatus(request, $"Loading {pageTitle}…");
            var statsTask = _fetchPage(pageTitle, token);
            var usesTask = _fetchUses(pageTitle, token);
            await Task.WhenAll(statsTask, usesTask);
            token.ThrowIfCancellationRequested();

            var result = await statsTask;
            var (uses, usesError) = await usesTask;
            ApplyUses(uses, usesError);
            if (!string.IsNullOrWhiteSpace(result.Error) &&
                string.IsNullOrWhiteSpace(result.ItemStats) && result.Spell is null)
            {
                SetStatus(request, result.Error);
                return;
            }

            _pageKind = result.Kind;
            _spell = result.Spell;
            _basePageTitle = result.PageTitle;
            BaseStats = result.ItemStats;
            RaisePropertyChanged(nameof(WikiUrl));
            RaiseKindChanged();
            RefreshUpgradeSummary();
            RefreshDisplayStats();
            SetStatus(request, string.IsNullOrWhiteSpace(result.Error) ? $"Loaded {pageTitle}." : result.Error);
            rankLoad = LoadRankElevenStatsAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_loadCts, request)) _loadCts = null;
            RefreshBusy();
        }
        if (rankLoad is not null) await rankLoad;
    }

    private static (string Title, bool RankEleven) ParseRankRequest(string text)
    {
        var title = EqWikiItemSearch.NormalizeTitle(text);
        return title.EndsWith(" +11", StringComparison.Ordinal)
            ? (title[..^4], true)
            : (title == "+11" ? string.Empty : title, false);
    }

    private void SetStatus(CancellationTokenSource request, string status)
    {
        if (ReferenceEquals(_statusOwner, request)) StatusText = status;
    }

    private void RefreshBusy() => IsBusy = _searchCts is not null || _loadCts is not null;

    public void OpenWiki()
    {
        if (!HasSelection) return;
        OpenUrl(WikiUrl);
    }

    public void OpenUseLink(WikiUseLink? link)
    {
        if (link is null || string.IsNullOrWhiteSpace(link.Url)) return;
        OpenUrl(link.Url);
    }

    private void ApplyUses(EqWikiItemUses.ItemUseInfo uses, string? usesError)
    {
        ClearUses();
        foreach (var quest in uses.Quests)
            QuestUses.Add(new WikiUseLink(quest, EqWikiLinks.ForPage(quest)));
        foreach (var recipe in uses.Recipes)
            RecipeUses.Add(new WikiUseLink(recipe, EqWikiLinks.ForPage(recipe)));

        UsesEmptyText = HasUseLinks
            ? string.Empty
            : (usesError ?? "No known quest/recipe uses on wiki.");
        RaisePropertyChanged(nameof(HasUseLinks));
        RaisePropertyChanged(nameof(UsesEmptyVisibility));
        RaisePropertyChanged(nameof(QuestUsesVisibility));
        RaisePropertyChanged(nameof(RecipeUsesVisibility));
    }

    private void ClearUses()
    {
        QuestUses.Clear();
        RecipeUses.Clear();
        UsesEmptyText = string.Empty;
        RaisePropertyChanged(nameof(HasUseLinks));
        RaisePropertyChanged(nameof(UsesEmptyVisibility));
        RaisePropertyChanged(nameof(QuestUsesVisibility));
        RaisePropertyChanged(nameof(RecipeUsesVisibility));
    }

    private void RefreshDisplayStats()
    {
        if (_spell is not null)
        {
            DisplayStats = EqWikiSpellPage.Format(_spell, UpgradeTier);
            return;
        }

        DisplayStats = string.IsNullOrWhiteSpace(BaseStats)
            ? string.Empty
            : UpgradeTier == EqWikiItemUpgrade.MaxTier && _rankElevenStats is not null
            ? _rankElevenStats
            : EqWikiItemUpgrade.ApplyTier(BaseStats, UpgradeTier);
    }

    private void RefreshUpgradeSummary()
    {
        UpgradeSummary = _spell is not null
            ? EqWikiSpellPage.BonusSummary(UpgradeTier, _spell)
            : !IsEquipment
            ? string.Empty
            : UpgradeTier == EqWikiItemUpgrade.MaxTier && _rankElevenStats is not null
            ? "+11 stats from the ranked wiki page."
            : EqWikiItemUpgrade.BonusSummary(UpgradeTier);
    }

    private void RaiseKindChanged()
    {
        RaisePropertyChanged(nameof(DetailsHeader));
        RaisePropertyChanged(nameof(StatsHeader));
        RaiseHeroicProperties();
    }

    private void RaiseHeroicProperties()
    {
        RaisePropertyChanged(nameof(ShowHeroicBonus));
        RaisePropertyChanged(nameof(HeroicTooltipInput));
        RaisePropertyChanged(nameof(HeroicBonusText));
    }

    private async Task LoadRankElevenStatsAsync()
    {
        if (!ShowHeroicBonus || _rankElevenRequested) return;
        _rankElevenRequested = true;
        using var request = new CancellationTokenSource();
        _rankElevenCts = request;
        var token = request.Token;
        var pageTitle = _basePageTitle ?? SelectedTitle;
        try
        {
            var stats = await _fetchRankEleven(pageTitle, token);
            token.ThrowIfCancellationRequested();
            _rankElevenStats = stats;
            RefreshDisplayStats();
            RefreshUpgradeSummary();
            RaiseHeroicProperties();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_rankElevenCts, request)) _rankElevenCts = null;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // ignore
        }
    }

    public sealed record TierChoice(int Tier, string Label);

    public sealed record WikiUseLink(string Name, string Url);
}
