// Code-behind for News.razor: the page's state and handlers. Members that contain Razor inline templates (@<...>) stay in the .razor file.
using Microsoft.AspNetCore.Components;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using static Microsoft.AspNetCore.Components.Web.RenderMode;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using AiPulse;
using AiPulse.Components;
using AiPulse.Components.Shared;
using AiPulse.Models;
using AiPulse.Services;

namespace AiPulse.Components.Pages;

public partial class News
{
    [SupplyParameterFromQuery(Name = "tag")]

    public string? TagParam { get; set; }

    [SupplyParameterFromQuery(Name = "date")]

    public string? DateParam { get; set; }

    [SupplyParameterFromQuery(Name = "dateFrom")]

    public string? DateFromParam { get; set; }

    [SupplyParameterFromQuery(Name = "dateTo")]

    public string? DateToParam { get; set; }

    [SupplyParameterFromQuery(Name = "view")]

    public string? ViewParam { get; set; }

    [SupplyParameterFromQuery(Name = "filter")]

    public string? FilterParam { get; set; }

    [SupplyParameterFromQuery(Name = "contentType")]

    public string? ContentTypeParam { get; set; }

    [SupplyParameterFromQuery(Name = "category")]

    public string? CategoryParam { get; set; }

    [SupplyParameterFromQuery(Name = "level")]

    public string? LevelParam { get; set; }

    [SupplyParameterFromQuery(Name = "source")]

    public string? SourceParam { get; set; }

    [SupplyParameterFromQuery(Name = "sort")]

    public string? SortParam { get; set; }

    private FeedResult? _result;

    private FeedResult? _pendingResult;

    private int _pendingNewCount;

    private bool _loading;

    private string? _loadError;

    private string _filter = "Unread";

    private string _search = "";

    private string _contentType = "";

    private string _category = "";

    private string _level = "";

    private string _sourceSearch = "";

    private HashSet<string> _sources = new(StringComparer.OrdinalIgnoreCase);

    private string _sort = "newest";

    private string _tag = "";

    private DateOnly? _dateFrom;

    private DateOnly? _dateTo;

    private FeedDensity _density = FeedDensity.Grid;

    private bool _showFilters;

    private int _lastTotal;

    private IJSObjectReference? _prefs;

    private int _page = 1;

    // Starts small: rendering 100 cards cost 170-320 ms per interaction (vs 37-51 ms for 20) and shipped a
    // 468 KB document - fine on a desktop, a 46,000 px scroll and laggy typing on a phone. Grows to 100 on
    // wide viewports once the circuit can ask the browser (OnAfterRenderAsync); a size the user picks wins.
    private const int WidePageSize = 100;

    private int _pageSize = 20;

    private bool _pageSizeChosen;

    private DateTimeOffset _sinceVisit = DateTimeOffset.MinValue;

    private List<FeedItem> _visibleItems = new();

    private readonly HashSet<string> _expandedLinks = new();

    private readonly HashSet<string> _expandedComments = new();

    private readonly Dictionary<string, int> _commentCounts = new();

    private readonly HashSet<string> _commentCountsRequested = new();

    private int _focusedIndex = -1;

    private bool _showShortcutsHelp;

