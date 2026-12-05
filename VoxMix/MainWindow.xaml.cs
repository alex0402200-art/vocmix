using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
        public int Source { get; set; }
        public int FxMode { get; set; }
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

    readonly AudioEngine engine = new();
    readonly MMDeviceEnumerator en = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly List<DeviceItem> mics = new();
    readonly List<DeviceItem> outs = new();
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
        SelectByName(MicCombo, mics, s.Mic);
        SelectByName(OutCombo, outs, s.Out);
        MonoCheck.IsChecked = s.Mono;
        foreach (var t in Tones) if (s.V.TryGetValue(t.Name, out var v)) t.Value = v;
        foreach (var f in Faders) if (s.V.TryGetValue(f.Name, out var v)) f.Value = v;
        FxStudio.IsChecked = s.FxMode == 0;
        FxEcho.IsChecked = s.FxMode == 1;
        FxHall.IsChecked = s.FxMode == 2;
        SourceCombo.SelectedIndex = Math.Clamp(s.Source, 0, 1);
        engine.Music.Source = SourceCombo.SelectedIndex;
        ready = true;
        PushParams();
        timer.Start();

        try
        {
            await Web.EnsureCoreWebView2Async();
            Web.CoreWebView2.Navigate("https://www.youtube.com");
        }
        catch (Exception ex)
        {
            Status.Text = "Layar YouTube tidak bisa dimuat (" + ex.Message +
                "). Pasang WebView2 Runtime dari https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        }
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
        MicCombo.ItemsSource = mics;
        OutCombo.ItemsSource = outs;
        MicCombo.SelectedIndex = 0;
        OutCombo.SelectedIndex = 0;
    }

    static void SelectByName(ComboBox cb, List<DeviceItem> list, string name)
    {
        int i = list.FindIndex(x => x.Name == name);
        if (i >= 0) cb.SelectedIndex = i;
    }

    MMDevice Resolve(List<DeviceItem> list, ComboBox cb, DataFlow flow)
    {
        if (cb.SelectedItem is DeviceItem it && it.Device != null) return it.Device;
        var usb = list.Skip(1).FirstOrDefault(x => x.Name.Contains("USB", StringComparison.OrdinalIgnoreCase));
        if (usb != null) return usb.Device;
        return en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
    }

    // ---------- mixer ----------
    void StartMixer()
    {
        try
        {
            var mic = Resolve(mics, MicCombo, DataFlow.Capture);
            var o = Resolve(outs, OutCombo, DataFlow.Render);
            PushParams();
            engine.Start(mic, o);
            StartBtn.Content = "Stop Mixer";
            Status.Text = "Berjalan - Mic: " + mic.FriendlyName + "  |  Keluar: " + o.FriendlyName;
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
        v.Fx.Mode = FxEcho.IsChecked == true ? 1 : FxHall.IsChecked == true ? 2 : 0;
    }

    void Param_Changed() => PushParams();
    void Mono_Click(object sender, RoutedEventArgs e) => PushParams();

    void Fx_Click(object sender, RoutedEventArgs e)
    {
        foreach (var b in new[] { FxStudio, FxEcho, FxHall }) b.IsChecked = ReferenceEquals(b, sender);
        PushParams();
    }

    // ---------- musik ----------
    void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        engine.Music.Source = SourceCombo.SelectedIndex;
        if (engine.Running) { StopMixer(); StartMixer(); }
        if (SourceCombo.SelectedIndex == 1)
            Status.Text = "Mode Audio YouTube: output Windows (default) harus BEDA dari output aplikasi. Lihat README.";
    }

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
            SourceCombo.SelectedIndex = 0;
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
            Mic = (MicCombo.SelectedItem as DeviceItem)?.Name ?? "",
            Out = (OutCombo.SelectedItem as DeviceItem)?.Name ?? "",
            Mono = MonoCheck.IsChecked == true,
            Source = SourceCombo.SelectedIndex,
            FxMode = FxEcho.IsChecked == true ? 1 : FxHall.IsChecked == true ? 2 : 0
        };
        foreach (var t in Tones) s.V[t.Name] = t.Value;
        foreach (var f in Faders) s.V[f.Name] = f.Value;
        s.Save();
    }
}
