using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal sealed class TunnelWindow : Window
{
    private readonly TextBox bearing = new() { Width = 85, Margin = new Thickness(6, 0, 15, 0), Padding = new Thickness(4) };
    private readonly TextBox speed = new() { Width = 65, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4) };
    private readonly TextBlock error = Label("", 12, true, Ink(0xAB3528));
    private readonly TextBlock source = Label("", 12, false, Muted);
    private TunnelInlet? preset;
    public TunnelInlet Inlet { get; private set; }
    public bool Volume { get; private set; }
    public bool Openings { get; private set; }

    public TunnelWindow(Window owner, Wind? wind, string windSource, TunnelInlet? previous, bool volume,
        bool openings = true, WindModel model = null)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "Wind Tunnel · CFD";
        Width = 510;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Background = Paper;
        var stack = new StackPanel { Margin = new Thickness(20) };
        Content = stack;
        stack.Children.Add(Label("Wind Tunnel · CFD", 22, true));
        stack.Children.Add(new TextBlock
        {
            Text = "Choose an exterior or indoor airflow study. A and B share one fixed inlet.",
            TextWrapping = TextWrapping.Wrap, Foreground = Muted, Margin = new Thickness(0, 5, 0, 16)
        });
        var mode = new ComboBox
        {
            ItemsSource = new[] { "3D animation · exterior CFD", "2D CFD · horizontal plane", "3D CFD · doors and windows open" },
            SelectedIndex = openings ? 2 : volume ? 0 : 1,
            Margin = new Thickness(0, 0, 0, 13),
            Padding = new Thickness(5)
        };
        System.Windows.Automation.AutomationProperties.SetName(mode, "Wind calculation mode");
        Volume = volume;
        Openings = openings;
        var guidance = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Muted, Margin = new Thickness(0, 7, 0, 12)
        };
        void SetMode()
        {
            Volume = mode.SelectedIndex != 1;
            Openings = mode.SelectedIndex == 2;
            guidance.Text = Openings
                ? $"Assumed open for wind · {model?.Doors ?? 0} Revit doors / {model?.Windows ?? 0} Revit windows. " +
                    "Existing gaps also pass wind. See violet opening marks and dashed paths in 2D Plan."
                : "Colors indicate relative speed. Use the reduced model for comparing orientations and wakes.";
        }
        SetMode();
        mode.SelectionChanged += (_, _) => SetMode();
        stack.Children.Add(mode);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Label("From ° True North", 13, true));
        row.Children.Add(bearing);
        row.Children.Add(Label("Inlet m/s", 13, true));
        row.Children.Add(speed);
        stack.Children.Add(row);
        System.Windows.Automation.AutomationProperties.SetName(bearing, "Wind from True North");
        System.Windows.Automation.AutomationProperties.SetName(speed, "Inlet speed m/s");
        var demo = new TunnelInlet(270, 3) { Source = "Demo inlet" };
        var presets = new WrapPanel { Margin = new Thickness(0, 8, 0, 3) };
        if (wind is { Speed: > 0 } current)
        {
            var studyInlet = new TunnelInlet(current.From, current.Speed) { Source = windSource };
            presets.Children.Add(Button("Use study wind", () => Fill(studyInlet)));
            Fill(previous ?? studyInlet);
        }
        else Fill(previous ?? demo);
        presets.Children.Add(Button("Demo inlet · W at 3 m/s", () => Fill(demo)));
        stack.Children.Add(presets);
        stack.Children.Add(source);
        bearing.TextChanged += (_, _) => ShowSource();
        speed.TextChanged += (_, _) => ShowSource();
        stack.Children.Add(error);
        stack.Children.Add(guidance);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Button("Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        var solve = Button("Solve A / B", Apply, "tunnel", true);
        solve.IsDefault = true;
        footer.Children.Add(cancel);
        footer.Children.Add(solve);
        stack.Children.Add(footer);
    }

    private void Fill(TunnelInlet value)
    {
        preset = value;
        bearing.Text = value.From.ToString("0.##", CultureInfo.InvariantCulture);
        speed.Text = value.Speed.ToString("0.##", CultureInfo.InvariantCulture);
        ShowSource();
        error.Text = "";
    }

    private string InletSource()
    {
        if (preset is { } selected &&
            bearing.Text == selected.From.ToString("0.##", CultureInfo.InvariantCulture) &&
            speed.Text == selected.Speed.ToString("0.##", CultureInfo.InvariantCulture))
            return selected.Source ?? "Manual inlet";
        return "Manual inlet";
    }

    private void ShowSource() => source.Text = "Inlet source · " + InletSource();

    private void Apply()
    {
        if (!Climate.Number(bearing.Text, out double from) || from < 0 || from > 360 ||
            !Climate.Number(speed.Text, out double value) || value <= 0 || value > 40)
        {
            error.Text = "Use a bearing from 0 to 360° and speed above 0 through 40 m/s.";
            return;
        }
        Inlet = new TunnelInlet(Climate.Wrap(from), value) { Source = InletSource() };
        DialogResult = true;
    }
}

