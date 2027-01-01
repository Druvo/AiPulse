// Code-behind for Explore.razor: the page's state and handlers. Members that contain Razor inline templates (@<...>) stay in the .razor file.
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

public partial class Explore
{
    [SupplyParameterFromQuery(Name = "tab")]

    public string? TabParam { get; set; }

    private static readonly HashSet<string> ValidSections = new() { "models", "benchmarks", "github", "try" };

    private static readonly (string Key, string Label, string Icon)[] Sections =
    {
        ("github", "GitHub Trending", "code"),
        ("models", "Models & Datasets", "sparkle"),
        ("try", "Try a Model", "play"),
        ("benchmarks", "Benchmarks", "activity"),
    };

    [CascadingParameter] private Task<AuthenticationState>? AuthState { get; set; }

    /// <summary>"Try a Model" talks to the host's own Ollama (installed models, pull, delete) and shows the host's RAM/GPU/disk, so it is
    /// an operator tool: only signed-in admins ever see it or can reach its actions. Everyone else gets the public tabs only.</summary>
    private bool _isAdmin;

    /// <summary>Forcing a refresh spends the server's quota with Hugging Face and GitHub, so anonymous visitors only ever read the cache.</summary>
    private bool _signedIn;

    private IEnumerable<(string Key, string Label, string Icon)> VisibleSections =>
        (Kb.Packs.AiEnabled ? Sections : Sections.Where(s => s.Key == "github")).Where(s => s.Key != "try" || _isAdmin);

    private string _section = "github";

    private bool _modelsLoading = true;

    private bool _reposLoading = true;

    private bool _developersLoading = true;

    private bool _ggufLoading = true;

    private List<TrendingModel> _models = new();

    private List<TrendingDataset> _datasets = new();

    private List<TrendingRepo> _repos = new();

    private List<TrendingDeveloper> _developers = new();

    private int _modelPage = 1;

    private int _modelPageSize = 20;

    private int _datasetPage = 1;

    private int _datasetPageSize = 20;

    private int _repoPage = 1;

    private int _repoPageSize = 20;

    private int _devPage = 1;

    private int _devPageSize = 20;

    private int _ggufPage = 1;

    private int _ggufPageSize = 10;

    private readonly HashSet<string> _expandedModels = new();

    private readonly HashSet<string> _expandedDatasets = new();

    private string _hfQuery = "";

    private string _hfActiveQuery = "";

    private bool _hfSearching;

    private string _repoQuery = "";

    private string _repoActiveQuery = "";

    private bool _repoSearching;

    private string _since = "daily";

    private DateOnly? _historyDate;

    private bool _showHistoryCalendar;

    private bool _ollamaChecked;

    private bool _ollamaRunning;

    private bool _refreshingInstalled;

    private List<OllamaModel> _installedModels = new();

    private List<ModelUsageRecord> _recentlyUsed = new();

    private string? _pullingModel;

    private OllamaPullProgress? _pullProgress;

    private List<TrendingModel> _ggufModels = new();

    private string _ggufQuery = "";

    private string _ggufActiveQuery = "";

    private bool _ggufSearching;

    private double? _ramGb;

    private double? _vramGb;

    private string? _gpuName;

    private string _storagePath = "";

    private double? _storageFreeGb;

    protected override async Task OnInitializedAsync()
    {
        var user = AuthState is null ? null : (await AuthState).User;
        _isAdmin = user?.IsInRole("Admin") == true;
        _signedIn = user?.Identity?.IsAuthenticated == true;

        if (TabParam is not null && ValidSections.Contains(TabParam) && (Kb.Packs.AiEnabled || TabParam == "github") && (TabParam != "try" || _isAdmin))
            _section = TabParam;

        if (_isAdmin)
        {
            (_ramGb, _vramGb, _gpuName) = SystemInfo.Detect();
            (_storagePath, _storageFreeGb) = SystemInfo.DetectOllamaStorage();
        }

        // Each data source loads and renders independently - a slow/unreachable one (Hugging Face and
        // GitHub are both third parties outside our control) no longer blocks the whole page behind one
        // shared "Loading..." gate; every panel shows its own state instead.
        _ = LoadModelsAsync();
        _ = LoadReposAsync();
        _ = LoadDevelopersAsync();
        if (_isAdmin)
        {
            _ = LoadGgufAsync();   // only the Try a Model tab uses these
            _ = CheckOllama();
        }
    }

