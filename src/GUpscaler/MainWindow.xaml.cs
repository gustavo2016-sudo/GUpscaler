using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace GUpscaler;

public partial class MainWindow : Window
{
    private readonly Preferences storage;
    private AppSettings settings;
    private readonly ObservableCollection<QueueJob> jobs = [];
    private readonly Dictionary<string, Control> fields = [];
    private readonly List<Grid> fieldGroups = [];
    private int workflowStep;
    private bool updatingWorkflow;
    private Backend backend;
    private bool ready, loading, busy, closeRequested;
    private CancellationTokenSource? queueCancellation, currentCancellation;
    private Capabilities? capabilities;
    private MediaEngine? engine;
    private readonly Stopwatch elapsed = new();
    private readonly bool renderOnly;
    private bool checkingUpdates, updatingAndClosing;
    private UpdateRelease? availableUpdate;
    private string compatibilityNotice = "";
    private string? detectedTools;
    private MediaInfo[] PendingMedia => jobs.Where(j => j.Media is not null && j.Status != "Completed").Select(j => j.Media!).ToArray();
    private string[] ValidFilters(JobOptions o) => (capabilities?.AvailableFilters() ?? JobPlanner.Filters).Where(f => o.Height == 0 || PendingMedia.All(m => JobPlanner.CanScale(m, f, o.Height))).ToArray();
    private JobOptions SupportedOptions(JobOptions o)
    {
        if (capabilities is null) return o;
        var codecs = capabilities.Codecs(o.Backend).ToArray();
        if (codecs.Length == 0) return o;
        if (!codecs.Contains(o.Codec)) o = o with { Codec = codecs[0] };
        var presets = capabilities.Presets(o).ToArray();
        if (!presets.Contains(o.Preset)) o = o with { Preset = presets[0] };
        var modes = capabilities.Modes(o).ToArray();
        if (!modes.Contains(o.Mode)) o = o with { Mode = modes[0] };
        var filters = ValidFilters(o);
        if (!filters.Contains(o.Filter)) o = filters.Length > 0 ? o with { Filter = filters[0] } : o with { Height = 0, Filter = "Lanczos" };
        return o;
    }

