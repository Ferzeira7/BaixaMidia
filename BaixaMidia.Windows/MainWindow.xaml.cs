using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using BaixaMidia.Windows.Services;
using Microsoft.Win32;

namespace BaixaMidia.Windows;

public partial class MainWindow : Window
{
    private const string BestQuality = "Melhor disponível";
    private static readonly string[] DefaultQualities = [BestQuality, "2160p (4K)", "1440p", "1080p", "720p", "480p", "360p"];
    private static readonly string[] MediaExtensions =
        [".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".ts", ".mp3", ".m4a", ".wav", ".aac", ".flac", ".ogg", ".opus", ".wma"];
    private static readonly HttpClient ThumbnailClient = new() { Timeout = TimeSpan.FromSeconds(12) };

    private enum StatusKind { Idle, Busy, Success, Error, Warning }

    private readonly AppSettings _settings;
    private readonly YtDlpService _ytDlp;
    private readonly DispatcherTimer _playbackTimer;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _probeCts;
    private bool _busy;
    private string? _lastOutputFile;
    private string? _previewLoadedFor;

    // Estado do recorte
    private string? _selectedMediaPath;
    private MediaInfo? _mediaInfo;
    private bool _mediaReady;        // duração conhecida via FFprobe: o corte funciona
    private bool _previewReady;      // o player do Windows conseguiu abrir: a prévia funciona
    private bool _isPlaying;
    private double _mediaDurationSeconds;
    private double _playbackPositionSeconds;
    private double _trimStartSeconds;
    private double _trimEndSeconds;
    private bool _draggingStartHandle;
    private bool _draggingEndHandle;
    private bool _draggingPlayhead;

    // Progresso do download
    private int _downloadPart;
    private double _lastDownloadedBytes;
    private string? _downloadedFilePath;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        _ytDlp = new YtDlpService(_settings);

        QualityCombo.ItemsSource = DefaultQualities;
        QualityCombo.SelectedIndex = 0;
        CompatibleToggle.IsChecked = _settings.PreferCompatibleVideo;
        OpenWhenDoneToggle.IsChecked = _settings.OpenFolderWhenDone;
        OutputBox.Text = !string.IsNullOrWhiteSpace(_settings.OutputFolder)
            ? _settings.OutputFolder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "BaixaMidia");

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        AppVersionText.Text = $"BaixaMidia {version?.Major}.{version?.Minor}.{version?.Build}";
        EngineVersionText.Text = $"yt-dlp {ToolManager.EmbeddedYtDlpVersion} · FFmpeg";
        StatusIcon.RenderTransformOrigin = new Point(0.5, 0.5);

        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _playbackTimer.Tick += PlaybackTimer_Tick;

