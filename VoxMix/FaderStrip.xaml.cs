using System.Windows;
using System.Windows.Controls;

namespace VoxMix;

public partial class FaderStrip : UserControl
{
    public event Action Changed;

    /// <summary>Nilai 0..1</summary>
    public double Value { get => S.Value / 100.0; set => S.Value = value * 100.0; }
    public bool Muted { get => M.IsChecked == true; set => M.IsChecked = value; }

    public FaderStrip() { InitializeComponent(); }

    /// <summary>Level meter 0..1 (0 = kosong).</summary>
    public void SetLevel(double l)
    {
        double h = MeterBox.ActualHeight;
        Cover.Height = Math.Max(0, (1 - Math.Clamp(l, 0, 1)) * h) + 1;
    }

    void S_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Val == null) return;
        Val.Text = Math.Round(S.Value).ToString("0") + "%";
        Changed?.Invoke();
    }

    void M_Click(object sender, RoutedEventArgs e) => Changed?.Invoke();
}
