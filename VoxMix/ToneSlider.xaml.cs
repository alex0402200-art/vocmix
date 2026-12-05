using System.Windows;
using System.Windows.Controls;

namespace VoxMix;

public partial class ToneSlider : UserControl
{
    string unit = "dB";
    public event Action Changed;

    public string Label { get => Lbl.Text; set => Lbl.Text = value; }
    public string Unit { get => unit; set { unit = value; UpdateText(); } }
    public double Minimum { get => S.Minimum; set => S.Minimum = value; }
    public double Maximum { get => S.Maximum; set => S.Maximum = value; }
    public double Value { get => S.Value; set => S.Value = value; }

    public ToneSlider()
    {
        InitializeComponent();
        S.Minimum = -12;
        S.Maximum = 12;
        S.Value = 0;
        UpdateText();
    }

    void S_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateText();
        Changed?.Invoke();
    }

    void UpdateText()
    {
        if (Val == null || S == null) return;
        double v = Math.Round(S.Value);
        Val.Text = unit == "%" ? v.ToString("0") + "%" : (v > 0 ? "+" : "") + v.ToString("0") + " dB";
    }
}
