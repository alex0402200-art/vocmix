using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using VoxMix.Audio;

namespace VoxMix;

public partial class MainWindow : Window
{
    sealed class DeviceItem
    {
        public string Name { get; set; }
        public MMDevice Device { get; set; }
    }

    sealed class Settings
    {
        public string Mic { get; set; } = "";
        public string Out { get; set; } = "";
        public bool Mono { get; set; } = true;
        public int FxMode { get; set; } = 1;
        public Dictionary<string, double> V { get; set; } = new();

        static string FilePath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxMix", "settings.json");

        public static Settings Load()
        {
            try { return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { return new Settings(); }
        }

        public void Save()
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                System.IO.File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
            }
            catch { }
        }
    }

    static readonly string[] FxNames =
        { "Bersih (tanpa efek)", "Studio", "Hall", "Gema", "Echo cepat", "Panggung" };

    readonly AudioEngine engine = new();
    readonly MMDeviceEnumerator en = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly List<DeviceItem> mics = new();
    readonly List<DeviceItem> outs = new();
    DeviceItem selMic, selOut;
    int fxMode = 1;
    bool ready;
    float mmMusic, mmMic, mmFx;
    int clipHold;

    ToneSlider[] Tones => new[] { MusicHi, MusicMid, MusicLo, MicHi, MicMid, MicLo, MicComp };
    FaderStrip[] Faders => new[] { MusicFader, MicFader, FxFader };

    public MainWindow()
    {
        InitializeComponent();
        Web.CreationProperties = new CoreWebView2CreationProperties
        {
            AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
            UserDataFolder = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxMix", "WebView2")
        };
        timer.Tick += Tick;
        engine.Error += msg => Dispatcher.BeginInvoke(new Action(() =>
        {
            StopMixer();
            Status.Text = "Error audio: " + msg;
        }));
        Loaded += async (_, _) => await InitAsync();
        Closing += (_, _) =>
        {
            SaveSettings();
            timer.Stop();
            engine.Dispose();
        };
    }

    async Task InitAsync()
    {
        LoadDevices();
        var s = Settings.Load();
        selMic = mics.FirstOrDefault(x => x.Name == s.Mic) ?? mics[0];
        selOut = outs.FirstOrDefault(x => x.Name == s.Out) ?? outs[0];
        MonoCheck.IsChecked = s.Mono;
        fxMode = Math.Clamp(s.FxMode, 0, FxNames.Length - 1);
        foreach (var t in Tones) if (s.V.TryGetValue(t.Name, out var v)) t.Value = v;
        foreach (var f in Faders) if (s.V.TryGetValue(f.Name, out var v)) f.Value = v;
        UpdateButtons();
        ready = true;
        PushParams();
        timer.Start();

        try
        {
            await Web.EnsureCoreWebView2Async();
            await Web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(HookJs);
            Web.CoreWebView2.NavigationCompleted += (_, _) => PushWeb();
            Web.CoreWebView2.Navigate("https://www.youtube.com");
        }
        catch (Exception ex)
        {
            Status.Text = "Layar YouTube tidak bisa dimuat (" + ex.Message +
                "). Pasang WebView2 Runtime dari https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        }
    }

    // ---------- tombol Input / Output / Efek ----------
    void UpdateButtons()
    {
        InTxt.Text = "Input: " + (selMic?.Name ?? "Otomatis") + "  \u25BE";
        OutTxt.Text = "Output: " + (selOut?.Name ?? "Otomatis") + "  \u25BE";
        FxTxt.Text = FxNames[fxMode] + "  \u25BE";
    }

    void ShowMenu(FrameworkElement anchor, PlacementMode where, IEnumerable<(string Text, bool Checked, Action Pick)> items)
    {
        var cm = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = where,
            MinWidth = anchor.ActualWidth
        };
        foreach (var it in items)
        {
            var pick = it.Pick;
            var mi = new MenuItem { Header = it.Text, IsChecked = it.Checked, Padding = new Thickness(6, 8, 6, 8) };
            mi.Click += (_, _) => pick();
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    void In_Click(object sender, RoutedEventArgs e)
    {
        LoadDevices();
        ShowMenu(InBtn, PlacementMode.Top, mics.Select(d => (d.Name, d == selMic || d.Name == selMic?.Name, (Action)(() =>
        {
            selMic = d; UpdateButtons();
            if (engine.Running) { StopMixer(); StartMixer(); }
        }))));
    }

    void Out_Click(object sender, RoutedEventArgs e)
    {
        LoadDevices();
        ShowMenu(OutBtn, PlacementMode.Top, outs.Select(d => (d.Name, d == selOut || d.Name == selOut?.Name, (Action)(() =>
        {
            selOut = d; UpdateButtons();
            if (engine.Running) { StopMixer(); StartMixer(); }
        }))));
    }

    void Fx_Click(object sender, RoutedEventArgs e)
    {
        ShowMenu(FxBtn, PlacementMode.Bottom, FxNames.Select((n, i) => (n, i == fxMode, (Action)(() =>
        {
            fxMode = i; UpdateButtons(); PushParams();
        }))));
    }

    // ---------- perangkat ----------
    void LoadDevices()
    {
        mics.Clear(); outs.Clear();
        mics.Add(new DeviceItem { Name = "Otomatis (utamakan USB)", Device = null });
        outs.Add(new DeviceItem { Name = "Otomatis (utamakan USB)", Device = null });
        try
        {
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                mics.Add(new DeviceItem { Name = d.FriendlyName, Device = d });
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                outs.Add(new DeviceItem { Name = d.FriendlyName, Device = d });
        }
        catch (Exception ex) { Status.Text = "Gagal membaca perangkat audio: " + ex.Message; }
        // jaga pilihan saat ini tetap menunjuk ke objek yang baru
        if (selMic != null) selMic = mics.FirstOrDefault(x => x.Name == selMic.Name) ?? mics[0];
        if (selOut != null) selOut = outs.FirstOrDefault(x => x.Name == selOut.Name) ?? outs[0];
    }

    MMDevice Resolve(DeviceItem sel, List<DeviceItem> list, DataFlow flow)
    {
        if (sel?.Device != null) return sel.Device;
        var usb = list.Skip(1).FirstOrDefault(x => x.Name.Contains("USB", StringComparison.OrdinalIgnoreCase));
        if (usb != null) return usb.Device;
        return en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
    }

    // ---------- mixer ----------
    void StartMixer()
    {
        try
        {
            var mic = Resolve(selMic, mics, DataFlow.Capture);
            var o = Resolve(selOut, outs, DataFlow.Render);
            PushParams();
            engine.Start(mic, o);
            StartBtn.Content = "Stop Mixer";
            Status.Text = "Berjalan - Input: " + mic.FriendlyName + "  |  Output: " + o.FriendlyName;
        }
        catch (Exception ex)
        {
            engine.Stop();
            StartBtn.Content = "Mulai Mixer";
            Status.Text = "Gagal memulai: " + ex.Message;
        }
    }

    void StopMixer()
    {
        engine.Stop();
        StartBtn.Content = "Mulai Mixer";
        Status.Text = "Mixer berhenti.";
    }

    void Start_Click(object sender, RoutedEventArgs e)
    {
        if (engine.Running) StopMixer(); else StartMixer();
    }

    void PushParams()
    {
        if (!ready) return;
        var m = engine.Music;
        m.Volume = (float)MusicFader.Value;
        m.Mute = MusicFader.Muted;
        m.Eq.HighDb = (float)MusicHi.Value;
        m.Eq.MidDb = (float)MusicMid.Value;
        m.Eq.LowDb = (float)MusicLo.Value;

        var v = engine.Voice;
        v.MicVol = (float)MicFader.Value;
        v.MicMute = MicFader.Muted;
        v.Eq.HighDb = (float)MicHi.Value;
        v.Eq.MidDb = (float)MicMid.Value;
        v.Eq.LowDb = (float)MicLo.Value;
        v.Comp.Amount = (float)(MicComp.Value / 100.0);
        v.FxVol = (float)FxFader.Value;
        v.FxMute = FxFader.Muted;
        v.Mono = MonoCheck.IsChecked == true;
        v.Fx.Mode = fxMode;
        PushWeb();
    }

    void Param_Changed() => PushParams();
    void Mono_Click(object sender, RoutedEventArgs e) => PushParams();

    // ---------- musik dari laptop ----------
    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Audio|*.mp3;*.wav;*.aac;*.m4a;*.wma;*.flac|Semua file|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            engine.Music.Open(dlg.FileName);
            Status.Text = "File dimuat: " + engine.Music.FileName;
        }
        catch (Exception ex) { Status.Text = "Gagal membuka file: " + ex.Message; }
    }

    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!engine.Music.HasFile) { Open_Click(sender, e); if (!engine.Music.HasFile) return; }
        if (engine.Music.Playing) { engine.Music.Pause(); return; }
        if (!engine.Running) StartMixer();
        engine.Music.Play();
    }

    void StopFile_Click(object sender, RoutedEventArgs e) => engine.Music.StopFile();

    // ---------- YouTube ----------
    void Go_Click(object sender, RoutedEventArgs e) => Navigate();

    void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Navigate();
    }

    void Navigate()
    {
        var t = UrlBox.Text.Trim();
        if (t.Length == 0 || Web.CoreWebView2 == null) return;
        string url;
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = t;
        else if (t.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || t.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
            url = "https://" + t;
        else
            url = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(t);
        Web.CoreWebView2.Navigate(url);
    }

    // ---------- Musik (Treble/Mid/Bass + volume) untuk audio YouTube di layar ----------
    // Audio YouTube diputar oleh WebView2 langsung ke output default Windows, jadi
    // EQ dan volume-nya diterapkan di dalam halaman YouTube lewat Web Audio.
    const string HookJs = @"
(function(){
  if (window.__vox) return;
  var V = window.__vox = { ctx:null, ns:[], vol:0.6, lo:0, mid:0, hi:0, mute:false };
  function apply(){
    for (var i=0;i<V.ns.length;i++){
      var n=V.ns[i];
      n.lo.gain.value=V.lo; n.mi.gain.value=V.mid; n.hi.gain.value=V.hi;
      n.g.gain.value = V.mute ? 0 : V.vol*V.vol;
    }
  }
  V.set=function(vol,lo,mid,hi,mute){ V.vol=vol; V.lo=lo; V.mid=mid; V.hi=hi; V.mute=mute; apply(); };
  function hook(v){
    if (v.__vox) return; v.__vox=1;
    try{
      var c=V.ctx||(V.ctx=new (window.AudioContext||window.webkitAudioContext)());
      var s=c.createMediaElementSource(v);
      var lo=c.createBiquadFilter(); lo.type='lowshelf'; lo.frequency.value=200;
      var mi=c.createBiquadFilter(); mi.type='peaking'; mi.frequency.value=1200; mi.Q.value=0.8;
      var hi=c.createBiquadFilter(); hi.type='highshelf'; hi.frequency.value=3500;
      var g=c.createGain();
      s.connect(lo); lo.connect(mi); mi.connect(hi); hi.connect(g); g.connect(c.destination);
      V.ns.push({lo:lo,mi:mi,hi:hi,g:g}); apply();
      v.addEventListener('play',function(){ if (c.state==='suspended') c.resume(); });
      if (c.state==='suspended') c.resume();
    }catch(e){}
  }
  function scan(){ var vs=document.querySelectorAll('video'); for (var i=0;i<vs.length;i++) hook(vs[i]); }
  document.addEventListener('DOMContentLoaded',scan);
  new MutationObserver(scan).observe(document,{childList:true,subtree:true});
  setInterval(scan,1000);
})();
";

    void PushWeb()
    {
        if (!ready || Web.CoreWebView2 == null) return;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        string js = string.Format(ci, "window.__vox&&window.__vox.set({0},{1},{2},{3},{4})",
            MusicFader.Value, MusicLo.Value, MusicMid.Value, MusicHi.Value,
            MusicFader.Muted ? "true" : "false");
        _ = Web.CoreWebView2.ExecuteScriptAsync(js);
    }

    // ---------- meter ----------
    static double ToLevel(float p) => p <= 0f ? 0 : Math.Clamp((20 * Math.Log10(p) + 60) / 60, 0, 1);

    void Tick(object sender, EventArgs e)
    {
        mmMusic = Math.Max(engine.Music.Meter.Take(), mmMusic * 0.85f);
        mmMic = Math.Max(engine.Voice.MicMeter.Take(), mmMic * 0.85f);
        mmFx = Math.Max(engine.Voice.FxMeter.Take(), mmFx * 0.85f);
        MusicFader.SetLevel(ToLevel(mmMusic));
        MicFader.SetLevel(ToLevel(mmMic));
        FxFader.SetLevel(ToLevel(mmFx));

        PlayBtn.Content = engine.Music.Playing ? "Jeda" : "Putar";
        FileTxt.Text = engine.Music.HasFile ? engine.Music.FileName + "   " + engine.Music.TimeText : "Belum ada file";

        if (engine.TakeClip()) clipHold = 30;
        if (clipHold > 0) clipHold--;
        ClipTxt.Visibility = clipHold > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    // ---------- simpan pengaturan ----------
    void SaveSettings()
    {
        var s = new Settings
        {
            Mic = selMic?.Name ?? "",
            Out = selOut?.Name ?? "",
            Mono = MonoCheck.IsChecked == true,
            FxMode = fxMode
        };
        foreach (var t in Tones) s.V[t.Name] = t.Value;
        foreach (var f in Faders) s.V[f.Name] = f.Value;
        s.Save();
    }
}
