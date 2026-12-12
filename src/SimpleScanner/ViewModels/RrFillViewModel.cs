// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Hunter;
using SimpleScanner.RadioReference;

namespace SimpleScanner.ViewModels;

/// <summary>A county of the home state, ticked to be fetched for the hunter.</summary>
public sealed partial class RrCountyChoice(int id, string name, bool home, bool on) : ObservableObject
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public bool Home { get; } = home;
    public string Title => Home ? $"{Name} (home)" : Name;
    [ObservableProperty] private bool _isOn = on;
    /// <summary>What has been fetched for it: "1,204 frequencies · 12 Dec", or nothing.</summary>
    [ObservableProperty] private string _kept = "";
}

/// <summary>
/// The Signal Hunter's fill-in from RadioReference: the counties to fetch (the home county, and any of the state the user
/// ticks), with a limit on requests, progress and a way to stop. What is fetched goes in the hunter's own file, to say whose
/// a frequency heard may be; nothing of it reaches the stored channels until the user saves a frequency from the log.
/// It uses the account the RadioReference window signs in with, when its password is kept.
/// </summary>
public sealed partial class RrFillViewModel : ObservableObject
{
    private readonly HuntStore _store;
    private readonly RrClient _client;
    private readonly Settings _settings;
    private readonly Func<string?> _findKey;
    private readonly IRrLogins _logins;
    private readonly Action? _saveSettings;
    private CancellationTokenSource? _cancel;
    private string _stateCode = "";

    public RrFillViewModel(HuntStore store, RrClient client, Settings settings, Action? saveSettings = null,
        Func<string?>? findKey = null, IRrLogins? logins = null)
    {
        _store = store;
        _client = client;
        _settings = settings;
        _saveSettings = saveSettings;
        _findKey = findKey ?? RrKey.Find;
        _logins = logins ?? RrLogins.ForThisComputer(AppFiles.Folder);
        _limit = Math.Clamp(settings.HuntRrLimit, 10, 5000);
        ShowKept();
    }

    private Settings.RrPlace Place => _settings.RadioReference ??= new Settings.RrPlace();

    [ObservableProperty] private IReadOnlyList<RrCountyChoice> _counties = [];
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private IReadOnlyList<RrCountyChoice> _shown = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _keptText = "";
    [ObservableProperty] private bool _ready;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private int _limit;

