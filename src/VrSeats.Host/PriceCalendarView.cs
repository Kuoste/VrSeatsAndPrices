using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VrSeats.Host;

/// <summary>
/// Shows the price-calendar month grid (HTML from PriceCalendarHtml) in a WebView2. When a day is
/// clicked the page posts its ISO date back, which we hand to <c>onPickDate</c> so the host can
/// adopt it in the seat-timeline bar.
/// </summary>
public sealed class PriceCalendarView : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Action<DateOnly> _onPickDate;

    private PriceCalendarView(string title, Action<DateOnly> onPickDate)
    {
        _onPickDate = onPickDate;
        Text = title;
        Width = 1080;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
    }

    public static async Task ShowAsync(string html, string title, Action<DateOnly> onPickDate)
    {
        var view = new PriceCalendarView(title, onPickDate);
        view.Show();
        await view.LoadAsync(html);
    }

    private async Task LoadAsync(string html)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrSeats", "pricecal");
        Directory.CreateDirectory(dir);
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dir, "wv2"));
        await _web.EnsureCoreWebView2Async(env);
        _web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                if (DateOnly.TryParse(e.TryGetWebMessageAsString(), out var d))
                    BeginInvoke(() => _onPickDate(d));
            }
            catch { }
        };

        string file = Path.Combine(dir, "calendar.html");
        await File.WriteAllTextAsync(file, html);
        _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
    }
}
