using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal sealed class SettingsWindow : Window
{
    private readonly StudyState s;
    private readonly TextBox coordinates = new();
    private readonly TextBox time = new();
    private readonly DatePicker date = new();
    private readonly CheckBox full = new() { Content = "Show full-day timeline (00:00–23:59)" };
    private readonly TextBlock station = Label("", 12, false, Muted);
    private readonly TextBlock windHint = Label("", 12, false, Muted);
    private readonly ComboBox windSource = new() { Padding = new Thickness(5), Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock check = Label("", 12, true);
    private readonly ComboBox pins = new() { Visibility = Visibility.Collapsed };
    private Weather pending;
    public bool FullDay { get; private set; }
    public int Minute { get; private set; }

    public SettingsWindow(Window owner, StudyState state, bool fullDay)
    {
        s = state;
        pending = s.Weather;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "Study Settings";
        Width = 550;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Background = Paper;
        var stack = new StackPanel { Margin = new Thickness(22, 17, 22, 17) };
        MaxHeight = SystemParameters.WorkArea.Height;
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        stack.Children.Add(Label("Study Settings", 24, true));
        stack.Children.Add(new TextBlock
        {
            Text = "These inputs are shared by A and B. Model True North stays fixed.",
            Foreground = Muted, Margin = new Thickness(0, 4, 0, 15)
        });
        stack.Children.Add(Label("Project coordinates · latitude, longitude", 14, true));
        coordinates.Text = FormattableString.Invariant($"{s.Latitude:0.000000}, {s.Longitude:0.000000}");
        coordinates.Padding = new Thickness(6);
        coordinates.Margin = new Thickness(0, 5, 0, 5);
        System.Windows.Automation.AutomationProperties.SetName(coordinates, "Project coordinates latitude longitude");
        stack.Children.Add(coordinates);
        var loc = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        loc.Children.Add(Button("Verify coordinates", () => Verify()));
        loc.Children.Add(Button("Import KML pins…", ImportKml));
        stack.Children.Add(loc);
        pins.Margin = new Thickness(0, 0, 0, 5);
        System.Windows.Automation.AutomationProperties.SetName(pins, "KML pin");
        stack.Children.Add(pins);
        check.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(check);
        Verify();

        var timing = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 7) };
        timing.Children.Add(Label("Date", 14, true));
        date.SelectedDate = s.Date;
        date.Width = 145;
        date.Margin = new Thickness(8, 0, 16, 0);
        timing.Children.Add(date);
        timing.Children.Add(Label("Time ICT", 14, true));
        time.Text = s.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        time.Width = 73;
        time.Padding = new Thickness(5);
        time.Margin = new Thickness(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(time, "Time ICT");
        timing.Children.Add(time);
        stack.Children.Add(timing);
        full.IsChecked = fullDay;
        stack.Children.Add(full);

        var windTitle = Label("Wind source · shared by A and B", 14, true);
        windTitle.Margin = new Thickness(0, 13, 0, 0);
        stack.Children.Add(windTitle);
        windSource.ItemsSource = new[]
        {
            "Thailand · season by study date",
            "ฤดูฝน · SW monsoon (225°)",
            "ฤดูหนาว · NE monsoon (045°)",
            "ฤดูร้อน · SE transition scenario (135°)",
            "EPW · hourly station data"
        };
        System.Windows.Automation.AutomationProperties.SetName(windSource, "Wind source");
        windSource.SelectedIndex = (int)s.WindSource;
        windSource.SelectionChanged += (_, _) => WindLabel();
        date.SelectedDateChanged += (_, _) => WindLabel();
        stack.Children.Add(windSource);
        windHint.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(windHint);
        WindLabel();

        var weather = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 7) };
        weather.Children.Add(Button("Load Thai EPW…", LoadWeather, "export", true));
        weather.Children.Add(Button("Clear EPW", () => { pending = null; WeatherLabel(); }));
        stack.Children.Add(weather);
        station.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(station);
        WeatherLabel();

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0) };
        var cancel = Button("Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        footer.Children.Add(cancel);
        var apply = Button("Apply to A and B", Apply, null, true);
        apply.IsDefault = true;
        footer.Children.Add(apply);
        stack.Children.Add(footer);
    }

    private bool Verify()
    {
        if (!Climate.Coordinates(coordinates.Text, out double lat, out double lon))
        {
            check.Text = "Enter two decimal values, e.g. 13.7563, 100.5018.";
            check.Foreground = Ink(0xAE3E28);
            return false;
        }
        bool likelyThai = lat >= 5.5 && lat <= 20.7 && lon >= 97 && lon <= 106;
        check.Text = FormattableString.Invariant($"Preview  ·  Latitude {lat:0.000000}°   Longitude {lon:0.000000}°   ·   UTC+07:00")
            + (likelyThai ? "" : "\nOutside Thailand’s approximate coordinate range. Check both values.");
        check.Foreground = likelyThai ? Ink(0x25664F) : Ink(0x936003);
        return true;
    }

    private void ImportKml()
    {
        var file = new OpenFileDialog { Filter = "Google Earth KML (*.kml)|*.kml", CheckFileExists = true };
        if (file.ShowDialog(this) != true) return;
        try
        {
            var data = Climate.ReadKml(file.FileName);
            if (data.Length == 0) throw new FormatException("No valid Point placemarks were found.");
            var items = data.Select(p => new Pin(p.Name, p.Lat, p.Lon)).ToArray();
            pins.SelectionChanged -= OnPin;
            pins.ItemsSource = items;
            pins.SelectionChanged += OnPin;
            pins.Visibility = Visibility.Visible;
            pins.SelectedIndex = 0;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "KML import"); }
    }

    private sealed record Pin(string Name, double Lat, double Lon)
    {
        public override string ToString() => FormattableString.Invariant($"{Name}   ·   {Lat:0.000000}, {Lon:0.000000}");
    }

    private void OnPin(object sender, SelectionChangedEventArgs e)
    {
        if (pins.SelectedItem is not Pin p) return;
        coordinates.Text = FormattableString.Invariant($"{p.Lat:0.000000}, {p.Lon:0.000000}");
        Verify();
    }

    private void LoadWeather()
    {
        var file = new OpenFileDialog { Filter = "EnergyPlus weather (*.epw)|*.epw", CheckFileExists = true };
        if (file.ShowDialog(this) != true) return;
        try
        {
            pending = Weather.Load(file.FileName);
            windSource.SelectedIndex = (int)WindMode.HourlyEpw;
            WeatherLabel();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "EPW import"); }
    }

    private void WeatherLabel()
    {
        station.Text = pending == null ? "EPW · choose an hourly station file at UTC+07:00."
            : $"{pending.Station}\n{pending.Source}\n{pending.Period}\n{Path.GetFileName(pending.Path)}";
    }

    private void WindLabel()
    {
        var mode = ThaiSeasonalWind.Resolve((WindMode)windSource.SelectedIndex, date.SelectedDate ?? s.Date);
        windHint.Text = ThaiSeasonalWind.Scenario(mode) is Wind wind
            ? $"{ThaiSeasonalWind.Label(mode)} · {Climate.WindDirectionLabel(wind.From)} True North\n" +
                "TMD seasonal pattern · 3 m/s study input · local winds may vary."
            : "Wind direction and speed follow the selected station and timeline hour.";
    }

    private void Apply()
    {
        if (!Verify() || !Climate.Coordinates(coordinates.Text, out double lat, out double lon)) return;
        if (!TimeSpan.TryParseExact(time.Text.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out var value) &&
            !TimeSpan.TryParseExact(time.Text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out value))
        {
            MessageBox.Show(this, "Use a 24-hour time, e.g. 15:00.", "Study time");
            return;
        }
        if (!date.SelectedDate.HasValue) { MessageBox.Show(this, "Select a study date.", "Study date"); return; }
        Minute = (int)value.TotalMinutes;
        FullDay = full.IsChecked == true || Minute < 360 || Minute > 1080;
        s.Date = date.SelectedDate.Value;
        s.Latitude = lat;
        s.Longitude = lon;
        s.Weather = pending;
        s.WindSource = (WindMode)windSource.SelectedIndex;
        DialogResult = true;
    }
}