    private async Task LoadModelsAsync(bool force = false)
    {
        _modelsLoading = true;
        StateHasChanged();
        try { (_models, _datasets) = await HuggingFace.GetTrendingAsync(force && _signedIn); }
        finally { _modelsLoading = false; StateHasChanged(); }
    }

    private async Task LoadReposAsync(bool force = false)
    {
        _reposLoading = true;
        StateHasChanged();
        try { _repos = await GitHubTrending.GetTrendingReposAsync(_since, force && _signedIn); }
        finally { _reposLoading = false; StateHasChanged(); }
    }

    private async Task LoadDevelopersAsync(bool force = false)
    {
        _developersLoading = true;
        StateHasChanged();
        try { _developers = await GitHubTrending.GetTrendingDevelopersAsync(_since, force && _signedIn); }
        finally { _developersLoading = false; StateHasChanged(); }
    }

    private async Task LoadGgufAsync(bool force = false)
    {
        _ggufLoading = true;
        StateHasChanged();
        try { _ggufModels = await HuggingFace.GetTrendingGgufAsync(force && _signedIn); }
        finally { _ggufLoading = false; StateHasChanged(); }
    }

    private string LastUpdatedLabel(DateTimeOffset? at) =>
        at is null ? "never fetched yet" : $"updated {at.Value.ToLocalTime():g}";

    private void ToggleModelExpanded(string id)
    {
        if (!_expandedModels.Remove(id)) _expandedModels.Add(id);
    }

    private void ToggleDatasetExpanded(string id)
    {
        if (!_expandedDatasets.Remove(id)) _expandedDatasets.Add(id);
    }

    private async Task CopySnippet(string text) => await JS.InvokeVoidAsync("copyText", text);

    /// <summary>
    /// A few concrete ways to actually use a trending model, since the Hub API only gives us metadata,
    /// not a runnable environment - these are the same code paths Hugging Face's own model card shows,
    /// generated from data we already have (id, library, pipeline tag) rather than an extra API call.
    /// </summary>
    private static List<(string Label, string Snippet)> ModelSnippets(TrendingModel m)
    {
        var snippets = new List<(string, string)>();

        if (string.IsNullOrWhiteSpace(m.LibraryName) || m.LibraryName == "transformers")
        {
            var cls = m.PipelineTag switch
            {
                "text-generation" or "text2text-generation" or "conversational" => "AutoModelForCausalLM",
                _ => "AutoModel"
            };
            snippets.Add(("Python (🤗 transformers)",
                $"pip install transformers\n\nfrom transformers import {cls}, AutoTokenizer\n\nmodel = {cls}.from_pretrained(\"{m.Id}\")\ntokenizer = AutoTokenizer.from_pretrained(\"{m.Id}\")"));
        }

        snippets.Add(("Run locally via Ollama",
            $"# Works if this repo includes GGUF weights - Ollama will say so if it doesn't\nollama run hf.co/{m.Id}"));

        snippets.Add(("Hosted Inference API (cURL)",
            $"curl https://api-inference.huggingface.co/models/{m.Id} \\\n  -H \"Authorization: Bearer $HF_TOKEN\" \\\n  -d '{{\"inputs\": \"Hello, world!\"}}'"));

        return snippets;
    }

    private static string DatasetSnippet(TrendingDataset d) =>
        $"pip install datasets\n\nfrom datasets import load_dataset\n\ndataset = load_dataset(\"{d.Id}\")";

    private bool StorageIsTight() => _storageFreeGb is not null && _storageFreeGb.Value < 45;

    private void SetSection(string section)
    {
        if (section == "try" && !_isAdmin) return;
        _section = section;
        Nav.NavigateTo($"explore?tab={section}", replace: true);
    }

    private async Task SearchHuggingFace()
    {
        if (string.IsNullOrWhiteSpace(_hfQuery)) return;
        _hfSearching = true;
        StateHasChanged();
        try
        {
            _hfActiveQuery = _hfQuery.Trim();
            (_models, _datasets) = await HuggingFace.SearchAsync(_hfActiveQuery);
        }
        finally
        {
            _hfSearching = false;
        }
    }

    private async Task ClearHuggingFaceSearch()
    {
        _hfQuery = "";
        _hfActiveQuery = "";
        (_models, _datasets) = await HuggingFace.GetTrendingAsync();
    }

    private async Task SearchRepos()
    {
        if (string.IsNullOrWhiteSpace(_repoQuery)) return;
        _historyDate = null; // keyword search always hits the live Search API, so leave history browsing
        _repoSearching = true;
        StateHasChanged();
        try
        {
            _repoActiveQuery = _repoQuery.Trim();
            _repos = await GitHubTrending.SearchAsync(_repoActiveQuery);
        }
        finally
        {
            _repoSearching = false;
        }
    }

