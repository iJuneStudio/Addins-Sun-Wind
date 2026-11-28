using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal sealed class StudyWindow : Window
{
    private readonly StudyState s;
    private readonly Grid root = new();
    private readonly Grid workspace = new();
    private readonly Grid[] decks = { new(), new() };
    private readonly Border[,] panes = new Border[2, 3];
    private readonly OrbitView[] orbits = new OrbitView[2];
    private readonly PlanView[] plans = new PlanView[2];
    private readonly SectionView[] sections = new SectionView[2];
    private readonly TextBlock[] planTitles = new TextBlock[2];
    private readonly Button[] views = new Button[3];
    private readonly Slider timeline = new();
    private readonly TimelineTicks ticks = new();
    private readonly TextBox angle = new();
    private readonly TextBlock status = Label("", 11, false, Muted);
    private readonly Button choosePivot, play, aButton, bButton;
    private readonly TextBlock bLabel = Label("B   0°", 15, true, Blue);
    private readonly ComboBox mode;
    private readonly DispatcherTimer frames;
    private readonly DispatcherTimer refresh;
    private readonly DispatcherTimer windCamera;
    private readonly ClimateFrames[] climate;
    private readonly ClimateFrame[] displayed = new ClimateFrame[2];
    private (ClimateInput A, ClimateInput B)? climateRequest;
    private CancellationTokenSource climateCancellation;
    private Task climateTask;
    private bool alternative = true, compare, playing, tunnelMode, closed;
    private readonly Button tunnelButton;
    private CancellationTokenSource solveCancellation;
    private (int Level, Rotation Pose)? solvedGeometry;
    private (int Level, Rotation Pose)? pendingGeometry;
    private TunnelInlet? lastInlet;
    private FlowResult[] fields;
    private bool volumeTunnel = true;
    private bool openingsTunnel = true;
    private string tunnelStatus;
    private int expanded = -1;
    private DateTime lastFrame = DateTime.UtcNow, lastStep = DateTime.UtcNow;

    public StudyWindow(Scene scene, string action)
    {
        s = new StudyState(scene);
        climate = new[] { new ClimateFrames(s), new ClimateFrames(s) };
        windCamera = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(115) };
        windCamera.Tick += (_, _) =>
        {
            windCamera.Stop();
            foreach (var orbit in orbits)
                if (orbit.IsVisible) orbit.RebuildWindForCamera();
        };
        Title = "Sun & Wind Study   ·   " + scene.Title;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = Paper;
        Width = Math.Min(1460, SystemParameters.WorkArea.Width - 55);
        Height = Math.Min(820, SystemParameters.WorkArea.Height - 55);
        MinWidth = 910;
        MinHeight = 590;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowState = WindowState.Maximized;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        root.Background = Paper;
        Content = root;
        foreach (var length in new[] { new GridLength(70), new GridLength(43), new GridLength(1, GridUnitType.Star),
                     new GridLength(82), new GridLength(22) })
            root.RowDefinitions.Add(new RowDefinition { Height = length });

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 10, 4) };
        Toolbar("Sun & Wind Study", "sun", () => { expanded = -1; Layout(); }, true);
        Toolbar("Run Study", "play", RunStudy);
        Toolbar("Study Settings", "settings", Settings);
        Toolbar("Results", "results", Results);
        Toolbar("Export Images", "export", Export);
        Toolbar("Help", "help", () => MessageBox.Show(this, Entry.Help, "Sun & Wind Study"));
        tunnelButton = Toolbar("Wind Tunnel", "tunnel", ToggleTunnel);
        tunnelButton.ToolTip = "Switch between the selected incoming wind and the CFD wind tunnel";
        Place(root, new Border { Child = toolbar, Background = Ink(0xF0F3F8), BorderBrush = StyleKit.Border,
            BorderThickness = new Thickness(0, 0, 0, 1) }, 0);

        Button Toolbar(string name, string icon, Action click, bool active = false)
        {
            var item = Button(name, click, null, active);
            var inside = new StackPanel();
            inside.Children.Add(new Image { Source = Icon(icon, 29), Width = 29, Height = 29, Margin = new Thickness(0, 0, 0, 3) });
            var label = Label(name, 13, active);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            inside.Children.Add(label);
            item.Content = inside;
            item.MinWidth = active ? 147 : 87;
            item.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            if (!active) item.Background = Brushes.Transparent;
            toolbar.Children.Add(item);
            return item;
        }

        var selector = new DockPanel { LastChildFill = true, Margin = new Thickness(11, 5, 11, 5) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(controls, Dock.Right);
        selector.Children.Add(controls);
        angle.Width = 62;
        angle.Margin = new Thickness(6, 0, 6, 0);
        angle.VerticalContentAlignment = VerticalAlignment.Center;
        angle.ToolTip = "Type decimal degrees and press Enter. Positive is clockwise.";
        System.Windows.Automation.AutomationProperties.SetName(angle, "B angle degrees");
        angle.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitAngle(); Keyboard.ClearFocus(); e.Handled = true; } };
        angle.LostKeyboardFocus += (_, _) => CommitAngle();
        controls.Children.Add(Label("B angle °", 12, true));
        controls.Children.Add(angle);
        choosePivot = Button("Set pivot", () =>
        {
            alternative = true;
            s.SetPivot = !s.SetPivot;
            if (expanded != 1 && expanded >= 0) expanded = 1;
            Layout();
        });
        controls.Children.Add(choosePivot);
        controls.Children.Add(Label("View mode", 12, true));
        mode = new ComboBox { Width = 132, Margin = new Thickness(7, 0, 0, 0), ItemsSource = new[] { "Concept Preview", "Compare A / B" },
            SelectedIndex = 0, VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(mode, "View mode");
        mode.SelectionChanged += (_, _) => { compare = mode.SelectedIndex == 1; Layout(); };
        controls.Children.Add(mode);
        var viewBar = new StackPanel { Orientation = Orientation.Horizontal };
        viewBar.Children.Add(new TextBlock { Text = "Views", Foreground = Text, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 13, 0) });
        string[] names = { "3D Orbit", "2D Plan", "Section" };
        string[] icons = { "cube", "plan", "section" };
        for (int i = 0; i < 3; i++)
        {
            int j = i;
            views[i] = Button(names[i], () => TogglePane(j), icons[i], i == 0);
            viewBar.Children.Add(views[i]);
        }
        selector.Children.Add(viewBar);
        Place(root, selector, 1);

        workspace.Margin = new Thickness(5, 0, 5, 0);
        workspace.RowDefinitions.Add(new RowDefinition());
        workspace.RowDefinitions.Add(new RowDefinition());
        var sceneMeshes = new OrbitView.SceneMeshes(scene);
        for (int v = 0; v < 2; v++)
        {
            bool b = v == 1;
            var deck = decks[v];
            foreach (double w in new[] { 34.0, 38.0, 27.0 })
                deck.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            orbits[v] = new OrbitView(s, b, sceneMeshes) { CameraChanged = UpdateCameras };
            plans[v] = new PlanView(s, b, Edited, SetCut);
            sections[v] = new SectionView(s, b);
            panes[v, 0] = Pane(v, 0, "3D Orbit", "cube", orbits[v], null);
            var levels = new ComboBox { ItemsSource = scene.Levels.Select(l => l.Name), SelectedIndex = s.Level, MaxWidth = 135,
                MinWidth = 65, Height = 23, Margin = new Thickness(0, 0, 5, 0) };
            System.Windows.Automation.AutomationProperties.SetName(levels, "Plan level " + (b ? "B" : "A"));
            levels.SelectionChanged += (_, _) =>
            {
                if (levels.SelectedIndex < 0 || s.Level == levels.SelectedIndex) return;
                s.Level = levels.SelectedIndex;
                CheckTunnelGeometry();
                foreach (var combo in levelSelectors)
                    if (combo != null) combo.SelectedIndex = s.Level;
                RefreshNow();
            };
            levelSelectors[v] = levels;
            panes[v, 1] = Pane(v, 1, "2D Plan", "plan", plans[v], levels);
            var cut = new Slider
            {
                Minimum = s.CutMin, Maximum = s.CutMax, Value = s.CutY,
                Width = 87, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true,
                ToolTip = "Move section A–A, or drag its line in plan"
            };
            System.Windows.Automation.AutomationProperties.SetName(cut, "Move section A–A " + (b ? "B" : "A"));
            cut.ValueChanged += (_, _) => SetCut(cut.Value);
            cutSelectors[v] = cut;
            panes[v, 2] = Pane(v, 2, "Section · A–A", "section", sections[v], cut);
            for (int p = 0; p < 3; p++)
            {
                Grid.SetColumn(panes[v, p], p);
                deck.Children.Add(panes[v, p]);
            }
            Place(workspace, deck, v);
        }
        Place(root, workspace, 2);

        var bottom = new Grid { Margin = new Thickness(12, 6, 11, 4) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        play = Button("▶  Play", TogglePlay, null, true);
        play.Margin = new Thickness(0, 19, 12, 5);
        play.Background = Blue;
        play.Content = Label("▶  Play", 17, true, Brushes.White);
        bottom.Children.Add(play);

        var timeBox = new Grid { Margin = new Thickness(3, 0, 13, 0) };
        timeline.Minimum = 360;
        timeline.Maximum = 1080;
        timeline.Value = s.Minute;
        timeline.TickFrequency = 5;
        timeline.IsSnapToTickEnabled = true;
        timeline.IsMoveToPointEnabled = true;
        timeline.Foreground = Blue;
        timeline.Opacity = 0;
        timeline.Margin = new Thickness(15, 23, 15, 16);
        System.Windows.Automation.AutomationProperties.SetName(timeline, "ICT timeline");
        ticks.IsHitTestVisible = false;
        timeBox.Children.Add(timeline);
        timeBox.Children.Add(ticks);
        timeline.ValueChanged += (_, _) =>
        {
            s.Minute = (int)timeline.Value;
            ticks.InvalidateVisual();
            QueueRefresh();
        };
        Grid.SetColumn(timeBox, 1);
        bottom.Children.Add(timeBox);
        var variants = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6, 0, 0, 5) };
        aButton = Button("A   0°", () => Activate(false));
        bButton = Button("B   0°", () => Activate(true), null, true);
        aButton.Content = Label("A   0°", 15, true);
        bButton.Content = bLabel;
        foreach (var item in new[] { aButton, bButton })
        {
            item.MinWidth = 87;
            item.Height = 40;
            variants.Children.Add(item);
        }
        Grid.SetColumn(variants, 2);
        bottom.Children.Add(variants);
        Place(root, new Border { Child = bottom, BorderBrush = StyleKit.Border, BorderThickness = new Thickness(0, 1, 0, 0) }, 3);
        status.Margin = new Thickness(12, 0, 9, 0);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        Place(root, status, 4);
        ticks.Slider = timeline;
        refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(55) };
        refresh.Tick += (_, _) => { refresh.Stop(); RefreshNow(); };
        frames = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        frames.Tick += (_, _) => Frame();
        frames.Start();
        Closed += (_, _) =>
        {
            closed = true;
            solveCancellation?.Cancel();
            climateCancellation?.Cancel();
            windCamera.Stop();
            frames.Stop();
            refresh.Stop();
        };
        Loaded += (_, _) =>
        {
            Layout();
            if (action == "settings") Dispatcher.BeginInvoke(Settings);
            if (action == "results") Dispatcher.BeginInvoke(Results);
            if (action == "export") Dispatcher.BeginInvoke(Export);
            if (action == "tunnel") ToggleTunnel();
        };
    }

    private readonly ComboBox[] levelSelectors = new ComboBox[2];
    private readonly Slider[] cutSelectors = new Slider[2];

    private Border Pane(int variant, int pane, string title, string icon, FrameworkElement view, UIElement control)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(31) });
        grid.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { Background = new LinearGradientBrush(Color.FromRgb(197, 221, 249),
            Color.FromRgb(219, 229, 250), 0), Margin = new Thickness(0, 0, 0, 1) };
        var expand = Button("⤢", () => TogglePane(pane));
        expand.Margin = new Thickness(0);
        expand.Padding = new Thickness(7, 0, 7, 0);
        expand.Background = Brushes.Transparent;
        expand.BorderThickness = new Thickness(0);
        expand.ToolTip = "Expand or restore " + title;
        System.Windows.Automation.AutomationProperties.SetName(expand, "Expand or restore " + title + " " + (variant == 1 ? "B" : "A"));
        DockPanel.SetDock(expand, Dock.Right);
        header.Children.Add(expand);
        if (control != null)
        {
            DockPanel.SetDock(control, Dock.Right);
            header.Children.Add(control);
        }
        var mark = new Image { Source = Icon(icon, 19), Width = 19, Height = 19, Margin = new Thickness(8, 0, 7, 0) };
        DockPanel.SetDock(mark, Dock.Left);
        header.Children.Add(mark);
        var label = Label(title, 14, true);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(label);
        if (pane == 1) planTitles[variant] = label;
        Place(grid, header, 0);
        Place(grid, view, 1);
        return new Border { Background = Brushes.White, BorderBrush = StyleKit.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Margin = new Thickness(1.5),
            ClipToBounds = true, Child = grid };
    }

    private static void Place(Grid grid, UIElement child, int row)
    {
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    private void TogglePane(int view) { expanded = expanded == view ? -1 : view; Layout(); }

    private void Activate(bool b)
    {
        alternative = b;
        s.SetPivot = false;
        if (compare) mode.SelectedIndex = 0;
        Layout();
    }

    private void Layout()
    {
        if (aButton == null) return;
        for (int i = 0; i < 3; i++)
            views[i].Background = (expanded == i || (expanded < 0 && i == 0)) ? Ink(0xDCEBFF) : Brushes.White;
        workspace.RowDefinitions[1].Height = compare ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        for (int v = 0; v < 2; v++)
        {
            var deck = decks[v];
            deck.Visibility = compare || (v == 1) == alternative ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(deck, compare ? v : 0);
            for (int p = 0; p < 3; p++)
            {
                panes[v, p].Visibility = expanded < 0 || expanded == p ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetColumn(panes[v, p], expanded < 0 ? p : 0);
                Grid.SetColumnSpan(panes[v, p], expanded < 0 ? 1 : 3);
            }
        }
        aButton.Background = !alternative || compare ? Ink(0xE4EAF2) : Brushes.White;
        bButton.Background = alternative || compare ? Ink(0xDCEBFF) : Brushes.White;
        Edited();
    }

    private void Edited()
    {
        if (!angle.IsKeyboardFocusWithin) angle.Text = s.B.ToString("0.0#", CultureInfo.InvariantCulture);
        bLabel.Text = "B   " + AngleLabel(s.B);
        choosePivot.Background = s.SetPivot ? Ink(0xDCEBFF) : Brushes.White;
        CheckTunnelGeometry();
        orbits[1].UpdateGeometry();
        foreach (var plan in plans) plan.InvalidateVisual();
        foreach (var section in sections) section.InvalidateVisual();
        QueueRefresh();
    }

    internal static string AngleLabel(double degrees, bool suffix = false)
    {
        if (Math.Abs(degrees) < .049) return "0°";
        return (degrees > 0 ? "+" : "−") + Math.Abs(degrees).ToString("0.0", CultureInfo.InvariantCulture) + "°"
            + (suffix ? (degrees > 0 ? " CW" : " CCW") : "");
    }

    private void CommitAngle()
    {
        if (!Climate.Number(angle.Text.Trim(), out double value))
        {
            angle.Text = s.B.ToString("0.0#", CultureInfo.InvariantCulture);
            return;
        }
        double updated = value % 360;
        if (Math.Abs(s.B - updated) < .00001) return;
        s.B = updated;
        if (!compare && !alternative) { alternative = true; Layout(); }
        Edited();
    }

    private void SetCut(double y)
    {
        y = Math.Clamp(y, s.CutMin, s.CutMax);
        if (Math.Abs(s.CutY - y) < .00001) return;
        s.CutY = y;
        foreach (var slider in cutSelectors)
            if (slider != null) slider.Value = y;
        foreach (var plan in plans) plan.InvalidateVisual();
        foreach (var section in sections) section.InvalidateVisual();
        QueueRefresh();
    }

    private void UpdateCameras()
    {
        foreach (var orbit in orbits)
            if (orbit?.IsVisible == true) orbit.Camera();
        windCamera.Stop();
        windCamera.Start();
    }

    private (int Level, Rotation Pose) GeometryKey => (s.Level, s.Rotation(true));

    private void ToggleTunnel()
    {
        tunnelMode = !tunnelMode;
        tunnelButton.Background = tunnelMode ? Ink(0xDCEBFF) : Brushes.Transparent;
        tunnelButton.BorderThickness = tunnelMode ? new Thickness(1) : new Thickness(0);
        tunnelButton.BorderBrush = Blue;
        ApplyTunnelDisplay();
    }

    private void CheckTunnelGeometry()
    {
        var key = GeometryKey;
        if (pendingGeometry.HasValue && pendingGeometry.Value != key) solveCancellation?.Cancel();
        if (solvedGeometry.HasValue && solvedGeometry.Value != key)
        {
            fields = null;
            solvedGeometry = null;
            tunnelStatus = "Model study changed · Run Study";
            if (tunnelMode) ApplyTunnelDisplay();
        }
    }

    private void ApplyTunnelDisplay()
    {
        for (int v = 0; v < 2; v++)
        {
            var field = tunnelMode ? fields?[v] : null;
            orbits[v].ShowTunnel(tunnelMode, field, tunnelStatus);
            plans[v].Flow = field;
            plans[v].InvalidateVisual();
        }
    }

    private async void RunStudy()
    {
        if (!tunnelMode)
        {
            RefreshNow();
            return;
        }
        if (solveCancellation != null) return;
        if (playing) TogglePlay();
        string source = s.ActiveWindMode == WindMode.HourlyEpw ? $"EPW {s.Time:yyyy-MM-dd HH:mm} ICT" : s.WindSourceLabel;
        var inletDialog = new TunnelWindow(this, s.Wind, source, lastInlet, volumeTunnel, openingsTunnel, s.Scene.WindWithOpenings);
        if (inletDialog.ShowDialog() != true) return;
        var inlet = inletDialog.Inlet;
        lastInlet = inlet;
        bool volume = volumeTunnel = inletDialog.Volume;
        bool openings = openingsTunnel = inletDialog.Openings;
        var key = GeometryKey;
        double z = s.PlanCutZ, span = s.Span, ground = s.GroundZ, height = s.Bounds.Max.Z - s.GroundZ;
        V center = s.Center;
        Scene scene = s.Scene;
        using var run = new CancellationTokenSource();
        solveCancellation = run;
        pendingGeometry = key;
        fields = null;
        solvedGeometry = null;
        tunnelStatus = openings ? "Solving indoor and outdoor flow…" :
            volume ? "Solving 3D flow for A / B…" : "Solving 2D flow for A / B…";
        ApplyTunnelDisplay();
        try
        {
            FlowResult Solve(Rotation pose) => volume
                ? WindVolumeSolver.Solve(scene, center, span, height, ground, z, pose, inlet, run.Token, openings)
                : TunnelSolver.Solve(scene, center, span, z, pose, inlet, run.Token);
            var results = await Task.Run(() => new[] { Solve(default), Solve(key.Pose) }, run.Token);
            if (closed || run.IsCancellationRequested || GeometryKey != key)
                return;
            fields = results;
            solvedGeometry = key;
            tunnelStatus = null;
        }
        catch (OperationCanceledException)
        {
            tunnelStatus = "Model study changed · Run Study";
        }
        catch (Exception ex)
        {
            tunnelStatus = "Solve failed · Run Study to retry";
            if (!closed) MessageBox.Show(this, ex.Message, "Wind Tunnel · CFD");
        }
        finally
        {
            pendingGeometry = null;
            solveCancellation = null;
            if (!closed) ApplyTunnelDisplay();
        }
    }

    private void QueueRefresh()
    {
        if (refresh != null && !refresh.IsEnabled) refresh.Start();
    }

    private void RefreshNow()
    {
        V sun = s.Sun;
        ClimateInput Input(int v)
        {
            if (!compare && (v == 1) != alternative) return default;
            return new ClimateInput(expanded == 2 ? null : new ShadowKey(sun, s.Rotation(v == 1)),
                expanded is 0 or 1 ? null : new SectionLightKey(sun, s.SectionInput(v == 1)));
        }
        var next = (A: Input(0), B: Input(1));
        for (int v = 0; v < 2; v++)
            if (compare || (v == 1) == alternative) PresentClimate(v, v == 0 ? next.A : next.B);
        if (climateRequest != next)
        {
            climateRequest = next;
            climateCancellation?.Cancel();
            if (climateTask == null || climateTask.IsCompleted) climateTask = RefreshClimate();
        }
        string level = s.Scene.Levels[s.Level].Name;
        for (int v = 0; v < 2; v++)
            planTitles[v].Text = (compare ? (v == 1 ? "B · " : "A · ") : "") + "2D Plan · " + level;
        string station = s.ActiveWindMode != WindMode.HourlyEpw ? s.WindSourceLabel :
            s.Weather == null ? "No weather file loaded" : s.Weather.Station + " · " + s.Weather.Source;
        string skipped = s.Scene.Skipped > 0 ? $"   |   {s.Scene.Skipped} elements skipped" : "";
        status.Text = $"{s.Time:yyyy-MM-dd HH:mm} ICT   |   {s.Latitude:0.00000}, {s.Longitude:0.00000}   |   {station}   |   Read-only Revit snapshot{skipped}";
    }

    private async Task RefreshClimate()
    {
        while (!closed)
        {
            var input = climateRequest.Value;
            using var run = new CancellationTokenSource();
            climateCancellation = run;
            try
            {
                var result = await Task.Run(() => new[]
                {
                    climate[0].Calculate(input.A, run.Token),
                    climate[1].Calculate(input.B, run.Token)
                }, run.Token);
                if (closed || run.IsCancellationRequested || climateRequest != input) continue;
                for (int v = 0; v < 2; v++)
                {
                    displayed[v] = result[v];
                    if (compare || (v == 1) == alternative) PresentClimate(v, result[v].Input);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!closed) status.Text = "Climate calculation failed · " + ex.Message;
                climateRequest = null;
                return;
            }
            finally { climateCancellation = null; }
            if (climateRequest == input) return;
        }
    }

    private void PresentClimate(int v, ClimateInput input)
    {
        var frame = displayed[v];
        var shadow = input.Shadow is { } current && current.Sun.Z > .005 &&
            frame?.Input.Shadow?.Pose == current.Pose ? frame.Shadow : null;
        if (!ReferenceEquals(plans[v].Shadow, shadow))
        {
            plans[v].Shadow = shadow;
            plans[v].InvalidateVisual();
        }
        if (expanded < 0 || expanded == 0) orbits[v].UpdateClimate(shadow);
        if (input.Section is { } cut) sections[v].SetClimate(cut, frame);
    }

    private void TogglePlay()
    {
        playing = !playing;
        lastStep = DateTime.UtcNow;
        play.Content = Label(playing ? "Ⅱ  Pause" : "▶  Play", 17, true, Brushes.White);
        System.Windows.Automation.AutomationProperties.SetName(play, playing ? "Pause" : "Play");
    }

    private void Frame()
    {
        DateTime now = DateTime.UtcNow;
        double dt = Math.Clamp((now - lastFrame).TotalSeconds, 0, .15);
        lastFrame = now;
        double speed = tunnelMode ? (fields?[0]?.Inlet.Speed ?? 0) : (s.Wind?.Speed ?? 0);
        if (speed > 0 && WindowState != WindowState.Minimized && expanded is -1 or 0)
        {
            double phase = speed * dt * .08;
            if (tunnelMode) s.TunnelPhase += phase;
            else s.WindPhase = (s.WindPhase + phase) % 1;
            if (compare || !alternative) orbits[0].WindFrame();
            if (compare || alternative) orbits[1].WindFrame();
        }
        if (!playing || (now - lastStep).TotalSeconds < .60) return;
        lastStep = now;
        double next = timeline.Value + 10;
        timeline.Value = next > timeline.Maximum ? timeline.Minimum : next;
    }

    private void Settings()
    {
        if (playing) TogglePlay();
        var oldSource = s.WindSource;
        var oldMode = s.ActiveWindMode;
        var oldWeather = s.Weather;
        var oldWind = s.Wind;
        var window = new SettingsWindow(this, s, timeline.Minimum == 0);
        if (window.ShowDialog() != true) return;
        timeline.Minimum = s.FirstMinute = window.FullDay ? 0 : 360;
        timeline.Maximum = s.LastMinute = window.FullDay ? 1439 : 1080;
        timeline.Value = s.Minute = window.Minute;
        if (oldSource != s.WindSource || oldMode != s.ActiveWindMode || oldWeather != s.Weather || oldWind != s.Wind)
        {
            solveCancellation?.Cancel();
            lastInlet = null;
            fields = null;
            solvedGeometry = null;
            tunnelStatus = "Wind source changed · Run Study";
            if (tunnelMode) ApplyTunnelDisplay();
        }
        ticks.InvalidateVisual();
        RefreshNow();
    }

    private async void Results()
    {
        if (playing) TogglePlay();
        V sun = s.Sun;
        double altitude = Math.Asin(Math.Clamp(sun.Z, -1, 1)) / Climate.Rad;
        double bearing = Climate.Wrap(Math.Atan2(sun.Dot(Climate.East(s.Scene.North)), sun.Dot(s.Scene.North)) / Climate.Rad);
        var keyA = new SectionLightKey(sun, s.SectionInput(false));
        var keyB = new SectionLightKey(sun, s.SectionInput(true));
        double a, b;
        root.IsEnabled = false;
        try
        {
            double Length(SectionLightKey key) =>
                s.Sunlit(s.Section(key.Section, CancellationToken.None), key, CancellationToken.None).Sum(x => x.Length) * .3048;
            (a, b) = await Task.Run(() => (Length(keyA), Length(keyB)));
        }
        catch (Exception ex)
        {
            if (!closed) MessageBox.Show(this, ex.Message, "Results");
            return;
        }
        finally { root.IsEnabled = true; }
        if (closed) return;
        string weather = s.ActiveWindMode != WindMode.HourlyEpw
            ? $"{s.WindSourceLabel}\nTMD seasonal pattern · 3 m/s study input"
            : s.Weather == null ? "No EPW loaded" : $"{s.Weather.Station}\n{s.Weather.Source}\n{s.Weather.Period}\n{s.Weather.Path}";
        string wind = s.Wind is Wind w ? $"{w.Speed:0.0} m/s · {Climate.WindDirectionLabel(w.From)} True North" : "Unavailable";
        if (tunnelMode)
        {
            wind = fields?[0] is { } flow
                ? $"{(flow.IsVolume ? "3D" : "2D")} CFD inlet {flow.Inlet.Speed:0.0} m/s · {Climate.WindDirectionLabel(flow.Inlet.From)} True North · {flow.CellFeet * .3048:0.00} m cell size\nInlet source · {flow.Inlet.Source}"
                : "CFD field unavailable · Run Study";
            if (fields?[0]?.IndoorTraces != null)
                wind += $"\nAssumed open · {fields[0].DoorCount} doors / {fields[0].WindowCount} windows" +
                    $" · {fields[0].EstimatedOpeningCuts} estimated wall cuts" +
                    "\nResolved entry-to-exit traces (display samples) · A " +
                    fields[0].IndoorTraces.Count(t => t.HasEntry && t.HasExit) + "  ·  B " +
                    fields[1].IndoorTraces.Count(t => t.HasEntry && t.HasExit);
        }
        MessageBox.Show(this, $"{s.Time:yyyy-MM-dd HH:mm} ICT   ·   {s.Latitude:0.00000}, {s.Longitude:0.00000}\n" +
            $"Solar altitude {altitude:0.0}°   ·   Azimuth {bearing:0.0}° from True North\n\n" +
            $"Direct Sun · estimated lit section edge length\nA  0°      {a:0.00} m\nB  {AngleLabel(s.B)}      {b:0.00} m\n\n" +
            $"{(tunnelMode ? "Wind Tunnel" : "Incoming Wind")} · {wind}\n{weather}", "Results · shared A/B conditions");
    }

    private async void Export()
    {
        if (playing) TogglePlay();
        var save = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", AddExtension = true,
            FileName = "SunWind-" + (compare ? "Compare" : alternative ? "B" : "A") + "-" + s.Time.ToString("HHmm") + ".png" };
        if (save.ShowDialog(this) != true) return;
        try
        {
            root.IsEnabled = false;
            RefreshNow();
            if (climateTask != null) await climateTask;
            if (closed) return;
            if (!climateRequest.HasValue) throw new InvalidOperationException("The current climate frame could not be calculated.");
            root.IsEnabled = true;
            root.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(root);
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var output = File.Create(save.FileName);
            encoder.Save(output);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export Images"); }
        finally { root.IsEnabled = true; }
    }

    private sealed class TimelineTicks : FrameworkElement
    {
        public Slider Slider;
        protected override void OnRender(DrawingContext dc)
        {
            if (Slider == null || ActualWidth < 50) return;
            const double start = 20, y = 37;
            double end = ActualWidth - 20;
            double X(double minute) => start + (end - start) * (minute - Slider.Minimum) / (Slider.Maximum - Slider.Minimum);
            double x = X(Slider.Value);
            dc.DrawLine(Stroke(Ink(0xBCC5D0), 4), new Point(start, y), new Point(end, y));
            dc.DrawLine(Stroke(Blue, 4), new Point(start, y), new Point(x, y));
            for (double minute = Slider.Minimum; minute <= Slider.Maximum; minute += Slider.Minimum == 0 ? 120 : 60)
            {
                double tick = X(minute);
                dc.DrawEllipse(Brushes.White, Stroke(minute <= Slider.Value ? Ink(0x4A77AD) : Ink(0x9DAAB8), 2),
                    new Point(tick, y), 3.8, 3.8);
                if (ActualWidth < 650 && ((int)minute / 60) % 2 != 0) continue;
                Write(dc, TimeSpan.FromMinutes(minute).ToString(@"hh\:mm"), new Point(tick - 16, y + 11), 12, Text,
                    (int)Slider.Value == (int)minute);
            }
            dc.DrawEllipse(Blue, Stroke(Brushes.White, 2), new Point(x, y), 8.5, 8.5);
            double label = Math.Clamp(x - 42, 0, ActualWidth - 86);
            dc.DrawRoundedRectangle(Blue, null, new Rect(label, 0, 86, 24), 5, 5);
            Write(dc, TimeSpan.FromMinutes(Slider.Value).ToString(@"hh\:mm") + " ICT", new Point(label + 8, 3), 13, Brushes.White, true);
        }
    }
}