        UpdateCookieStatus();
        RefreshHistory();
        ResetCutState();
        UpdateNavigation();
        _ytDlp.EngineUpdated += () => _ = RefreshEngineVersionAsync();
        Loaded += async (_, _) =>
        {
            HandleStartupArgument();
            await RefreshEngineVersionAsync();
            // Mantém o yt-dlp em dia sem incomodar: os sites mudam com frequência.
            try
            {
                if (await _ytDlp.DailyUpdateCheckAsync(CancellationToken.None))
                    await RefreshEngineVersionAsync();
            }
            catch { /* sem internet: tenta de novo na próxima abertura */ }
        };
    }

    /// <summary>Permite abrir o app com um arquivo (vai para Cortar) ou um link (vai para Baixar).</summary>
    private void HandleStartupArgument()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length < 2) return;
        var argument = args[1].Trim();
        if (File.Exists(argument) && MediaExtensions.Contains(Path.GetExtension(argument).ToLowerInvariant()))
        {
            NavCut.IsChecked = true;
            OpenMediaFile(argument);
        }
        else if (YtDlpService.IsHttpUrl(argument))
        {
            UrlBox.Text = argument;
        }
    }

    // =====================================================================
    // Navegação e janela
    // =====================================================================

    private void Nav_Checked(object sender, RoutedEventArgs e) => UpdateNavigation();

    private void UpdateNavigation()
    {
        if (DownloadPage is null || StartButton is null) return;
        DownloadPage.Visibility = NavDownload.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CutPage.Visibility = NavCut.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = NavHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var hasAction = NavDownload.IsChecked == true || NavCut.IsChecked == true;
        StartButton.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        if (NavCut.IsChecked == true)
        {
            StartGlyph.Text = "";
            StartLabel.Text = "Cortar e salvar";
        }
        else
        {
            StartGlyph.Text = "";
            StartLabel.Text = "Baixar agora";
        }
        if (NavHistory.IsChecked == true) RefreshHistory();
        if (NavCut.IsChecked != true && _isPlaying) PausePlayback();
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (NavCut.IsChecked == true) CutLocalMedia();
        else Download();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        // Com WindowChrome, a janela maximizada ultrapassa a tela pela borda de redimensionamento.
        var maximized = WindowState == WindowState.Maximized;
        RootBorder.Margin = maximized ? new Thickness(7) : new Thickness(0);
        RootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Restaurar" : "Maximizar";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            var answer = MessageBox.Show(this, "Uma operação ainda está em andamento. Deseja cancelar e sair?",
                "Sair do BaixaMidia", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        _operationCts?.Cancel();
        _previewCts?.Cancel();
        _probeCts?.Cancel();
        ProcessRunner.KillAll();
        _settings.OutputFolder = OutputBox.Text.Trim();
        _settings.Save();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var typing = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.Escape && _busy)
        {
            Cancel_Click(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement == UrlBox)
        {
            Inspect_Click(this, e);
            e.Handled = true;
        }
        else if (NavCut.IsChecked == true && !typing && _mediaReady && !_busy)
        {
            switch (e.Key)
            {
                case Key.Space: CutPlayPause_Click(this, e); e.Handled = true; break;
                case Key.I: MarkStart_Click(this, e); e.Handled = true; break;
                case Key.O: MarkEnd_Click(this, e); e.Handled = true; break;
            }
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText))
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_busy) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            var file = files[0];
            if (!MediaExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            {
                ShowStatus(StatusKind.Warning, "Formato não reconhecido", "Arraste um arquivo de vídeo ou áudio para cortar.");
                return;
            }
            NavCut.IsChecked = true;
            OpenMediaFile(file);
        }
        else if (e.Data.GetData(DataFormats.UnicodeText) is string text && YtDlpService.IsHttpUrl(text.Trim()))
        {
            NavDownload.IsChecked = true;
            UrlBox.Text = text.Trim();
        }
    }

    // =====================================================================
    // Status, progresso e estado ocupado
    // =====================================================================

    private void ShowStatus(StatusKind kind, string title, string detail = "")
    {
        StatusText.Text = title;
        StatusDetail.Text = detail;
        StatusDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        var (glyph, color, background) = kind switch
        {
            StatusKind.Busy => ("", "AccentHoverBrush", "AccentSoftBrush"),
            StatusKind.Success => ("", "SuccessBrush", "TealSoftBrush"),
            StatusKind.Error => ("", "DangerBrush", "DangerSoftBrush"),
            StatusKind.Warning => ("", "DangerBrush", "DangerSoftBrush"),
            _ => ("", "MutedBrush", "PanelRaisedBrush")
        };
        StatusIcon.Text = glyph;
        StatusIcon.Foreground = (Brush)FindResource(color);
        StatusIconBox.Background = (Brush)FindResource(background);

        if (kind == StatusKind.Busy)
            StatusIconRotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        else
            StatusIconRotation.BeginAnimation(RotateTransform.AngleProperty, null);

        TaskbarInfo.ProgressState = kind switch
        {
            StatusKind.Busy => DownloadProgress.Value > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate,
            StatusKind.Error => TaskbarItemProgressState.Error,
            _ => TaskbarItemProgressState.None
        };
    }

    private void SetProgress(double percent)
    {
        DownloadProgress.Value = Math.Clamp(percent, 0, 100);
        if (_busy)
        {
            TaskbarInfo.ProgressState = TaskbarItemProgressState.Normal;
            TaskbarInfo.ProgressValue = DownloadProgress.Value / 100;
        }
    }

    private CancellationToken BeginOperation(string title, string detail = "")
    {
        _previewCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        SetBusy(true);
        SetProgress(0);
        _lastOutputFile = null;
        ShowFileButton.Visibility = Visibility.Collapsed;
        ShowStatus(StatusKind.Busy, title, detail);
        return _operationCts.Token;
    }

    private void EndOperation()
    {
        SetBusy(false);
        // Se a prévia foi interrompida pela operação, carrega-a agora.
        var url = UrlBox.Text.Trim();
        if (YtDlpService.IsHttpUrl(url) && _previewLoadedFor != url && _previewCts is null) StartPreview(url);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !busy;
        InspectButton.IsEnabled = !busy;
        PasteButton.IsEnabled = !busy;
        UrlBox.IsEnabled = !busy;
        BrowseFolderButton.IsEnabled = !busy;
        OutputBox.IsEnabled = !busy;
        VideoModeRadio.IsEnabled = !busy;
        AudioModeRadio.IsEnabled = !busy;
        QualityCombo.IsEnabled = !busy;
        CompatibleToggle.IsEnabled = !busy;
        foreach (var chip in new[] { AudioMp3, AudioM4a, AudioWav, AudioOpus }) chip.IsEnabled = !busy;
        OpenMediaButton.IsEnabled = !busy;
        UpdateEngineButton.IsEnabled = !busy;
        CookieFileButton.IsEnabled = !busy;
        RemoveCookieButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(_settings.CookiesFile);
        UpdateCutControls();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_operationCts is null || _operationCts.IsCancellationRequested) return;
        _operationCts.Cancel();
        ShowStatus(StatusKind.Busy, "Cancelando…", "Encerrando o processo em andamento.");
    }

    private void OnOperationSucceeded(string title, string? filePath, string kind)
    {
        SetProgress(100);
        _lastOutputFile = filePath is not null && File.Exists(filePath) ? filePath : null;
        ShowStatus(StatusKind.Success, title, _lastOutputFile ?? "");
        ShowFileButton.Visibility = _lastOutputFile is null ? Visibility.Collapsed : Visibility.Visible;
        if (_lastOutputFile is not null)
        {
            _settings.AddHistory(new HistoryEntry
            {
                FilePath = _lastOutputFile,
                Title = Path.GetFileNameWithoutExtension(_lastOutputFile),
                Kind = kind,
                Date = DateTime.Now
            });
            if (_settings.OpenFolderWhenDone) RevealInExplorer(_lastOutputFile);
        }
    }

    private void OnOperationFailed(Exception ex, string title, string? url = null)
    {
        SetProgress(0);
        if (ex is OperationCanceledException)
        {
            ShowStatus(StatusKind.Idle, "Operação cancelada", "Nada foi salvo. Você pode tentar novamente quando quiser.");
            return;
        }
        var message = url is null ? ex.Message : YtDlpService.GetFriendlyError(url, ex.Message);
        ShowStatus(StatusKind.Error, title, message.Split('\n')[0]);
        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOutputFile is not null) RevealInExplorer(_lastOutputFile);
    }

    // =====================================================================
    // Baixar
    // =====================================================================

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                UrlBox.Text = Clipboard.GetText().Trim();
                UrlBox.CaretIndex = UrlBox.Text.Length;
            }
        }
        catch { /* área de transferência ocupada por outro app */ }
        UrlBox.Focus();
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (VideoOptionsPanel is null || AudioOptionsPanel is null) return;
        var audio = AudioModeRadio.IsChecked == true;
        VideoOptionsPanel.Visibility = audio ? Visibility.Collapsed : Visibility.Visible;
        AudioOptionsPanel.Visibility = audio ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CompatibleToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.PreferCompatibleVideo = CompatibleToggle.IsChecked == true;
        _settings.Save();
    }

    private string SelectedAudioFormat =>
        new[] { AudioMp3, AudioM4a, AudioWav, AudioOpus }.FirstOrDefault(c => c.IsChecked == true)?.Tag?.ToString() ?? "mp3";

    private bool TryGetUrl(out string url)
    {
        url = UrlBox.Text.Trim();
        if (YtDlpService.IsHttpUrl(url)) return true;
        ShowStatus(StatusKind.Warning, "Cole um link válido", "O endereço precisa começar com http:// ou https://");
        UrlBox.Focus();
        return false;
    }

    private bool TryPrepareOutputFolder(out string folder)
    {
        folder = OutputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            ShowStatus(StatusKind.Warning, "Escolha onde salvar", "Defina a pasta de destino.");
            return false;
        }
        try
        {
            folder = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
            Directory.CreateDirectory(folder);
            _settings.OutputFolder = folder;
            _settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Não foi possível usar a pasta de destino.\n\n{ex.Message}", "Pasta inválida", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !TryGetUrl(out var url)) return;
        var token = BeginOperation("Analisando o link…", "Consultando título e qualidades disponíveis.");
        try
        {
            var result = await _ytDlp.RunAsync(
                ["--dump-single-json", "--skip-download", "--no-warnings", "--no-playlist", url],
                ToolManager.ToolDirectory, null, s => StatusDetail.Text = s, true, token);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
                throw new InvalidOperationException(YtDlpService.FormatProcessError(result));

            using var document = JsonDocument.Parse(result.StandardOutput.Trim());
            var root = document.RootElement;
            await ApplyMediaPreviewAsync(root, url, token);

            var heights = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
            if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
                foreach (var format in formats.EnumerateArray())
                    if (format.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out var value) && value > 0)
                        heights.Add(value);

            if (heights.Count > 0)
            {
                QualityCombo.ItemsSource = new[] { BestQuality }.Concat(heights.Select(h => $"{h}p")).ToArray();
                QualityCombo.SelectedIndex = 0;
            }
            SetProgress(0);
            var available = heights.Count > 0 ? string.Join(", ", heights.Take(6).Select(h => $"{h}p")) : "não informadas pelo site";
            ShowStatus(StatusKind.Success, "Link pronto para baixar", $"Qualidades: {available}");
        }
        catch (Exception ex)
        {
            OnOperationFailed(ex, "Não foi possível analisar o link", url);
        }
        finally
        {
            EndOperation();
        }
    }

    private async void Download()
    {
        if (_busy || !TryGetUrl(out var url) || !TryPrepareOutputFolder(out var destination)) return;
        var isAudio = AudioModeRadio.IsChecked == true;
        var token = BeginOperation("Preparando o download…", "Verificando as ferramentas.");
        _downloadPart = 0;
        _lastDownloadedBytes = 0;
        _downloadedFilePath = null;
        // Partes temporárias (.part, faixas antes da junção) ficam fora da pasta do usuário.
        var tempFolder = Path.Combine(ToolManager.AppDataDirectory, "temp", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempFolder);
            var ffmpeg = await ToolManager.EnsureFfmpegAsync(token);
            var arguments = new List<string>
            {
                "--newline", "--no-colors", "--no-playlist", "--no-mtime", "--progress",
                "--progress-template",
                "download:BMPROG|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
                "--print", "after_move:BMFILE|%(filepath)s",
                "--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!,
                "-P", destination,
                "-P", $"temp:{tempFolder}",
                "-o", "%(title).150B [%(id)s].%(ext)s"
            };
            if (isAudio)
            {
                arguments.AddRange(["-f", "bestaudio/best", "-x", "--audio-format", SelectedAudioFormat, "--audio-quality", "0"]);
            }
            else
            {
                var height = GetHeightLimit(QualityCombo.SelectedItem?.ToString() ?? BestQuality);
                var resolution = height is null ? "res" : $"res:{height}";
                // Compatível: H.264 + AAC (abre em qualquer player). Caso contrário: maior qualidade (VP9/AV1).
                var sort = CompatibleToggle.IsChecked == true ? $"vcodec:h264,{resolution},acodec:aac" : $"{resolution},acodec:aac";
                arguments.AddRange(["-f", "bv*+ba/b", "-S", sort, "--merge-output-format", "mp4"]);
            }
            arguments.Add(url);

            ShowStatus(StatusKind.Busy, "Conectando…", "Obtendo as informações da mídia.");
            var result = await _ytDlp.RunAsync(arguments, destination, OnDownloadLine, s => StatusDetail.Text = s, true, token);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(YtDlpService.FormatProcessError(result));

            var file = _downloadedFilePath;
            OnOperationSucceeded("Download concluído!", file, isAudio ? "audio" : "video");
            if (file is null) StatusDetail.Text = $"Arquivo salvo em {destination}";
            StatusDetail.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            OnOperationFailed(ex, "O download não foi concluído", url);
        }
        finally
        {
            try { if (Directory.Exists(tempFolder)) Directory.Delete(tempFolder, true); } catch { }
            EndOperation();
        }
    }

    /// <summary>Chamado nas threads de leitura do processo; atualiza a interface via Dispatcher.</summary>
    private void OnDownloadLine(string line)
    {
        if (line.StartsWith("BMFILE|", StringComparison.Ordinal))
        {
            var path = line["BMFILE|".Length..].Trim();
            Dispatcher.InvokeAsync(() => _downloadedFilePath = path);
            return;
        }
        if (!line.StartsWith("BMPROG|", StringComparison.Ordinal)) return;

        var parts = line.Split('|');
        if (parts.Length < 6) return;
        var downloaded = ParseNumber(parts[1]);
        var total = ParseNumber(parts[2]) ?? ParseNumber(parts[3]);
        var speed = ParseNumber(parts[4]);
        var eta = ParseNumber(parts[5]);
        Dispatcher.InvokeAsync(() =>
        {
            if (downloaded is null) return;
            // Vídeo e áudio são baixados em sequência: o contador recomeça a cada parte.
            if (_downloadPart == 0 || downloaded < _lastDownloadedBytes * 0.5) _downloadPart++;
            _lastDownloadedBytes = downloaded.Value;
            var percent = total is > 0 ? downloaded.Value / total.Value * 100 : 0;
            SetProgress(percent);
            var title = _downloadPart > 1 ? $"Baixando (parte {_downloadPart})… {percent:0}%" : $"Baixando… {percent:0}%";
            if (percent >= 99.9) title = "Finalizando o arquivo…";
            var details = new List<string> { $"{FormatBytes(downloaded.Value)}{(total is > 0 ? " de " + FormatBytes(total.Value) : "")}" };
            if (speed is > 0) details.Add($"{FormatBytes(speed.Value)}/s");
            if (eta is > 0) details.Add($"{FormatEta(eta.Value)} restantes");
            StatusText.Text = title;
            StatusDetail.Text = string.Join("  ·  ", details);
            StatusDetail.Visibility = Visibility.Visible;
        });
    }

    private static double? ParseNumber(string value) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string FormatBytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var index = 0;
        while (bytes >= 1024 && index < units.Length - 1) { bytes /= 1024; index++; }
        return $"{bytes.ToString(index == 0 ? "0" : "0.0", CultureInfo.CurrentCulture)} {units[index]}";
    }

    private static string FormatEta(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h{t.Minutes:00}min" : t.TotalMinutes >= 1 ? $"{t.Minutes}min{t.Seconds:00}s" : $"{t.Seconds}s";
    }

    private static int? GetHeightLimit(string quality)
    {
        var digits = new string(quality.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var height) ? height : null;
    }

    // ---------- Prévia automática do link ----------

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _previewCts?.Cancel();
        if (ThumbnailBorder is null) return;
        var url = UrlBox.Text.Trim();
        if (!YtDlpService.IsHttpUrl(url))
        {
            ResetPreview(string.IsNullOrEmpty(url) ? "Aguardando um link" : "Link incompleto",
                "A prévia aparece aqui assim que você colar um link",
                "Dica: você também pode arrastar um link para esta janela.", false);
            QualityCombo.ItemsSource = DefaultQualities;
            QualityCombo.SelectedIndex = 0;
            return;
        }

        StartPreview(url);
    }

    private void StartPreview(string url)
    {
        _previewLoadedFor = null;
        ResetPreview("Carregando prévia…", "Buscando informações do link", "", true);
        var cancellation = new CancellationTokenSource();
        _previewCts = cancellation;
        _ = LoadPreviewAsync(url, cancellation);
    }

    private async Task LoadPreviewAsync(string url, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(600, cancellation.Token);
            if (_busy) return;
            // A prévia não tenta todos os navegadores (isso fica para o download) e é encerrada se o link mudar.
            var result = await _ytDlp.RunAsync(
                ["--dump-single-json", "--skip-download", "--no-warnings", "--no-playlist", url],
                ToolManager.ToolDirectory, null, null, false, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
                throw new InvalidOperationException(YtDlpService.FormatProcessError(result));
            using var document = JsonDocument.Parse(result.StandardOutput.Trim());
            await ApplyMediaPreviewAsync(document.RootElement, url, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested && url == UrlBox.Text.Trim())
            {
                var friendly = YtDlpService.GetFriendlyError(url, ex.Message, triedSessions: false);
                ResetPreview("Prévia indisponível", "Não foi possível carregar a prévia",
                    friendly.Split('\n')[0] + " Você ainda pode tentar baixar.", false);
                PreviewDot.Fill = (Brush)FindResource("DangerBrush");
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cancellation)) _previewCts = null;
            cancellation.Dispose();
        }
    }

    private async Task ApplyMediaPreviewAsync(JsonElement media, string url, CancellationToken token)
    {
        string? Text(string name) => media.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var title = Text("title");
        var thumbnail = Text("thumbnail");
        var site = Text("extractor_key") ?? Text("extractor") ?? new Uri(url).Host;
        var author = Text("uploader") ?? Text("channel") ?? Text("creator");
        string? duration = null;
        if (media.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var seconds) && seconds > 0)
            duration = TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

        var image = await LoadThumbnailAsync(thumbnail, token);
        if (url != UrlBox.Text.Trim()) return;

        PreviewTitle.Text = string.IsNullOrWhiteSpace(title) ? "Mídia encontrada" : title;
        PreviewMeta.Text = string.Join("  ·  ", new[] { site, author }.Where(p => !string.IsNullOrWhiteSpace(p)));
        _previewLoadedFor = url;
        PreviewState.Text = "Pronto para baixar";
        PreviewDot.Fill = (Brush)FindResource("SuccessBrush");
        DurationText.Text = duration ?? "";
        DurationBadge.Visibility = duration is null ? Visibility.Collapsed : Visibility.Visible;
        if (image is not null)
        {
            ThumbnailBorder.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            ThumbnailPlaceholder.Visibility = Visibility.Collapsed;
        }
    }

    private static async Task<ImageSource?> LoadThumbnailAsync(string? thumbnailUrl, CancellationToken token)
    {
        if (!YtDlpService.IsHttpUrl(thumbnailUrl)) return null;
        try
        {
            using var response = await ThumbnailClient.GetAsync(thumbnailUrl, token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > 12_000_000) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            if (bytes.Length > 12_000_000) return null;
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 480;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private void ResetPreview(string state, string title, string meta, bool loading)
    {
        ThumbnailBorder.Background = (Brush)FindResource("PanelRaisedBrush");
        ThumbnailPlaceholder.Visibility = Visibility.Visible;
        DurationBadge.Visibility = Visibility.Collapsed;
        PreviewState.Text = state;
        PreviewTitle.Text = title;
        PreviewMeta.Text = meta;
        PreviewDot.Fill = (Brush)FindResource(loading ? "AccentBrush" : "SubtleBrush");
    }

    // ---------- Pasta de destino ----------

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Escolha a pasta para salvar os arquivos",
            InitialDirectory = Directory.Exists(OutputBox.Text) ? OutputBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;
        OutputBox.Text = dialog.FolderName;
        _settings.OutputFolder = dialog.FolderName;
        _settings.Save();
    }

    private void OutputBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _settings.OutputFolder = OutputBox.Text.Trim();
        _settings.Save();
    }

    private void OpenOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = OutputBox.Text.Trim();
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowStatus(StatusKind.Warning, "Não foi possível abrir a pasta", ex.Message);
        }
    }

    // =====================================================================
    // Cortar
    // =====================================================================

    private void OpenMedia_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Escolha o arquivo de vídeo ou áudio",
            Filter = "Arquivos de mídia|" + string.Join(";", MediaExtensions.Select(x => "*" + x)) + "|Todos os arquivos|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true) OpenMediaFile(dialog.FileName);
    }

    private void ResetCutState()
    {
        _probeCts?.Cancel();
        _mediaReady = false;
        _previewReady = false;
        _mediaInfo = null;
        _isPlaying = false;
        _mediaDurationSeconds = 0;
        _playbackPositionSeconds = 0;
        _trimStartSeconds = 0;
        _trimEndSeconds = 0;
        _playbackTimer.Stop();
        CutMediaPlayer.Stop();
        CutMediaPlayer.Source = null;
        CutPlayGlyph.Text = "";
        UpdateTrimDisplay();
        UpdateCutControls();
    }

    private async void OpenMediaFile(string path)
    {
        ResetCutState();
        _selectedMediaPath = path;
        SelectedMediaText.Text = path;
        SetCutPlaceholder("", "Analisando o arquivo…", Path.GetFileName(path));
        CutMediaInfoText.Text = "Lendo duração e faixas com o FFprobe…";

        var cancellation = new CancellationTokenSource();
        _probeCts = cancellation;
        try
        {
            var info = await MediaProbe.ProbeAsync(path, cancellation.Token);
            if (!ReferenceEquals(_probeCts, cancellation)) return;
            _mediaInfo = info;
            _mediaReady = true;
            _mediaDurationSeconds = info.DurationSeconds;
            _trimStartSeconds = 0;
            _trimEndSeconds = info.DurationSeconds;
            CutVideoModeRadio.IsChecked = info.HasVideo;
            CutAudioModeRadio.IsChecked = !info.HasVideo;
            CutMediaInfoText.Text = info.HasVideo
                ? $"Vídeo {info.Width}×{info.Height}  ·  {info.VideoCodec?.ToUpperInvariant()}  ·  {FormatTime(info.DurationSeconds)}{(info.HasAudio ? "" : "  ·  sem áudio")}"
                : $"Áudio  ·  {FormatTime(info.DurationSeconds)}";
            SetCutPlaceholder(info.HasVideo ? "" : "", "Carregando prévia…", "");
            UpdateTrimDisplay();
            UpdateCutControls();
            ShowStatus(StatusKind.Idle, "Arquivo pronto para cortar", "Arraste os marcadores ou digite os tempos de início e fim.");
            CutMediaPlayer.Source = new Uri(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_probeCts, cancellation)) return;
            _selectedMediaPath = null;
            SelectedMediaText.Text = "";
            SetCutPlaceholder("", "Não foi possível abrir este arquivo", ex.Message.Split('\n')[0]);
            CutMediaInfoText.Text = "Escolha outro arquivo de vídeo ou áudio.";
            ShowStatus(StatusKind.Error, "Arquivo inválido", ex.Message.Split('\n')[0]);
        }
    }

    private void SetCutPlaceholder(string glyph, string title, string hint)
    {
        CutPlaceholderPanel.Visibility = Visibility.Visible;
        CutPlaceholderGlyph.Text = glyph;
        CutPreviewPlaceholder.Text = title;
        CutPreviewHint.Text = hint;
        CutPreviewHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CutMediaPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady) return;
        _previewReady = true;
        var hasVideo = CutMediaPlayer.NaturalVideoWidth > 0 && CutMediaPlayer.NaturalVideoHeight > 0;
        if (hasVideo)
        {
            CutPlaceholderPanel.Visibility = Visibility.Collapsed;
            // Exibe o primeiro quadro.
            CutMediaPlayer.Play();
            CutMediaPlayer.Pause();
            CutMediaPlayer.Position = TimeSpan.Zero;
        }
        else
        {
            SetCutPlaceholder("", "Arquivo de áudio", "Use Reproduzir para ouvir e marcar o trecho.");
        }
        UpdateCutControls();
    }

    private void CutMediaPlayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _previewReady = false;
        if (_mediaReady)
            SetCutPlaceholder("", "Prévia indisponível para este formato",
                "O player do Windows não abre este arquivo, mas o corte funciona normalmente. Defina os tempos e clique em Cortar e salvar.");
        UpdateCutControls();
    }

    private void UpdateCutControls()
    {
        if (CutRangeCanvas is null) return;
        var canEdit = _mediaReady && !_busy;
        CutRangeCanvas.IsEnabled = canEdit;
        CutStartBox.IsEnabled = canEdit;
        CutEndBox.IsEnabled = canEdit;
        MarkStartButton.IsEnabled = canEdit;
        MarkEndButton.IsEnabled = canEdit;
        CutPlayPauseButton.IsEnabled = canEdit && _previewReady;
        PreviewCutButton.IsEnabled = canEdit && _previewReady;
        CutVideoModeRadio.IsEnabled = !_busy && (_mediaInfo?.HasVideo ?? true);
        CutAudioModeRadio.IsEnabled = !_busy && (_mediaInfo?.HasAudio ?? true);
    }

    private void CutPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewReady) return;
        if (_isPlaying)
        {
            PausePlayback();
            return;
        }
        var position = CutMediaPlayer.Position.TotalSeconds;
        if (position < _trimStartSeconds || position >= _trimEndSeconds - 0.05) SetPlaybackPosition(_trimStartSeconds);
        StartPlayback();
    }

    private void PreviewCut_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewReady) return;
        SetPlaybackPosition(_trimStartSeconds);
        StartPlayback();
    }

    private void StartPlayback()
    {
        CutMediaPlayer.Play();
        _isPlaying = true;
        CutPlayGlyph.Text = "";
        _playbackTimer.Start();
    }

    private void PausePlayback()
    {
        CutMediaPlayer.Pause();
        _isPlaying = false;
        CutPlayGlyph.Text = "";
        _playbackTimer.Stop();
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (!_previewReady) return;
        var position = CutMediaPlayer.Position.TotalSeconds;
        _playbackPositionSeconds = position;
        UpdateRangeSelectorVisuals();
        CutCurrentTimeText.Text = FormatTime(position);
        if (position >= _trimEndSeconds)
        {
            PausePlayback();
            SetPlaybackPosition(_trimEndSeconds);
        }
    }

    private void MarkStart_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady) return;
        SetTrim(_playbackPositionSeconds, _trimEndSeconds);
    }

    private void MarkEnd_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady) return;
        SetTrim(_trimStartSeconds, _playbackPositionSeconds);
    }

    private void CutTimeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyTimeBox((TextBox)sender);
        e.Handled = true;
    }

    private void CutTimeBox_LostFocus(object sender, RoutedEventArgs e) => ApplyTimeBox((TextBox)sender);

    private void ApplyTimeBox(TextBox box)
    {
        if (!_mediaReady) return;
        if (!TryParseTime(box.Text, out var seconds))
        {
            UpdateTrimDisplay();
            ShowStatus(StatusKind.Warning, "Tempo inválido", "Use minutos e segundos, como 1:23.5, ou só segundos, como 83.5.");
            return;
        }
        if (box == CutStartBox) SetTrim(seconds, _trimEndSeconds);
        else SetTrim(_trimStartSeconds, seconds);
    }

    /// <summary>Aplica tempos digitados que ainda não foram confirmados com Enter ou saída do campo.</summary>
    private bool CommitTimeBoxes()
    {
        if (!TryParseTime(CutStartBox.Text, out var start) || !TryParseTime(CutEndBox.Text, out var end))
        {
            ShowStatus(StatusKind.Warning, "Tempo inválido", "Use minutos e segundos, como 1:23.5, ou só segundos, como 83.5.");
            return false;
        }
        // Os campos exibem décimos; só reaplica se o usuário de fato mudou o valor.
        if (CutStartBox.Text == FormatTime(_trimStartSeconds) && CutEndBox.Text == FormatTime(_trimEndSeconds)) return true;
        return SetTrim(start, end);
    }

    private bool SetTrim(double start, double end)
    {
        var minimumGap = Math.Min(0.1, _mediaDurationSeconds / 100);
        start = Math.Clamp(start, 0, Math.Max(0, _mediaDurationSeconds - minimumGap));
        end = Math.Clamp(end, 0, _mediaDurationSeconds);
        if (end - start < minimumGap)
        {
            ShowStatus(StatusKind.Warning, "Trecho inválido", "O fim precisa ficar depois do início.");
            UpdateTrimDisplay();
            return false;
        }
        _trimStartSeconds = start;
        _trimEndSeconds = end;
        UpdateTrimDisplay();
        SetPlaybackPosition(Math.Clamp(_playbackPositionSeconds, start, end));
        return true;
    }

    private void UpdateTrimDisplay()
    {
        if (CutStartBox is null) return;
        CutStartBox.Text = _mediaReady ? FormatTime(_trimStartSeconds) : "";
        CutEndBox.Text = _mediaReady ? FormatTime(_trimEndSeconds) : "";
        CutLengthText.Text = $"Duração {FormatTime(Math.Max(0, _trimEndSeconds - _trimStartSeconds))}";
        CutDurationText.Text = FormatTime(_mediaDurationSeconds);
        CutCurrentTimeText.Text = FormatTime(_playbackPositionSeconds);
        UpdateRangeSelectorVisuals();
    }

    private void CutRangeCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_mediaReady) return;
        var x = e.GetPosition(CutRangeCanvas).X;
        var startDistance = Math.Abs(x - GetRangeX(_trimStartSeconds));
        var endDistance = Math.Abs(x - GetRangeX(_trimEndSeconds));
        _draggingStartHandle = startDistance <= 12 && startDistance <= endDistance;
        _draggingEndHandle = endDistance <= 12 && !_draggingStartHandle;
        _draggingPlayhead = !_draggingStartHandle && !_draggingEndHandle;
        if (_isPlaying) PausePlayback();
        HandlePointer(x);
        CutRangeCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void CutRangeCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (CutRangeCanvas.IsMouseCaptured) HandlePointer(e.GetPosition(CutRangeCanvas).X);
    }

    private void CutRangeCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggingStartHandle = _draggingEndHandle = _draggingPlayhead = false;
        if (CutRangeCanvas.IsMouseCaptured) CutRangeCanvas.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void CutRangeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRangeSelectorVisuals();

    private void HandlePointer(double pointerX)
    {
        var trackWidth = Math.Max(1, CutRangeCanvas.ActualWidth - 14);
        var seconds = Math.Clamp((pointerX - 7) / trackWidth, 0, 1) * _mediaDurationSeconds;
        var minimumGap = Math.Min(0.1, _mediaDurationSeconds / 100);
        if (_draggingStartHandle)
        {
            _trimStartSeconds = Math.Clamp(seconds, 0, Math.Max(0, _trimEndSeconds - minimumGap));
            UpdateTrimDisplay();
            SetPlaybackPosition(_trimStartSeconds);
        }
        else if (_draggingEndHandle)
        {
            _trimEndSeconds = Math.Clamp(seconds, Math.Min(_mediaDurationSeconds, _trimStartSeconds + minimumGap), _mediaDurationSeconds);
            UpdateTrimDisplay();
            SetPlaybackPosition(_trimEndSeconds);
        }
        else if (_draggingPlayhead)
        {
            SetPlaybackPosition(Math.Clamp(seconds, _trimStartSeconds, _trimEndSeconds));
        }
    }

    private void SetPlaybackPosition(double seconds)
    {
        if (!_mediaReady) return;
        _playbackPositionSeconds = Math.Clamp(seconds, 0, _mediaDurationSeconds);
        if (_previewReady) CutMediaPlayer.Position = TimeSpan.FromSeconds(_playbackPositionSeconds);
        CutCurrentTimeText.Text = FormatTime(_playbackPositionSeconds);
        UpdateRangeSelectorVisuals();
    }

    private double GetRangeX(double seconds)
    {
        var trackWidth = Math.Max(0, CutRangeCanvas.ActualWidth - 14);
        var duration = Math.Max(0.001, _mediaDurationSeconds);
        return 7 + Math.Clamp(seconds / duration, 0, 1) * trackWidth;
    }

    private void UpdateRangeSelectorVisuals()
    {
        if (CutRangeCanvas is null || CutRangeCanvas.ActualWidth <= 0) return;
        var width = Math.Max(1, CutRangeCanvas.ActualWidth - 14);
        var visible = _mediaReady ? Visibility.Visible : Visibility.Hidden;
        CutRangeSelection.Visibility = CutRangeStartHandle.Visibility = CutRangeEndHandle.Visibility = CutPlaybackMarker.Visibility = visible;
        var startX = GetRangeX(_trimStartSeconds);
        var endX = GetRangeX(_trimEndSeconds);
        CutRangeTrack.Width = width;
        Canvas.SetLeft(CutRangeTrack, 7);
        Canvas.SetTop(CutRangeTrack, 14);
        CutRangeSelection.Width = Math.Max(0, endX - startX);
        Canvas.SetLeft(CutRangeSelection, startX);
        Canvas.SetTop(CutRangeSelection, 14);
        Canvas.SetLeft(CutRangeStartHandle, startX - 7);
        Canvas.SetTop(CutRangeStartHandle, 4);
        Canvas.SetLeft(CutRangeEndHandle, endX - 7);
        Canvas.SetTop(CutRangeEndHandle, 4);
        Canvas.SetLeft(CutPlaybackMarker, Math.Clamp(GetRangeX(_playbackPositionSeconds) - 1.5, 7, 7 + width - 3));
        Canvas.SetTop(CutPlaybackMarker, 5);
    }

    private void CutMode_Checked(object sender, RoutedEventArgs e) { }

    private async void CutLocalMedia()
    {
        if (_busy) return;
        if (!_mediaReady || _selectedMediaPath is null)
        {
            ShowStatus(StatusKind.Warning, "Abra um arquivo primeiro", "Escolha ou arraste um vídeo ou áudio do computador.");
            return;
        }
        if (!CommitTimeBoxes()) return;
        var start = _trimStartSeconds;
        var end = _trimEndSeconds;
        if (end - start <= 0.05)
        {
            ShowStatus(StatusKind.Warning, "Trecho inválido", "O fim precisa ficar depois do início.");
            return;
        }

        var audioOnly = CutAudioModeRadio.IsChecked == true;
        var extension = audioOnly ? ".mp3" : ".mp4";
        var outputFolder = OutputBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Title = "Salvar recorte",
            InitialDirectory = Directory.Exists(outputFolder) ? outputFolder : Path.GetDirectoryName(_selectedMediaPath),
            FileName = $"{Path.GetFileNameWithoutExtension(_selectedMediaPath)}_corte_{FormatTime(start).Replace(':', '-')}{extension}",
            DefaultExt = extension,
            Filter = audioOnly ? "Áudio MP3|*.mp3" : "Vídeo MP4|*.mp4",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(_selectedMediaPath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Escolha um nome diferente do arquivo original.", "Destino inválido", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_isPlaying) PausePlayback();
        var output = dialog.FileName;
        var token = BeginOperation("Cortando…", Path.GetFileName(output));
        var tempOutput = Path.Combine(Path.GetDirectoryName(output)!, $".{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.partial{extension}");
        try
        {
            var ffmpeg = await ToolManager.EnsureFfmpegAsync(token);
            var duration = end - start;
            var arguments = new List<string>
            {
                "-hide_banner", "-y",
                "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", _selectedMediaPath,
                "-t", duration.ToString("0.###", CultureInfo.InvariantCulture)
            };
            arguments.AddRange(audioOnly ? ["-map", "0:a:0"] : ["-map", "0:v:0", "-map", "0:a:0?"]);
            if (audioOnly)
                arguments.AddRange(["-vn", "-c:a", "libmp3lame", "-q:a", "2"]);
            else
                arguments.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
            arguments.AddRange(["-progress", "pipe:1", "-nostats", tempOutput]);

            var result = await ProcessRunner.RunAsync(ffmpeg, arguments, ToolManager.ToolDirectory, line =>
            {
                if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) ||
                    !long.TryParse(line.AsSpan("out_time_us=".Length), out var timeUs)) return;
                var percent = Math.Clamp(timeUs / 1_000_000d / duration * 100, 0, 99);
                Dispatcher.InvokeAsync(() =>
                {
                    SetProgress(percent);
                    StatusText.Text = $"Cortando… {percent:0}%";
                });
            }, token);
            if (result.ExitCode != 0)
                throw new InvalidOperationException("O FFmpeg não conseguiu cortar o arquivo.\n\n" + YtDlpService.FormatProcessError(result));

            File.Move(tempOutput, output, true);
            OnOperationSucceeded("Recorte salvo!", output, audioOnly ? "audio" : "cut");
        }
        catch (Exception ex)
        {
            OnOperationFailed(ex, "Não foi possível cortar");
        }
        finally
        {
            try { if (File.Exists(tempOutput)) File.Delete(tempOutput); } catch { }
            EndOperation();
        }
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var tenths = time.Milliseconds / 100;
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{tenths}"
            : $"{time.Minutes:00}:{time.Seconds:00}.{tenths}";
    }

    private static bool TryParseTime(string text, out double seconds)
    {
        seconds = 0;
        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is 0 or > 3) return false;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0) return false;
            seconds = seconds * 60 + value;
        }
        return true;
    }

    // =====================================================================
    // Histórico
    // =====================================================================

    private sealed record HistoryItemView(string Title, string Subtitle, string Glyph, string FilePath, bool Exists)
    {
        public double Opacity => Exists ? 1 : 0.55;
    }

    private void RefreshHistory()
    {
        var items = _settings.History.Select(h =>
        {
            var exists = File.Exists(h.FilePath);
            var glyph = h.Kind switch { "audio" => "", "cut" => "", _ => "" };
            var size = exists ? "  ·  " + FormatBytes(new FileInfo(h.FilePath).Length) : "  ·  arquivo não encontrado";
            var subtitle = $"{h.Date:dd/MM/yyyy HH:mm}{size}  ·  {Path.GetDirectoryName(h.FilePath)}";
            return new HistoryItemView(h.Title, subtitle, glyph, h.FilePath, exists);
        }).ToList();
        HistoryList.ItemsSource = items;
        HistoryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearHistoryButton.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void HistoryOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception ex) { ShowStatus(StatusKind.Warning, "Não foi possível abrir o arquivo", ex.Message); }
    }

    private void HistoryReveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path) RevealInExplorer(path);
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Limpar a lista do histórico? Os arquivos baixados não serão apagados.",
            "Limpar histórico", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _settings.History.Clear();
        _settings.Save();
        RefreshHistory();
    }

    private void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(Path.GetDirectoryName(path)))
                Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(path)!, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowStatus(StatusKind.Warning, "Não foi possível abrir a pasta", ex.Message);
        }
    }

    // =====================================================================
    // Ajustes
    // =====================================================================

    private async Task RefreshEngineVersionAsync()
    {
        try
        {
            var version = await _ytDlp.GetVersionAsync(CancellationToken.None);
            EngineVersionDetail.Text = $"Versão instalada: {version}";
            EngineVersionText.Text = $"yt-dlp {version} · FFmpeg";
        }
        catch (Exception ex)
        {
            EngineVersionDetail.Text = $"Não foi possível verificar a versão: {ex.Message}";
        }
    }

    private async void UpdateEngine_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var token = BeginOperation("Atualizando o yt-dlp…", "Procurando a versão mais recente no GitHub oficial.");
        EngineStatusText.Visibility = Visibility.Collapsed;
        try
        {
            var result = await _ytDlp.UpdateAsync(token);
            var lastLine = (result.StandardOutput + "\n" + result.StandardError)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
            if (result.ExitCode != 0) throw new InvalidOperationException(YtDlpService.FormatProcessError(result));
            await RefreshEngineVersionAsync();
            var upToDate = lastLine.Contains("up to date", StringComparison.OrdinalIgnoreCase);
            EngineStatusText.Text = upToDate ? "Você já está na versão mais recente." : "Atualizado com sucesso.";
            EngineStatusText.Visibility = Visibility.Visible;
            SetProgress(100);
            ShowStatus(StatusKind.Success, upToDate ? "O yt-dlp já está atualizado" : "yt-dlp atualizado", EngineVersionDetail.Text);
        }
        catch (Exception ex)
        {
            OnOperationFailed(ex, "Não foi possível atualizar o yt-dlp");
        }
        finally
        {
            EndOperation();
        }
    }

    private void UpdateCookieStatus()
    {
        if (!string.IsNullOrWhiteSpace(_settings.CookiesFile) && File.Exists(_settings.CookiesFile))
        {
            CookieStatusText.Text = $"Arquivo alternativo: {Path.GetFileName(_settings.CookiesFile)}";
            CookieStatusText.ToolTip = _settings.CookiesFile;
        }
        else
        {
            var browsers = _ytDlp.GetCookieBrowserCandidates();
            CookieStatusText.Text = browsers.Count > 0
                ? $"Detecção automática: {string.Join(", ", browsers.Select(YtDlpService.GetBrowserDisplayName))}"
                : "Nenhum navegador compatível encontrado. Links públicos funcionam normalmente.";
            CookieStatusText.ToolTip = null;
        }
        RemoveCookieButton.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_settings.CookiesFile);
    }

    private void CookieFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecionar cookies.txt exportado da sua sessão",
            Filter = "Arquivo de cookies (Netscape)|*.txt|Todos os arquivos|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        _settings.CookiesFile = dialog.FileName;
        _settings.Save();
        UpdateCookieStatus();
    }

    private void RemoveCookie_Click(object sender, RoutedEventArgs e)
    {
        _settings.CookiesFile = null;
        _settings.Save();
        UpdateCookieStatus();
    }

    private void CookieGuide_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://github.com/yt-dlp/yt-dlp/wiki/Extractors#exporting-youtube-cookies");

    private void OpenWhenDone_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.OpenFolderWhenDone = OpenWhenDoneToggle.IsChecked == true;
        _settings.Save();
    }

    private void OpenToolsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ToolManager.ToolDirectory);
        Process.Start(new ProcessStartInfo { FileName = ToolManager.ToolDirectory, UseShellExecute = true });
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) { ShowStatus(StatusKind.Warning, "Não foi possível abrir o navegador", ex.Message); }
    }
}
