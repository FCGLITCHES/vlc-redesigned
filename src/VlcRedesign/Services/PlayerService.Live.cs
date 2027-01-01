using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace VlcRedesign.Services;

/// <summary>
/// Things that change while an item plays without re-opening it: the size and height of the subtitles, and the screen
/// the picture goes to (a Chromecast or TV found on the network).
/// </summary>
public sealed partial class PlayerService
{
    private int _subtitleScale = 100, _subtitleMargin;

    /// <summary>
    /// Size of the subtitles in percent of their normal size (25-500). libVLC's text renderer inherits "sub-text-scale"
    /// from the player each time it draws a line, so a change shows from the next line on.
    /// </summary>
    public int SubtitleScale
    {
        get => _subtitleScale;
        set
        {
            _subtitleScale = Math.Clamp(value, 25, 500);
            int scale = _subtitleScale;
            Send(() => SetVariable(_player.NativeReference, "sub-text-scale", scale, create: true));
        }
    }

    /// <summary>How far the subtitles are raised from their own place, in pixels of the output; negative lowers them.</summary>
    public int SubtitleMargin
    {
        get => _subtitleMargin;
        set
        {
            _subtitleMargin = value;
            Send(() =>
            {
                // The player's copy is what the next video output starts from; the running outputs each have their own.
                SetVariable(_player.NativeReference, "sub-margin", value, create: true);
                foreach (var vout in HoldChildren("video output"))
                {
                    var_SetChecked(vout, "sub-margin", VarInteger, value);
                    vlc_object_release(vout);
                }
            });
        }
    }

    /// <summary>The player's child objects of one type, each held: release them.</summary>
    private List<IntPtr> HoldChildren(string type)
    {
        var found = new List<IntPtr>();
        IntPtr list = vlc_list_children(_player.NativeReference);
        if (list == IntPtr.Zero) return found;
        try
        {
            int count = Marshal.ReadInt32(list, 4);
            IntPtr children = Marshal.ReadIntPtr(list, 8);
            for (int i = 0; i < count; i++)
            {
                IntPtr child = Marshal.ReadIntPtr(children, i * 8);
                if (child != IntPtr.Zero && Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(child)) == type) found.Add(vlc_object_hold(child));
            }
        }
        finally { vlc_list_release(list); }
        return found;
    }

    // ---------------------------------------------------------------- casting

    private RendererDiscoverer? _discoverer;
    private readonly List<RendererItem> _renderers = [];

    /// <summary>Devices found on the network that can show the video (Chromecast and compatible TVs).</summary>
    public IReadOnlyList<RendererItem> Renderers => _renderers;

    /// <summary>The device playing in place of this window; null when the window plays.</summary>
    public RendererItem? Renderer { get; private set; }

    public event EventHandler? RenderersChanged;

    /// <summary>Starts looking for devices; false when libVLC has no way to look here.</summary>
    public bool StartDiscovery()
    {
        if (_discoverer != null) return true;
        var service = _libVlc.RendererList.FirstOrDefault(r => r.Name.Contains("microdns", StringComparison.OrdinalIgnoreCase));
        if (service.Name == null) return false;
        var discoverer = new RendererDiscoverer(_libVlc, service.Name);
        // libVLC calls from its own thread; the item stays valid until its deletion is announced.
        discoverer.ItemAdded += (_, e) => { var item = e.RendererItem; Post(() => { if (_renderers.All(r => r.Name != item.Name || r.Type != item.Type)) _renderers.Add(item); RenderersChanged?.Invoke(this, EventArgs.Empty); }); };
        discoverer.ItemDeleted += (_, e) =>
        {
            var name = e.RendererItem.Name;
            Post(() => { if (Renderer?.Name != name) _renderers.RemoveAll(r => r.Name == name); RenderersChanged?.Invoke(this, EventArgs.Empty); });
        };
        if (!discoverer.Start()) { discoverer.Dispose(); return false; }
        _discoverer = discoverer;
        return true;
    }

    /// <summary>
    /// Plays on <paramref name="device"/>, or back in the window for null, from where the item is now. libVLC takes the
    /// device when an item opens, so the current one is opened again in place.
    /// </summary>
    public void CastTo(RendererItem? device)
    {
        if (ReferenceEquals(Renderer, device)) return;
        Renderer = device;
        Send(() => { _player.Stop(); _player.SetRenderer(device); });
        RenderersChanged?.Invoke(this, EventArgs.Empty);
        if (Current != null) Reload();
    }

    private void StopDiscovery()
    {
        _discoverer?.Stop();
        _discoverer?.Dispose();
        _discoverer = null;
    }

    /// <summary>Language codes ("eng", "fr") of the subtitle tracks inside the file, by track id.</summary>
    public IReadOnlyDictionary<int, string> SubtitleLanguages
    {
        get
        {
            var map = new Dictionary<int, string>();
            try
            {
                foreach (var t in CurrentMedia()?.Tracks ?? [])
                    if (t.TrackType == TrackType.Text && !string.IsNullOrEmpty(t.Language)) map[t.Id] = t.Language;
            }
            catch (Exception ex) { Diagnostics.Note("subtitle languages: " + ex.Message); }
            return map;
        }
    }
}
