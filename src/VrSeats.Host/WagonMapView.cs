using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VrSeats.Host;

/// <summary>
/// A window that renders the composed wagon-map HTML (real vr.fi floorplan SVGs + occupancy
/// strips) in a WebView2. The HTML is written to a temp file and navigated to, which sidesteps
/// NavigateToString's size limit (the inlined SVGs can be large).
/// </summary>
public sealed class WagonMapView : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    private WagonMapView(string title)
    {
        Text = title;
        Width = 1180;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
    }

    public static async Task ShowAsync(string html, string title)
    {
        var view = new WagonMapView(title);
        view.Show();
        await view.LoadAsync(html);
    }

    private async Task LoadAsync(string html)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrSeats", "wagonmap");
        Directory.CreateDirectory(dir);
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dir, "wv2"));
        await _web.EnsureCoreWebView2Async(env);

        string file = Path.Combine(dir, "map.html");
        await File.WriteAllTextAsync(file, html);
        _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
    }
}