    private async Task ClearRepoSearch()
    {
        _repoQuery = "";
        _repoActiveQuery = "";
        _repos = _historyDate is not null
            ? (RepoHistory.GetSnapshot(_historyDate.Value, _since) ?? Array.Empty<TrendingRepo>()).ToList()
            : await GitHubTrending.GetTrendingReposAsync(_since);
    }

    private Task OnSinceChanged(ChangeEventArgs e)
    {
        _since = e.Value?.ToString() ?? "daily";
        _repoPage = 1;
        _devPage = 1;

        var tasks = new List<Task> { LoadDevelopersAsync() };
        if (_historyDate is not null)
            _repos = (RepoHistory.GetSnapshot(_historyDate.Value, _since) ?? Array.Empty<TrendingRepo>()).ToList();
        else if (string.IsNullOrWhiteSpace(_repoActiveQuery))
            tasks.Add(LoadReposAsync());
        return Task.WhenAll(tasks);
    }

    private Task OnHistoryDatePicked((DateOnly Start, DateOnly End) range)
    {
        _historyDate = range.Start;
        _repoQuery = "";
        _repoActiveQuery = "";
        _repoPage = 1;
        _repos = (RepoHistory.GetSnapshot(_historyDate.Value, _since) ?? Array.Empty<TrendingRepo>()).ToList();
        return Task.CompletedTask;
    }

    private async Task BackToLiveRepos()
    {
        _historyDate = null;
        _repoPage = 1;
        await LoadReposAsync();
    }

    private async Task SearchGguf()
    {
        if (string.IsNullOrWhiteSpace(_ggufQuery)) return;
        _ggufSearching = true;
        StateHasChanged();
        try
        {
            _ggufActiveQuery = _ggufQuery.Trim();
            _ggufModels = await HuggingFace.SearchGgufAsync(_ggufActiveQuery);
        }
        finally
        {
            _ggufSearching = false;
        }
    }

    private async Task ClearGgufSearch()
    {
        _ggufQuery = "";
        _ggufActiveQuery = "";
        _ggufModels = await HuggingFace.GetTrendingGgufAsync();
    }

    private async Task CheckOllama()
    {
        _ollamaRunning = await Ollama.IsRunningAsync();
        _ollamaChecked = true;
        if (_ollamaRunning)
        {
            _installedModels = await Ollama.GetInstalledModelsAsync();
            _recentlyUsed = await ModelUsage.GetRecentAsync();
        }
        StateHasChanged();
    }

    private async Task RefreshInstalled()
    {
        _refreshingInstalled = true;
        StateHasChanged();
        try
        {
            _installedModels = await Ollama.GetInstalledModelsAsync();
        }
        finally
        {
            _refreshingInstalled = false;
        }
    }

    private string TotalInstalledSize() =>
        (_installedModels.Sum(m => m.SizeBytes) / 1_000_000_000.0).ToString("0.#");

    private List<ModelUsageRecord> PreviouslyUsed() =>
        _recentlyUsed
            .Where(u => !_installedModels.Any(im =>
                im.Name.Equals(u.Slug, StringComparison.OrdinalIgnoreCase) ||
                im.Name.StartsWith(u.Slug + ":", StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>Ollama's pull name from a model-directory entry's Ollama library URL, e.g. ".../library/llama3.3" -> "llama3.3".</summary>
    private static string? OllamaSlug(string? ollamaUrl) =>
        string.IsNullOrWhiteSpace(ollamaUrl) ? null : ollamaUrl.TrimEnd('/').Split('/').LastOrDefault();

    private async Task PullModel(string slug)
    {
        if (!_isAdmin) return;
        _pullingModel = slug;
        _pullProgress = null;
        StateHasChanged();
        try
        {
            await Ollama.PullModelAsync(slug, progress =>
            {
                _pullProgress = progress;
                StateHasChanged();
                return Task.CompletedTask;
            });
            _installedModels = await Ollama.GetInstalledModelsAsync();
            await ModelUsage.RecordUsageAsync(slug);
            _recentlyUsed = await ModelUsage.GetRecentAsync();
        }
        finally
        {
            _pullingModel = null;
            StateHasChanged();
        }
    }

    private async Task RemoveModel(string name)
    {
        if (!_isAdmin) return;
        await Ollama.DeleteModelAsync(name);
        _installedModels = await Ollama.GetInstalledModelsAsync();
    }
}
