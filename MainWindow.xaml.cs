using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SrtEditor;

public partial class MainWindow : Window
{
    private const string FileFilter = "Субтитры SRT (*.srt)|*.srt|Все файлы (*.*)|*.*";
    private const string AudioFilter = "Аудиофайлы|*.wav;*.mp3;*.ogg;*.oga;*.opus;*.m4a;*.aac;*.flac;*.wma|Все файлы (*.*)|*.*";
    private const double DefaultAudioPanelHeight = 176;
    private const double MinimumAudioPanelHeight = 154;
    private readonly EditorViewModel editor = new(
        new VersionStore(AppPaths.VersionsDirectory))
    {
        SplitTimeInput = EditorPreferences.ReadSplitTimeInput()
    };
    private readonly DispatcherTimer editRefreshTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(80)
    };
    private readonly WindowPlacementTracker placement;
    private Point dragOrigin;
    private CueRow? draggedCue;
    private ListBoxItem? dropMarker;
    private Guid? diffRestoreTarget;
    private GridLength? previousAudioHeight;
    private WindowBounds? closingBounds;
    private double? savedAudioPanelRatio;
    private bool hasUserLayoutChange;
    private bool suppressStateSaveUntilChanged;
    private CancellationTokenSource? updateOperation;
    private UpdateReleaseInfo? availableUpdate;
    private bool closingForUpdate;

    public MainWindow()
    {
        InitializeComponent();
        LiquidGlassWindow.Apply(this);
        AppTheme.Changed += OnThemeChanged;
        placement = WindowPlacement.Attach(this, WindowPlacement.MainKey, allowResize: true, saveOnClose: false);
        LocationChanged += (_, _) => MarkWindowStateDirtyIfLoaded();
        SizeChanged += (_, _) => MarkWindowStateDirtyIfLoaded();
        StateChanged += (_, _) => MarkWindowStateDirtyIfLoaded();
        DataContext = editor;
        editor.PropertyChanged += Editor_PropertyChanged;
        editor.CuesChanged += SoundPanel.UpdateCues;
        editor.EditRefreshRequested += editRefreshTimer.Start;
        editRefreshTimer.Tick += (_, _) => RefreshPendingEdits();
        SoundPanel.OpenAudioRequested += OpenAudio;
        SoundPanel.AudioFileDropped += LoadAudioFile;
        SoundPanel.AudioClosedByUser += OnAudioClosedByUser;
        SoundPanel.LayoutChanged += SaveCurrentLayout;
        SoundPanel.VolumeChangedByUser += () => suppressStateSaveUntilChanged = false;
        SoundPanel.TranscriptionRequested += TranscribeAudio;
        SoundPanel.MarkerDragStarted += StartMarkerDrag;
        SoundPanel.MarkerDragMoved += MoveMarkerDrag;
        SoundPanel.MarkerDragFinished += FinishMarkerDrag;
        VoiceoverPanel.DraftChanged += VoiceoverChanged;
        VoiceoverPanel.BuildRequested += BuildVoiceoverCues;
        VoiceoverPanel.AutoMarkText = voiceover.MarkAutomatically;
        RestoreLayoutPreferences();
        RestoreStartupDocuments();
        UpdateDocumentChrome();
        Loaded += MainWindow_Loaded;
    }

    private void MarkWindowStateDirtyIfLoaded()
    {
        if (IsLoaded)
            suppressStateSaveUntilChanged = false;
    }

    private void RestoreLayoutPreferences()
    {
        var layout = EditorPreferences.ReadMainLayout();
        if (layout.SubtitlesListRatio is { } subtitlesRatio)
            ApplySubtitlesListRatio(subtitlesRatio);

        savedAudioPanelRatio = layout.AudioPanelRatio;
        if (layout.AudioPanelOpen)
            SetAudioPanelOpen(true, persist: false);
    }

    private void RestoreStartupDocuments()
    {
        string? lastSrt = EditorPreferences.ReadLastSrtFile();
        if (lastSrt is not null)
        {
            if (File.Exists(lastSrt))
            {
                try
                {
                    editor.Open(lastSrt);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                 FormatException or DecoderFallbackException)
                {
                    editor.New();
                    editor.Status = $"Не удалось открыть последний файл: {exception.Message}";
                }
            }
            else
            {
                EditorPreferences.SaveLastSrtFile(null);
                editor.New();
            }
        }
        else
        {
            editor.New();
        }

        string? lastVoiceover = EditorPreferences.ReadLastVoiceoverFile();
        if (lastVoiceover is not null)
        {
            if (File.Exists(lastVoiceover))
            {
                try
                {
                    voiceover.Open(lastVoiceover);
                    VoiceoverPanel.Text = voiceover.Text;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    voiceover.Reset();
                    VoiceoverPanel.Text = voiceover.Text;
                }
            }
            else
            {
                EditorPreferences.SaveLastVoiceoverFile(null);
            }
        }

        SoundPanel.SetSelectedCue(editor.Selected?.Data.Id);

        string? lastAudio = EditorPreferences.ReadLastAudioFile();
        if (lastAudio is not null)
        {
            if (File.Exists(lastAudio))
                SoundPanel.Open(lastAudio, editor.Rows.Select(row => row.Data));
            else
                EditorPreferences.SaveLastAudioFile(null);
        }
    }

    private void OpenAudio()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Открыть аудиофайл",
            Filter = AudioFilter,
            CheckFileExists = true,
            InitialDirectory = ResolveOpenAudioInitialDirectory()
        };
        if (dialog.ShowDialog(this) == true)
            LoadAudioFile(dialog.FileName);
    }

    private void LoadAudioFile(string path)
    {
        EditorPreferences.SaveLastAudioFile(path);
        SoundPanel.SetSelectedCue(editor.Selected?.Data.Id);
        SoundPanel.Open(path, editor.Rows.Select(row => row.Data));
    }

    private void OnAudioClosedByUser() => EditorPreferences.SaveLastAudioFile(null);

    internal string ResolveOpenSrtInitialDirectory() =>
        EditorPreferences.ResolveInitialDirectory(
            EditorPreferences.ReadLastSrtDirectory(),
            Path.GetDirectoryName(editor.FilePath),
            EditorPreferences.ReadLastDirectory());

    internal string ResolveSaveSrtInitialDirectory() =>
        EditorPreferences.ResolveInitialDirectory(
            Path.GetDirectoryName(editor.FilePath),
            EditorPreferences.ReadLastSrtDirectory(),
            EditorPreferences.ReadLastDirectory());

    internal string ResolveOpenAudioInitialDirectory() =>
        EditorPreferences.ResolveInitialDirectory(
            EditorPreferences.ReadLastAudioDirectory(),
            Path.GetDirectoryName(SoundPanel.CurrentFilePath),
            Path.GetDirectoryName(editor.FilePath),
            EditorPreferences.ReadLastDirectory());

    internal string ResolveOpenVoiceoverInitialDirectory() =>
        EditorPreferences.ResolveInitialDirectory(
            EditorPreferences.ReadLastVoiceoverDirectory(),
            Path.GetDirectoryName(voiceover.FilePath),
            Path.GetDirectoryName(editor.FilePath),
            EditorPreferences.ReadLastDirectory());

    internal string ResolveSaveVoiceoverInitialDirectory() =>
        EditorPreferences.ResolveInitialDirectory(
            Path.GetDirectoryName(voiceover.FilePath),
            EditorPreferences.ReadLastVoiceoverDirectory(),
            Path.GetDirectoryName(editor.FilePath),
            EditorPreferences.ReadLastDirectory());

    private void New_Click(object sender, RoutedEventArgs e) => NewActiveDocument();
    private void Open_Click(object sender, RoutedEventArgs e) => OpenActiveDocument();

    private void TranscribeAudio(string audioPath)
    {
        if (!ConfirmVoiceoverChange())
            return;

        var dialog = new TranscriptionWindow(audioPath) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Result is { Cues.Length: > 0 } recognition)
            ShowRecognition(recognition.Cues, recognition.Words);
    }

    private void ToggleAudioPanel_Click(object sender, RoutedEventArgs e) =>
        SetAudioPanelOpen(SoundPanel.Visibility == Visibility.Collapsed);

    private void SetAudioPanelOpen(bool open, bool persist = true)
    {
        if (open)
        {
            if (previousAudioHeight is null && savedAudioPanelRatio is { } ratio)
            {
                double clamped = Math.Clamp(ratio, EditorPreferences.MinAudioPanelRatio, EditorPreferences.MaxAudioPanelRatio);
                EditorRow.Height = new GridLength(1.0 - clamped, GridUnitType.Star);
                AudioRow.Height = new GridLength(clamped, GridUnitType.Star);
            }
            else
            {
                if (previousAudioHeight is null)
                {
                    double editorHeight = Math.Max(EditorRow.MinHeight, EditorRow.ActualHeight - DefaultAudioPanelHeight);
                    EditorRow.Height = new GridLength(editorHeight, GridUnitType.Star);
                }

                AudioRow.Height = previousAudioHeight ?? new GridLength(DefaultAudioPanelHeight, GridUnitType.Star);
            }

            AudioRow.MinHeight = MinimumAudioPanelHeight;
        }
        else
        {
            if (ReadCurrentAudioPanelRatio() is { } currentRatio)
                savedAudioPanelRatio = currentRatio;

            previousAudioHeight = AudioRow.Height;
            AudioRow.MinHeight = 0;
            AudioRow.Height = new GridLength(0);
        }

        SoundPanel.Visibility = AudioSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AudioDisclosure.Content = open ? "Скрыть аудио" : "Показать аудио";
        if (open && IsLoaded && IsVisible)
            LiquidGlassWindow.AnimateReveal(SoundPanel, offsetY: 20, durationMs: 240, startOpacity: 0.0);

        if (persist)
        {
            hasUserLayoutChange = true;
            suppressStateSaveUntilChanged = false;
            EditorPreferences.SaveMainLayout(CaptureLayoutPreferences());
        }
    }

    private void SubtitlesSplitter_DragCompleted(object sender, DragCompletedEventArgs e) => SaveCurrentLayout();

    private void AudioSplitter_DragCompleted(object sender, DragCompletedEventArgs e) => SaveCurrentLayout();

    private void SaveCurrentLayout()
    {
        if (SoundPanel.Visibility == Visibility.Visible && ReadCurrentAudioPanelRatio() is { } ratio)
            savedAudioPanelRatio = ratio;

        hasUserLayoutChange = true;
        suppressStateSaveUntilChanged = false;
        EditorPreferences.SaveMainLayout(CaptureLayoutPreferences());
    }

    private MainLayoutPreferences CaptureLayoutPreferences()
    {
        bool audioOpen = SoundPanel.Visibility == Visibility.Visible;
        double? audioRatio = audioOpen ? ReadCurrentAudioPanelRatio() : savedAudioPanelRatio;
        return new MainLayoutPreferences(audioOpen, audioRatio, ReadSubtitlesListRatio(), SoundPanel.GetWaveColumnRatio());
    }

    private double? ReadCurrentAudioPanelRatio()
    {
        double editorHeight = EditorRow.ActualHeight;
        double audioHeight = AudioRow.ActualHeight;
        if (editorHeight > 0 && audioHeight > 0)
        {
            return Math.Clamp(audioHeight / (editorHeight + audioHeight),
                EditorPreferences.MinAudioPanelRatio, EditorPreferences.MaxAudioPanelRatio);
        }

        if (EditorRow.Height.IsStar && AudioRow.Height.IsStar &&
            EditorRow.Height.Value > 0 && AudioRow.Height.Value > 0)
        {
            double total = EditorRow.Height.Value + AudioRow.Height.Value;
            return Math.Clamp(AudioRow.Height.Value / total,
                EditorPreferences.MinAudioPanelRatio, EditorPreferences.MaxAudioPanelRatio);
        }

        return savedAudioPanelRatio;
    }

    private double ReadSubtitlesListRatio()
    {
        double left = SubtitlesListColumn.ActualWidth;
        double right = PreviewColumn.ActualWidth;
        if (left > 0 && right > 0)
        {
            return Math.Clamp(left / (left + right),
                EditorPreferences.MinSubtitlesListRatio, EditorPreferences.MaxSubtitlesListRatio);
        }

        if (SubtitlesListColumn.Width.IsStar && PreviewColumn.Width.IsStar &&
            SubtitlesListColumn.Width.Value > 0 && PreviewColumn.Width.Value > 0)
        {
            double total = SubtitlesListColumn.Width.Value + PreviewColumn.Width.Value;
            return Math.Clamp(SubtitlesListColumn.Width.Value / total,
                EditorPreferences.MinSubtitlesListRatio, EditorPreferences.MaxSubtitlesListRatio);
        }

        return EditorPreferences.DefaultSubtitlesListRatio;
    }

    private void ApplySubtitlesListRatio(double? ratio)
    {
        if (ratio is { } value && double.IsFinite(value))
        {
            double clamped = Math.Clamp(value, EditorPreferences.MinSubtitlesListRatio, EditorPreferences.MaxSubtitlesListRatio);
            SubtitlesListColumn.Width = new GridLength(clamped, GridUnitType.Star);
            PreviewColumn.Width = new GridLength(1.0 - clamped, GridUnitType.Star);
        }
        else
        {
            SubtitlesListColumn.Width = new GridLength(1.65, GridUnitType.Star);
            PreviewColumn.Width = new GridLength(1.0, GridUnitType.Star);
        }
    }

    private void ResetLayoutToDefaults()
    {
        ApplySubtitlesListRatio(null);
        savedAudioPanelRatio = null;
        previousAudioHeight = null;
        if (SoundPanel.Visibility == Visibility.Visible)
        {
            double editorHeight = Math.Max(EditorRow.MinHeight, EditorRow.ActualHeight - DefaultAudioPanelHeight);
            EditorRow.Height = new GridLength(editorHeight, GridUnitType.Star);
            AudioRow.Height = new GridLength(DefaultAudioPanelHeight, GridUnitType.Star);
        }

        hasUserLayoutChange = false;
        suppressStateSaveUntilChanged = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveActiveDocument();
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveActiveDocument(saveAs: true);
    private void Undo_Click(object sender, RoutedEventArgs e) => UndoActiveDocument();
    private void Add_Click(object sender, RoutedEventArgs e) => AddCue();
    private void Delete_Click(object sender, RoutedEventArgs e) => editor.Delete();
    private void LatestComparison_Click(object sender, RoutedEventArgs e) => editor.UseComparisonVersion(null);

    private void Versions_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new VersionHistoryWindow(editor.FileName, editor.ReadVersions()) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.SelectedVersion is not { } version)
                return;

            if (dialog.RestoreSelected)
            {
                editor.RestoreVersion(version);
                ScrollToSelected();
            }
            else
            {
                editor.UseComparisonVersion(version);
            }
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            ShowFileError("Не удалось открыть историю файла.", exception);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new EditorSettingsWindow(editor) { Owner = this };
        dialog.ShowDialog();
        SoundPanel.RefreshPreferences();
        if (dialog.SettingsWereReset)
        {
            ResetLayoutToDefaults();
            UpdateBanner.Visibility = Visibility.Collapsed;
        }

        if (dialog.PendingUpdateToInstall is { } staged)
            ApplyStagedUpdate(staged);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!AppUpdater.DisableAutomaticChecksForTests && IsVisible && EditorPreferences.ReadCheckUpdatesOnStartup())
            _ = CheckForUpdatesOnStartupAsync();
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (updateOperation is not null)
            return;

        using var operation = new CancellationTokenSource();
        updateOperation = operation;
        try
        {
            UpdateCheckResult result = await AppUpdater.CheckForUpdatesAsync(isManual: false, operation.Token);
            if (operation.IsCancellationRequested || result.Status != UpdateCheckStatus.UpdateAvailable ||
                result.Release is not { } release)
            {
                return;
            }

            string? skipped = EditorPreferences.ReadSkippedUpdateVersion();
            if (string.Equals(skipped, release.TagName, StringComparison.OrdinalIgnoreCase))
                return;

            ShowAvailableUpdateCore(release);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
        }
        finally
        {
            if (updateOperation == operation)
                updateOperation = null;
        }
    }

    internal void ShowAvailableUpdateCore(UpdateReleaseInfo release)
    {
        availableUpdate = release;
        bool hasDirectExe = release.AssetDownloadUrl is not null;
        UpdateBannerText.Text = hasDirectExe
            ? $"Доступно обновление SrtEditor v{release.Version} (установлена {AppUpdater.GetCurrentVersionDisplay()})"
            : $"На GitHub вышла версия SrtEditor v{release.Version} (скачайте со страницы релиза)";
        UpdateBannerInstallButton.Content = hasDirectExe ? $"Обновить до v{release.Version}" : "Обновить сейчас";
        UpdateBannerInstallButton.Visibility = hasDirectExe ? Visibility.Visible : Visibility.Collapsed;
        UpdateBannerInstallButton.IsEnabled = true;
        UpdateBannerCancelButton.Visibility = Visibility.Collapsed;
        UpdateBannerProgress.Visibility = Visibility.Collapsed;
        UpdateBannerOpenButton.Visibility = Visibility.Visible;
        UpdateBannerSkipButton.Visibility = Visibility.Visible;
        UpdateBannerDismissButton.Visibility = Visibility.Visible;

        bool wasCollapsed = UpdateBanner.Visibility != Visibility.Visible;
        UpdateBanner.Visibility = Visibility.Visible;
        if (wasCollapsed && IsLoaded && IsVisible)
            LiquidGlassWindow.AnimateReveal(UpdateBanner, offsetY: -6, durationMs: 200, startOpacity: 0.4);
    }

    private async void UpdateBannerInstall_Click(object sender, RoutedEventArgs e)
    {
        if (updateOperation is not null || availableUpdate is not { } release)
            return;

        if (!AppUpdater.CanSelfUpdate(Environment.ProcessPath, out string? selfUpdateError))
        {
            UpdateBannerText.Text = selfUpdateError ?? "Автозамена EXE недоступна. Откройте релиз на GitHub вручную.";
            UpdateBannerInstallButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (string.IsNullOrWhiteSpace(release.AssetDownloadUrl))
        {
            UpdateBannerText.Text = "В релизе не найден файл SrtEditor.exe. Откройте страницу релиза вручную.";
            UpdateBannerInstallButton.Visibility = Visibility.Collapsed;
            return;
        }

        using var operation = new CancellationTokenSource();
        updateOperation = operation;
        UpdateBannerInstallButton.IsEnabled = false;
        UpdateBannerSkipButton.IsEnabled = false;
        UpdateBannerDismissButton.IsEnabled = false;
        UpdateBannerCancelButton.Visibility = Visibility.Visible;
        UpdateBannerCancelButton.IsEnabled = true;
        UpdateBannerProgress.Visibility = Visibility.Visible;
        UpdateBannerProgress.IsIndeterminate = true;
        UpdateBannerProgress.Value = 0;
        UpdateBannerText.Text = $"Подготовка к загрузке SrtEditor v{release.Version}…";

        var progress = new Progress<UpdateDownloadProgress>(update =>
        {
            if (updateOperation != operation || operation.IsCancellationRequested)
                return;

            UpdateBannerText.Text = update.Message;
            UpdateBannerProgress.IsIndeterminate = update.Percent is null;
            if (update.Percent is { } percent)
                UpdateBannerProgress.Value = percent;
        });

        StagedAppUpdate? staged = null;
        try
        {
            staged = await AppUpdater.DownloadAndStageUpdateAsync(release, progress, operation.Token);
            EditorPreferences.SaveSkippedUpdateVersion(null);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            UpdateBannerText.Text = $"Загрузка v{release.Version} отменена.";
        }
        catch (Exception exception)
        {
            UpdateBannerText.Text = $"Не удалось загрузить обновление. {exception.Message}";
        }
        finally
        {
            if (operation.IsCancellationRequested)
                await Dispatcher.Yield();

            if (updateOperation == operation)
                updateOperation = null;

            UpdateBannerCancelButton.Visibility = Visibility.Collapsed;
            UpdateBannerProgress.Visibility = Visibility.Collapsed;
            UpdateBannerInstallButton.IsEnabled = true;
            UpdateBannerSkipButton.IsEnabled = true;
            UpdateBannerDismissButton.IsEnabled = true;
        }

        if (staged is not null)
            ApplyStagedUpdate(staged);
    }

    private void UpdateBannerCancel_Click(object sender, RoutedEventArgs e)
    {
        if (updateOperation is not { IsCancellationRequested: false } operation)
            return;

        UpdateBannerCancelButton.IsEnabled = false;
        UpdateBannerProgress.IsIndeterminate = true;
        UpdateBannerText.Text = "Отмена загрузки…";
        operation.Cancel();
    }

    private void UpdateBannerOpen_Click(object sender, RoutedEventArgs e)
    {
        string url = availableUpdate?.ReleaseUrl ?? AppUpdater.ReleasesPageUrl;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception exception)
        {
            MessageBox.Show(this, $"Не удалось открыть ссылку.\n\n{exception.Message}", "Обновления GitHub",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateBannerSkip_Click(object sender, RoutedEventArgs e)
    {
        if (availableUpdate is { } release)
            EditorPreferences.SaveSkippedUpdateVersion(release.TagName);

        DismissUpdateBannerCore();
    }

    private void UpdateBannerDismiss_Click(object sender, RoutedEventArgs e) => DismissUpdateBannerCore();

    internal void DismissUpdateBannerCore()
    {
        availableUpdate = null;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void ApplyStagedUpdate(StagedAppUpdate staged)
    {
        string? targetExePath = Environment.ProcessPath;
        if (!AppUpdater.CanSelfUpdate(targetExePath, out string? selfUpdateError) || string.IsNullOrWhiteSpace(targetExePath))
        {
            MessageBox.Show(this,
                selfUpdateError ?? "Автозамена EXE недоступна. Скачайте обновление со страницы релиза.",
                "Обновление SRT Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!ConfirmVoiceoverChange() || !ConfirmDocumentChange())
        {
            editor.Status = "Обновление отложено до сохранения изменений.";
            return;
        }

        try
        {
            AppUpdater.LaunchApplyScript(staged, Environment.ProcessId, targetExePath);
            closingForUpdate = true;
            Close();
            Application.Current?.Shutdown();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                         Win32Exception or InvalidOperationException)
        {
            closingForUpdate = false;
            MessageBox.Show(this, $"Не удалось запустить обновление.\n\n{exception.Message}",
                "Обновление SRT Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnThemeChanged(AppThemeInfo _)
    {
        InlinePreview.Refresh(DiffPreview, editor.PreviewRows);
        SoundPanel.RefreshTheme();
    }

    private void Editor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.PreviewRows))
            InlinePreview.Update(DiffPreview, editor.PreviewRows);
        else if (e.PropertyName == nameof(EditorViewModel.Selected))
            SoundPanel.SetSelectedCue(editor.Selected?.Data.Id);
    }

    private void DiffPreview_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        RefreshPendingEdits();
        var position = e.CursorLeft < 0
            ? DiffPreview.CaretPosition
            : DiffPreview.GetPositionFromPoint(Mouse.GetPosition(DiffPreview), snapToText: false);
        var row = position?.Paragraph?.Tag as PreviewCue;
        diffRestoreTarget = row is { Changed: true } ? row.Id : null;
        DiffRestoreItem.Visibility = DiffRestoreSeparator.Visibility =
            diffRestoreTarget.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (diffRestoreTarget.HasValue)
            DiffRestoreItem.Header = row!.RestoreLabel;
    }

    private void RestorePreviewCue_Click(object sender, RoutedEventArgs e)
    {
        if (diffRestoreTarget is Guid id)
        {
            editor.RestorePreviewCue(id);
            ScrollToSelected();
        }
    }

    private void NewDocument()
    {
        if (ConfirmDocumentChange())
        {
            editor.New();
            EditorPreferences.SaveLastSrtFile(null);
        }
    }

    private void OpenSrt_Click(object sender, RoutedEventArgs e) => OpenDocument();

    private void OpenDocument()
    {
        var dialog = new OpenFileDialog
        {
            Filter = FileFilter,
            DefaultExt = ".srt",
            CheckFileExists = true,
            InitialDirectory = ResolveOpenSrtInitialDirectory()
        };
        if (dialog.ShowDialog(this) != true || !ConfirmDocumentChange())
            return;

        LoadSrtFile(dialog.FileName);
    }

    private void LoadSrtFile(string path)
    {
        try
        {
            editor.Open(path);
            EditorPreferences.SaveLastSrtFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                         FormatException or DecoderFallbackException)
        {
            ShowFileError("Не удалось открыть файл.", exception);
        }
    }

    internal static string? FindDroppedSrtPath(IEnumerable<string>? paths)
    {
        if (paths is null)
            return null;

        foreach (string path in paths)
        {
            if (Path.GetExtension(path).Equals(".srt", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                return path;
        }
        return null;
    }

    private void OpenSrtPanel_DragOver(object sender, DragEventArgs e)
    {
        string? path = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? FindDroppedSrtPath(e.Data.GetData(DataFormats.FileDrop) as string[])
            : null;
        e.Effects = path is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OpenSrtPanel_Drop(object sender, DragEventArgs e)
    {
        string? path = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? FindDroppedSrtPath(e.Data.GetData(DataFormats.FileDrop) as string[])
            : null;
        e.Handled = true;
        if (path is not null && ConfirmDocumentChange())
            LoadSrtFile(path);
    }

    private bool SaveDocument(bool saveAs = false)
    {
        RefreshPendingEdits();
        if (!editor.PrepareToSave())
        {
            ScrollToSelected();
            return false;
        }

        string? suggestedName = null;
        while (true)
        {
            string? path = editor.FilePath;
            if (saveAs || path is null)
            {
                var dialog = new SaveFileDialog
                {
                    Filter = FileFilter,
                    DefaultExt = ".srt",
                    AddExtension = true,
                    OverwritePrompt = true,
                    InitialDirectory = ResolveSaveSrtInitialDirectory(),
                    FileName = suggestedName ?? (path is null ? "subtitles.srt" : Path.GetFileName(path))
                };
                if (dialog.ShowDialog(this) != true)
                    return false;

                path = dialog.FileName;
            }

            try
            {
                editor.Save(path);
                EditorPreferences.SaveLastSrtFile(path);
                return true;
            }
            catch (ExternalSrtChangeException exception)
            {
                if (MessageBox.Show(this, $"{exception.Message}\n\nСохранить правки под другим именем?",
                    "Файл изменился на диске", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return false;

                suggestedName = Path.GetFileNameWithoutExtension(editor.FilePath) + " - правки.srt";
                saveAs = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EncoderFallbackException or FormatException)
            {
                ShowFileError("Не удалось сохранить файл.", exception);
                return false;
            }
        }
    }

    private void RefreshPendingEdits()
    {
        editRefreshTimer.Stop();
        editor.FlushPendingEdits();
    }

    private bool ConfirmDocumentChange()
    {
        RefreshPendingEdits();
        return !editor.IsDirty || ConfirmSave(editor.FileName, () => SaveDocument());
    }

    private bool ConfirmSave(string fileName, Func<bool> save)
    {
        var result = MessageBox.Show(this, $"Сохранить изменения в документе «{fileName}»?",
            "Несохранённые изменения", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return result == MessageBoxResult.No || (result == MessageBoxResult.Yes && save());
    }

    private void ShowFileError(string message, Exception exception) =>
        MessageBox.Show(this, $"{message}\n\n{exception.Message}", "SRT Editor",
            MessageBoxButton.OK, MessageBoxImage.Error);

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!closingForUpdate)
            e.Cancel = !ConfirmVoiceoverChange() || !ConfirmDocumentChange();

        if (!e.Cancel)
        {
            updateOperation?.Cancel();
            closingBounds = placement.CaptureBounds();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        AppTheme.Changed -= OnThemeChanged;
        editRefreshTimer.Stop();
        updateOperation?.Cancel();
        if (!suppressStateSaveUntilChanged)
        {
            var bounds = closingBounds ?? placement.CaptureBounds();
            if (bounds.HasValue || hasUserLayoutChange)
                EditorPreferences.SaveMainWindowState(bounds, CaptureLayoutPreferences(), SoundPanel.Volume);
            else
                SoundPanel.FlushPendingPreferences();
        }
        SoundPanel.Close();
        base.OnClosed(e);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleShortcutKey(e.Key, Keyboard.Modifiers, e.IsRepeat, e.OriginalSource))
            e.Handled = true;
    }

    internal bool HandleShortcutKey(Key key, ModifierKeys modifiers, bool isRepeat, object? originalSource)
    {
        if (modifiers == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.N: NewActiveDocument(); break;
                case Key.O: OpenActiveDocument(); break;
                case Key.S: SaveActiveDocument(); break;
                case Key.Z when originalSource is not TextBoxBase { IsReadOnly: false, IsUndoEnabled: true }:
                    UndoActiveDocument(); break;
                case Key.M:
                    if (!isRepeat)
                    {
                        if (IsVoiceoverActive)
                            VoiceoverPanel.ToggleBoundaryAtCaret();
                        else
                            MarkSelectedCueStart();
                    }
                    break;
                case Key.Enter when !IsVoiceoverActive: AddCue(); break;
                default: return false;
            }
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S)
        {
            SaveActiveDocument(saveAs: true);
        }
        else if (modifiers == ModifierKeys.None && key == Key.Escape && SoundPanel.CancelActiveMarkerDrag())
        {
            return true;
        }
        else if (modifiers == ModifierKeys.None && key == Key.Space && SoundPanel.CanTogglePlayback &&
                 originalSource is not (ButtonBase or TextBoxBase { IsReadOnly: false }))
        {
            if (!isRepeat)
                SoundPanel.TogglePlaybackFromKeyboard();
        }
        else if (modifiers == ModifierKeys.None && key == Key.M && !IsVoiceoverActive &&
                 originalSource is not (TextBoxBase { IsReadOnly: false } or MenuBase or MenuItem))
        {
            if (editor.Selected is null && editor.Rows.Count == 0)
                return false;
            if (!isRepeat)
                MarkSelectedCueStart();
        }
        else
        {
            return false;
        }

        return true;
    }

    private bool StartMarkerDrag(Guid cueId)
    {
        RefreshPendingEdits();
        if (!editor.BeginTimeDrag(cueId))
            return false;

        ScrollToSelected();
        return true;
    }

    private void MoveMarkerDrag(Guid cueId, WaveformMarkerEdge edge, long milliseconds,
        Guid? neighborCueId, WaveformMarkerEdge neighborEdge, long neighborMilliseconds, bool neighborPushed,
        bool neighborSnapped) =>
        editor.UpdateTimeDrag(cueId, edge == WaveformMarkerEdge.End, milliseconds,
            neighborCueId, neighborEdge == WaveformMarkerEdge.End, neighborMilliseconds, neighborPushed,
            neighborSnapped);

    private void FinishMarkerDrag(bool commit) => editor.EndTimeDrag(commit);

    private void MarkSelectedCueStart()
    {
        if (!SoundPanel.CanTogglePlayback)
        {
            editor.Status = "Откройте аудиофайл, чтобы задавать начало блока клавишей M.";
            return;
        }

        if (editor.Selected is null)
        {
            if (editor.Rows.Count > 0)
                editor.Status = "Выберите блок, чтобы задать его начало клавишей M.";
            return;
        }

        RefreshPendingEdits();
        bool focusInCueList = CueList.IsKeyboardFocusWithin;
        if (!editor.MarkSelectedStart(SoundPanel.CaptureSubtitlePositionMilliseconds()))
            return;

        ScrollToSelected();
        if (!focusInCueList || editor.Selected is not { } targetRow)
            return;

        if (CueList.ItemContainerGenerator.ContainerFromItem(targetRow) is ListBoxItem readyItem)
        {
            readyItem.Focus();
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (editor.Selected == targetRow && CueList.IsKeyboardFocusWithin &&
                CueList.ItemContainerGenerator.ContainerFromItem(targetRow) is ListBoxItem loadedItem)
                loadedItem.Focus();
        }));
    }

    private void StartInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None ||
            sender is not TimecodeInput { DataContext: CueRow row })
            return;

        int next = editor.Rows.IndexOf(row) + 1;
        if (next < editor.Rows.Count)
            FocusTimeField(editor.Rows[next], "StartInput");
        else
            FocusTimeField(row, "EndInput");
        e.Handled = true;
    }

    private void AddCue()
    {
        var row = editor.Add();
        FocusTimeField(row, "StartInput");
    }

    private void FillEnds_Click(object sender, RoutedEventArgs e)
    {
        RefreshPendingEdits();
        editor.FillEnds();
        ScrollToSelected();
    }

    private void CopyPreviousEnd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CueRow row })
        {
            RefreshPendingEdits();
            editor.CopyPreviousEnd(row);
        }
    }

    private void FocusTimeField(CueRow row, string field)
    {
        CueList.ScrollIntoView(row);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (CueList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
                FindVisual<TimecodeInput>(item, input => input.Name == field)?.FocusEditor();
        }));
    }

    private void ScrollToSelected()
    {
        if (editor.Selected is not null)
            CueList.ScrollIntoView(editor.Selected);
    }

    private void Field_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TimecodeInput input && e.NewFocus is Visual next && input.IsAncestorOf(next))
            return;

        editor.EndEdit();
    }

    private void Cue_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: CueRow row })
            editor.Selected = row;
    }

    private void Grip_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var grip = (FrameworkElement)sender;
        if (grip.DataContext is CueRow row)
            editor.Selected = row;

        dragOrigin = e.GetPosition(CueList);
        grip.CaptureMouse();
        e.Handled = true;
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        var grip = (FrameworkElement)sender;
        if (!grip.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
            grip.DataContext is not CueRow row)
            return;

        Vector distance = e.GetPosition(CueList) - dragOrigin;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        grip.ReleaseMouseCapture();
        draggedCue = row;
        try
        {
            DragDrop.DoDragDrop(grip, new DataObject(typeof(CueRow), row), DragDropEffects.Move);
        }
        finally
        {
            draggedCue = null;
            SetDropMarker(null);
        }
    }

    private void Grip_MouseUp(object sender, MouseButtonEventArgs e) =>
        ((FrameworkElement)sender).ReleaseMouseCapture();

    private void CueList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (draggedCue is null)
            return;

        if (FindVisual<ScrollViewer>(CueList) is { } scroll)
        {
            double y = e.GetPosition(scroll).Y;
            if (y < 24)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 12);
            else if (y > scroll.ActualHeight - 24)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 12);
        }

        var (target, before) = DropTarget(e);
        SetDropMarker(target, before);
        e.Effects = DragDropEffects.Move;
    }

    private void CueList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (draggedCue is null)
            return;

        var (target, before) = DropTarget(e);
        if (target?.DataContext is CueRow row)
        {
            int index = editor.Rows.IndexOf(row);
            if (index >= 0)
                editor.Move(draggedCue, before ? index : index + 1);
        }

        SetDropMarker(null);
        e.Effects = DragDropEffects.Move;
    }

    private void CueList_DragLeave(object sender, DragEventArgs e) => SetDropMarker(null);

    private (ListBoxItem? Item, bool Before) DropTarget(DragEventArgs e)
    {
        ListBoxItem? last = null;
        if (FindVisual<VirtualizingStackPanel>(CueList) is { } panel)
        {
            foreach (var item in panel.Children.OfType<ListBoxItem>())
            {
                if (e.GetPosition(item).Y < item.ActualHeight / 2)
                    return (item, true);

                last = item;
            }
        }

        return (last, false);
    }

    private void SetDropMarker(ListBoxItem? item, bool before = false)
    {
        if (dropMarker != item)
            dropMarker?.ClearValue(TagProperty);

        dropMarker = item;
        if (item is not null)
            item.Tag = before ? "Before" : "After";
    }

    private static T? FindVisual<T>(DependencyObject root, Predicate<T>? matches = null)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found && (matches is null || matches(found)))
                return found;

            if (FindVisual(child, matches) is { } descendant)
                return descendant;
        }

        return null;
    }
}
