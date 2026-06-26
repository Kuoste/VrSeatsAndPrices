using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VrSeats.Core.Capture;

namespace VrSeats.Host;

/// <summary>
/// Capture harness: a real (WAF-cleared) browser pointed at vr.fi that records every JSON
/// response the page fetches. Use it to discover the price-calendar / seat-map APIs, then
/// graduate those into typed clients in VrSeats.Core.
/// </summary>
public sealed class Form1 : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill };
    private readonly ListBox _log = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft };

    private CaptureLog? _capture;
    private readonly string _captureRoot;
    private bool _interestingOnly = true;
    private readonly string[] _args;
    private TaskCompletionSource<string>? _webMessage;

    // Seat-timeline selection UI.
    private VrSeats.Core.Digitraffic.StationDirectory? _stations;
    private DateOnly _tlDate = DateOnly.FromDateTime(DateTime.Today).AddDays(20);
    private readonly ComboBox _cboFrom = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    private readonly ComboBox _cboTo = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    private readonly ComboBox _cboTrain = new() { Width = 185, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _btnDate = new() { Width = 150, Height = 24, TextAlign = ContentAlignment.MiddleCenter };
    // Latched from the live vr.fi page so "Use vr.fi selection" can read what you picked there.
    private string? _lastSearchUrl;
    private string? _lastLegKey;
    private static readonly System.Globalization.CultureInfo Fi = System.Globalization.CultureInfo.GetCultureInfo("fi-FI");

    /// <summary>One direct-train entry in the train dropdown (label for display, train number for use).</summary>
    private sealed record TrainItem(string Train, string Label) { public override string ToString() => Label; }

    public Form1(string[]? args = null)
    {
        _args = args ?? Array.Empty<string>();
        Text = "VrSeats — capture harness";
        Width = 1400;
        Height = 900;
        StartPosition = FormStartPosition.CenterScreen;

        _captureRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VrSeats", "captures");
        Directory.CreateDirectory(_captureRoot);

        BuildLayout();
        Load += async (_, _) => await InitWebViewAsync();
    }

    private void BuildLayout()
    {
        // Top toolbar: address bar + Go.
        var go = new Button { Text = "Go", Dock = DockStyle.Right, Width = 50 };
        go.Click += (_, _) => Navigate(_address.Text);
        _address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(_address.Text); } };
        var toolbar = new Panel { Dock = DockStyle.Top, Height = 28 };
        toolbar.Controls.Add(_address);
        toolbar.Controls.Add(go);

        // Seat-timeline bar: type station names (autocomplete), pick a date (Monday-first calendar
        // + arrows), choose from the live train list — or pull it all from the vr.fi page.
        var tlMajor = new CheckBox { Text = "Major stops only", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
        var tlWagon = new CheckBox { Text = "Wagon map", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
        var btnSwap = new Button { Text = "⇄", Width = 30, Height = 24, Margin = new Padding(2, 3, 2, 3) };
        var btnPrev = new Button { Text = "◀", Width = 30, Height = 24 };
        var btnNext = new Button { Text = "▶", Width = 30, Height = 24 };
        var btnFromVr = new Button { Text = "Use vr.fi selection", Width = 130, Height = 24 };
        var tlBtn = new Button { Text = "Build seat timeline", Width = 130, Height = 24 };
        // Price-calendar box: its own group with night-cabins toggle + optional dep/arr windows.
        var tlCabins = new CheckBox { Text = "Night cabins", AutoSize = true, Left = 300, Top = 20 };
        var btnPrices = new Button { Text = "Build", Width = 96, Height = 24, Left = 418, Top = 15 };
        TextBox TimeBox(int x, string ph) => new() { Width = 46, Left = x, Top = 16, PlaceholderText = ph };
        var depAfter = TimeBox(40, "06:00"); var depBefore = TimeBox(98, "23:59");
        var arrAfter = TimeBox(186, "00:00"); var arrBy = TimeBox(244, "23:00");
        var priceBox = new GroupBox { Text = "Price calendar", Width = 524, Height = 46, Margin = new Padding(12, 0, 2, 2) };
        priceBox.Controls.Add(new Label { Text = "Dep", AutoSize = true, Left = 8, Top = 19 });
        priceBox.Controls.Add(new Label { Text = "–", AutoSize = true, Left = 88, Top = 19 });
        priceBox.Controls.Add(new Label { Text = "Arr", AutoSize = true, Left = 156, Top = 19 });
        priceBox.Controls.Add(new Label { Text = "–", AutoSize = true, Left = 234, Top = 19 });
        priceBox.Controls.AddRange(new Control[] { depAfter, depBefore, arrAfter, arrBy, tlCabins, btnPrices });

        var tlBar = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(2, 6, 2, 4) };
        void Lbl(string t) => tlBar.Controls.Add(new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 8, 1, 0) });
        Lbl("From"); tlBar.Controls.Add(_cboFrom);
        tlBar.Controls.Add(btnSwap);
        Lbl("To"); tlBar.Controls.Add(_cboTo);
        Lbl("Date"); tlBar.Controls.Add(btnPrev); tlBar.Controls.Add(_btnDate); tlBar.Controls.Add(btnNext);
        Lbl("Train"); tlBar.Controls.Add(_cboTrain);
        tlBar.Controls.Add(tlMajor); tlBar.Controls.Add(tlWagon);
        tlBar.Controls.Add(btnFromVr); tlBar.Controls.Add(tlBtn);
        tlBar.Controls.Add(priceBox);

        UpdateDateButton();
        _btnDate.Click += (_, _) => ShowCalendarPopup(_btnDate);
        btnPrev.Click += async (_, _) => { _tlDate = _tlDate.AddDays(-1); UpdateDateButton(); await RefreshTrainsAsync(); };
        btnNext.Click += async (_, _) => { _tlDate = _tlDate.AddDays(1); UpdateDateButton(); await RefreshTrainsAsync(); };
        _cboFrom.SelectedIndexChanged += async (_, _) => await RefreshTrainsAsync();
        _cboTo.SelectedIndexChanged += async (_, _) => await RefreshTrainsAsync();
        _cboFrom.Leave += async (_, _) => await RefreshTrainsAsync();
        _cboTo.Leave += async (_, _) => await RefreshTrainsAsync();
        btnSwap.Click += async (_, _) =>
        {
            (_cboFrom.Text, _cboTo.Text) = (_cboTo.Text, _cboFrom.Text);
            await RefreshTrainsAsync();
        };
        // When a specific train is chosen, surface its stations at the top of From/To.
        _cboTrain.SelectedIndexChanged += async (_, _) => { if (!_refreshing) await SetRouteStationsAsync(); };

        btnFromVr.Click += async (_, _) =>
        {
            if (!ApplyVrSelection()) { _status.Text = "No vr.fi search captured yet — search on the page first."; return; }
            await RefreshTrainsAsync();
        };

        tlBtn.Click += async (_, _) =>
        {
            tlBtn.Enabled = false;
            try
            {
                string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
                string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
                if (from == null || to == null) { _status.Text = "Pick valid From and To stations."; return; }
                string? train = (_cboTrain.SelectedItem as TrainItem) is { Train.Length: > 0 } ti ? ti.Train : null;

                var m = await BuildOccupancyAsync(from, to, _tlDate, train,
                    msg => BeginInvoke(() => _status.Text = msg), tlMajor.Checked);
                string fromName = _stations?.NameFor(from) ?? from, toName = _stations?.NameFor(to) ?? to;
                string title = $"Seat occupancy — {fromName}→{toName} {_tlDate:yyyy-MM-dd}" + (train != null ? $" (train {train})" : "");
                if (tlWagon.Checked && m.Coaches.Count > 0)
                {
                    _status.Text = "Drawing wagon map…";
                    using var store = new VrSeats.Core.Seats.FloorplanStore();
                    var names = _stations?.Stations.GroupBy(s => s.ShortCode).ToDictionary(g => g.Key, g => g.First().Name);
                    var html = await VrSeats.Core.Seats.WagonMapHtml.ComposeAsync(m, store, title, names);
                    await WagonMapView.ShowAsync(html, title);
                }
                else
                {
                    new OccupancyView(m, title).Show();
                }
                _status.Text = $"Timeline ready: {m.Seats.Count} seats × {m.SegmentCount} segments, {m.Coaches.Count} coaches.";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Seat timeline failed"); _status.Text = "timeline error: " + ex.Message; }
            finally { tlBtn.Enabled = true; }
        };

        btnPrices.Click += async (_, _) =>
        {
            btnPrices.Enabled = false;
            try
            {
                string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
                string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
                if (from == null || to == null) { _status.Text = "Pick valid From and To stations."; return; }

                var start = _tlDate;
                var end = _tlDate.AddMonths(2).AddDays(-1); // ~2 months from the selected date
                var scope = tlCabins.Checked ? VrSeats.Core.Vr.JourneyScope.OnlyBedCabins : VrSeats.Core.Vr.JourneyScope.All;
                int total = end.DayNumber - start.DayNumber + 1, done = 0;

                // Optional departure/arrival windows so "cheapest" ignores trains you wouldn't take.
                var filter = new VrSeats.Core.Vr.ScheduleFilter
                {
                    DepartAfter = ParseTimeOrNull(depAfter.Text),
                    DepartBefore = ParseTimeOrNull(depBefore.Text),
                    ArriveAfter = ParseTimeOrNull(arrAfter.Text),
                    ArriveBy = ParseTimeOrNull(arrBy.Text),
                };
                bool hasFilter = filter.DepartAfter != null || filter.DepartBefore != null ||
                                 filter.ArriveAfter != null || filter.ArriveBy != null;

                using var vr = new VrSeats.Core.Vr.VrClient();
                var svc = new VrSeats.Core.Pricing.PriceCalendarService(vr);
                var progress = new Progress<VrSeats.Core.Pricing.PriceCalendarService.DayResult>(
                    _ => { done++; if (done % 5 == 0 || done == total) _status.Text = $"Price calendar… {done}/{total} days"; });
                _status.Text = $"Building price calendar {from}→{to} {start:yyyy-MM-dd}…{end:yyyy-MM-dd}…";
                var results = await svc.BuildResultsAsync(from, to, start, end, scope, hasFilter ? filter.AsPredicate() : null, progress);

                var cal = new VrSeats.Core.Pricing.PriceCalendar(from, to);
                cal.Merge(results.Select(r => r.Price));

                // Per-day train list (cheapest first) for the hover popover.
                var dayTrains = results
                    .Where(r => r.Matching.Count > 0)
                    .ToDictionary(
                        r => r.Date,
                        r => (IReadOnlyList<VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain>)r.Matching
                            .OrderBy(o => o.TotalPrice)
                            .Select(o =>
                            {
                                var leg = o.Legs[0];
                                string lbl = $"{o.DepartureTime:HH:mm}→{o.ArrivalTime:HH:mm}  {leg.TrainType}{leg.TrainNumber}"
                                             + (o.Legs.Count > 1 ? "+" : "");
                                return new VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain(lbl, o.TotalPrice ?? 0m);
                            }).ToList());

                string fromName = _stations?.NameFor(from) ?? from, toName = _stations?.NameFor(to) ?? to;
                string title = $"Price calendar — {fromName}→{toName}"
                    + (tlCabins.Checked ? " (night cabins)" : "")
                    + (hasFilter ? $" · dep {Win(depAfter.Text, depBefore.Text)} arr {Win(arrAfter.Text, arrBy.Text)}" : "");
                var html = VrSeats.Core.Pricing.PriceCalendarHtml.Compose(cal, title, dayTrains);
                await PriceCalendarView.ShowAsync(html, title, d =>
                {
                    _tlDate = d; UpdateDateButton(); _ = RefreshTrainsAsync();
                    _status.Text = $"Date set to {_tlDate:ddd d.M.yyyy} from price calendar.";
                });
                _status.Text = $"Price calendar ready: {cal.Days.Count(x => x.Available)} priced days.";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Price calendar failed"); _status.Text = "price error: " + ex.Message; }
            finally { btnPrices.Enabled = true; }
        };

        // Right side: capture log + controls.
        var onlyInteresting = new CheckBox { Text = "Interesting only", Checked = true, Dock = DockStyle.Top, Height = 24 };
        onlyInteresting.CheckedChanged += (_, _) => _interestingOnly = onlyInteresting.Checked;
        var openFolder = new Button { Text = "Open capture folder", Dock = DockStyle.Top, Height = 28 };
        openFolder.Click += (_, _) => { if (_capture != null) OpenInExplorer(_capture.SessionDir); };
        var clear = new Button { Text = "Clear list", Dock = DockStyle.Top, Height = 28 };
        clear.Click += (_, _) => _log.Items.Clear();
        _log.DoubleClick += (_, _) => ShowSelectedBody();

        var rightHeader = new Label { Text = "Captured JSON responses (double-click to view)", Dock = DockStyle.Top, Height = 22 };
        var rightPanel = new Panel { Dock = DockStyle.Fill };
        rightPanel.Controls.Add(_log);
        rightPanel.Controls.Add(rightHeader);
        rightPanel.Controls.Add(clear);
        rightPanel.Controls.Add(openFolder);
        rightPanel.Controls.Add(onlyInteresting);

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_web);
        split.Panel2.Controls.Add(rightPanel);

        Controls.Add(split);
        Controls.Add(tlBar);
        Controls.Add(toolbar);
        Controls.Add(_status);
        // SplitterDistance must be set after the control is sized.
        Shown += (_, _) => { try { split.SplitterDistance = ClientSize.Width - 430; } catch { } };
    }

    private static string? Up(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();

    private static TimeOnly? ParseTimeOrNull(string? s) => TimeOnly.TryParse(s, out var t) ? t : null;

    private static string Win(string a, string b) => $"{(string.IsNullOrWhiteSpace(a) ? "·" : a)}–{(string.IsNullOrWhiteSpace(b) ? "·" : b)}";

    private void UpdateDateButton() => _btnDate.Text = _tlDate.ToDateTime(TimeOnly.MinValue).ToString("ddd d.M.yyyy", Fi);

    /// <summary>Drops a Monday-first month calendar under the date button.</summary>
    private void ShowCalendarPopup(Control anchor)
    {
        var cal = new MonthCalendar
        {
            FirstDayOfWeek = Day.Monday,
            MaxSelectionCount = 1,
            SelectionStart = _tlDate.ToDateTime(TimeOnly.MinValue),
        };
        var pop = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false, TopMost = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        pop.Controls.Add(cal);
        pop.Location = anchor.PointToScreen(new Point(0, anchor.Height));
        cal.DateSelected += async (_, e) =>
        {
            _tlDate = DateOnly.FromDateTime(e.Start);
            UpdateDateButton();
            pop.Close();
            await RefreshTrainsAsync();
        };
        pop.Deactivate += (_, _) => pop.Close();
        pop.Show(this);
    }

    private const string StationSep = "──────────";

    /// <summary>Loads the station list and seeds the From/To autocomplete combos.</summary>
    private async Task PopulateStationsAsync()
    {
        try
        {
            _stations = await VrSeats.Core.Digitraffic.StationDirectory.LoadAsync();
            FillStationItems(Array.Empty<string>());
            _cboFrom.Text = _stations.Stations.FirstOrDefault(s => s.ShortCode == "HKI")?.Display ?? "HKI";
            _cboTo.Text = _stations.Stations.FirstOrDefault(s => s.ShortCode == "OL")?.Display ?? "OL";
        }
        catch (Exception ex) { _status.Text = "station list error: " + ex.Message; }
    }

    /// <summary>Rebuilds the From/To item lists: the given route codes pinned on top, a separator,
    /// then every station. Preserves whatever the user has typed.</summary>
    private void FillStationItems(IReadOnlyList<string> routeCodes)
    {
        if (_stations == null) return;
        var routeDisplays = routeCodes
            .Select(c => _stations.Stations.FirstOrDefault(s => s.ShortCode == c)?.Display ?? c).ToList();
        var all = _stations.Stations.Select(s => s.Display).ToList();
        foreach (var cbo in new[] { _cboFrom, _cboTo })
        {
            var txt = cbo.Text;
            cbo.BeginUpdate();
            cbo.Items.Clear();
            foreach (var d in routeDisplays) cbo.Items.Add(d);
            if (routeDisplays.Count > 0) cbo.Items.Add(StationSep);
            foreach (var d in all) cbo.Items.Add(d);
            cbo.EndUpdate();
            cbo.Text = txt;
        }
    }

    /// <summary>On train selection, pins that train's stations to the top of From/To. Already-passed
    /// stops are dropped when the journey is today. Auto-pick restores the plain station list.</summary>
    private async Task SetRouteStationsAsync()
    {
        if ((_cboTrain.SelectedItem as TrainItem) is not { Train.Length: > 0 } item)
        {
            FillStationItems(Array.Empty<string>());
            return;
        }
        try
        {
            using var dt = new VrSeats.Core.Digitraffic.DigitrafficClient();
            var stops = await dt.GetCommercialStopTimesAsync(_tlDate, item.Train);
            bool today = _tlDate == DateOnly.FromDateTime(DateTime.Today);
            var now = DateTimeOffset.UtcNow;
            var codes = stops
                .Where(s => !today || s.Time == null || s.Time.Value.ToUniversalTime() >= now)
                .Select(s => s.Code).ToList();
            FillStationItems(codes);
            _status.Text = $"Train {item.Train}: {codes.Count} upcoming stop(s) pinned to From/To.";
        }
        catch (Exception ex) { _status.Text = "route stations error: " + ex.Message; }
    }

    private bool _refreshing;

    /// <summary>Repopulates the direct-train dropdown for the current route + date, keeping the
    /// previously chosen train selected if it still runs.</summary>
    private async Task RefreshTrainsAsync()
    {
        if (_refreshing) return;
        string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
        string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
        if (from == null || to == null || from == to) return;

        _refreshing = true;
        string? keep = _pendingTrain ?? (_cboTrain.SelectedItem as TrainItem)?.Train;
        _pendingTrain = null;
        try
        {
            using var vr = new VrSeats.Core.Vr.VrClient();
            var opts = await vr.SearchJourneyAsync(from, to, _tlDate);
            var directs = opts.Where(o => o.IsDirect).OrderBy(o => o.DepartureTime).ToList();

            _cboTrain.BeginUpdate();
            _cboTrain.Items.Clear();
            _cboTrain.Items.Add(new TrainItem("", "(auto-pick)"));
            foreach (var o in directs)
            {
                var leg = o.Legs[0];
                string price = o.TotalPrice is { } p ? $"  €{p:0.00}" : "";
                _cboTrain.Items.Add(new TrainItem(leg.TrainNumber,
                    $"{o.DepartureTime:HH:mm}→{o.ArrivalTime:HH:mm}  {leg.TrainType}{leg.TrainNumber}{price}"));
            }
            int sel = 0;
            if (keep != null)
                for (int i = 1; i < _cboTrain.Items.Count; i++)
                    if (_cboTrain.Items[i] is TrainItem t && t.Train == keep) { sel = i; break; }
            _cboTrain.SelectedIndex = sel;
            _cboTrain.EndUpdate();
            _status.Text = $"{directs.Count} direct train(s) {from}→{to} on {_tlDate:yyyy-MM-dd}.";
        }
        catch (Exception ex) { _status.Text = "train list error: " + ex.Message; }
        finally { _refreshing = false; }
    }

    /// <summary>Fills From/To/Date from the most recent vr.fi search captured on the page, and the
    /// train from the last opened wagon-map legKey. Returns false if nothing has been captured.</summary>
    private bool ApplyVrSelection()
    {
        if (_lastSearchUrl == null) return false;
        try
        {
            int ix = _lastSearchUrl.IndexOf("input=", StringComparison.Ordinal);
            if (ix < 0) return false;
            string enc = _lastSearchUrl[(ix + 6)..];
            int amp = enc.IndexOf('&'); if (amp >= 0) enc = enc[..amp];
            using var doc = System.Text.Json.JsonDocument.Parse(Uri.UnescapeDataString(enc));
            var inp = doc.RootElement.GetProperty("0");
            string from = inp.GetProperty("departureStation").GetString() ?? "";
            string to = inp.GetProperty("arrivalStation").GetString() ?? "";
            string date = inp.GetProperty("departureTime").GetString() ?? "";

            if (_stations != null)
            {
                _cboFrom.Text = _stations.Stations.FirstOrDefault(s => s.ShortCode == from)?.Display ?? from;
                _cboTo.Text = _stations.Stations.FirstOrDefault(s => s.ShortCode == to)?.Display ?? to;
            }
            else { _cboFrom.Text = from; _cboTo.Text = to; }
            if (DateOnly.TryParse(date, out var d)) { _tlDate = d; UpdateDateButton(); }

            // legKey "FROM-TO-TRAIN-departISO" → train is the third dash-separated field.
            if (_lastLegKey != null)
            {
                var parts = _lastLegKey.Split('-');
                if (parts.Length >= 3) _pendingTrain = parts[2];
            }
            _status.Text = $"From vr.fi: {from}→{to} {date}" + (_pendingTrain != null ? $" train {_pendingTrain}" : "");
            return true;
        }
        catch (Exception ex) { _status.Text = "vr.fi parse error: " + ex.Message; return false; }
    }

    private string? _pendingTrain;

    private async Task InitWebViewAsync()
    {
        _status.Text = "Initializing WebView2…";
        var userData = Path.Combine(_captureRoot, "wv2-profile");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
        await _web.EnsureCoreWebView2Async(env);

        _capture = new CaptureLog(_captureRoot);

        var core = _web.CoreWebView2;
        core.WebResourceResponseReceived += OnResponseReceived;
        core.SourceChanged += (_, _) => BeginInvoke(() => _address.Text = core.Source);
        core.WebMessageReceived += (_, e) =>
        {
            try { _webMessage?.TrySetResult(e.TryGetWebMessageAsString()); } catch { }
        };

        _status.Text = $"Ready. Capturing to: {_capture.SessionDir}";

        // Seed station autocomplete + the initial train list (independent of the browser session).
        await PopulateStationsAsync();
        await RefreshTrainsAsync();

        // CLI self-tests: `VrSeats.Host seatflow FROM TO yyyy-MM-dd`
        //                 `VrSeats.Host occupancy FROM TO yyyy-MM-dd [TRAIN]`
        if (_args.Length >= 4 && _args[0].Equals("seatflow", StringComparison.OrdinalIgnoreCase))
            core.NavigationCompleted += async (_, _) => await RunSeatFlowSelfTest(_args[1], _args[2], _args[3]);
        else if (_args.Length >= 4 && _args[0].Equals("occupancy", StringComparison.OrdinalIgnoreCase))
            core.NavigationCompleted += async (_, _) => await RunOccupancySelfTest(_args[1], _args[2], _args[3], _args.Length > 4 ? _args[4] : null);
        else if (_args.Length >= 1 && _args[0].Equals("wagonmap", StringComparison.OrdinalIgnoreCase))
            core.NavigationCompleted += async (_, _) => await RunWagonMapSelfTest();
        else if (_args.Length >= 1 && _args[0].Equals("pricecaldemo", StringComparison.OrdinalIgnoreCase))
            core.NavigationCompleted += async (_, _) => await RunPriceCalDemo();

        Navigate("https://www.vr.fi/junaliput");
    }

    /// <summary>Runs a page-context script and awaits its postMessage result (with timeout).</summary>
    private async Task<string> RunScriptAsync(string js, int timeoutSec = 45)
    {
        _webMessage = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _web.CoreWebView2.ExecuteScriptAsync(js);
        var done = await Task.WhenAny(_webMessage.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
        return done == _webMessage.Task ? _webMessage.Task.Result : "{\"error\":\"timeout\"}";
    }

    private bool _selfTestDone;

    private async Task RunSeatFlowSelfTest(string from, string to, string date)
    {
        if (_selfTestDone) return;
        _selfTestDone = true;
        try
        {
            _status.Text = $"Seat-flow self-test: {from}->{to} {date}…";
            var result = await RunScriptAsync(VrSeats.Core.Vr.SeatFlow.BuildScript(from, to, date));
            File.WriteAllText(Path.Combine(_capture!.SessionDir, $"seatflow-{from}-{to}-{date}.json"), result);
            _status.Text = "Seat-flow result: " + (result.Length > 160 ? result[..160] : result);
        }
        catch (Exception ex) { _status.Text = "seatflow error: " + ex.Message; }
    }

    /// <summary>
    /// Builds the per-segment occupancy matrix for one train and writes an ASCII chart, to validate
    /// the multi-leg driver headlessly before wiring the visual UI.
    /// </summary>
    private async Task RunOccupancySelfTest(string from, string to, string date, string? train)
    {
        if (_selfTestDone) return;
        _selfTestDone = true;
        try
        {
            var matrix = await BuildOccupancyAsync(from, to, DateOnly.Parse(date), train,
                msg => BeginInvoke(() => _status.Text = msg));
            var outFile = Path.Combine(_capture!.SessionDir, $"occupancy-{from}-{to}-{date}.txt");
            File.WriteAllText(outFile, $"{from}->{to} {date} train {train}\nstops: {string.Join(" ", matrix.Stops)}  ({matrix.Seats.Count} seats)\n\n" + matrix.ToAsciiChart(0));
            _status.Text = $"Occupancy done: {matrix.Seats.Count} seats, {matrix.SegmentCount} segments -> {Path.GetFileName(outFile)}";
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(_capture!.SessionDir, "occupancy-error.txt"), ex.ToString()); } catch { }
            _status.Text = "occupancy error: " + ex.Message;
        }
    }

    /// <summary>
    /// Fast offline check of the wagon-map renderer: builds a SYNTHETIC matrix over the real
    /// (cached) EDO floorplans and reports how many seats matched a shape and where the occupancy
    /// strips landed — validating the SVG geometry without running the live, rate-limited sale flow.
    /// </summary>
    /// <summary>Offline render check for the price calendar: synthetic prices → HTML in the main view.</summary>
    private async Task RunPriceCalDemo()
    {
        if (_selfTestDone) return;
        _selfTestDone = true;
        try
        {
            var cal = new VrSeats.Core.Pricing.PriceCalendar("HKI", "OL");
            var start = DateOnly.FromDateTime(DateTime.Today);
            var list = new List<VrSeats.Core.Pricing.DayPrice>();
            for (var d = start; d < start.AddMonths(2); d = d.AddDays(1))
            {
                decimal? price = (d.DayNumber % 11 == 0) ? null
                    : 29m + (d.DayNumber % 7) * 6m + (d.DayOfWeek == DayOfWeek.Friday ? 24m : 0m);
                list.Add(new VrSeats.Core.Pricing.DayPrice(d, price));
            }
            cal.Merge(list);

            // Sample per-day trains so the hover popover is exercised.
            var dayTrains = new Dictionary<DateOnly, IReadOnlyList<VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain>>();
            foreach (var dp in list.Where(x => x.Available))
                dayTrains[dp.Date] = new[]
                {
                    new VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain("07:12→14:05  IC51", dp.LowestPrice!.Value + 12m),
                    new VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain("12:04→18:30  IC35", dp.LowestPrice!.Value),
                    new VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain("22:09→09:14  P273+", dp.LowestPrice!.Value + 6m),
                };
            var html = VrSeats.Core.Pricing.PriceCalendarHtml.Compose(cal, "PRICE CALENDAR DEMO — Helsinki→Oulu", dayTrains);
            string dir = Path.Combine(_captureRoot, "pricecal-demo");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "calendar.html");
            await File.WriteAllTextAsync(file, html);

            var navDone = new TaskCompletionSource();
            void H(object? s, CoreWebView2NavigationCompletedEventArgs e) { _web.CoreWebView2.NavigationCompleted -= H; navDone.TrySetResult(); }
            _web.CoreWebView2.NavigationCompleted += H;
            _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
            await Task.WhenAny(navDone.Task, Task.Delay(8000));
            await Task.Delay(500);
            // Pop the hover on a priced day so the train list is visible for inspection.
            await _web.CoreWebView2.ExecuteScriptAsync(
                "(function(){var t=document.querySelector('td.day[data-date]');" +
                "if(t)t.dispatchEvent(new MouseEvent('mouseenter'));})();");
            _status.Text = "price calendar demo rendered.";
        }
        catch (Exception ex) { _status.Text = "pricecaldemo error: " + ex.Message; }
    }

    private async Task RunWagonMapSelfTest()
    {
        if (_selfTestDone) return;
        _selfTestDone = true;
        try
        {
            _status.Text = "Wagon-map self-test: fetching floorplans…";
            using var store = new VrSeats.Core.Seats.FloorplanStore();
            var down = await store.GetAsync("EDO", "down");
            var up = await store.GetAsync("EDO", "up");
            if (down == null) { _status.Text = "self-test: EDO_down.svg unavailable"; return; }

            // Real seat numbers per deck, parsed straight from the SVGs.
            int[] Nums(string? svg) => svg == null ? Array.Empty<int>()
                : System.Text.RegularExpressions.Regex.Matches(svg, "id=\"seat_(\\d+)\"")
                    .Select(m => int.Parse(m.Groups[1].Value)).Distinct().OrderBy(n => n).ToArray();
            var floor1 = Nums(down);
            var floor2 = Nums(up);

            var matrix = new VrSeats.Core.Seats.OccupancyMatrix(new[] { "HKI", "TPE", "OL" });
            matrix.SetCoaches(new[] { new VrSeats.Core.Seats.CoachInfo(1, "EDO", up == null ? 1 : 2, 1) });
            // Vary occupancy: alternate seats taken on seg0, every third on seg1.
            void Add(int floor, int[] nums)
            {
                int k = 0;
                foreach (var n in nums)
                {
                    var info = new VrSeats.Core.Seats.SeatInfo(new VrSeats.Core.Seats.SeatKey(1, floor, n), "ECO_CLASS_SEAT", "WINDOW", false);
                    var seg0 = new[] { new VrSeats.Core.Seats.SeatStatus(info, k % 2 != 0) }; // bookable=false → taken
                    var seg1 = new[] { new VrSeats.Core.Seats.SeatStatus(info, k % 3 != 0) };
                    matrix.ApplySegment(0, seg0);
                    matrix.ApplySegment(1, seg1);
                    k++;
                }
            }
            Add(1, floor1);
            if (up != null) Add(2, floor2);

            var demoNames = new Dictionary<string, string> { ["HKI"] = "Helsinki", ["TPE"] = "Tampere", ["OL"] = "Oulu" };
            var html = await VrSeats.Core.Seats.WagonMapHtml.ComposeAsync(matrix, store, "WAGON-MAP SELF-TEST EDO", demoNames);
            string dir = Path.Combine(_captureRoot, "wagonmap-selftest");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "map.html");
            await File.WriteAllTextAsync(file, html);

            var navDone = new TaskCompletionSource();
            void H(object? s, CoreWebView2NavigationCompletedEventArgs e) { _web.CoreWebView2.NavigationCompleted -= H; navDone.TrySetResult(); }
            _web.CoreWebView2.NavigationCompleted += H;
            _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
            await Task.WhenAny(navDone.Task, Task.Delay(8000));
            await Task.Delay(700); // let the overlay script run

            const string probe = """
(function(){
  const occ = JSON.parse(document.getElementById('occ').textContent);
  // Each seat strip should sit ON its seat (center within ~1 seat width), not piled at a corner.
  const strips = document.querySelectorAll('.occ-strip');
  let onSeat = 0;
  for (const st of strips) {
    const g = st.parentNode;
    const a = st.getBoundingClientRect(), b = g.getBoundingClientRect();
    if (a.width <= 0 || b.width <= 0) continue;
    const dx = (a.x+a.width/2)-(b.x+b.width/2), dy = (a.y+a.height/2)-(b.y+b.height/2);
    if (Math.hypot(dx, dy) <= b.width) onSeat++;
  }
  // Flip check: after orienting, the biggest seat number should sit left of the smallest.
  let flip = null;
  const deck = document.querySelector('.deck');
  if (deck) {
    const svg = deck.querySelector('svg');
    const ss = occ.seats.filter(s => s.coach === +deck.dataset.coach && s.floor === +deck.dataset.floor);
    let lo = null, hi = null;
    for (const s of ss) { const g = svg.querySelector('#seat_'+s.num); if (!g) continue;
      const cr = g.getBoundingClientRect(); const cx = cr.x + cr.width/2;
      if (lo === null || s.num < lo.n) lo = { n:s.num, cx };
      if (hi === null || s.num > hi.n) hi = { n:s.num, cx }; }
    if (lo && hi) flip = { loNum: lo.n, hiNum: hi.n, biggestOnLeft: hi.cx < lo.cx };
  }
  window.chrome.webview.postMessage(JSON.stringify({
    seatsInData: occ.seats.length, decks: document.querySelectorAll('.deck').length,
    strips: strips.length, onSeat, flip }));
})();
""";
            var result = await RunScriptAsync(probe, 15);
            await File.WriteAllTextAsync(Path.Combine(dir, "selftest-result.json"), result);
            _status.Text = "wagonmap self-test: " + result;
            Console.WriteLine("WAGONMAP-SELFTEST " + result);
        }
        catch (Exception ex)
        {
            _status.Text = "wagonmap self-test error: " + ex.Message;
            Console.WriteLine("WAGONMAP-SELFTEST ERROR " + ex);
        }
    }

    /// <summary>
    /// The multi-leg driver: determine the train's sellable segments, then for each run the seat
    /// flow (create→read wagon map→ALWAYS release), folding bookable bits into the matrix.
    /// Strictly sequential so at most one sale exists at a time.
    /// </summary>
    private async Task<VrSeats.Core.Seats.OccupancyMatrix> BuildOccupancyAsync(
        string from, string to, DateOnly date, string? train, Action<string>? progress = null, bool majorStopsOnly = true)
    {
        using var dt = new VrSeats.Core.Digitraffic.DigitrafficClient();
        string d = date.ToString("yyyy-MM-dd");

        // 0) Start from a clean session: a stale sessionId cookie makes tRPC return 401.
        //    Clearing cookies + reloading re-mints both the session and the WAF token.
        progress?.Invoke("Refreshing session…");
        await ClearSessionAndReloadAsync();

        // 1) Pick the train (page context, ONE search) if not given.
        if (string.IsNullOrEmpty(train))
        {
            progress?.Invoke("Finding direct trains…");
            var pick = await RunWithRetryAsync(VrSeats.Core.Vr.SeatFlow.BuildSearchTrainsScript(from, to, d));
            using var pdoc = System.Text.Json.JsonDocument.Parse(pick);
            train = pdoc.RootElement.TryGetProperty("trains", out var ts) && ts.GetArrayLength() > 0
                ? ts[0].GetProperty("train").GetString()
                : throw new InvalidOperationException("No direct train found for " + from + "->" + to);
            progress?.Invoke($"Train {train}.");
        }

        // 2) Commercial stops (Digitraffic, read-only open data), sliced to the span.
        var stopTimes = await dt.GetCommercialStopTimesAsync(date, train!);
        var allStops = stopTimes.Select(s => s.Code).ToList();
        IReadOnlyList<string> span = VrSeats.Core.Digitraffic.DigitrafficClient.Slice(allStops, from, to);
        if (span.Count < 2) throw new InvalidOperationException($"Could not resolve stops {from}->{to} on train {train}.");
        if (majorStopsOnly)
        {
            span = VrSeats.Core.Digitraffic.Stations.CoarsenToMajor(span);
            progress?.Invoke($"Major stops only: {span.Count} of {VrSeats.Core.Digitraffic.DigitrafficClient.Slice(allStops, from, to).Count} stops.");
        }

        // 2b) If we're riding today, drop stops the train has already passed so the refreshed map
        //     starts at the next station ahead. (Future dates: nothing has passed.)
        if (date == DateOnly.FromDateTime(DateTime.Today))
        {
            var timeOf = stopTimes.Where(s => s.Time != null)
                .GroupBy(s => s.Code).ToDictionary(g => g.Key, g => g.Last().Time!.Value.ToUniversalTime());
            var now = DateTimeOffset.UtcNow;
            int firstKeep = 0;
            while (firstKeep < span.Count - 1 && timeOf.TryGetValue(span[firstKeep], out var tt) && tt < now) firstKeep++;
            if (firstKeep > 0)
            {
                span = span.Skip(firstKeep).ToList();
                progress?.Invoke($"Skipping {firstKeep} passed stop(s); starting at {span[0]}.");
            }
        }

        // 3) Walk the stops in page context, lazily merging unsellable micro-hops. One sale per
        //    sellable segment, strictly sequential, always released, with polite pacing.
        var segments = new List<(string from, string to, IReadOnlyList<VrSeats.Core.Seats.SeatStatus> seats)>();
        string? coachJson = null; // coach composition (constant across legs) for the wagon map
        int i = 0;
        while (i < span.Count - 1)
        {
            int j = i + 1;
            IReadOnlyList<VrSeats.Core.Seats.SeatStatus>? seats = null;
            for (; j < span.Count; j++)
            {
                progress?.Invoke($"Reading {span[i]}→{span[j]} (segment {segments.Count + 1})…");
                var js = VrSeats.Core.Vr.SeatFlow.BuildSegmentScript(span[i], span[j], d, train!);
                var resultJson = await RunWithRetryAsync(js);
                using var doc = System.Text.Json.JsonDocument.Parse(resultJson);
                var root = doc.RootElement;
                bool matched = root.TryGetProperty("matched", out var mm) && mm.ValueKind == System.Text.Json.JsonValueKind.True;
                if (matched && root.TryGetProperty("map", out var map) && map.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    seats = VrSeats.Core.Seats.WagonMap.Parse(map.GetRawText());
                    coachJson ??= map.GetRawText();
                    break; // sellable: this is the segment [i, j]
                }
                await Task.Delay(800); // not sellable (micro-hop); extend and retry, politely
            }
            if (seats == null) { i++; continue; }     // nothing sellable from i; skip a stop
            segments.Add((span[i], span[j], seats));
            i = j;
            await Task.Delay(1000); // polite gap between sales
        }

        if (segments.Count == 0) throw new InvalidOperationException("No sellable segments returned data (rate-limited?).");

        // 4) Build the matrix over the sellable boundaries.
        var kept = new List<string> { segments[0].from };
        foreach (var seg in segments) kept.Add(seg.to);
        var matrix = new VrSeats.Core.Seats.OccupancyMatrix(kept);
        for (int s = 0; s < segments.Count; s++) matrix.ApplySegment(s, segments[s].seats);
        if (coachJson != null) matrix.SetCoaches(VrSeats.Core.Seats.WagonMap.ParseCoaches(coachJson));
        return matrix;
    }

    /// <summary>Runs a page-context script; on a 401 (session/rate-limit) reloads the page once and retries.</summary>
    private async Task<string> RunWithRetryAsync(string js)
    {
        var result = await RunScriptAsync(js);
        if (result.Contains("\"sjStatus\":401"))
        {
            await ClearSessionAndReloadAsync();
            result = await RunScriptAsync(js);
        }
        return result;
    }

    private async Task ClearSessionAndReloadAsync()
    {
        try { _web.CoreWebView2.CookieManager.DeleteAllCookies(); } catch { }
        await ReloadAndWaitAsync();
        await Task.Delay(2500); // let the WAF challenge + fresh session settle
    }

    private async Task ReloadAndWaitAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) { _web.CoreWebView2.NavigationCompleted -= Handler; tcs.TrySetResult(); }
        _web.CoreWebView2.NavigationCompleted += Handler;
        _web.CoreWebView2.Reload();
        await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(20)));
    }

    private void Navigate(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        try { _web.CoreWebView2.Navigate(url); } catch (Exception ex) { _status.Text = "Navigate error: " + ex.Message; }
    }

    private async void OnResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        try
        {
            var url = e.Request.Uri;
            var method = e.Request.Method;
            var status = e.Response.StatusCode;

            // Latch the live page's selection so "Use vr.fi selection" can replay it.
            if (url.Contains("journey.searchJourney")) _lastSearchUrl = url;
            var contentType = e.Response.Headers.Contains("content-type")
                ? e.Response.Headers.GetHeader("content-type")
                : "";

            if (!CaptureClassifier.LooksLikeJson(contentType)) return;

            string? body = null;
            try
            {
                using var stream = await e.Response.GetContentAsync();
                if (stream != null)
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    body = await reader.ReadToEndAsync();
                }
            }
            catch { /* body not retrievable (already consumed / streamed) — keep metadata only */ }

            // For POSTs, grab the request body too — that's where GraphQL query + variables live.
            string? requestBody = null;
            try
            {
                var content = e.Request.Content;
                if (content != null)
                {
                    using var rs = new StreamReader(content, Encoding.UTF8);
                    requestBody = await rs.ReadToEndAsync();
                }
            }
            catch { /* request body not available */ }

            if (body != null && body.Contains("\"legKey\""))
            {
                var mk = System.Text.RegularExpressions.Regex.Match(body, "\"legKey\":\"([^\"]+)\"");
                if (mk.Success) _lastLegKey = mk.Groups[1].Value;
            }

            bool interesting = CaptureClassifier.Classify(url, body ?? requestBody).Count > 0;
            var rec = _capture!.Add(method, url, status, contentType, body, requestBody);

            if (_interestingOnly && !interesting) return;
            var line = $"#{rec.Seq:D4} {status} [{string.Join(",", rec.Tags)}] {Trim(url, 110)}";
            BeginInvoke(() =>
            {
                _log.Items.Add(line);
                _log.TopIndex = _log.Items.Count - 1;
                _status.Text = $"{_log.Items.Count} shown · session {Path.GetFileName(_capture!.SessionDir)}";
            });
        }
        catch { /* never let capture break browsing */ }
    }

    private void ShowSelectedBody()
    {
        if (_log.SelectedItem is not string line || _capture == null) return;
        var hash = line.IndexOf('#');
        if (hash < 0) return;
        var seqStr = new string(line.Skip(hash + 1).TakeWhile(char.IsDigit).ToArray());
        if (!int.TryParse(seqStr, out var seq)) return;
        var match = Directory.GetFiles(_capture.SessionDir, $"{seq:D4}-*.json").FirstOrDefault();
        if (match == null) { _status.Text = "No body file for #" + seq; return; }
        OpenInExplorer(match, select: true);
    }

    private static void OpenInExplorer(string path, bool select = false)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("explorer.exe",
                select ? $"/select,\"{path}\"" : $"\"{path}\"") { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch { /* ignore */ }
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