    public MainWindow(bool renderOnly = false)
    {
        this.renderOnly = renderOnly;
        storage = renderOnly ? new Preferences(Path.Combine(Path.GetTempPath(), "GUpscaler-ui-" + Guid.NewGuid().ToString("N"))) : new Preferences();
        settings = storage.Load();
        backend = settings.Backend;
        InitializeComponent();
        Title = Preferences.AppName + " " + typeof(App).Assembly.GetName().Version?.ToString(3);
        AppTitle.Text = Preferences.AppName + "_";
        Width = double.IsFinite(settings.Width) ? Math.Clamp(settings.Width, 760, SystemParameters.VirtualScreenWidth) : 1000;
        Height = double.IsFinite(settings.Height) ? Math.Clamp(settings.Height, 650, Math.Max(650, SystemParameters.VirtualScreenHeight)) : 900;
        if (settings.Left is { } left && settings.Top is { } top && double.IsFinite(left) && double.IsFinite(top) && left >= SystemParameters.VirtualScreenLeft && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 && top >= SystemParameters.VirtualScreenTop && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            Left = left;
            Top = top;
            WindowStartupLocation = WindowStartupLocation.Manual;
        }
        QueueGrid.ItemsSource = jobs;
        OutputFolder.Text = settings.OutputFolder;
        BundledTools.IsChecked = settings.BundledTools;
        KeepLogs.IsChecked = settings.KeepLogs;
        PrivatePaths.IsChecked = settings.IncludePrivatePaths;
        StopOnError.IsChecked = settings.StopOnError;
        UniqueNames.IsChecked = settings.UniqueNames;
        AutoUpdates.IsChecked = settings.CheckUpdatesOnStartup;
        UpdateStatus.Text = "GitHub · v" + typeof(App).Assembly.GetName().Version?.ToString(3);
        FfmpegBox.Text = settings.FfmpegPath;
        FfprobeBox.Text = settings.FfprobePath;
        DataLocation.Text = "Data: " + storage.DataDirectory;
        if (backend == Backend.Intel)
        {
            Tabs.Items.Insert(3, new TabItem { Header = "Intel", Tag = "Intel" });
        }
        Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString());
        BuildForm();
        ReloadPresets();
        ToolsChanged(this, new RoutedEventArgs());
        ready = true;
        UpdateWorkflow();
        Notice.Text = storage.Notice ?? "";
        Loaded += async (_, _) => { await Guard(InitializeTools); if (!renderOnly && settings.CheckUpdatesOnStartup) await CheckUpdates(true); };
        PreviewKeyDown += async (_, e) => { if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await Guard(PickVideos); } else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await Guard(Start); } else if (e.Key == Key.Escape && busy) currentCancellation?.Cancel(); };
    }
    private async Task Guard(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) { StageText.Text = "Cancelled"; }
        catch (Exception error) { ShowError(error); }
    }
    private void ShowError(Exception error)
    {
        var text = storage.Redact(error.Message, PrivatePaths.IsChecked == true);
        Notice.Text = text.Split('\n')[0];
        Details.Text = text;
        try
        {
            storage.Log(text, settings);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private static string Value(Control control) => control switch { ComboBox combo => combo.SelectedItem is ComboBoxItem item ? item.Content?.ToString() ?? "" : combo.SelectedItem?.ToString() ?? "", TextBox text => text.Text.Trim(), CheckBox check => check.IsChecked == true ? "True" : "False", _ => "" };
    private string V(string key) => Value(fields[key]);
    private void BuildForm()
    {
        loading = true;
        try
        {
            fields.Clear();
            fieldGroups.Clear();
            foreach (var grid in new[] { Form, AdvancedForm, OutputOptions })
            {
                grid.Children.Clear();
                grid.RowDefinitions.Clear();
            }
            fieldGroups.AddRange([Form, OutputOptions]);
            var previous = settings.Profiles[backend];
            var o = SupportedOptions(previous);
            settings.Profiles[backend] = o;
            compatibilityNotice = previous == o ? "" : "Unsupported saved options adjusted: " + previous.Codec + "/" + previous.Filter + "/" + previous.Preset + "/" + previous.Mode + " → " + o.Codec + "/" + o.Filter + "/" + o.Preset + "/" + o.Mode;
            if (previous != o) settings.SelectedPresets[backend] = "custom";
            Grid Group(string heading, int column)
            {
                var stack = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 12, 0, column == 0 ? 12 : 0, 0) };
                stack.Children.Add(new TextBlock { Text = heading, Foreground = Brushes.DarkGray, Margin = new Thickness(0, 0, 0, 12) });
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new());
                grid.ColumnDefinitions.Add(new());
                stack.Children.Add(grid);
                Grid.SetColumn(stack, column);
                AdvancedForm.Children.Add(stack);
                fieldGroups.Add(grid);
                return grid;
            }
            var video = Group("VIDEO", 0);
            var encoding = Group("ENCODING / " + o.Encoder, 1);
            void Field(Grid grid, string key, string label, Control control)
            {
                int columns = grid.ColumnDefinitions.Count;
                int count = grid.Children.Count, row = count / columns, column = count % columns;
                if (column == 0)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var stack = new StackPanel { Margin = new Thickness(0, 0, column < grid.ColumnDefinitions.Count - 1 ? 12 : 0, 10) };
                stack.Children.Add(new Label { Content = label, Target = control });
                stack.Children.Add(control);
                Grid.SetRow(stack, row);
                Grid.SetColumn(stack, column);
                grid.Children.Add(stack);
                fields[key] = control;
                System.Windows.Automation.AutomationProperties.SetName(control, label);
                if (control is ComboBox combo)
                    combo.SelectionChanged += FieldChanged;
                if (control is TextBox text)
                {
                    text.TextChanged += FieldChanged;
                    text.LostFocus += FieldChanged;
                }
                if (control is CheckBox check)
                {
                    check.Checked += FieldChanged;
                    check.Unchecked += FieldChanged;
                }
            }
            static ComboBox Combo(IEnumerable<string> choices, string selected)
            {
                var c = new ComboBox();
                foreach (var choice in choices)
                    c.Items.Add(new ComboBoxItem { Content = choice });
                c.SelectedItem = c.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Content.ToString() == selected);
                return c;
            }
            static TextBox Text(string value) => new()
            {
                Text = value
            };
            Field(Form, "Height", "Resolution", Combo(["Original", "720", "1080", "1440", "2160", "Custom"], o.Height == 0 ? "Original" : new[] { 720, 1080, 1440, 2160 }.Contains(o.Height) ? o.Height.ToString() : "Custom"));
            Field(Form, "Fps", "Output FPS", Combo(["Source", "30", "48", "50", "60", "Custom"], new[] { "Source", "30", "48", "50", "60" }.Contains(o.Fps) ? o.Fps : "Custom"));
            Field(Form, "Filter", "Scaling", Combo(ValidFilters(o).DefaultIfEmpty("Lanczos"), o.Filter));
            Field(Form, "Codec", "Codec", Combo(capabilities?.Codecs(backend) ?? ["h264", "hevc"], o.Codec));
            Field(Form, "CustomHeight", "Custom height", Text(o.Height == 0 ? "1080" : o.Height.ToString()));
            Field(Form, "CustomFps", "Custom FPS", Text(o.Fps == "Source" ? "59.94" : o.Fps));
            Field(video, "Audio", "Audio", Combo(["Copy", "AAC"], o.CopyAudio ? "Copy" : "AAC"));
            Field(video, "AudioBitrate", "Audio kbps", Text(o.AudioBitrate.ToString()));
            Field(video, "SampleRate", "Sample rate", Combo(["22050", "24000", "32000", "44100", "48000", "96000"], o.AudioSampleRate.ToString()));
            Field(video, "Container", "Container", Combo(["mp4", "mkv", "mov"], o.Container));
            Field(video, "Streams", "Incompatible streams", Combo(["Preserve", "Convert", "Omit"], o.StreamPolicy));
            Field(OutputOptions, "Metadata", "Metadata / chapters", new CheckBox { Content = "Preserve", IsChecked = o.PreserveMetadata });
            Field(OutputOptions, "Folders", "Folder structure", new CheckBox { Content = "Preserve", IsChecked = o.PreserveFolders });
            Field(encoding, "Preset", "Encoder preset", Combo(capabilities?.Presets(o) ?? JobPlanner.Presets(backend), o.Preset));
            Field(encoding, "Mode", "Rate control", Combo(capabilities?.Modes(o) ?? JobPlanner.Modes(backend), o.Mode));
            Field(encoding, "Bitrate", "Bitrate · Mbps", Text(o.Bitrate.ToString(CultureInfo.InvariantCulture)));
            Field(encoding, "Maximum", "Max bitrate · Mbps", Text(o.MaxBitrate.ToString(CultureInfo.InvariantCulture)));
            Field(encoding, "Quality", backend == Backend.Cpu ? "CRF" : backend == Backend.Intel ? "Quality" : "CQ / QP", Text(o.Quality.ToString()));
            Field(encoding, "QpI", "I-frame QP", Text(o.QpI.ToString()));
            Field(encoding, "QpP", "P-frame QP", Text(o.QpP.ToString()));
            Field(encoding, "QpB", "B-frame QP", Text(o.QpB.ToString()));
            fields["Streams"].ToolTip = "Preserve blocks incompatible streams; Convert explicitly converts compatible text/audio; Omit explicitly drops incompatible streams. The preflight lists changes.";
            UpdateFields();
        }
        finally { loading = false; }
    }
    private void UpdateFields()
    {
        void Show(string id, bool visible) => ((FrameworkElement)fields[id].Parent).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Show("CustomHeight", V("Height") == "Custom");
        Show("CustomFps", V("Fps") == "Custom");
        Show("AudioBitrate", V("Audio") == "AAC");
        Show("SampleRate", V("Audio") == "AAC");
        var mode = V("Mode");
        Show("Bitrate", mode is "vbr" or "cbr" or "abr");
        Show("Maximum", mode == "vbr" && backend is Backend.Amd or Backend.Intel);
        Show("Quality", backend switch
        {
            Backend.Cpu => mode == "crf",
            Backend.Nvidia => mode is "vbr" or "cqp",
            Backend.Intel => mode == "quality",
            _ => false
        });
        foreach (var key in new[] { "QpI", "QpP", "QpB" })
            Show(key, backend == Backend.Amd && mode == "cqp" && (key != "QpB" || V("Codec") == "h264"));
        Show("Filter", V("Height") != "Original");
        foreach (var group in fieldGroups)
        {
            var visible = group.Children.Cast<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToArray();
            group.RowDefinitions.Clear();
            int columns = group.ColumnDefinitions.Count;
            for (int i = 0; i < visible.Length; i++)
            {
                if (i % columns == 0)
                    group.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(visible[i], i / columns);
                Grid.SetColumn(visible[i], i % columns);
                visible[i].Margin = new Thickness(0, 0, i % columns < columns - 1 ? 12 : 0, 10);
            }
        }
    }
    private JobOptions ReadOptions()
    {
        int I(string key) => int.TryParse(V(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException("Invalid " + key + ".");
        double D(string key) => double.TryParse(V(key), CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException("Invalid " + key + ".");
        var o = new JobOptions { Backend = backend, Codec = V("Codec"), Filter = V("Filter"), Height = V("Height") == "Original" ? 0 : V("Height") == "Custom" ? I("CustomHeight") : I("Height"), Fps = V("Fps") == "Custom" ? V("CustomFps") : V("Fps"), Mode = V("Mode"), Preset = V("Preset"), Bitrate = D("Bitrate"), MaxBitrate = D("Maximum"), Quality = I("Quality"), QpI = I("QpI"), QpP = I("QpP"), QpB = I("QpB"), Container = V("Container"), CopyAudio = V("Audio") == "Copy", AudioBitrate = I("AudioBitrate"), AudioSampleRate = I("SampleRate"), StreamPolicy = V("Streams"), PreserveMetadata = V("Metadata") == "True", PreserveFolders = V("Folders") == "True" };
        JobPlanner.Validate(o);
        return o;
    }
    private void FieldChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || loading)
            return;
        if (backend == Backend.Amd && ReferenceEquals(sender, fields["Codec"]))
        {
            loading = true;
            var qp = V("Codec") == "hevc" ? new[] { 16, 18, 20 } : new[] { 12, 12, 12 };
            int i = 0;
            foreach (var key in new[] { "QpI", "QpP", "QpB" })
                ((TextBox)fields[key]).Text = qp[i++].ToString();
            loading = false;
        }
        var refresh = new[] { "Codec", "Preset", "Mode", "Height" }.Any(key => ReferenceEquals(sender, fields[key])) || ReferenceEquals(sender, fields["CustomHeight"]) && e.RoutedEvent == LostFocusEvent;
        if (refresh)
        {
            try { settings.Profiles[backend] = ReadOptions(); BuildForm(); AvailabilityNotice(); }
            catch (ArgumentException) { UpdateFields(); }
        }
        else UpdateFields();
        settings.SelectedPresets[backend] = "custom";
        ReloadPresets("custom");
    }
    private void ReloadPresets(string? selected = null)
    {
        var previous = loading;
        loading = true;
        PresetBox.ItemsSource = Preferences.BuiltIns(backend).Concat(settings.Presets.Where(p => p.Backend == backend)).Where(p => capabilities is null || capabilities.Supports(p.Options) && ValidFilters(p.Options).Contains(p.Options.Filter)).Append(new("custom", "Custom", backend, settings.Profiles[backend], true)).ToList();
        PresetBox.SelectedValue = selected ?? settings.SelectedPresets.GetValueOrDefault(backend, "custom");
        if (PresetBox.SelectedItem is null)
            PresetBox.SelectedValue = "custom";
        loading = previous;
    }
    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || loading || PresetBox.SelectedItem is not SavedPreset preset)
            return;
        settings.SelectedPresets[backend] = preset.Id;
        if (preset.Id != "custom")
        {
            settings.Profiles[backend] = preset.Options;
            BuildForm();
        }
        AvailabilityNotice();
    }
    private void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || loading || e.Source != Tabs)
            return;
        try
        {
            settings.Profiles[backend] = ReadOptions();
            ReadMisc();
            var tag = ((TabItem)Tabs.SelectedItem).Tag?.ToString();
            if (tag != "Misc" && Enum.TryParse<Backend>(tag, out var next))
            {
                backend = next;
                settings.Backend = backend;
                BuildForm();
                ReloadPresets();
                AvailabilityNotice();
            }
            UpdateWorkflow();
            AnimatePage();
        }
        catch (Exception error) { ShowError(error); loading = true; Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString()); loading = false; }
    }
    private void AnimatePage()
    {
        PageScroll.ScrollToTop();
        if (!SystemParameters.ClientAreaAnimation) return;
        AnimationHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        ((TranslateTransform)AnimationHost.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(160)));
    }
    private void UpdateWorkflow()
    {
        var misc = (Tabs.SelectedItem as TabItem)?.Tag?.ToString() == "Misc";
        VideosPage.Visibility = !misc && workflowStep == 0 ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = !misc && workflowStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        OutputPage.Visibility = !misc && workflowStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        MiscPanel.Visibility = misc ? Visibility.Visible : Visibility.Collapsed;
        StepNavigation.Visibility = WorkflowActions.Visibility = misc ? Visibility.Collapsed : Visibility.Visible;
        StepNavigation.IsEnabled = WorkflowActions.IsEnabled = VideosPage.IsEnabled = OutputPage.IsEnabled = !busy;
        BackButton.IsEnabled = workflowStep > 0 && !busy;
        NextButton.Visibility = workflowStep < 2 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = workflowStep == 0 ? "Settings →" : "Output →";
        StartButton.Visibility = !misc && workflowStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        CancelCurrentButton.Visibility = CancelQueueButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        QueueCount.Text = jobs.Count + (jobs.Count == 1 ? " video" : " videos");
        updatingWorkflow = true;
        VideosStep.IsChecked = workflowStep == 0;
        SettingsStep.IsChecked = workflowStep == 1;
        OutputStep.IsChecked = workflowStep == 2;
        updatingWorkflow = false;
        if (!misc && workflowStep == 2 && fields.Count > 0)
        {
            var o = ReadOptions();
            int pending = PendingMedia.Length;
            OutputSummary.Text = pending + (pending == 1 ? " video ready" : " videos ready") + " → " + (o.Height == 0 ? "Original resolution" : o.Height + "p") + " · " + (o.Fps == "Source" ? "Source FPS" : o.Fps + " fps") + " · " + o.Codec.ToUpperInvariant() + "\n" + backend + (o.Height == 0 ? "" : " · " + o.Filter) + " · " + o.Container.ToUpperInvariant() + " · " + (o.CopyAudio ? "Copy audio" : "AAC " + o.AudioBitrate + " kbps");
        }
    }
    private void SelectStep(int step)
    {
        if (busy) return;
        if (step == 2) _ = ReadOptions();
        workflowStep = Math.Clamp(step, 0, 2);
        UpdateWorkflow();
        AnimatePage();
    }
    private void StepChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || updatingWorkflow) return;
        try { SelectStep(int.Parse((string)((RadioButton)sender).Tag, CultureInfo.InvariantCulture)); }
        catch (ArgumentException error) { ShowError(error); UpdateWorkflow(); }
    }
    private void NextStep(object sender, RoutedEventArgs e)
    {
        try { SelectStep(workflowStep + 1); }
        catch (ArgumentException error) { ShowError(error); }
    }
    private void PreviousStep(object sender, RoutedEventArgs e) => SelectStep(workflowStep - 1);
    private void ReadMisc()
    {
        settings.BundledTools = BundledTools.IsChecked == true;
        if (!settings.BundledTools)
        {
            settings.FfmpegPath = FfmpegBox.Text.Trim();
            settings.FfprobePath = FfprobeBox.Text.Trim();
        }
        settings.KeepLogs = KeepLogs.IsChecked == true;
        settings.IncludePrivatePaths = PrivatePaths.IsChecked == true;
        settings.StopOnError = StopOnError.IsChecked == true;
        settings.UniqueNames = UniqueNames.IsChecked == true;
        settings.CheckUpdatesOnStartup = AutoUpdates.IsChecked == true;
        settings.OutputFolder = OutputFolder.Text.Trim();
    }
    private MediaEngine CreateEngine()
    {
        ReadMisc();
        string Resolve(string name, string custom) => settings.BundledTools ? ToolBootstrapper.DefaultExecutable(name) : Path.GetFullPath(string.IsNullOrWhiteSpace(custom) ? throw new ArgumentException("Enter the " + name + " path in Misc.") : custom, AppContext.BaseDirectory);
        return new(Resolve("ffmpeg.exe", settings.FfmpegPath), Resolve("ffprobe.exe", settings.FfprobePath));
    }
    private void ToolsChanged(object sender, RoutedEventArgs e)
    {
        if (FfmpegBox is null || FfprobeBox is null)
            return;
        if (ready && BundledTools.IsChecked == true)
        {
            settings.FfmpegPath = FfmpegBox.Text.Trim();
            settings.FfprobePath = FfprobeBox.Text.Trim();
        }
        FfmpegBox.IsEnabled = FfprobeBox.IsEnabled = BundledTools.IsChecked != true;
        if (BundledTools.IsChecked == true)
        {
            FfmpegBox.Text = ToolBootstrapper.DefaultExecutable("ffmpeg.exe");
            FfprobeBox.Text = ToolBootstrapper.DefaultExecutable("ffprobe.exe");
        }
        else if (ready)
        {
            FfmpegBox.Text = settings.FfmpegPath;
            FfprobeBox.Text = settings.FfprobePath;
        }
    }
    private void AvailabilityNotice()
    {
        if (capabilities is null)
            return;
        var o = settings.Profiles[backend];
        Notice.Text = !capabilities.Usable(o.Encoder) ? o.Encoder + " is unavailable. Check Misc → Run diagnostics." : o.Filter == "FSRCNNX" && o.Height != 0 && capabilities.ShaderError is not null ? "FSRCNNX unavailable. Choose another filter or check diagnostics." : compatibilityNotice;
    }
    private static string HardwareSummary()
    {
        try
        {
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            using var adapters = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\VIDEO");
            var names = new HashSet<string>();
            if (adapters is not null)
                foreach (var key in adapters.GetValueNames())
                    if (adapters.GetValue(key) is string path && path.StartsWith(@"\Registry\Machine\", StringComparison.OrdinalIgnoreCase))
                    {
                        using var adapter = Registry.LocalMachine.OpenSubKey(path[@"\Registry\Machine\".Length..]);
                        var name = adapter?.GetValue("DriverDesc")?.ToString();
                        if (!string.IsNullOrWhiteSpace(name))
                            names.Add(name);
                    }
            return "CPU: " + (cpu?.GetValue("ProcessorNameString") ?? "Unavailable") + "\nGPU names: " + (names.Count > 0 ? string.Join(", ", names) : "Unavailable; see functional encoder probes");
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return "CPU/GPU names unavailable; see functional probes."; }
    }
    internal async Task VerifyAndPrepareRender(string imagePath)
    {
        var originalBackend = backend;
        var originalProfiles = new Dictionary<Backend, JobOptions>(settings.Profiles);
        var originalSelected = new Dictionary<Backend, string>(settings.SelectedPresets);
        void Check(bool valid, string what)
        {
            if (!valid)
                throw new InvalidOperationException("UI verification: " + what);
        }
        Check(FindName("VideosPage") is FrameworkElement && FindName("OutputPage") is FrameworkElement && FindName("StepNavigation") is FrameworkElement, "Guided workflow pages are missing");
        Check(VideosPage.Visibility == Visibility.Visible && StartButton.Visibility == Visibility.Collapsed, "workflow does not start on Videos");
        SelectStep(1);
        Check(Editor.Visibility == Visibility.Visible && !AdvancedOptions.IsExpanded, "Settings or collapsed advanced options missing");
        foreach (var b in new[] { Backend.Nvidia, Backend.Amd, Backend.Cpu })
        {
            var tab = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == b.ToString());
            if (capabilities?.Codecs(b).Any() != true) { Check(!tab.IsEnabled, "unsupported backend remains enabled"); continue; }
            Tabs.SelectedItem = tab;
            PresetBox.SelectedValue = "balanced";
            Check(backend == b && ((TabItem)Tabs.SelectedItem).Tag?.ToString() == b.ToString(), "preset changed backend");
            Check(PresetBox.SelectedItem is SavedPreset p && p.Name == "Balanced / smaller file", "preset label");
            SelectStep(2);
            SelectStep(0);
            SelectStep(1);
            Check(PresetBox.SelectedItem is SavedPreset selected && selected.Id == "balanced" && backend == b, "workflow navigation renamed preset or changed backend");
            ((ComboBox)fields["Fps"]).SelectedItem = ((ComboBox)fields["Fps"]).Items.Cast<ComboBoxItem>().First(i => i.Content.ToString() == "Custom");
            ((TextBox)fields["CustomFps"]).Text = "60000/1001";
            Check(ReadOptions().Fps == "60000/1001", "custom FPS");
            var options = ReadOptions();
            SelectStep(2);
            Check(OutputPage.Visibility == Visibility.Visible && OutputSummary.Text.Contains("60000/1001 fps"), "Output review does not reflect custom FPS");
            Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == "Misc");
            Check(MiscPanel.Visibility == Visibility.Visible && StepNavigation.Visibility == Visibility.Collapsed, "Misc overlaps workflow");
            Tabs.SelectedItem = tab;
            Check(workflowStep == 2 && OutputPage.Visibility == Visibility.Visible && ReadOptions() == options, "Misc or workflow navigation lost settings");
            SelectStep(0);
            SelectStep(1);
            Check(ReadOptions() == options && (string?)PresetBox.SelectedValue == "custom", "step navigation changed preset or options");
        }
        ((TextBox)fields["CustomFps"]).Text = "invalid";
        try { SelectStep(2); throw new InvalidOperationException("UI verification: invalid FPS reached Output"); }
        catch (ArgumentException) { Check(workflowStep == 1, "invalid settings changed workflow step"); }
        ((TextBox)fields["CustomFps"]).Text = "60000/1001";
        SetBusy(true);
        SelectStep(0);
        Check(workflowStep == 1 && !StepNavigation.IsEnabled && !WorkflowActions.IsEnabled && CancelQueueButton.Visibility == Visibility.Visible, "busy workflow remains editable");
        SetBusy(false);
        settings.Profiles = originalProfiles;
        settings.SelectedPresets = originalSelected;
        backend = originalBackend;
        loading = true;
        Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString());
        loading = false;
        BuildForm();
        ReloadPresets();
        var folder = Path.Combine(Path.GetDirectoryName(imagePath)!, "tests");
        var fixture = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "clip*.mp4", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (fixture is not null)
        {
            var second = Path.Combine(Path.GetDirectoryName(imagePath)!, "queue-" + Guid.NewGuid().ToString("N") + ".mp4");
            File.Copy(fixture, second);
            await Import([fixture, second], "");
        }
        OutputFolder.Text = Path.Combine(Path.GetDirectoryName(imagePath)!, "output");
        if (fixture is not null)
        {
            backend = Backend.Cpu;
            settings.Profiles[backend] = JobOptions.For(backend) with
            {
                Height = 180,
                Fps = "60",
                Preset = "ultrafast"
            };
            loading = true;
            Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == "Cpu");
            loading = false;
            BuildForm();
            ReloadPresets("custom");
            await Start();
            Check(jobs.Count == 2 && jobs.All(job => job.Status == "Completed") && PercentText.Text == "100%", "native UI queue did not complete");
            Check(!StartButton.IsEnabled && !busy, "completed queue remains incorrectly runnable or busy");
            var previousOutput = jobs.First().Output;
            await Import([fixture], "");
            Check(jobs.Count == 2 && jobs.Count(j => j.Status == "Waiting") == 1 && StartButton.IsEnabled, "completed input cannot be added again");
            await Start();
            Check(jobs.All(j => j.Status == "Completed") && File.Exists(previousOutput) && jobs.Last().Output != previousOutput, "repeat upscale failed or overwrote a completed output");
            var third = Path.Combine(Path.GetDirectoryName(imagePath)!, "another-" + Guid.NewGuid().ToString("N") + ".mp4");
            File.Copy(fixture, third);
            await Import([third], "");
            Check(StartButton.IsEnabled && !busy, "new video cannot be added after completion");
            await Start();
            Check(jobs.Count == 3 && jobs.All(j => j.Status == "Completed") && !busy, "second queue cannot complete without restarting");
            await Task.Delay(180);
        }
        File.WriteAllText(imagePath + ".checks.txt", "PASS native WPF initialization, Guided steps and review, invalid settings blocked, busy navigation locked, Misc round-trip, stable presets/custom FPS, sequential conversion, re-adding a completed input and processing a new video without restarting. Window was not shown.");
    }
    internal void PrepareRenderStep(int step, bool advanced = false)
    {
        SelectStep(step);
        AdvancedOptions.IsExpanded = advanced;
        FreezeForRender();
    }
    internal void VerifyRenderLayout(FrameworkElement root, double height)
    {
        foreach (var control in new FrameworkElement[] { StepNavigation, WorkflowActions, JobProgress, StartButton })
        {
            if (control.Visibility != Visibility.Visible) continue;
            var position = control.TranslatePoint(new Point(), root);
            if (control.ActualHeight <= 0 || control.ActualWidth <= 0 || position.Y < -1 || position.Y + control.ActualHeight > height + 1)
                throw new InvalidOperationException("UI verification: workflow control outside viewport: " + control.Name);
        }
    }
    internal void FreezeForRender()
    {
        AnimationHost.BeginAnimation(OpacityProperty, null);
        AnimationHost.Opacity = 1;
        var transform = (TranslateTransform)AnimationHost.RenderTransform;
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.Y = 0;
    }
    public async Task InitializeTools()
    {
        if (busy)
            return;
        engine = CreateEngine();
        if (settings.BundledTools && (!File.Exists(engine.Ffmpeg) || !File.Exists(engine.Ffprobe)))
        {
            Notice.Text = @"FFmpeg was not found in C:\ffmpeg. Install it or set custom paths in Misc.";
            if (!renderOnly) await InstallTools();
            return;
        }
        SetBusy(true);
        queueCancellation = new();
        try
        {
            StageText.Text = "Detecting capabilities…";
            string? backendNotice = null;
            capabilities = await engine.Detect(queueCancellation.Token, new Progress<string>(text => { if (busy) StageText.Text = text; }));
            detectedTools = engine.Ffmpeg + "\n" + engine.Ffprobe;
            foreach (var tab in Tabs.Items.Cast<TabItem>().Where(t => Enum.TryParse<Backend>(t.Tag?.ToString(), out _)))
            {
                var b = Enum.Parse<Backend>(tab.Tag.ToString()!);
                tab.IsEnabled = capabilities.Codecs(b).Any();
                tab.ToolTip = tab.IsEnabled ? null : "No encoder configuration passed on this PC. See Misc diagnostics.";
            }
            if (!capabilities.Codecs(backend).Any())
            {
                var supported = Enum.GetValues<Backend>().Where(b => capabilities.Codecs(b).Any()).ToArray();
                if (supported.Length == 0) throw new InvalidOperationException("No working encoder configuration was found. Check FFmpeg and drivers in Misc.");
                var previousBackend = backend;
                backend = supported.Contains(Backend.Cpu) ? Backend.Cpu : supported[0];
                settings.Backend = backend;
                loading = true;
                Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString());
                loading = false;
                backendNotice = previousBackend + " is unavailable. Selected " + backend + ".";
            }
            ToolStatus.Text = capabilities.Version.Replace("ffmpeg version ", "").Split(" Copyright")[0];
            var report = $"{Preferences.AppName} {typeof(App).Assembly.GetName().Version}\n{System.Runtime.InteropServices.RuntimeInformation.OSDescription} / {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}\nLogical CPUs: {Environment.ProcessorCount}\n" + HardwareSummary() + "\n" + capabilities.BuildConfiguration + "\n" + capabilities.ProbeVersion + "\n" + string.Join("\n", capabilities.Encoders.Select(p => p.Key + ": " + (p.Value ?? "Available (functional probe passed)"))) + "\nFSRCNNX: " + (capabilities.ShaderError ?? "Functional probe passed") + "\nVulkan device: " + capabilities.VulkanDevice + "\nFilters: " + string.Join("\n", capabilities.FilterTests!.Select(p => p.Key + ": " + (p.Value ?? "Passed"))) + "\nEncoder configurations:\n" + string.Join("\n", capabilities.Configurations!.Select(p => p.Key + ": " + (p.Value ?? "Passed")));
            Details.Text = storage.Redact(report, settings.IncludePrivatePaths);
            Directory.CreateDirectory(storage.LogsDirectory);
            File.WriteAllText(Path.Combine(storage.LogsDirectory, "diagnostics.txt"), Details.Text);
            if (capabilities.Codecs(Backend.Intel).Any())
                if (!Tabs.Items.Cast<TabItem>().Any(t => t.Tag?.ToString() == "Intel"))
                    Tabs.Items.Insert(3, new TabItem { Header = "Intel", Tag = "Intel" });
            BuildForm();
            AvailabilityNotice();
            if (backendNotice is not null) Notice.Text = backendNotice + " " + Notice.Text;
            StageText.Text = "Ready";
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
    }
    private void SetBusy(bool value)
    {
        busy = value;
        Tabs.IsEnabled = MiscPanel.IsEnabled = OutputFolder.IsEnabled = QueueGrid.IsEnabled = !value;
        Editor.IsEnabled = !value && (capabilities is null || capabilities.Codecs(backend).Any());
        CancelQueueButton.IsEnabled = value;
        CancelCurrentButton.IsEnabled = value && currentCancellation is not null;
        StartButton.IsEnabled = !value && jobs.Any(j => j.Media is not null && j.Status != "Completed");
        InstallUpdateButton.IsEnabled = !value;
        UpdateWorkflow();
        if (!value && closeRequested)
            Dispatcher.BeginInvoke(Close);
    }
    private async Task PickVideos()
    {
        if (busy)
            return;
        var picker = new OpenFileDialog { Multiselect = true, Filter = "Video files|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.ts;*.wmv|All files|*.*", InitialDirectory = settings.LastInputFolder };
        if (picker.ShowDialog(this) == true)
            await Import(picker.FileNames, "");
    }
    private async void CheckUpdatesClicked(object sender, RoutedEventArgs e) => await CheckUpdates(false);
    private async void InstallToolsClicked(object sender, RoutedEventArgs e) => await Guard(InstallTools);
    private async Task InstallTools()
    {
        if (busy || MessageBox.Show(this, @"Download verified FFmpeg 8.1.1 from Gyan's official GitHub release to C:\ffmpeg\bin? Existing FFmpeg/FFprobe files there will be replaced.", "Install FFmpeg", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        SetBusy(true);
        queueCancellation = new();
        try
        {
            SetProgress(0);
            StageText.Text = "Downloading / verifying FFmpeg…";
            var progress = new Progress<double>(p => { if (busy) SetProgress(Math.Min(99, p)); });
            await ToolBootstrapper.DownloadAndInstall(ToolBootstrapper.DefaultDirectory, progress, queueCancellation.Token);
            BundledTools.IsChecked = true;
            ToolsChanged(this, new RoutedEventArgs());
            ReadMisc();
            storage.Save(settings);
            SetProgress(100);
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
        await InitializeTools();
    }
    private async Task CheckUpdates(bool automatic)
    {
        if (checkingUpdates || busy || renderOnly) return;
        checkingUpdates = true;
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatus.Text = "Checking GitHub…";
        try
        {
            availableUpdate = await new GitHubUpdates(GitHubUpdates.Repository).Check(typeof(App).Assembly.GetName().Version!, CancellationToken.None);
            UpdateBanner.Visibility = availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
            UpdateStatus.Text = availableUpdate is null ? "Up to date / no published release" : "v" + availableUpdate.Version + " available";
            if (availableUpdate is not null) UpdateMessage.Text = "GUpscaler " + availableUpdate.Version + " available · " + (availableUpdate.Size / 1048576d).ToString("0") + " MB";
        }
        catch (Exception error)
        {
            UpdateStatus.Text = "Update check unavailable. Try again later.";
            if (!automatic) ShowError(error);
        }
        finally { checkingUpdates = false; CheckUpdatesButton.IsEnabled = true; }
    }
    private async void InstallUpdateClicked(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (busy || availableUpdate is null) return;
        var release = availableUpdate;
        var prompt = "Download GUpscaler " + release.Version + ", close the app and run the update installer?\nSettings, presets and C:\\ffmpeg are kept.";
        if (jobs.Count > 0) prompt += "\nThe current queue will need to be added again after restarting.";
        if (MessageBox.Show(this, prompt, "Update GUpscaler", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        settings.Profiles[backend] = ReadOptions();
        ReadMisc();
        storage.Save(settings);
        SetBusy(true);
        queueCancellation = new();
        string script;
        try
        {
            StageText.Text = "Downloading update…";
            SetProgress(0);
            var progress = new Progress<double>(p => { if (busy) { SetProgress(Math.Min(99, p)); StageText.Text = "Downloading / verifying update · " + p.ToString("0") + "%"; } });
            script = await UpdateInstaller.Prepare(new(GitHubUpdates.Repository), release, storage.DataDirectory, progress, queueCancellation.Token);
            queueCancellation.Token.ThrowIfCancellationRequested();
            StageText.Text = "Update verified";
            SetProgress(100);
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
        UpdateInstaller.Launch(script);
        updatingAndClosing = true;
        Close();
    });
    private async Task Import(IEnumerable<string> inputs, string root)
    {
        if (busy)
            return;
        var paths = inputs.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !jobs.Any(j => j.Status != "Completed" && string.Equals(j.Input, p, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (paths.Length == 0)
            return;
        settings.Profiles[backend] = ReadOptions();
        if ((Tabs.SelectedItem as TabItem)?.Tag?.ToString() == "Misc")
            Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString());
        SelectStep(0);
        engine = CreateEngine();
        SetBusy(true);
        queueCancellation = new();
        try
        {
            foreach (var path in paths)
            {
                queueCancellation.Token.ThrowIfCancellationRequested();
                foreach (var completed in jobs.Where(j => j.Status == "Completed" && string.Equals(j.Input, path, StringComparison.OrdinalIgnoreCase)).ToArray()) jobs.Remove(completed);
                var job = new QueueJob { Input = path, ImportRoot = root, Status = "Probing" };
                jobs.Add(job);
                StageText.Text = "Probing " + job.Name;
                try
                {
                    job.Media = await engine.Probe(path, queueCancellation.Token);
                    job.Status = "Waiting";
                }
                catch (OperationCanceledException) { job.Status = "Cancelled"; throw; }
                catch (Exception error) { job.Error = storage.Redact(error.Message); job.Status = "Failed"; ShowError(error); }
            }
            settings.LastInputFolder = Path.GetDirectoryName(paths[0]) ?? "";
            BuildForm();
            ReloadPresets();
            AvailabilityNotice();
            StageText.Text = "Ready";
            SetProgress(0);
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
    }
    private async void AddVideo(object sender, RoutedEventArgs e) => await Guard(PickVideos);
    private async void AddFolder(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (busy)
            return;
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) != true)
            return;
        SetBusy(true);
        queueCancellation = new();
        string[] paths;
        try
        {
            StageText.Text = "Scanning folder…";
            var token = queueCancellation.Token;
            paths = await Task.Run(() => Directory.EnumerateFiles(picker.FolderName, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(path =>
            {
                token.ThrowIfCancellationRequested();
                return new[] { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv", ".flv", ".m2ts" }.Contains(Path.GetExtension(path).ToLowerInvariant());
            }).ToArray(), token);
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
        if (closeRequested)
            return;
        await Import(paths, picker.FolderName);
    });
    private async void FilesDropped(object sender, DragEventArgs e) => await Guard(async () => { if (!busy && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await Import(paths.Where(File.Exists), ""); });
    private void RemoveSelected(object sender, RoutedEventArgs e)
    {
        if (busy)
            return;
        foreach (var job in QueueGrid.SelectedItems.Cast<QueueJob>().ToArray())
            jobs.Remove(job);
        StartButton.IsEnabled = jobs.Any(j => j.Media is not null && j.Status != "Completed");
        UpdateWorkflow();
    }
    private void ClearQueue(object sender, RoutedEventArgs e)
    {
        if (!busy && jobs.Count > 0 && MessageBox.Show(this, "Clear the queue? Input files are kept.", Title, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            jobs.Clear();
            StartButton.IsEnabled = false;
            UpdateWorkflow();
        }
    }
    private void QueueSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QueueGrid.SelectedItem is QueueJob job)
        {
            OutputPreview.Text = job.Output;
            if (job.Error.Length > 0)
                Details.Text = job.Error;
            else if (job.Media is not null)
                Details.Text = storage.Redact(job.Media.ProbeJson, PrivatePaths.IsChecked == true);
        }
    }
    private void ChooseOutput(object sender, RoutedEventArgs e)
    {
        if (busy)
            return;
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true)
            OutputFolder.Text = picker.FolderName;
    }
    private static void OpenDirectory(string path)
    {
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenDirectory(OutputFolder.Text);
        }
        catch (Exception error) { ShowError(error); }
    }
    private void OpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(storage.LogsDirectory);
            OpenDirectory(storage.LogsDirectory);
        }
        catch (Exception error) { ShowError(error); }
    }
    private void CopyDetails(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Details.Text);
        }
        catch (Exception error) { ShowError(error); }
    }
    private async void RunDiagnostics(object sender, RoutedEventArgs e) => await Guard(InitializeTools);
    private void CancelCurrent(object sender, RoutedEventArgs e) => currentCancellation?.Cancel();
    private void CancelQueue(object sender, RoutedEventArgs e) => queueCancellation?.Cancel();
    private async void StartQueue(object sender, RoutedEventArgs e) => await Guard(Start);
    private async Task Start()
    {
        if (busy)
            return;
        if ((Tabs.SelectedItem as TabItem)?.Tag?.ToString() == "Misc")
            Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == backend.ToString());
        SelectStep(2);
        var options = ReadOptions();
        ReadMisc();
        settings.Profiles[backend] = options;
        var selectedEngine = CreateEngine();
        if (capabilities is null || detectedTools != selectedEngine.Ffmpeg + "\n" + selectedEngine.Ffprobe)
            await InitializeTools();
        engine = selectedEngine;
        if (capabilities is null)
            throw new InvalidOperationException("Run diagnostics first.");
        options = ReadOptions();
        if (!capabilities.Supports(options)) throw new InvalidOperationException("This encoder combination did not pass diagnostics.");
        if (!capabilities.Usable(options.Encoder))
            throw new InvalidOperationException(options.Encoder + " unavailable. Choose a supported backend.\n" + capabilities.Encoders.GetValueOrDefault(options.Encoder));
        if (options.Filter == "FSRCNNX" && options.Height > 0 && capabilities.ShaderError is not null)
            throw new InvalidOperationException("FSRCNNX unavailable.\n" + capabilities.ShaderError);
        if (string.IsNullOrWhiteSpace(OutputFolder.Text))
            throw new ArgumentException("Choose an output folder.");
        var outputFolder = Path.GetFullPath(OutputFolder.Text.Trim());
        var waiting = jobs.Where(j => j.Media is not null && j.Status != "Completed").ToArray();
        if (waiting.Length == 0)
            return;
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<(QueueJob Job, string Path, bool Replace)>();
        var summary = new List<string>();
        foreach (var job in waiting)
        {
            var folder = outputFolder;
            if (options.PreserveFolders && job.ImportRoot.Length > 0)
            {
                var relative = Path.GetRelativePath(job.ImportRoot, Path.GetDirectoryName(job.Input)!);
                if (relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                    folder = Path.Combine(folder, relative);
            }
            var destination = Path.Combine(folder, Path.GetFileNameWithoutExtension(job.Input) + " - Upscaled." + options.Container);
            bool replace = false;
            if (settings.UniqueNames || reserved.Contains(destination))
            {
                var number = 2;
                var original = destination;
                while (File.Exists(destination) || reserved.Contains(destination))
                    destination = Path.Combine(folder, Path.GetFileNameWithoutExtension(original) + $" ({number++})." + options.Container);
            }
            else if (File.Exists(destination))
            {
                if (MessageBox.Show(this, "Replace existing output?\n" + destination, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    continue;
                replace = true;
            }
            if (jobs.Any(j => string.Equals(Path.GetFullPath(j.Input), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("An output path matches a queued input.");
            var plan = JobPlanner.Build(job.Media!, options, destination, capabilities.VulkanDevice);
            reserved.Add(destination);
            plans.Add((job, destination, replace));
            summary.Add($"{job.Name}\n{job.Media!.Video.Width}×{job.Media.Video.Height} / {job.Media.SourceFps:0.###} fps → {plan.Width}×{plan.Height} / {(options.Fps == "Source" ? "source FPS" : options.Fps + " fps")}\n{destination}\n" + string.Join("\n", plan.Warnings));
        }
        if (plans.Count == 0)
            return;
        SetBusy(true);
        queueCancellation = new();
        try
        {
            foreach (var planned in plans)
            {
                StageText.Text = "Checking compatibility · " + planned.Job.Name;
                await engine.VerifyPlan(JobPlanner.Build(planned.Job.Media!, options, planned.Path, capabilities.VulkanDevice), queueCancellation.Token);
            }
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; SetBusy(false); }
        if (closeRequested) return;
        var preflight = $"{plans.Count} job(s) · {options.Encoder} · {options.Preset} · {options.Mode}\n{options.Filter} · audio {(options.CopyAudio ? "copy" : "AAC")} · interpolation OFF\n\n" + string.Join("\n\n", summary);
        if (!renderOnly && MessageBox.Show(this, preflight, Title + " — preflight", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            return;
        if (!renderOnly)
            storage.Save(settings);
        SetBusy(true);
        queueCancellation = new();
        elapsed.Restart();
        try
        {
            foreach (var (job, path, replace) in plans)
            {
                if (queueCancellation.IsCancellationRequested)
                    break;
                elapsed.Restart();
                currentCancellation = CancellationTokenSource.CreateLinkedTokenSource(queueCancellation.Token);
                CancelCurrentButton.IsEnabled = true;
                job.Status = "Processing";
                job.Output = path;
                OutputPreview.Text = path;
                SetProgress(0);
                StageText.Text = "Encoding " + job.Name;
                try
                {
                    var progress = new Progress<EncodeProgress>(p => { if (job.Status != "Processing") return; SetProgress(p.Percent); StageText.Text = p.Stage + " · " + job.Name; var remaining = job.Media!.Duration > 0 && p.Seconds > 0 ? TimeSpan.FromSeconds(Math.Max(0, (job.Media.Duration - p.Seconds) * elapsed.Elapsed.TotalSeconds / p.Seconds)).ToString(@"hh\:mm\:ss") : "—"; Statistics.Text = $"{p.Fps} fps · {p.Speed} · {p.Size} · elapsed {elapsed.Elapsed:hh\\:mm\\:ss} · ETA {remaining}"; });
                    await engine.Encode(job.Media!, options, path, replace, capabilities, progress, text => { try { storage.Log($"[{job.Id}] {text}", settings); } catch (IOException) { } catch (UnauthorizedAccessException) { } }, currentCancellation.Token);
                    job.Status = "Completed";
                    SetProgress(100);
                }
                catch (OperationCanceledException) { job.Status = "Cancelled"; StageText.Text = "Cancelled"; }
                catch (Exception error) { job.Error = storage.Redact(error.Message, settings.IncludePrivatePaths); job.Status = "Failed"; ShowError(error); if (settings.StopOnError) break; }
                finally { currentCancellation.Dispose(); currentCancellation = null; }
            }
            foreach (var item in plans.Where(p => p.Job.Status is "Waiting" or "Probing"))
                if (queueCancellation.IsCancellationRequested)
                    item.Job.Status = "Cancelled";
            StageText.Text = queueCancellation.IsCancellationRequested ? "Queue cancelled" : plans.All(p => p.Job.Status == "Completed") ? "Completed" : "Queue finished — review statuses";
        }
        finally { queueCancellation.Dispose(); queueCancellation = null; elapsed.Stop(); SetBusy(false); }
    }
    private void SetProgress(double value)
    {
        PercentText.Text = $"{value:0}%";
        JobProgress.IsIndeterminate = false;
        if (value is > 0 and < 100 && SystemParameters.ClientAreaAnimation)
            JobProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new DoubleAnimation(JobProgress.Value, value, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.HoldEnd });
        else
        {
            JobProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
            JobProgress.Value = value;
        }
    }
    private string? AskName(string title, string initial = "")
    {
        var dialog = new Window { Owner = this, Title = title, Width = 390, Height = 170, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground, FontFamily = FontFamily };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var input = new TextBox { Text = initial, MaxLength = 80, Style = (Style)FindResource(typeof(TextBox)) };
        var button = new Button { Content = "Save", IsDefault = true, Style = (Style)FindResource(typeof(Button)), Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(input);
        panel.Children.Add(button);
        dialog.Content = panel;
        button.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }
    private void SavePreset(object sender, RoutedEventArgs e)
    {
        try
        {
            var options = ReadOptions();
            var name = AskName("Save preset");
            if (name is null)
                return;
            if (Preferences.BuiltIns(backend).Concat(settings.Presets.Where(p => p.Backend == backend)).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose a different preset name.");
            var preset = new SavedPreset(Guid.NewGuid().ToString("N"), name, backend, options);
            settings.Presets.Add(preset);
            settings.Profiles[backend] = options;
            settings.SelectedPresets[backend] = preset.Id;
            storage.Save(settings);
            ReloadPresets(preset.Id);
            Notice.Text = "Preset saved.";
        }
        catch (Exception error) { ShowError(error); }
    }
    private void ManagePresets(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Item(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => { try { action(); } catch (Exception error) { ShowError(error); } };
            menu.Items.Add(item);
        }
        Item("Rename selected", () => { if (PresetBox.SelectedItem is not SavedPreset p || p.BuiltIn) throw new ArgumentException("Duplicate a built-in preset before renaming it."); var name = AskName("Rename preset", p.Name); if (name is null) return; if (settings.Presets.Any(other => other.Id != p.Id && other.Backend == backend && other.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || Preferences.BuiltIns(backend).Any(other => other.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Preset name already exists."); settings.Presets[settings.Presets.FindIndex(x => x.Id == p.Id)] = p with { Name = name }; storage.Save(settings); ReloadPresets(p.Id); });
        Item("Duplicate selected", () => SavePreset(sender, e));
        Item("Import JSON", () => { var picker = new OpenFileDialog { Filter = "Preset JSON|*.json" }; if (picker.ShowDialog(this) != true) return; if (new FileInfo(picker.FileName).Length > 1_000_000) throw new ArgumentException("Preset file is too large."); var preset = JsonSerializer.Deserialize<SavedPreset>(File.ReadAllText(picker.FileName), Preferences.Json) ?? throw new ArgumentException("Empty preset."); Preferences.ValidatePreset(preset); if (preset.Backend != backend) throw new ArgumentException("Select the " + preset.Backend + " tab first."); if (settings.Presets.Any(p => p.Backend == backend && p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)) || Preferences.BuiltIns(backend).Any(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Preset name already exists."); preset = preset with { Id = Guid.NewGuid().ToString("N"), BuiltIn = false }; settings.Presets.Add(preset); settings.Profiles[backend] = preset.Options; settings.SelectedPresets[backend] = preset.Id; BuildForm(); storage.Save(settings); ReloadPresets(preset.Id); });
        Item("Export selected JSON", () => { if (PresetBox.SelectedItem is not SavedPreset p) return; var picker = new SaveFileDialog { Filter = "Preset JSON|*.json", FileName = string.Join('_', p.Name.Split(Path.GetInvalidFileNameChars())) + ".json" }; if (picker.ShowDialog(this) == true) Preferences.WriteJson(picker.FileName, p with { BuiltIn = false }); });
        menu.PlacementTarget = (Button)sender;
        menu.IsOpen = true;
    }
    private void RestoreDefaults(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Restore preferences? Custom presets are kept.", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        var presets = settings.Presets;
        settings = new()
        {
            Presets = presets
        };
        backend = Backend.Cpu;
        loading = true;
        Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(t => t.Tag?.ToString() == "Cpu");
        loading = false;
        BundledTools.IsChecked = true;
        KeepLogs.IsChecked = true;
        PrivatePaths.IsChecked = false;
        StopOnError.IsChecked = false;
        UniqueNames.IsChecked = true;
        AutoUpdates.IsChecked = true;
        BuildForm();
        ReloadPresets();
        SelectStep(0);
        storage.Save(settings);
    }
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (renderOnly || updatingAndClosing)
            return;
        if (busy)
        {
            e.Cancel = true;
            if (MessageBox.Show(this, "Cancel the active operation and close?", Title, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            {
                closeRequested = true;
                queueCancellation?.Cancel();
            }
            return;
        }
        try
        {
            settings.Profiles[backend] = ReadOptions();
            ReadMisc();
            settings.Width = RestoreBounds.Width;
            settings.Height = RestoreBounds.Height;
            settings.Left = RestoreBounds.Left;
            settings.Top = RestoreBounds.Top;
            storage.Save(settings);
        }
        catch (Exception error) { e.Cancel = MessageBox.Show(this, "Settings could not be saved. Close anyway?\n" + error.Message, Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes; }
    }
}