    private DotNetObjectReference<News>? _dotNetRef;

    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }
    private int? _userId;

    private HashSet<string> _followedSources = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> _followedTags = new(StringComparer.OrdinalIgnoreCase);

    private readonly string[] _filters = { "Unread", "New", "Read", "All", "Following" };

    private readonly string[] _categories = { "News", "Research", "Tools", "Community" };

    private readonly string[] _contentTypes = { "News", "Tutorial", "Paper", "Discussion", "Video" };

    private readonly string[] _levels = { "Beginner", "Intermediate", "Advanced" };

    private readonly string[] _sortOptions = { "newest", "oldest", "source", "title" };

    /// <summary>
    /// Filter state is read from the query string, absent meaning "default" - SyncUrl omits defaults, so the
    /// two are exact mirrors. Runs on every parameter change, not just first load: otherwise following any
    /// in-app link to /news (sidebar "News Feed", a tag link, global search) while already on this page
    /// rewrote the URL but silently kept the old filters applied, and a refresh then jumped somewhere else.
    /// </summary>
    protected override void OnParametersSet() => ApplyQueryParams();

    private void ApplyQueryParams()
    {
        _tag = !string.IsNullOrWhiteSpace(TagParam) ? TagParam : "";

        if (DateOnly.TryParse(DateFromParam, out var dFrom) && DateOnly.TryParse(DateToParam, out var dTo))
        {
            _dateFrom = dFrom < dTo ? dFrom : dTo;
            _dateTo = dFrom < dTo ? dTo : dFrom;
        }
        else if (DateOnly.TryParse(DateParam, out var d))
        {
            _dateFrom = d;
            _dateTo = d;
        }
        else
        {
            _dateFrom = null;
            _dateTo = null;
        }

        // ?view= is an override for shared/old links (List|Grid|comfortable|compact); otherwise the reader's saved density stands.
        if (!string.IsNullOrWhiteSpace(ViewParam)) _density = ContentUi.ParseDensity(ViewParam, _density);
        _filter = !string.IsNullOrWhiteSpace(FilterParam) && _filters.Contains(FilterParam) ? FilterParam : "Unread";
        _contentType = !string.IsNullOrWhiteSpace(ContentTypeParam) && _contentTypes.Contains(ContentTypeParam) ? ContentTypeParam : "";
        _category = !string.IsNullOrWhiteSpace(CategoryParam) && _categories.Contains(CategoryParam) ? CategoryParam : "";
        _level = !string.IsNullOrWhiteSpace(LevelParam) && _levels.Contains(LevelParam) ? LevelParam : "";
        _sources = !string.IsNullOrWhiteSpace(SourceParam)
            ? new HashSet<string>(SourceParam.Split(',').Select(Uri.UnescapeDataString), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _sort = !string.IsNullOrWhiteSpace(SortParam) && _sortOptions.Contains(SortParam) ? SortParam : "newest";
    }

    protected override void OnInitialized()
    {
        // The saved density, mirrored into a cookie by feed-prefs.js, so the prerendered page already has the right layout (no
        // flash of the default grid before the browser's localStorage can be read).
        try
        {
            if (HttpContextAccessor.HttpContext?.Request.Cookies[ContentUi.DensityStorageKey] is { Length: > 0 } saved)
                _density = ContentUi.ParseDensity(saved);
        }
        catch { /* no request context on this pass - the browser-side copy is applied after first render */ }

        // Peek (don't mark yet) so prerender + the interactive circuit's own OnInitializedAsync - two
        // separate component instances, both hitting this - agree on the same cutoff. Marking the visit
        // itself is deferred to OnAfterRenderAsync(firstRender), which Blazor Server guarantees runs exactly
        // once in the real circuit; doing the mutate-on-read here would let the interactive pass read back
        // the timestamp the prerender pass had just written, collapsing "New" to ~0 items every time.
        _sinceVisit = Reading.LastNewsVisit;

        // Show what we already know instantly instead of a blank "Fetching..." state - FeedHistoryService's
        // persisted items are already on disk and available with no network wait, even right after a
        // restart. Load() below still runs and replaces this with the live, fully-deduped result once it
        // resolves; in the meantime this is at least real (if slightly stale, and not fuzzy-deduped) data.
        var historyItems = History.Items;
        if (historyItems.Count > 0)
        {
            _result = new FeedResult { Items = historyItems.ToList(), Errors = new(), FetchedAt = DateTimeOffset.MinValue };
        }

        // Progressive fill-in: as each source finishes during the live fetch, update the list instead of
        // waiting for the entire batch - with 100+ Reddit sources sharing one rate-limited host, "the whole
        // batch" can take 10+ minutes, so a one-shot swap at the end would leave the page looking frozen.
        Feeds.PartialProgress += OnPartialProgress;
        Feeds.CacheUpdated += OnCacheUpdated;

        // Fire-and-forget: this page must render immediately instead of blocking behind Feeds.GetAsync()
        // on a cold cache - a blocking OnInitializedAsync would leave the page showing nothing at all for
        // however long the live fetch takes.
        _ = Load(false);

        // Same fire-and-forget reasoning: don't block the page's first render on a DB round-trip just to
        // find out whether this visitor even has an account.
        _ = LoadFollowsAsync();
    }

    /// <summary>Resolves the signed-in user's id (null for anonymous, since News is public now) and their
    /// followed sources/tags, for the "Following" filter and the per-card follow star.</summary>
    private async Task LoadFollowsAsync()
    {
        if (AuthStateTask is null) return;
        var authState = await AuthStateTask;
        var idClaim = authState.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(idClaim, out var uid)) return;

        _userId = uid;
        _followedSources = await Follow.GetFollowedSourcesAsync(uid);
        _followedTags = await Follow.GetFollowedTagsAsync(uid);
        StateHasChanged();
    }

    private async Task ToggleFollowSource(string sourceName)
    {
        if (_userId is not { } uid) return;
        var following = await Follow.ToggleFollowSourceAsync(uid, sourceName);
        if (following) _followedSources.Add(sourceName); else _followedSources.Remove(sourceName);
    }

    /// <summary>
    /// A poll finished somewhere else: the background watcher (every few minutes, whether or not anyone is looking) or a WebSub push. Route it
    /// through the same buffer as everything else, so an open tab shows the "N new items ready" banner instead of the list silently going stale
    /// or jumping under the reader. A fetch started by this very tab already delivers its own result, so it is skipped here.
    /// </summary>
    private void OnCacheUpdated(FeedResult result) => _ = InvokeAsync(() =>
    {
        if (_loading) return;
        BufferOrApply(result);
        StateHasChanged();
    });

    private void OnPartialProgress(IReadOnlyList<FeedItem> items)
    {
        _ = InvokeAsync(() =>
        {
            // Only while a live fetch is actually in flight - once Load() finishes, its own fully-deduped
            // result should stand rather than a stray late progress tick from some other page's refresh.
            if (!_loading) return;
            BufferOrApply(new FeedResult { Items = items.ToList(), Errors = _result?.Errors ?? new(), FetchedAt = DateTimeOffset.Now });
            StateHasChanged();
        });
    }

    /// <summary>
    /// The visible list only ever changes when the user asks it to - it used to reshuffle live on every
    /// progressive tick (and on every Refresh), which with 100+ sources completing at different times meant
    /// the list could visibly jump several times while someone was mid-read. Still on the History-preloaded
    /// placeholder (nothing real shown yet, nothing to disrupt)? Apply immediately - that's what makes the
    /// cold-start fill-in feel fast. Otherwise, buffer the incoming data and surface it as a "N new items"
    /// banner instead, same for a progressive tick or a completed Refresh.
    /// </summary>
    private void BufferOrApply(FeedResult candidate)
    {
        if (_result is null || _result.FetchedAt == DateTimeOffset.MinValue)
        {
            ApplyResult(candidate);
            return;
        }

        _pendingResult = candidate;
        var currentLinks = new HashSet<string>(_result.Items.Select(i => i.Link), StringComparer.OrdinalIgnoreCase);
        _pendingNewCount = candidate.Items.Count(i => !currentLinks.Contains(i.Link));
    }

    /// <summary>
    /// A live fetch (partial or final) only contains what feeds serve right now, so showing it as-is made the
    /// list collapse from the whole saved history (~15k items) to whatever the first few sources had returned
    /// (20 items, then slowly growing) the moment the first progress tick landed - and the final result never
    /// brought the saved items back. Merging history in by link keeps the list from ever shrinking below what's
    /// saved; the live copy wins for items in both. History is recorded from already-deduped live results, so
    /// this doesn't resurrect near-duplicates the live pass folded into "+N more sources".
    /// </summary>
    private void ApplyResult(FeedResult live)
    {
        var liveLinks = new HashSet<string>(live.Items.Select(i => i.Link), StringComparer.OrdinalIgnoreCase);

        // History is deduped against itself, and the live result against itself, but a story that dropped out of its first source's
        // feed can still be in history under that link while the live result now carries it from another source. Hide the stored copy
        // when the live one has the same normalised title within the same-story window (a dictionary lookup, not an all-pairs scan,
        // because this runs on every progress tick).
        var liveByKey = new Dictionary<string, List<DateTimeOffset>>();
        foreach (var item in live.Items)
            if (FeedDeduplicator.TitleKey(item.Title) is { } k)
                (liveByKey.TryGetValue(k, out var times) ? times : liveByKey[k] = new()).Add(item.Published);
        bool SameStoryAsLive(FeedItem h) =>
            FeedDeduplicator.TitleKey(h.Title) is { } k && liveByKey.TryGetValue(k, out var times)
            && times.Any(t => (t - h.Published).Duration() <= FeedDeduplicator.SameStoryWindow);

        // A progress tick is the raw, unmerged list of what has arrived so far, so the same link can be in it twice.
        var merged = FeedDeduplicator.CollapseSameLink(live.Items)
            .Concat(History.Items.Where(i => !liveLinks.Contains(i.Link) && !SameStoryAsLive(i)))
            .OrderByDescending(i => i.Published)
            .ToList();
        _result = new FeedResult { Items = merged, Errors = live.Errors, FetchedAt = live.FetchedAt };
    }

    private void ApplyPending()
    {
        if (_pendingResult is null) return;
        ApplyResult(_pendingResult);
        _pendingResult = null;
        _pendingNewCount = 0;
        _page = 1;
    }

    private void DismissPending()
    {
        _pendingResult = null;
        _pendingNewCount = 0;
    }

    private async Task SetDensity(FeedDensity density)
    {
        if (_density == density) return;
        _density = density;
        _focusedIndex = -1;
        if (!string.IsNullOrWhiteSpace(ViewParam)) SyncUrl(resetPage: false); // drop a now-stale ?view= override from the address
        try
        {
            if (_prefs is not null) await _prefs.InvokeVoidAsync("set", ContentUi.DensityStorageKey, ContentUi.DensityKey(density));
        }
        catch { /* storage blocked or circuit gone - the choice still applies for this visit */ }
    }

    private static string DensityLabel(FeedDensity d) => d switch
    {
        FeedDensity.Comfortable => "Comfortable list",
        FeedDensity.Compact => "Compact headlines",
        _ => "Grid of cards"
    };

    private sealed record FilterChip(string Label, EventCallback Clear);

    /// <summary>Everything narrowing the list beyond the Unread/New/... tab, as removable chips - so the sticky bar always says why the list looks the way it does.</summary>
    private List<FilterChip> ActiveFilters()
    {
        var chips = new List<FilterChip>();
        EventCallback Do(Action a) => EventCallback.Factory.Create(this, a);

        if (!string.IsNullOrWhiteSpace(_search)) chips.Add(new($"“{_search.Trim()}”", Do(() => { _search = ""; _page = 1; })));
        if (!string.IsNullOrEmpty(_tag)) chips.Add(new($"#{_tag}", Do(() => SetTag(""))));
        if (_dateFrom is not null && _dateTo is not null)
            chips.Add(new(_dateFrom == _dateTo ? $"{_dateFrom.Value:MMM d}" : $"{_dateFrom.Value:MMM d} – {_dateTo.Value:MMM d}", Do(ClearDate)));
        if (!string.IsNullOrEmpty(_category)) chips.Add(new(_category, Do(() => { _category = ""; SyncUrl(); })));
        if (!string.IsNullOrEmpty(_contentType)) chips.Add(new(_contentType, Do(() => { _contentType = ""; SyncUrl(); })));
        if (!string.IsNullOrEmpty(_level)) chips.Add(new(_level, Do(() => { _level = ""; SyncUrl(); })));
        if (_sources.Count is > 0 and <= 3)
            foreach (var src in _sources.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList())
                chips.Add(new(src, Do(() => ToggleSource(src))));
        else if (_sources.Count > 3)
            chips.Add(new($"{_sources.Count} sources", Do(ClearSources)));
        if (_sort != "newest")
            chips.Add(new(_sort switch { "oldest" => "Oldest first", "source" => "Source A-Z", _ => "Title A-Z" }, Do(() => { _sort = "newest"; SyncUrl(); })));
        return chips;
    }

    /// <summary>How many filters set inside the (collapsible) filter panel are on - shown on the Filters button so a closed panel never hides an active filter.</summary>
    private int PanelFilterCount() =>
        (string.IsNullOrEmpty(_category) ? 0 : 1) + (string.IsNullOrEmpty(_contentType) ? 0 : 1) + (string.IsNullOrEmpty(_level) ? 0 : 1) +
        (_sources.Count > 0 ? 1 : 0) + (string.IsNullOrEmpty(_tag) ? 0 : 1) + (_dateFrom is null ? 0 : 1) + (_sort != "newest" ? 1 : 0);

    private void SetFilter(string filter) { _filter = filter; SyncUrl(); }

    private void SetTag(string tag) { _tag = tag; SyncUrl(); }

    private void ClearDate() { _dateFrom = null; _dateTo = null; SyncUrl(); }

    private void SetDateRange(DateOnly start, DateOnly end) { _dateFrom = start; _dateTo = end; SyncUrl(); }

    private void OnCalendarRangeChanged((DateOnly Start, DateOnly End) range) => SetDateRange(range.Start, range.End);

    private void ToggleSource(string source)
    {
        if (!_sources.Remove(source))
            _sources.Add(source);
        SyncUrl();
    }

    private void ClearSources() { _sources.Clear(); SyncUrl(); }

    /// <summary>Reflects the current filter/view state into the URL so a refresh (or a shared link) lands back in the same place.</summary>
    private void SyncUrl() => SyncUrl(resetPage: true);

    private void SyncUrl(bool resetPage)
    {
        if (resetPage) _page = 1; // any filter/sort change invalidates the current page

        // Density is a per-browser preference now (feed-prefs.js), not part of the address.
        var query = new List<string>();
        if (_filter != "Unread") query.Add($"filter={Uri.EscapeDataString(_filter)}");
        if (!string.IsNullOrEmpty(_tag)) query.Add($"tag={Uri.EscapeDataString(_tag)}");
        if (_dateFrom is not null && _dateTo is not null)
        {
            if (_dateFrom == _dateTo) query.Add($"date={_dateFrom:yyyy-MM-dd}");
            else query.Add($"dateFrom={_dateFrom:yyyy-MM-dd}&dateTo={_dateTo:yyyy-MM-dd}");
        }
        if (!string.IsNullOrEmpty(_category)) query.Add($"category={Uri.EscapeDataString(_category)}");
        if (!string.IsNullOrEmpty(_contentType)) query.Add($"contentType={Uri.EscapeDataString(_contentType)}");
        if (!string.IsNullOrEmpty(_level)) query.Add($"level={Uri.EscapeDataString(_level)}");
        if (_sources.Count > 0) query.Add($"source={string.Join(",", _sources.Select(Uri.EscapeDataString))}");
        if (_sort != "newest") query.Add($"sort={_sort}");
        var qs = query.Count > 0 ? "?" + string.Join("&", query) : "";
        Nav.NavigateTo($"news{qs}", replace: true);
    }

    private async Task Load(bool force)
    {
        // Skipping the cache re-polls every source, so it is an account action: hiding the Refresh button is not enough, because
        // the "r" key and "Try again" come through here too. A visitor's request is served from the cache like any page load.
        force &= _userId is not null;
        _loading = true;
        _loadError = null;
        try
        {
            BufferOrApply(await Feeds.GetAsync(force));
        }
        catch (Exception ex)
        {
            // Fire-and-forget from OnInitialized: without a catch the failure vanished and the page sat on "saved history" with no clue why.
            Log.LogWarning(ex, "Loading the feed failed");
            _loadError = "Couldn't fetch the latest items just now. You're seeing saved history.";
        }
        finally
        {
            _loading = false;
            StateHasChanged(); // Load() is fire-and-forget from OnInitialized(), so this is what tells the circuit to push the finished state.
        }
    }

    private bool _savingSearch;

    private string _savedSearchName = "";

    private bool HasSaveableFilters() =>
        !string.IsNullOrWhiteSpace(_search) || !string.IsNullOrEmpty(_tag) || !string.IsNullOrEmpty(_category) || !string.IsNullOrEmpty(_contentType) ||
        !string.IsNullOrEmpty(_level) || _sources.Count > 0 || (_dateFrom is not null && _dateTo is not null);

    private void SaveCurrentSearch()
    {
        if (string.IsNullOrWhiteSpace(_savedSearchName)) return;

        // Only capture the date range as a reusable relative window when it trails up to today (e.g. "last
        // 7 days") - an arbitrary fixed historical range wouldn't mean the same thing next time this is applied.
        int? windowDays = null;
        if (_dateFrom is not null && _dateTo is not null && _dateTo == DateOnly.FromDateTime(DateTime.Today))
            windowDays = _dateTo.Value.DayNumber - _dateFrom.Value.DayNumber + 1;

        Reading.AddSavedSearch(new SavedSearch
        {
            Name = _savedSearchName.Trim(),
            Search = _search,
            Tag = _tag,
            Category = _category,
            ContentType = _contentType,
            Level = _level,
            Sources = _sources.ToList(),
            Sort = _sort,
            DateWindowDays = windowDays
        });

        _savingSearch = false;
        _savedSearchName = "";
    }

    private void ApplySavedSearch(SavedSearch saved)
    {
        _search = saved.Search;
        _tag = saved.Tag;
        _category = saved.Category;
        _contentType = saved.ContentType;
        _level = saved.Level;
        _sources = new HashSet<string>(saved.Sources, StringComparer.OrdinalIgnoreCase);
        _sort = saved.Sort;

        if (saved.DateWindowDays is { } days)
        {
            _dateTo = DateOnly.FromDateTime(DateTime.Today);
            _dateFrom = _dateTo.Value.AddDays(-(days - 1));
        }
        else
        {
            _dateFrom = null;
            _dateTo = null;
        }

        SyncUrl();
    }

    private static string SavedSearchSummary(SavedSearch s)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.Search)) parts.Add($"\"{s.Search}\"");
        if (!string.IsNullOrEmpty(s.Tag)) parts.Add($"tag: {s.Tag}");
        if (!string.IsNullOrEmpty(s.Category)) parts.Add(s.Category);
        if (!string.IsNullOrEmpty(s.ContentType)) parts.Add(s.ContentType);
        if (!string.IsNullOrEmpty(s.Level)) parts.Add(s.Level);
        if (s.Sources.Count > 0) parts.Add($"{s.Sources.Count} source(s)");
        if (s.DateWindowDays is { } d) parts.Add(d == 1 ? "today" : $"last {d} days");
        return parts.Count > 0 ? string.Join(" · ", parts) : "No filters";
    }

    private List<string> AvailableTags() =>
        _result?.Items.SelectMany(i => i.Tags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToList() ?? new();

    /// <summary>
    /// The configured (enabled) source list, not "sources seen in the current item snapshot" - the latter
    /// used to grow/shrink/reorder visibly as progressive loading streamed in more items and the preload
    /// placeholder swapped for the live result, making the chip list look like it was constantly changing.
    /// The full source list is stable regardless of fetch progress.
    /// </summary>
    private List<string> AvailableSources() =>
        Kb.Sources.Where(s => s.Enabled).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();

    /// <summary>Narrows the (potentially 100+ entry) source chip list by name as the admin types - the list itself stays the stable AvailableSources() set, this is just what's rendered.</summary>
    private List<string> FilteredSources()
    {
        var all = AvailableSources();
        return string.IsNullOrWhiteSpace(_sourceSearch)
            ? all
            : all.Where(s => s.Contains(_sourceSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>What the feed can ever show before any tab/search refinement - shared by Filtered() and the "New" tab badge so the badge can't count items (releases, muted sources, exclude-filter hits) that the tab itself hides.</summary>
    private IEnumerable<FeedItem> VisibleBase()
    {
        if (_result is null) return Enumerable.Empty<FeedItem>();
        IEnumerable<FeedItem> q = _result.Items;

        // GitHub release items now live on Explore's GitHub Trending tab instead of the News feed -
        // it already has a dedicated trending-repos section, so a separate release stream here was
        // redundant noise for the same ecosystem.
        q = q.Where(i => i.ContentType != "Release");

        if (Reading.ExcludeFilters.Count > 0)
            q = q.Where(i => !Reading.IsExcluded(i.Title + " " + i.Summary));

        if (Reading.MutedSources.Count > 0)
            q = q.Where(i => !Reading.IsSourceMuted(i.SourceName));

        return q;
    }

    private int NewCount() => VisibleBase().Count(i => i.Published > _sinceVisit);

    private bool IsNewItem(FeedItem item) => _userId is not null && item.Published > _sinceVisit;

    private List<FeedItem> Filtered()
    {
        if (_result is null) return new();
        var q = VisibleBase();

        q = _filter switch
        {
            "New" => q.Where(i => i.Published > _sinceVisit),
            "Unread" => q.Where(i => !Reading.IsRead(i.Link)),
            "Read" => q.Where(i => Reading.IsRead(i.Link)),
            "Following" => q.Where(i => _followedSources.Contains(i.SourceName) || i.Tags.Any(t => _followedTags.Contains(t))),
            _ => q
        };

        if (!string.IsNullOrEmpty(_category))
            q = q.Where(i => i.Category == _category);

        if (!string.IsNullOrEmpty(_contentType))
            q = q.Where(i => i.ContentType == _contentType);

        if (!string.IsNullOrEmpty(_level))
            q = q.Where(i => i.Level == _level);

        if (_sources.Count > 0)
            q = q.Where(i => _sources.Contains(i.SourceName));

        if (!string.IsNullOrEmpty(_tag))
            q = q.Where(i => i.Tags.Contains(_tag, StringComparer.OrdinalIgnoreCase));

        if (_dateFrom is not null && _dateTo is not null)
            q = q.Where(i =>
            {
                var d = DateOnly.FromDateTime(i.Published.LocalDateTime);
                return d >= _dateFrom.Value && d <= _dateTo.Value;
            });

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var s = _search.Trim();
            q = q.Where(i =>
                i.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                i.Summary.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                i.SourceName.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        q = _sort switch
        {
            "oldest" => q.OrderBy(i => i.Published),
            "source" => q.OrderBy(i => i.SourceName, StringComparer.OrdinalIgnoreCase).ThenByDescending(i => i.Published),
            "title" => q.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderByDescending(i => i.Published),
        };

        return q.ToList();
    }

    private (List<FeedItem> PageItems, int Total) GetPage()
    {
        var filtered = Filtered();

        // Marking items read (or muting a source) on the Unread tab shrinks the list under the user's feet;
        // without this, being on the last page when that happens left an out-of-range page: an empty grid
        // under a pager reading "Showing 3101-3054 of 3054".
        var lastPage = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)_pageSize));
        if (_page > lastPage) _page = lastPage;

        var page = filtered.Skip((_page - 1) * _pageSize).Take(_pageSize).ToList();
        return (page, filtered.Count);
    }

    private readonly Dictionary<string, (string Text, bool IsError)> _summaries = new();

    private readonly HashSet<string> _summarizing = new();

    /// <summary>Summaries cost a model call, so only signed-in people get the button, and only when a language model is configured.</summary>
    private bool CanSummarize => Ai.SummariesEnabled && _userId is not null;

    private string? GetSummaryText(FeedItem item) => _summaries.TryGetValue(item.Link, out var s) ? s.Text : null;

    private bool IsSummaryError(FeedItem item) => _summaries.TryGetValue(item.Link, out var s) && s.IsError;

    private async Task SummarizeAsync(FeedItem item)
    {
        if (_userId is not { } uid || !_summarizing.Add(item.Link)) return;

        _summaries.Remove(item.Link);
        try
        {
            var result = await Ai.SummarizeItemAsync(item, $"user:{uid}");
            _summaries[item.Link] = result.Ok
                ? (result.Summary!.Text, false)
                : (result.Message ?? "Couldn't summarize this item.", true);
        }
        catch (Exception ex)
        {
            // An unhandled exception in an event handler ends the whole circuit; a failed summary must not.
            Log.LogWarning(ex, "Summarizing {Link} failed", item.Link);
            _summaries[item.Link] = ("Couldn't summarize this item right now.", true);
        }
        finally
        {
            _summarizing.Remove(item.Link);
        }
    }

    private void Toggle(FeedItem item) => Reading.ToggleBookmark(item);

    private void ToggleRead(FeedItem item) => Reading.ToggleRead(item);

    /// <summary>Opening an item (whole-card click or the title link) marks it read - unlike the explicit
    /// eye-icon toggle, this never flips an already-read item back to unread.</summary>
    private void MarkAsRead(FeedItem item) => Reading.EnsureRead(item);

    /// <summary>Marks every item in the current filter/search/sort view as read, not just the current page. Offers an Undo toast since this has no other confirmation step. Uses the bulk save-once methods - the naive per-item loop measured well over a minute against a ~9,000-item filtered view, blocking the whole circuit for that long.</summary>
    private void MarkAllAsRead()
    {
        var toMark = Filtered().Where(i => !Reading.IsRead(i.Link)).ToList();
        if (toMark.Count == 0) return;

        Reading.EnsureReadBulk(toMark);

        Toasts.ShowWithAction($"Marked {toMark.Count} item(s) as read", "Undo", async () =>
        {
            Reading.MarkUnreadBulk(toMark.Select(i => i.Link));
            await InvokeAsync(StateHasChanged);
        });
    }

    private void ClearAllFilters()
    {
        _search = "";
        _filter = "Unread";
        _category = "";
        _contentType = "";
        _level = "";
        _sources.Clear();
        _sourceSearch = "";
        _tag = "";
        _dateFrom = null;
        _dateTo = null;
        _sort = "newest";
        SyncUrl();
    }

    private void MuteSource(string sourceName) => Reading.ToggleMutedSource(sourceName);

    private void ToggleExpanded(string link)
    {
        if (!_expandedLinks.Add(link))
            _expandedLinks.Remove(link);
    }

    private void ToggleComments(string link)
    {
        if (!_expandedComments.Add(link))
            _expandedComments.Remove(link);
    }

    private int GetCommentCount(FeedItem item) => _commentCounts.GetValueOrDefault(item.Link);

    /// <summary>Fetches counts for the links on the page being rendered that haven't been asked about yet, as one
    /// batched query and one re-render. It used to be one query plus one full-page re-render per visible card -
    /// 100 of each on every page load, measured against the server log.</summary>
    private void RequestCommentCounts(List<FeedItem> items)
    {
        var missing = items.Select(i => i.Link).Where(_commentCountsRequested.Add).ToList();
        if (missing.Count > 0)
            _ = LoadCommentCountsAsync(missing);
    }

    private async Task LoadCommentCountsAsync(List<string> links)
    {
        var counts = await CommentsSvc.GetCommentCountsAsync(links);
        foreach (var link in links)
            _commentCounts[link] = counts.GetValueOrDefault(link);
        await InvokeAsync(StateHasChanged);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        Reading.TouchNewsVisit(); // now that _sinceVisit is already committed to this render, safe to mark the visit
        _dotNetRef = DotNetObjectReference.Create(this);
        try
        {
            await JS.InvokeVoidAsync("aipulseKeyboard.register", _dotNetRef);

            _prefs = await JS.InvokeAsync<IJSObjectReference>("import", "./js/feed-prefs.js");
            await _prefs.InvokeVoidAsync("trackStickyOffset");
            if (string.IsNullOrWhiteSpace(ViewParam) && await _prefs.InvokeAsync<string?>("get", ContentUi.DensityStorageKey) is { Length: > 0 } saved
                && ContentUi.ParseDensity(saved, _density) != _density)
            {
                _density = ContentUi.ParseDensity(saved, _density);
                StateHasChanged();
            }

            if (!_pageSizeChosen && await JS.InvokeAsync<bool>("aipulseKeyboard.isWideViewport"))
            {
                _pageSize = WidePageSize;
                StateHasChanged();
            }
        }
        catch { /* circuit may already be gone */ }
    }

    private void OnPageSizeChanged(int size)
    {
        _pageSize = size;
        _pageSizeChosen = true;
    }

    [JSInvokable]
    public async Task HandleKey(string key)
    {
        if (_visibleItems.Count == 0 && key is not ("?" or "Escape" or "r")) return;

        switch (key)
        {
            case "r":
                if (!_loading)
                    _ = Load(true);
                break;
            case "j":
                _focusedIndex = Math.Min(_focusedIndex + 1, _visibleItems.Count - 1);
                await JS.InvokeVoidAsync("aipulseKeyboard.scrollToFocused", _focusedIndex);
                break;
            case "k":
                _focusedIndex = _focusedIndex < 0 ? 0 : Math.Max(_focusedIndex - 1, 0);
                await JS.InvokeVoidAsync("aipulseKeyboard.scrollToFocused", _focusedIndex);
                break;
            case "o":
            case "Enter":
                if (_focusedIndex >= 0 && _focusedIndex < _visibleItems.Count)
                {
                    var opened = _visibleItems[_focusedIndex];
                    MarkAsRead(opened);
                    await JS.InvokeVoidAsync("aipulseKeyboard.openLink", opened.Link);
                }
                break;
            case "m":
                if (_focusedIndex >= 0 && _focusedIndex < _visibleItems.Count)
                    ToggleRead(_visibleItems[_focusedIndex]);
                break;
            case "b":
                if (_focusedIndex >= 0 && _focusedIndex < _visibleItems.Count)
                    Toggle(_visibleItems[_focusedIndex]);
                break;
            case "?":
                _showShortcutsHelp = !_showShortcutsHelp;
                break;
            case "Escape":
                _showShortcutsHelp = false;
                _showFilters = false;
                _focusedIndex = -1;
                break;
        }
        StateHasChanged();
    }

    public async ValueTask DisposeAsync()
    {
        Feeds.PartialProgress -= OnPartialProgress;
        Feeds.CacheUpdated -= OnCacheUpdated;
        if (_prefs is not null)
        {
            try { await _prefs.DisposeAsync(); } catch { /* circuit may already be gone */ }
        }
        if (_dotNetRef is null) return;
        try { await JS.InvokeVoidAsync("aipulseKeyboard.unregister"); } catch { /* circuit may already be gone */ }
        _dotNetRef.Dispose();
    }
}