    public string FetchText => Busy ? "Stop" : "Fetch";

    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(FetchText));
    partial void OnFilterChanged(string value) => ShowCounties();
    partial void OnLimitChanged(int value)
    {
        _settings.HuntRrLimit = value;
        _saveSettings?.Invoke();
    }

    /// <summary>Signs in with the RadioReference window's kept account, and lists the home state's counties.</summary>
    public async Task OpenAsync()
    {
        if (_findKey() is not { } key)
        {
            Status = "This copy of SimpleScanner was built without RadioReference's application key, so it cannot fetch from RadioReference.";
            return;
        }
        string user = Place.Username ?? "";
        if (user.Length == 0 || _logins.Read(user) is not { Length: > 0 } password)
        {
            Status = "Sign in once in the RadioReference window (Channels, then RadioReference) with “Remember” ticked: the hunter uses that account.";
            return;
        }
        if (Place.State == 0 || Place.County == 0)
        {
            Status = "Choose your state and county (or look up your ZIP code) in the RadioReference window first: that is the home county.";
            return;
        }
        _client.Auth ??= new RrAuth(user, password, key);
        await Do("Fetching the counties of your state", async ct =>
        {
            if (Place.Country > 0)
            {
                var country = await _client.GetCountryAsync(Place.Country, ct: ct);
                _stateCode = country.States.FirstOrDefault(s => s.Id == Place.State)?.Code ?? "";
            }
            var state = await _client.GetStateAsync(Place.State, ct: ct);
            var ticked = _settings.HuntRrCounties?.ToHashSet() ?? [];
            Counties = state.Counties.OrderBy(c => c.Id != Place.County).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new RrCountyChoice(c.Id, c.Name, c.Id == Place.County, c.Id == Place.County || ticked.Contains(c.Id)))
                .ToList();
            foreach (var c in Counties) c.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RrCountyChoice.IsOn)) KeepTicks();
            };
            ShowKept();
            ShowCounties();
            Ready = true;
            Status = "Tick the counties to fetch. What was fetched in the last week costs no request.";
        });
        _store.RrHome = Place.County;
    }

    private void ShowCounties()
    {
        string f = Filter.Trim();
        Shown = f.Length == 0 ? Counties : Counties.Where(c => c.Name.Contains(f, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void KeepTicks()
    {
        _settings.HuntRrCounties = Counties.Where(c => c.IsOn && !c.Home).Select(c => c.Id).ToList();
        _saveSettings?.Invoke();
    }

    private void ShowKept()
    {
        var kept = _store.RrCounties;
        foreach (var c in Counties)
            c.Kept = kept.TryGetValue(c.Id, out var k)
                ? $"{k.Count:N0} frequenc{(k.Count == 1 ? "y" : "ies")} · {k.Fetched.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture)}{(k.Complete ? "" : " · not all")}"
                : "";
        int n = _store.RrCount;
        KeptText = kept.Count == 0 ? "Nothing fetched yet."
            : $"{n:N0} frequenc{(n == 1 ? "y" : "ies")} kept from {string.Join(", ", kept.Values.Select(v => v.Name))}.";
    }

    /// <summary>Fetch the counties ticked, or stop a fetch under way (so the button works while one runs).</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FetchAsync()
    {
        if (Busy)
        {
            _cancel?.Cancel();
            return;
        }
        var picked = Counties.Where(c => c.IsOn).ToList();
        if (picked.Count == 0)
        {
            Status = "Tick a county first";
            return;
        }
        int start = _client.Fetches, matched = 0;
        bool complete = true;
        var progress = new Progress<RrFillProgress>(p =>
        {
            Progress = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            ProgressText = $"{p.Text} · {_client.Fetches - start} of at most {Limit} requests";
        });
        await Do("Fetching", async ct =>
        {
            foreach (var county in picked)
            {
                int left = Limit - (_client.Fetches - start);
                if (left <= 0)
                {
                    complete = false;
                    break;
                }
                var result = await RrFill.CountyAsync(_client, county.Id, _stateCode, left, progress, ct);
                _store.KeepRr(result);
                complete &= result.Complete;
                ShowKept();
            }
            matched = _store.Hits.Count(h => h.RrMatch is not null);
        });
        ShowKept();
        Progress = 0;
        ProgressText = "";
        if (Status.Length > 0) return;              // stopped, or refused: Do said why
        int used = _client.Fetches - start;
        Status = $"Done: {used} request{(used == 1 ? "" : "s")}. {matched} frequenc{(matched == 1 ? "y" : "ies")} of the log {(matched == 1 ? "has" : "have")} a match."
                 + (complete ? "" : " The request limit was reached before everything was fetched: Fetch again to carry on (what is kept costs nothing).");
    }

    /// <summary>Forget what was fetched for the counties ticked.</summary>
    [RelayCommand]
    private void Forget()
    {
        var picked = Counties.Where(c => c.IsOn && _store.RrCounties.ContainsKey(c.Id)).ToList();
        foreach (var c in picked) _store.ForgetRr(c.Id);
        ShowKept();
        Status = picked.Count == 0 ? "Nothing is kept for the counties ticked" : $"Forgot what was fetched for {string.Join(", ", picked.Select(c => c.Name))}";
    }

    private async Task Do(string what, Func<CancellationToken, Task> work)
    {
        _cancel = new CancellationTokenSource();
        Busy = true;
        Status = "";
        ProgressText = what + "…";
        try { await work(_cancel.Token); }
        catch (OperationCanceledException) { Status = "Stopped. Fetch again to carry on: what was fetched in the last week costs no request."; }
        catch (RrException e) { Status = e.Message; }
        // The window closed mid-fetch and took the connection with it: nothing to say, nobody to say it to.
        catch (Exception) when (_cancel?.IsCancellationRequested == true) { }
        finally
        {
            Busy = false;
            _cancel.Dispose();
            _cancel = null;
        }
    }

    /// <summary>The window closes: a fetch under way stops.</summary>
    public void Close() => _cancel?.Cancel();
}
