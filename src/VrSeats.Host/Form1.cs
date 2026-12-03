using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VrSeats.Core.Capture;

namespace VrSeats.Host;

/// <summary>
/// The app: seat timeline, price calendar and a vr.fi browser tab. The browser page is also the
/// data path (vr.fi's firewall only answers a real page) and records every JSON response it
/// fetches to the capture folder, which is how the APIs were worked out.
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

    // Page-context calls: vr.fi's firewall only lets searchJourney and the wagon map through from a
    // real page, so they run as scripts in _web. One at a time (_pageLock), results matched by id.
    private const string VrHome = "https://www.vr.fi/junaliput";
    private readonly SemaphoreSlim _pageLock = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();
    private TaskCompletionSource<bool> _vrReady = NewReady(); // completes when a top-level navigation ends: true = vr.fi loaded
    private VrSeats.Core.Vr.VrClient? _pageVr;
    private VrSeats.Core.Vr.VrClient PageVr => _pageVr ??= new VrSeats.Core.Vr.VrClient(PageFetchAsync);

    private static TaskCompletionSource<bool> NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Seat-timeline selection UI.
    private VrSeats.Core.Digitraffic.StationDirectory? _stations;
    private DateOnly _tlDate = DateOnly.FromDateTime(DateTime.Today).AddDays(20);
    private readonly ComboBox _cboFrom = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    private readonly ComboBox _cboTo = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    private readonly DataGridView _trainGrid = new()
    {
        Width = 640, Height = 320,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, ReadOnly = true,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false,
        BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Margin = new Padding(3, 3, 3, 6),
    };
    private readonly Button _btnDate = new() { Width = 160, Height = 26, TextAlign = ContentAlignment.MiddleCenter };
    private static readonly System.Globalization.CultureInfo Fi = System.Globalization.CultureInfo.GetCultureInfo("fi-FI");

    // Price-calendar tab: embedded month grid + time-of-day filters (applied client-side).
    private readonly WebView2 _priceWeb = new() { Dock = DockStyle.Fill };
    private readonly CheckBox _cabins = new() { Text = "Night cabins", AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    private readonly CheckBox _plusDay = new() { Text = "Arrive +1 day", AutoSize = true, Margin = new Padding(8, 6, 8, 3) };
    private readonly ComboBox _depAfter = TimeCombo(), _depBefore = TimeCombo(), _arrAfter = TimeCombo(), _arrBy = TimeCombo();
    private readonly NumericUpDown _monthCount = new() { Minimum = 1, Maximum = 12, Value = 2, Width = 50, Margin = new Padding(2, 3, 8, 3), DecimalPlaces = 0 };
    private IReadOnlyList<VrSeats.Core.Pricing.PriceCalendarService.DayResult>? _priceResults; // raw cache; filtered client-side
    private string _priceFrom = "", _priceTo = "";
    private bool _priceBusy;
    private TabControl? _tabs;

    /// <summary>The train number for the currently selected row in the train table, or null (auto-pick).</summary>
    private string? SelectedTrain => _trainGrid.CurrentRow?.Tag as string;

    /// <summary>A time-of-day dropdown: "Any" plus each hour. "Any" means no constraint.</summary>
    private static ComboBox TimeCombo()
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 78, Margin = new Padding(2, 3, 2, 3) };
        c.Items.Add("Any");
        for (int h = 0; h < 24; h++) c.Items.Add($"{h:00}:00");
        c.SelectedIndex = 0;
        return c;
    }

    private static TimeOnly? ComboTime(ComboBox c) =>
        c.SelectedItem is string s && TimeOnly.TryParse(s, out var t) ? t : null;

    public Form1(string[]? args = null)
    {
        _args = args ?? Array.Empty<string>();
        Text = "VrSeats";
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

        // ---- "Plan trip" controls. Built from auto-sizing panels (no fixed pixel positions),
        //      so the layout survives any DPI / font scaling without overlapping. ----
        var tlMajor = new CheckBox { Text = "Major stops only", Checked = true, AutoSize = true };
        var btnSwap = new Button { Text = "⇄", Width = 34, Height = 26 };
        var btnPrev = new Button { Text = "◀", Width = 32, Height = 26 };
        var btnNext = new Button { Text = "▶", Width = 32, Height = 26 };
        var tlBtn = new Button { Text = "Build seat map", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12, 5, 12, 5) };
        var btnPrices = new Button { Text = "Load prices", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12, 5, 12, 5), Margin = new Padding(12, 3, 3, 3) };

        static Label Cap(string t) => new() { Text = t, AutoSize = false, Width = 62, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 6, 4) };
        static Label Dash() => new() { Text = "–", AutoSize = true, Margin = new Padding(2, 8, 2, 0) };
        static FlowLayoutPanel Row(params Control[] cs)
        {
            var r = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            r.Controls.AddRange(cs);
            return r;
        }

        FlowLayoutPanel Page() => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(16, 14, 16, 14) };

        // Shared header (Route + Date) — drives both the Seat-map and Price-calendar tabs.
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 12, 16, 6) };
        header.Controls.Add(Row(Cap("Route"), _cboFrom, btnSwap, _cboTo));
        header.Controls.Add(Row(Cap("Date"), btnPrev, _btnDate, btnNext));

        // Tab: Seat map — trains shown as a table (depart / arrive / duration / train / price).
        void Col(string name, string header, int weight, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
        {
            int i = _trainGrid.Columns.Add(name, header);
            var c = _trainGrid.Columns[i];
            c.FillWeight = weight;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.DefaultCellStyle.Alignment = align;
        }
        Col("dep", "Depart", 18); Col("arr", "Arrive", 18); Col("dur", "Duration", 24);
        Col("train", "Train", 24); Col("price", "Price", 16, DataGridViewContentAlignment.MiddleRight);

        var seatPage = Page();
        seatPage.Controls.Add(Row(Cap("Trains"), tlMajor));
        seatPage.Controls.Add(_trainGrid);
        seatPage.Controls.Add(Row(Cap(""), tlBtn));

        // Tab: Price calendar — filters on top, the month grid embedded below (in _priceWeb).
        // Time filters apply client-side, so changing them re-renders instantly without refetching.
        var priceFilters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(14, 8, 14, 8) };
        priceFilters.Controls.Add(_cabins);
        priceFilters.Controls.Add(Cap("Dep")); priceFilters.Controls.Add(_depAfter); priceFilters.Controls.Add(Dash()); priceFilters.Controls.Add(_depBefore);
        priceFilters.Controls.Add(Cap("Arr")); priceFilters.Controls.Add(_arrAfter); priceFilters.Controls.Add(Dash()); priceFilters.Controls.Add(_arrBy);
        priceFilters.Controls.Add(_plusDay);
        priceFilters.Controls.Add(Cap("Months")); priceFilters.Controls.Add(_monthCount);
        priceFilters.Controls.Add(btnPrices);
        var pricePage = new Panel { Dock = DockStyle.Fill };
        pricePage.Controls.Add(_priceWeb);   // fill
        pricePage.Controls.Add(priceFilters); // top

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
        _trainGrid.SelectionChanged += async (_, _) => { if (!_refreshing) await SetRouteStationsAsync(); };
        _trainGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) tlBtn.PerformClick(); };

        tlBtn.Click += async (_, _) =>
        {
            tlBtn.Enabled = false;
            try
            {
                string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
                string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
                if (from == null || to == null) { _status.Text = "Pick valid From and To stations."; return; }
                var (train, m) = await BuildOccupancyAsync(from, to, _tlDate, SelectedTrain, tlMajor.Checked);
                string fromName = _stations?.NameFor(from) ?? from, toName = _stations?.NameFor(to) ?? to;
                string title = $"Seat occupancy — {fromName}→{toName} {_tlDate:yyyy-MM-dd} (train {train})";

                _status.Text = "Drawing wagon map…";
                using var store = new VrSeats.Core.Seats.FloorplanStore();
                var names = _stations?.Stations.GroupBy(s => s.ShortCode).ToDictionary(g => g.Key, g => g.First().Name);
                var html = await VrSeats.Core.Seats.WagonMapHtml.ComposeAsync(m, store, title, names);
                await WagonMapView.ShowAsync(html, title);
                _status.Text = $"Seat map ready: {m.Seats.Count} seats × {m.SegmentCount} segments, {m.Coaches.Count} coaches.";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Seat map failed"); _status.Text = "seat map error: " + ex.Message; }
            finally { tlBtn.Enabled = true; }
        };

        btnPrices.Click += async (_, _) => await LoadPricesAsync();
        // Night cabins changes the data set → refetch. Time windows are client-side → just re-render.
        // Month count also requires a refetch but is applied manually via Load prices.
        _cabins.CheckedChanged += async (_, _) => await LoadPricesAsync();
        foreach (var c in new[] { _depAfter, _depBefore, _arrAfter, _arrBy })
            c.SelectedIndexChanged += (_, _) => RenderPriceCalendar();
        _plusDay.CheckedChanged += (_, _) => RenderPriceCalendar();

        // ---- "Capture (dev)" tab: the vr.fi browser + JSON log that drives the WAF-gated seat
        //      flow. Demoted to a background tab; normal use lives on "Plan trip". ----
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

        var capturePage = new TabPage("Capture (dev)");
        capturePage.Controls.Add(split);
        capturePage.Controls.Add(toolbar);

        var seatTab = new TabPage("Seat map") { BackColor = SystemColors.Window };
        seatTab.Controls.Add(seatPage);
        var priceTab = new TabPage("Price calendar") { BackColor = SystemColors.Window };
        priceTab.Controls.Add(pricePage);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        _tabs = tabs;
        tabs.TabPages.Add(seatTab);
        tabs.TabPages.Add(priceTab);
        tabs.TabPages.Add(capturePage);
        // The shared Route/Date header only applies to the two planning tabs, not the dev browser.
        tabs.SelectedIndexChanged += (_, _) => header.Visible = tabs.SelectedTab != capturePage;

        Controls.Add(tabs);
        Controls.Add(header);
        Controls.Add(_status);
        // SplitterDistance must be set after the control is sized.
        Shown += (_, _) => { try { split.SplitterDistance = Math.Max(200, ClientSize.Width - 430); } catch { } };
    }

    private static string? Up(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();

    private void UpdateDateButton() => _btnDate.Text = _tlDate.ToDateTime(TimeOnly.MinValue).ToString("ddd d.M.yyyy", Fi);

    /// <summary>Drops a Monday-first month calendar under the date button. Uses a ToolStripDropDown
    /// (a real popup) so it doesn't close itself on the opening click like a borderless form can.</summary>
    private void ShowCalendarPopup(Control anchor)
    {
        var cal = new MonthCalendar
        {
            FirstDayOfWeek = Day.Monday,
            MaxSelectionCount = 1,
            SelectionStart = _tlDate.ToDateTime(TimeOnly.MinValue),
        };
        var dd = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty };
        var host = new ToolStripControlHost(cal) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = cal.PreferredSize };
        dd.Items.Add(host);
        cal.DateSelected += async (_, e) =>
        {
            _tlDate = DateOnly.FromDateTime(e.Start);
            UpdateDateButton();
            dd.Close();
            await RefreshTrainsAsync();
        };
        dd.Show(anchor, new Point(0, anchor.Height));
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
        string? sel = SelectedTrain;
        if (string.IsNullOrEmpty(sel))
        {
            FillStationItems(Array.Empty<string>());
            return;
        }
        try
        {
            using var dt = new VrSeats.Core.Digitraffic.DigitrafficClient();
            var stops = await dt.GetCommercialStopTimesAsync(_tlDate, sel);
            bool today = _tlDate == DateOnly.FromDateTime(DateTime.Today);
            var now = DateTimeOffset.UtcNow;
            var codes = stops
                .Where(s => !today || s.Time == null || s.Time.Value.ToUniversalTime() >= now)
                .Select(s => s.Code).ToList();
            FillStationItems(codes);
            _status.Text = $"Train {sel}: {codes.Count} upcoming stop(s) pinned to From/To.";
        }
        catch (Exception ex) { _status.Text = "route stations error: " + ex.Message; }
    }

    private bool _refreshing;

    /// <summary>Repopulates the direct-train table for the current route + date, keeping the
    /// previously chosen train selected if it still runs.</summary>
    private async Task RefreshTrainsAsync()
    {
        if (_refreshing) return;
        string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
        string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
        if (from == null || to == null || from == to) return;

        _refreshing = true;
        string? keep = SelectedTrain;
        // Show the table is updating (and not yet current): busy cursor + dim/disable it.
        UseWaitCursor = true;
        _trainGrid.Enabled = false;
        _trainGrid.DefaultCellStyle.ForeColor = SystemColors.GrayText;
        try
        {
            var opts = await PageVr.SearchJourneyAsync(from, to, _tlDate);
            var directs = opts.Where(o => o.IsDirect).OrderBy(o => o.DepartureTime).ToList();

            _trainGrid.Rows.Clear();
            int autoIdx = _trainGrid.Rows.Add("", "", "", "(auto-pick)", "");
            _trainGrid.Rows[autoIdx].Tag = null;

            int selRow = 0;
            foreach (var o in directs)
            {
                var leg = o.Legs[0];
                var d = o.Duration;
                string dur = d.Hours > 0 ? $"{d.Hours} h {d.Minutes} min" : $"{d.Minutes} min";
                string price = o.Available ? $"€{o.TotalPrice:0.00}" : "sold out"; // vr.fi quotes 0 for a full train
                int idx = _trainGrid.Rows.Add($"{o.DepartureTime:HH:mm}", $"{o.ArrivalTime:HH:mm}", dur,
                    $"{leg.TrainType}{leg.TrainNumber}", price);
                _trainGrid.Rows[idx].Tag = leg.TrainNumber;
                if (!o.Available) _trainGrid.Rows[idx].DefaultCellStyle.ForeColor = SystemColors.GrayText;
                if (leg.TrainNumber == keep) selRow = idx;
            }

            _trainGrid.ClearSelection();
            _trainGrid.Rows[selRow].Selected = true;
            _trainGrid.CurrentCell = _trainGrid.Rows[selRow].Cells[0];
            int soldOut = directs.Count(o => !o.Available);
            _status.Text = $"{directs.Count} direct train(s) {from}→{to} on {_tlDate:yyyy-MM-dd}" +
                           (soldOut > 0 ? $", {soldOut} sold out." : ".");
        }
        catch (Exception ex) { _status.Text = "train list error: " + ex.Message; }
        finally
        {
            _trainGrid.DefaultCellStyle.ForeColor = SystemColors.ControlText;
            _trainGrid.Enabled = true;
            UseWaitCursor = false;
            _refreshing = false;
        }
    }

    /// <summary>Fetches the raw per-day options for the current route/date/scope (network), caches
    /// them, then renders. Time-of-day filters are applied later, client-side, by RenderPriceCalendar.</summary>
    private async Task LoadPricesAsync()
    {
        if (_priceBusy) return;
        string? from = _stations?.ResolveCode(_cboFrom.Text) ?? Up(_cboFrom.Text);
        string? to = _stations?.ResolveCode(_cboTo.Text) ?? Up(_cboTo.Text);
        if (from == null || to == null) { _status.Text = "Pick valid From and To stations."; return; }

        _priceBusy = true;
        UseWaitCursor = true;
        try
        {
            var start = _tlDate;
            var end = _tlDate.AddMonths((int)_monthCount.Value).AddDays(-1);
            var scope = _cabins.Checked ? VrSeats.Core.Vr.JourneyScope.OnlyBedCabins : VrSeats.Core.Vr.JourneyScope.All;
            int total = end.DayNumber - start.DayNumber + 1, done = 0;

            var svc = new VrSeats.Core.Pricing.PriceCalendarService(PageVr);
            var progress = new Progress<VrSeats.Core.Pricing.PriceCalendarService.DayResult>(
                _ => { done++; if (done % 5 == 0 || done == total) _status.Text = $"Loading prices… {done}/{total} days"; });
            _status.Text = $"Loading prices {from}→{to} {start:yyyy-MM-dd}…{end:yyyy-MM-dd}…";

            // No schedule filter here — fetch every option so the time windows can be re-applied live.
            _priceResults = await svc.BuildAsync(from, to, start, end, scope, progress);
            _priceFrom = from; _priceTo = to;
            RenderPriceCalendar();
            _status.Text = $"Prices loaded: {_priceResults.Count(r => r.Price.Available)} priced days. Adjust filters to refine.";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Price calendar failed"); _status.Text = "price error: " + ex.Message; }
        finally { _priceBusy = false; UseWaitCursor = false; }
    }

    private VrSeats.Core.Vr.ScheduleFilter? CurrentTimeFilter()
    {
        TimeOnly? da = ComboTime(_depAfter), db = ComboTime(_depBefore), aa = ComboTime(_arrAfter), ab = ComboTime(_arrBy);
        if (da is null && db is null && aa is null && ab is null) return null;
        // Default: no overnight (next-day) arrivals. The "Arrive +1 day" box opts them back in.
        return new VrSeats.Core.Vr.ScheduleFilter
        {
            DepartAfter = da, DepartBefore = db, ArriveAfter = aa, ArriveBy = ab, AllowOvernight = _plusDay.Checked,
        };
    }

    /// <summary>Re-renders the embedded month grid from the cached results, applying the current
    /// time-of-day filter — no network. Called on load and whenever a time dropdown changes.</summary>
    private void RenderPriceCalendar()
    {
        if (_priceWeb.CoreWebView2 is null) return;
        if (_priceResults is null)
        {
            _priceWeb.NavigateToString("<html><body style='font-family:Segoe UI;color:#5a6473;padding:24px'>" +
                "Pick a route and date, then click <b>Load prices</b>.</body></html>");
            return;
        }

        var filter = CurrentTimeFilter();
        var cal = new VrSeats.Core.Pricing.PriceCalendar(_priceFrom, _priceTo);
        var days = new List<VrSeats.Core.Pricing.DayPrice>();
        var dayTrains = new Dictionary<DateOnly, IReadOnlyList<VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain>>();
        foreach (var r in _priceResults)
        {
            var matching = (filter is null ? r.Matching : r.Matching.Where(filter.Matches)).ToList();
            decimal? lowest = matching.Count == 0 ? null : matching.Min(o => o.TotalPrice);
            days.Add(new VrSeats.Core.Pricing.DayPrice(r.Date, lowest));
            if (matching.Count > 0)
                dayTrains[r.Date] = matching.OrderBy(o => o.TotalPrice).Select(o =>
                {
                    var leg = o.Legs[0];
                    string lbl = $"{o.DepartureTime:HH:mm}→{o.ArrivalTime:HH:mm}  {leg.TrainType}{leg.TrainNumber}"
                                 + (o.Legs.Count > 1 ? "+" : "");
                    return new VrSeats.Core.Pricing.PriceCalendarHtml.DayTrain(lbl, o.TotalPrice ?? 0m);
                }).ToList();
        }
        cal.Merge(days);

        string fromName = _stations?.NameFor(_priceFrom) ?? _priceFrom, toName = _stations?.NameFor(_priceTo) ?? _priceTo;
        string title = $"{fromName} → {toName}"
            + (_cabins.Checked ? " · night cabins" : "")
            + (filter is null ? "" : $" · dep {WinText(_depAfter, _depBefore)} arr {WinText(_arrAfter, _arrBy)}"
                                     + (_plusDay.Checked ? " (+1 day)" : ""));
        _priceWeb.NavigateToString(VrSeats.Core.Pricing.PriceCalendarHtml.Compose(cal, title, dayTrains));
    }

    private static string WinText(ComboBox a, ComboBox b)
    {
        string sa = a.SelectedItem as string ?? "Any", sb = b.SelectedItem as string ?? "Any";
        return $"{(sa == "Any" ? "·" : sa)}–{(sb == "Any" ? "·" : sb)}";
    }

    private async Task InitWebViewAsync()
    {
        _status.Text = "Initializing WebView2…";
        // The browser lives on the background "Capture" tab; force its handle so WebView2 can
        // initialize and run the seat flow even while the "Plan trip" tab is in front.
        _ = _web.Handle;
        var userData = Path.Combine(_captureRoot, "wv2-profile");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
        await _web.EnsureCoreWebView2Async(env);

        _capture = new CaptureLog(_captureRoot);

        var core = _web.CoreWebView2;
        core.WebResourceResponseReceived += OnResponseReceived;
        core.SourceChanged += (_, _) => BeginInvoke(() => _address.Text = core.Source);
        core.NavigationStarting += (_, _) => { if (_vrReady.Task.IsCompleted) _vrReady = NewReady(); };
        core.NavigationCompleted += (_, e) => _vrReady.TrySetResult(e.IsSuccess && IsVrPage(core.Source));
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                var msg = e.TryGetWebMessageAsString();
                // Ignore unrelated page postMessage traffic; consume only our SeatFlow payloads.
                if (!msg.Contains("\"" + VrSeats.Core.Vr.SeatFlow.MessageMarker + "\"", StringComparison.Ordinal)) return;
                using var doc = System.Text.Json.JsonDocument.Parse(msg);
                if (doc.RootElement.TryGetProperty("rid", out var rid) && rid.GetString() is { } id &&
                    _pending.TryGetValue(id, out var waiting))
                    waiting.TrySetResult(msg);
            }
            catch { }
        };

        // Embedded price-calendar view (own WebView2, shares the same environment). Clicking a day
        // posts its ISO date back, which we adopt as the planning date.
        _ = _priceWeb.Handle;
        await _priceWeb.EnsureCoreWebView2Async(env);
        _priceWeb.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                if (DateOnly.TryParse(e.TryGetWebMessageAsString(), out var d))
                    BeginInvoke(() =>
                    {
                        _tlDate = d; UpdateDateButton(); _ = RefreshTrainsAsync();
                        _status.Text = $"Date set to {_tlDate:ddd d.M.yyyy} from price calendar.";
                    });
            }
            catch { }
        };
        RenderPriceCalendar(); // show the placeholder until prices are loaded

        _status.Text = $"Ready. Capturing to: {_capture.SessionDir}";

        // Command-line modes:
        //   seatflow FROM TO yyyy-MM-dd [TRAIN]   one segment's wagon map -> seatflow-*.txt
        //   occupancy FROM TO yyyy-MM-dd [TRAIN]  the whole seat timeline -> occupancy-*.txt
        //   wagonmap                              offline wagon-map render check
        //   pricecaldemo                          offline price-calendar render (stays open)
        //   pricetab [FROM TO]                    loads the price tab (stays open)
        // seatflow, occupancy and wagonmap close the app when done, with exit code 1 on failure.
        var mode = _args.Length > 0 ? _args[0].ToLowerInvariant() : "";
        if (mode is "seatflow" or "occupancy" && _args.Length < 4) mode = "";
        string? Arg(int i) => i < _args.Length ? _args[i] : null;

        // The train list, prices and seat maps are all fetched inside the vr.fi page; the offline
        // checks never load it. Filling the station boxes refreshes the train list (a vr.fi search),
        // so only the interactive modes do that.
        if (mode is not ("wagonmap" or "pricecaldemo")) Navigate(VrHome);
        if (mode is "" or "pricetab") await PopulateStationsAsync();

        switch (mode)
        {
            case "seatflow":
                ExitWith(await RunSeatFlowSelfTest(_args[1], _args[2], _args[3], Arg(4)));
                break;
            case "occupancy":
                ExitWith(await RunOccupancySelfTest(_args[1], _args[2], _args[3], Arg(4)));
                break;
            case "wagonmap":
                ExitWith(await RunWagonMapSelfTest());
                break;
            case "pricecaldemo":
                await RunPriceCalDemo();
                break;
            case "pricetab":
                _tabs!.SelectedIndex = 1;
                if (_args.Length >= 3) { _cboFrom.Text = _args[1]; _cboTo.Text = _args[2]; }
                await LoadPricesAsync();
                break;
            default:
                await RefreshTrainsAsync();
                break;
        }
    }

    /// <summary>Ends a command-line run: closes the app with exit code 0 or 1.</summary>
    private void ExitWith(bool ok)
    {
        Environment.ExitCode = ok ? 0 : 1;
        Close();
    }

    private static bool IsVrPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Host.Equals("www.vr.fi", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs an async JS function expression in the browser and returns the JSON object it returns
    /// (or <c>{"error":"timeout"}</c>). Calls are serialised; unless <paramref name="needVrPage"/>
    /// is false, a loaded vr.fi page is ensured first.
    /// </summary>
    private async Task<string> RunPageScriptAsync(string asyncFunction, int timeoutSec = 45, bool needVrPage = true,
        CancellationToken ct = default)
    {
        await _pageLock.WaitAsync(ct);
        try
        {
            if (needVrPage) await EnsureVrPageAsync();
            var rid = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[rid] = tcs;
            try
            {
                await _web.CoreWebView2.ExecuteScriptAsync(VrSeats.Core.Vr.SeatFlow.Wrap(asyncFunction, rid));
                var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec), ct));
                return done == tcs.Task ? tcs.Task.Result : "{\"error\":\"timeout\"}";
            }
            finally { _pending.TryRemove(rid, out _); }
        }
        finally { _pageLock.Release(); }
    }

    /// <summary>Waits for the browser to hold a loaded vr.fi page, navigating there if it doesn't. Call under _pageLock.</summary>
    private async Task EnsureVrPageAsync()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var ready = _vrReady.Task;
            var done = await Task.WhenAny(ready, Task.Delay(TimeSpan.FromSeconds(30)));
            if (done == ready && ready.Result && IsVrPage(_web.CoreWebView2.Source)) return;
            _vrReady = NewReady();
            _web.CoreWebView2.Navigate(VrHome);
        }
        throw new InvalidOperationException("The vr.fi page did not load. Check the Capture (dev) tab.");
    }

    /// <summary>
    /// VrClient transport: GET a vr.fi path from inside the page, so the request carries the WAF
    /// token. Callers may be on a pool thread (PriceCalendarService uses ConfigureAwait(false)),
    /// and WebView2 only works on the UI thread, so the call is started there.
    /// </summary>
    private Task<string> PageFetchAsync(string pathAndQuery, CancellationToken ct) =>
        OnUi(() => PageFetchOnUiAsync(pathAndQuery, ct));

    /// <summary>Starts <paramref name="work"/> on the UI thread (WebView2 only works there).</summary>
    private Task<T> OnUi<T>(Func<Task<T>> work) => InvokeRequired ? Invoke(work) : work();

    /// <summary>The UI-thread part of <see cref="PageFetchAsync"/>. On 401/403 the session is refreshed once and the request retried.</summary>
    private async Task<string> PageFetchOnUiAsync(string pathAndQuery, CancellationToken ct)
    {
        var script = VrSeats.Core.Vr.SeatFlow.BuildFetchScript(pathAndQuery);
        for (int attempt = 0; ; attempt++)
        {
            var result = await RunPageScriptAsync(script, 30, ct: ct);
            using var doc = System.Text.Json.JsonDocument.Parse(result);
            var r = doc.RootElement;
            int status = r.TryGetProperty("status", out var s) && s.TryGetInt32(out var si) ? si : 0;
            string body = r.TryGetProperty("body", out var b) && b.ValueKind == System.Text.Json.JsonValueKind.String ? b.GetString()! : "";
            if (status is >= 200 and < 300) return body;
            if (attempt == 0 && status is 401 or 403)
            {
                await ClearSessionAndReloadAsync();
                continue;
            }
            if (status == 0)
                throw new VrSeats.Core.Vr.VrHttpException(0, "vr.fi page request failed: " +
                    (r.TryGetProperty("error", out var err) ? err.ToString() : "no response"));
            throw VrSeats.Core.Vr.VrHttpException.From(status, body);
        }
    }

    /// <summary>Reads one segment's wagon map and writes a one-line summary. False if vr.fi failed.</summary>
    private async Task<bool> RunSeatFlowSelfTest(string from, string to, string date, string? train)
    {
        string file = Path.Combine(_capture!.SessionDir, $"seatflow-{from}-{to}-{date}.txt");
        try
        {
            _status.Text = $"Seat-flow self-test: {from}->{to} {date}…";
            var result = await ReadSegmentAsync(from, to, date, train);
            var failure = result.Failure(from, to);
            string summary = failure ?? (result.MapJson is { } map
                ? $"train {result.Train}: " + DescribeSeats(VrSeats.Core.Seats.WagonMap.Parse(map).Seats)
                : "no direct train sold for this pair");
            File.WriteAllText(file, summary + Environment.NewLine);
            return failure == null;
        }
        catch (Exception ex)
        {
            File.WriteAllText(file, "error: " + ex + Environment.NewLine);
            return false;
        }
    }

    /// <summary>Builds one train's seat timeline and writes it as an ASCII chart. False on any error.</summary>
    private async Task<bool> RunOccupancySelfTest(string from, string to, string date, string? train)
    {
        try
        {
            var (used, matrix) = await BuildOccupancyAsync(from, to, DateOnly.Parse(date), train);
            var outFile = Path.Combine(_capture!.SessionDir, $"occupancy-{from}-{to}-{date}.txt");
            File.WriteAllText(outFile, $"{from}->{to} {date} train {used}\nstops: {string.Join(" ", matrix.Stops)}  ({matrix.Seats.Count} seats)\n\n" + matrix.ToAsciiChart(0));
            return true;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(_capture!.SessionDir, "occupancy-error.txt"), ex.ToString());
            return false;
        }
    }

    /// <summary>Offline render check for the price calendar: synthetic prices → HTML in the main view.</summary>
    private async Task RunPriceCalDemo()
    {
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

    /// <summary>
    /// Fast offline check of the wagon-map renderer: builds a SYNTHETIC matrix over the real
    /// (cached) EDO floorplans and reports how many seats matched a shape and where the occupancy
    /// strips landed — validating the SVG geometry without any vr.fi API calls. Writes
    /// selftest-result.json; false if the floorplan is missing, nothing rendered or a strip is off its seat.
    /// </summary>
    private async Task<bool> RunWagonMapSelfTest()
    {
        string dir = Path.Combine(_captureRoot, "wagonmap-selftest");
        Directory.CreateDirectory(dir);
        string resultFile = Path.Combine(dir, "selftest-result.json");
        try
        {
            _status.Text = "Wagon-map self-test: fetching floorplans…";
            using var store = new VrSeats.Core.Seats.FloorplanStore();
            var down = await store.GetAsync("EDO", "down");
            var up = await store.GetAsync("EDO", "up");
            if (down == null) throw new InvalidOperationException("EDO_down.svg unavailable");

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
                    var info = new VrSeats.Core.Seats.SeatInfo(new VrSeats.Core.Seats.SeatKey(1, floor, n), "ECO_CLASS_SEAT", "WINDOW");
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
            string file = Path.Combine(dir, "map.html");
            await File.WriteAllTextAsync(file, html);

            var navDone = new TaskCompletionSource();
            void H(object? s, CoreWebView2NavigationCompletedEventArgs e) { _web.CoreWebView2.NavigationCompleted -= H; navDone.TrySetResult(); }
            _web.CoreWebView2.NavigationCompleted += H;
            _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
            await Task.WhenAny(navDone.Task, Task.Delay(8000));
            await Task.Delay(700); // let the overlay script run

            const string probe = """
async () => {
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
  return {
    seatsInData: occ.seats.length, decks: document.querySelectorAll('.deck').length,
    strips: strips.length, onSeat, flip };
}
""";
            var result = await RunPageScriptAsync(probe, 15, needVrPage: false);
            await File.WriteAllTextAsync(resultFile, result);
            using var doc = System.Text.Json.JsonDocument.Parse(result);
            var r = doc.RootElement;
            return r.TryGetProperty("strips", out var strips) && strips.GetInt32() > 0 &&
                   r.TryGetProperty("onSeat", out var onSeat) && onSeat.GetInt32() == strips.GetInt32();
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(resultFile, System.Text.Json.JsonSerializer.Serialize(new { error = ex.ToString() }));
            return false;
        }
    }

    /// <summary>Builds a train's seat occupancy (see <see cref="VrSeats.Core.Seats.OccupancyBuilder"/>), reporting progress in the status bar.</summary>
    private async Task<(string Train, VrSeats.Core.Seats.OccupancyMatrix Matrix)> BuildOccupancyAsync(
        string from, string to, DateOnly date, string? train, bool majorStopsOnly = true)
    {
        using var dt = new VrSeats.Core.Digitraffic.DigitrafficClient();
        var builder = new VrSeats.Core.Seats.OccupancyBuilder(PageVr, dt.GetCommercialStopTimesAsync,
            (f, t, d, tr, _) => ReadSegmentAsync(f, t, d, tr));
        return await builder.BuildAsync(from, to, date, train, majorStopsOnly, new Progress<string>(m => _status.Text = m));
    }

    private static string DescribeSeats(IReadOnlyList<VrSeats.Core.Seats.SeatStatus> seats) =>
        $"{seats.Count} seats, {seats.Count(s => s.Bookable)} free, {seats.Count(s => !s.Bookable)} taken";

    /// <summary>
    /// Reads one segment's wagon map in the vr.fi page. On a 401/403 (stale session or WAF token)
    /// it refreshes the page once and retries.
    /// </summary>
    private Task<VrSeats.Core.Vr.SegmentResult> ReadSegmentAsync(string from, string to, string date, string? train) =>
        OnUi(async () =>
        {
            var script = VrSeats.Core.Vr.SeatFlow.BuildSegmentScript(from, to, date, train);
            var result = VrSeats.Core.Vr.SegmentResult.Parse(await RunPageScriptAsync(script));
            if (!result.NeedsFreshSession) return result;
            await ClearSessionAndReloadAsync();
            return VrSeats.Core.Vr.SegmentResult.Parse(await RunPageScriptAsync(script));
        });

    /// <summary>
    /// Clears cookies and reloads vr.fi, which re-mints the session and the WAF token (a stale
    /// sessionId cookie makes tRPC answer 401). Holds the page lock so no script runs mid-reload.
    /// </summary>
    private async Task ClearSessionAndReloadAsync()
    {
        await _pageLock.WaitAsync();
        try
        {
            try { _web.CoreWebView2.CookieManager.DeleteAllCookies(); } catch { }
            _vrReady = NewReady();
            _web.CoreWebView2.Navigate(VrHome);
            await Task.WhenAny(_vrReady.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            await Task.Delay(2500); // let the WAF challenge + fresh session settle
        }
        finally { _pageLock.Release(); }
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
            var contentType = e.Response.Headers.Contains("content-type")
                ? e.Response.Headers.GetHeader("content-type")
                : "";

            // JSON responses are recorded in full. Non-JSON answers from vr.fi's API (e.g. a firewall
            // block page) are recorded as status only, so failures show up in the log.
            bool json = CaptureClassifier.LooksLikeJson(contentType);
            bool vrApi = url.StartsWith("https://www.vr.fi/api/", StringComparison.OrdinalIgnoreCase);
            if (!json && !vrApi) return;

            string? body = null;
            if (json) try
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
