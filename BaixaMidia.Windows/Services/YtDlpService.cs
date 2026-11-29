using System.IO;
using Microsoft.Win32;

namespace BaixaMidia.Windows.Services;

/// <summary>
/// Envolve o yt-dlp: prepara o Deno para o YouTube e, quando o YouTube pede login,
/// tenta as sessões locais dos navegadores e depois o cookies.txt escolhido pelo usuário.
/// </summary>
public sealed class YtDlpService(AppSettings settings)
{
    private static readonly string[] KnownBrowsers = ["brave", "chrome", "edge", "firefox", "opera", "vivaldi", "chromium", "whale"];

    private static readonly SemaphoreSlim UpdateLock = new(1, 1);
    private static bool _updateTriedThisSession;

    /// <summary>Descrição da última sessão de cookies que funcionou (para exibir na interface).</summary>
    public string? LastSessionUsed { get; private set; }

    /// <summary>Disparado quando o yt-dlp foi atualizado automaticamente (para a interface mostrar a nova versão).</summary>
    public event Action? EngineUpdated;

    public async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Action<string>? onLine,
        Action<string>? status,
        bool allowCookieDiscovery,
        CancellationToken cancellationToken)
    {
        var executable = await ToolManager.EnsureYtDlpAsync(cancellationToken);
        var url = arguments.LastOrDefault(IsHttpUrl);
        var isYouTube = IsYouTubeUrl(url);
        string? denoPath = null;
        if (isYouTube)
        {
            status?.Invoke("Preparando o suporte ao YouTube…");
            denoPath = await ToolManager.EnsureDenoAsync(status, cancellationToken);
        }

        Task<ProcessResult> Run(string? browser, string? cookieFile) =>
            ProcessRunner.RunAsync(executable, BuildArguments(denoPath, browser, cookieFile, arguments),
                workingDirectory, onLine, cancellationToken);

        // Um navegador que já funcionou antes é usado direto, evitando uma tentativa sem sessão.
        var preferred = isYouTube ? settings.PreferredCookieBrowser : null;
        var result = await Run(preferred, null);
        if (!isYouTube || result.ExitCode == 0) return result;

        // Versões antigas do yt-dlp fazem o YouTube pedir login sem necessidade.
        // Antes de recorrer aos cookies, atualiza o mecanismo (uma vez por execução do app) e tenta de novo.
        if (NeedsYoutubeSession(result) && !_updateTriedThisSession)
        {
            _updateTriedThisSession = true;
            status?.Invoke("O YouTube pediu login. Atualizando o mecanismo de download e tentando de novo…");
            var update = await UpdateAsync(cancellationToken);
            if (update.ExitCode == 0 && !update.CombinedOutput.Contains("up to date", StringComparison.OrdinalIgnoreCase))
            {
                EngineUpdated?.Invoke();
                result = await Run(preferred, null);
                if (result.ExitCode == 0) return result;
            }
        }
        var preferredCookieFailed = preferred is not null && IsBrowserCookieReadError(result);
        if (!NeedsYoutubeSession(result) && !preferredCookieFailed) return result;
        if (preferredCookieFailed)
        {
            // A sessão salva deixou de funcionar (navegador aberto, perfil removido…): tenta sem cookies.
            settings.PreferredCookieBrowser = null;
            settings.Save();
            result = await Run(null, null);
            if (result.ExitCode == 0 || !NeedsYoutubeSession(result)) return result;
        }

        if (allowCookieDiscovery)
        {
            foreach (var browser in GetCookieBrowserCandidates().Where(b => b != preferred))
            {
                status?.Invoke($"O YouTube pediu login. Tentando a sessão do {GetBrowserDisplayName(browser)}…");
                var attempt = await Run(browser, null);
                if (attempt.ExitCode == 0)
                {
                    settings.PreferredCookieBrowser = browser;
                    settings.Save();
                    LastSessionUsed = $"Sessão do {GetBrowserDisplayName(browser)}";
                    return attempt;
                }
                // Mantém o erro mais informativo; para se o erro não tiver relação com login/cookies.
                if (!NeedsYoutubeSession(attempt) && !IsBrowserCookieReadError(attempt)) return attempt;
                result = attempt;
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.CookiesFile) && File.Exists(settings.CookiesFile))
        {
            status?.Invoke("Tentando o arquivo cookies.txt…");
            var attempt = await Run(null, settings.CookiesFile);
            if (attempt.ExitCode == 0) LastSessionUsed = $"Arquivo {Path.GetFileName(settings.CookiesFile)}";
            return attempt;
        }

        return result;
    }

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken)
    {
        var executable = await ToolManager.EnsureYtDlpAsync(cancellationToken);
        var result = await ProcessRunner.RunAsync(executable, ["--version"], ToolManager.ToolDirectory, null, cancellationToken);
        return result.ExitCode == 0 ? result.StandardOutput.Trim() : ToolManager.EmbeddedYtDlpVersion;
    }

    public async Task<ProcessResult> UpdateAsync(CancellationToken cancellationToken)
    {
        // Duas atualizações simultâneas (prévia + download + verificação diária) disputariam o mesmo arquivo.
        await UpdateLock.WaitAsync(cancellationToken);
        try
        {
            var executable = await ToolManager.EnsureYtDlpAsync(cancellationToken);
            return await ProcessRunner.RunAsync(executable, ["-U"], ToolManager.ToolDirectory, null, cancellationToken);
        }
        finally
        {
            UpdateLock.Release();
        }
    }

    /// <summary>Verificação silenciosa, no máximo uma vez por dia. Retorna true se o yt-dlp mudou de versão.</summary>
    public async Task<bool> DailyUpdateCheckAsync(CancellationToken cancellationToken)
    {
        if (DateTime.Now - settings.LastEngineUpdateCheck < TimeSpan.FromHours(24)) return false;
        var result = await UpdateAsync(cancellationToken);
        if (result.ExitCode != 0) return false; // sem internet: tenta de novo na próxima abertura
        settings.LastEngineUpdateCheck = DateTime.Now;
        settings.Save();
        return !result.CombinedOutput.Contains("up to date", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> BuildArguments(string? denoPath, string? browser, string? cookieFile, IReadOnlyList<string> arguments)
    {
        var list = new List<string>();
        if (denoPath is not null) list.AddRange(["--js-runtimes", $"deno:{denoPath}"]);
        if (browser is not null) list.AddRange(["--cookies-from-browser", browser]);
        else if (cookieFile is not null) list.AddRange(["--cookies", cookieFile]);
        list.AddRange(arguments);
        return list;
    }

    public List<string> GetCookieBrowserCandidates()
    {
        var candidates = new List<string>();
        void Add(string? browser)
        {
            if (browser is not null && !candidates.Contains(browser, StringComparer.OrdinalIgnoreCase)) candidates.Add(browser);
        }

        if (IsValidBrowserSetting(settings.PreferredCookieBrowser)) Add(settings.PreferredCookieBrowser);
        var operaGx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Opera Software", "Opera GX Stable");
        if (Directory.Exists(operaGx)) Add($"opera:{operaGx}");
        var defaultBrowser = GetWindowsDefaultBrowser();
        if (defaultBrowser is not null && HasBrowserProfile(defaultBrowser)) Add(defaultBrowser);
        // Firefox primeiro: Chrome/Edge recentes protegem os cookies com criptografia ligada ao app,
        // o que costuma impedir a leitura por ferramentas externas.
        foreach (var browser in new[] { "firefox", "brave", "opera", "vivaldi", "chromium", "whale", "edge", "chrome" })
            if (HasBrowserProfile(browser)) Add(browser);
        return candidates;
    }

    private static bool IsValidBrowserSetting(string? value) =>
        value is not null && (KnownBrowsers.Contains(value, StringComparer.OrdinalIgnoreCase) ||
                              value.StartsWith("opera:", StringComparison.OrdinalIgnoreCase));

    private static string? GetWindowsDefaultBrowser()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var programId = choice?.GetValue("ProgId")?.ToString()?.ToLowerInvariant();
            if (programId is null) return null;
            if (programId.Contains("brave")) return "brave";
            if (programId.Contains("chrome")) return "chrome";
            if (programId.Contains("edge")) return "edge";
            if (programId.Contains("firefox")) return "firefox";
            if (programId.Contains("opera")) return "opera";
            if (programId.Contains("vivaldi")) return "vivaldi";
            if (programId.Contains("whale")) return "whale";
            if (programId.Contains("chromium")) return "chromium";
        }
        catch { }
        return null;
    }

    private static bool HasBrowserProfile(string browser)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return browser switch
        {
            "chrome" => Directory.Exists(Path.Combine(local, "Google", "Chrome", "User Data")),
            "edge" => Directory.Exists(Path.Combine(local, "Microsoft", "Edge", "User Data")),
            "brave" => Directory.Exists(Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data")),
            "vivaldi" => Directory.Exists(Path.Combine(local, "Vivaldi", "User Data")),
            "chromium" => Directory.Exists(Path.Combine(local, "Chromium", "User Data")),
            "whale" => Directory.Exists(Path.Combine(local, "Naver", "Naver Whale", "User Data")),
            "opera" => Directory.Exists(Path.Combine(roaming, "Opera Software", "Opera Stable")),
            "firefox" => File.Exists(Path.Combine(roaming, "Mozilla", "Firefox", "profiles.ini")),
            _ => false
        };
    }

    public static string GetBrowserDisplayName(string browser)
    {
        if (browser.StartsWith("opera:", StringComparison.OrdinalIgnoreCase)) return "Opera GX";
        return browser switch
        {
            "brave" => "Brave",
            "chrome" => "Google Chrome",
            "edge" => "Microsoft Edge",
            "firefox" => "Firefox",
            "opera" => "Opera",
            "vivaldi" => "Vivaldi",
            "chromium" => "Chromium",
            "whale" => "Whale",
            _ => browser
        };
    }

    public static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public static bool IsYouTubeUrl(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.TrimEnd('.').ToLowerInvariant();
        return host is "youtube.com" or "youtu.be" or "youtube-nocookie.com" ||
               host.EndsWith(".youtube.com") || host.EndsWith(".youtube-nocookie.com");
    }

    private static bool NeedsYoutubeSession(ProcessResult result)
    {
        var text = result.CombinedOutput;
        return text.Contains("sign in to confirm", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("not a bot", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("login_required", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("use --cookies", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("age-restricted", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBrowserCookieReadError(ProcessResult result)
    {
        var text = result.CombinedOutput;
        return text.Contains("could not copy", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("could not find", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("failed to decrypt", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("DPAPI", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("database is locked", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("failed to read", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("could not access", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("cookies from browser", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatProcessError(ProcessResult result)
    {
        var details = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
        var useful = details.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !line.StartsWith("[debug]", StringComparison.OrdinalIgnoreCase) &&
                           !line.StartsWith("BMPROG", StringComparison.Ordinal) &&
                           !line.StartsWith("[download]", StringComparison.OrdinalIgnoreCase))
            .TakeLast(6);
        var message = string.Join(Environment.NewLine, useful).Trim();
        return string.IsNullOrWhiteSpace(message) ? $"A ferramenta encerrou com o código {result.ExitCode}." : message;
    }

    /// <param name="triedSessions">
    /// true quando a operação tentou as sessões dos navegadores (Analisar/Baixar); false na prévia automática.
    /// </param>
    public static string GetFriendlyError(string url, string rawMessage, bool triedSessions = true)
    {
        var isYoutube = IsYouTubeUrl(url);
        if (rawMessage.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return "Este site ou link não é suportado. Confira se o endereço aponta para um vídeo ou publicação específica.";
        if (rawMessage.Contains("Private video", StringComparison.OrdinalIgnoreCase))
            return "Este vídeo é privado. Só é possível baixá-lo com uma sessão que tenha acesso a ele.";
        if (rawMessage.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase) ||
            rawMessage.Contains("This video is not available", StringComparison.OrdinalIgnoreCase))
            return "O vídeo não está disponível (removido, bloqueado na sua região ou restrito).";
        if (rawMessage.Contains("getaddrinfo", StringComparison.OrdinalIgnoreCase) ||
            rawMessage.Contains("Failed to resolve", StringComparison.OrdinalIgnoreCase) ||
            rawMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return "Não foi possível conectar. Verifique sua internet e tente novamente.";

        var cookieDecryptFailed = rawMessage.Contains("DPAPI", StringComparison.OrdinalIgnoreCase) ||
                                  rawMessage.Contains("failed to decrypt", StringComparison.OrdinalIgnoreCase);
        if (isYoutube && cookieDecryptFailed)
            return "O perfil do navegador foi encontrado, mas o Windows/navegador não permitiu ler os cookies protegidos. " +
                   "Essa proteção não pode ser contornada pelo app. Use a alternativa cookies.txt em Ajustes, " +
                   "exportada da sua própria sessão do YouTube (o Firefox costuma funcionar diretamente).";

        var requestsLogin = rawMessage.Contains("sign in to confirm", StringComparison.OrdinalIgnoreCase) ||
                            rawMessage.Contains("not a bot", StringComparison.OrdinalIgnoreCase) ||
                            rawMessage.Contains("cookies", StringComparison.OrdinalIgnoreCase);
        if (isYoutube && requestsLogin && !triedSessions)
            return "O YouTube pediu login para mostrar a prévia. Clique em Analisar ou Baixar para tentar com a sessão " +
                   "do seu navegador. Se estiver usando VPN, desligue e tente de novo.";
        if (isYoutube && requestsLogin)
            return "O YouTube pediu login e nenhuma sessão de navegador funcionou (o mecanismo de download já foi atualizado). " +
                   "Se estiver usando VPN, desligue e tente de novo. Se o vídeo exigir conta (idade, membros, privado), " +
                   "entre no YouTube pelo Firefox ou selecione em Ajustes um cookies.txt exportado da sua própria sessão.";
        return rawMessage;
    }
}
