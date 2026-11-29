using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace BaixaMidia.Windows.Services;

/// <summary>
/// Extrai e prepara as ferramentas externas (yt-dlp, FFmpeg, FFprobe e Deno) em
/// %LOCALAPPDATA%\BaixaMidia\tools. Toda extração é serializada e atômica: o arquivo
/// é escrito com outro nome e só é renomeado quando está completo, então uma cópia
/// interrompida nunca deixa um executável corrompido no lugar.
/// </summary>
public static class ToolManager
{
    public const string EmbeddedYtDlpVersion = "2026.08.19";
    private const string YtDlpResourceName = "BaixaMidia.Assets.yt-dlp.exe";
    private const string FfmpegResourceName = "BaixaMidia.Assets.ffmpeg.exe";
    private const string FfprobeResourceName = "BaixaMidia.Assets.ffprobe.exe";

    private static readonly SemaphoreSlim ExtractLock = new(1, 1);
    private static readonly SemaphoreSlim DenoLock = new(1, 1);
    private static readonly HttpClient DenoClient = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BaixaMidia");

    public static string ToolDirectory { get; } = Path.Combine(AppDataDirectory, "tools");

    public static string YtDlpPath => Path.Combine(ToolDirectory, "yt-dlp.exe");
    public static string FfmpegPath => Path.Combine(ToolDirectory, "ffmpeg.exe");
    public static string FfprobePath => Path.Combine(ToolDirectory, "ffprobe.exe");
    public static string DenoPath => Path.Combine(ToolDirectory, "deno.exe");

    public static async Task<string> EnsureYtDlpAsync(CancellationToken cancellationToken = default)
    {
        await EnsureExtractedAsync(YtDlpResourceName, YtDlpPath, cancellationToken);
        RemoveLegacyFiles();
        return YtDlpPath;
    }

    private static bool _legacyCleaned;

    /// <summary>A versão 1.x gravava "yt-dlp-AAAA.MM.DD.exe"; esses arquivos não são mais usados.</summary>
    private static void RemoveLegacyFiles()
    {
        if (_legacyCleaned) return;
        _legacyCleaned = true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(ToolDirectory, "yt-dlp-*.exe"))
                TryDelete(file);
            foreach (var file in Directory.EnumerateFiles(ToolDirectory, "*.partial"))
                TryDelete(file);
        }
        catch { }
    }

    public static async Task<string> EnsureFfmpegAsync(CancellationToken cancellationToken = default)
    {
        await EnsureExtractedAsync(FfmpegResourceName, FfmpegPath, cancellationToken);
        await EnsureExtractedAsync(FfprobeResourceName, FfprobePath, cancellationToken);
        return FfmpegPath;
    }

    /// <summary>
    /// Extrai um recurso embutido quando o arquivo não existe ou quando o recurso embutido
    /// mudou (nova versão do app). O carimbo ".stamp" registra qual recurso gerou o arquivo;
    /// assim, um yt-dlp atualizado pelo usuário só é substituído quando o próprio app traz
    /// uma versão nova.
    /// </summary>
    private static async Task EnsureExtractedAsync(string resourceName, string path, CancellationToken cancellationToken)
    {
        await ExtractLock.WaitAsync(cancellationToken);
        var partialPath = path + $".{Guid.NewGuid():N}.partial";
        try
        {
            Directory.CreateDirectory(ToolDirectory);
            await using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"O componente {Path.GetFileName(path)} não está incluído no aplicativo.");
            var stampPath = path + ".stamp";
            var stamp = $"{resourceName}:{source.Length}";
            if (File.Exists(path) && new FileInfo(path).Length > 0 &&
                File.Exists(stampPath) && File.ReadAllText(stampPath).Trim() == stamp)
                return;

            await using (var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await source.CopyToAsync(destination, cancellationToken);

            File.Move(partialPath, path, true);
            await File.WriteAllTextAsync(stampPath, stamp, cancellationToken);
        }
        finally
        {
            TryDelete(partialPath);
            ExtractLock.Release();
        }
    }

    public static async Task<string> EnsureDenoAsync(Action<string>? status, CancellationToken cancellationToken)
    {
        if (File.Exists(DenoPath) && new FileInfo(DenoPath).Length > 0) return DenoPath;

        await DenoLock.WaitAsync(cancellationToken);
        Directory.CreateDirectory(ToolDirectory);
        var archivePath = Path.Combine(ToolDirectory, $"deno-{Guid.NewGuid():N}.zip");
        var partialPath = DenoPath + $".{Guid.NewGuid():N}.partial";
        try
        {
            if (File.Exists(DenoPath) && new FileInfo(DenoPath).Length > 0) return DenoPath;
            const string assetName = "deno-x86_64-pc-windows-msvc.zip";
            const string releaseBase = "https://github.com/denoland/deno/releases/latest/download/";
            status?.Invoke("Baixando o Deno oficial (necessário para o YouTube)…");
            var checksumText = await DenoClient.GetStringAsync(releaseBase + assetName + ".sha256sum", cancellationToken);
            var expectedHash = Regex.Match(checksumText, "[A-Fa-f0-9]{64}");
            if (!expectedHash.Success)
                throw new InvalidDataException("O arquivo oficial de verificação SHA-256 do Deno está inválido.");

            using var response = await DenoClient.GetAsync(releaseBase + assetName, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > 200_000_000)
                throw new InvalidDataException("O pacote do Deno excedeu o tamanho esperado.");

            await using (var download = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var archive = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long copied = 0;
                int count;
                var total = response.Content.Headers.ContentLength;
                while ((count = await download.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    copied += count;
                    if (copied > 200_000_000) throw new InvalidDataException("O pacote do Deno excedeu o tamanho esperado.");
                    await archive.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    if (total is > 0) status?.Invoke($"Baixando o Deno oficial… {copied * 100d / total.Value:0}%");
                }
            }

            status?.Invoke("Verificando a integridade do Deno…");
            await using (var archiveStream = File.OpenRead(archivePath))
            {
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(archiveStream, cancellationToken));
                if (!string.Equals(actualHash, expectedHash.Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A verificação SHA-256 do Deno falhou; o arquivo baixado foi descartado.");
            }

            using (var zip = ZipFile.OpenRead(archivePath))
            {
                var entry = zip.GetEntry("deno.exe") ?? throw new InvalidDataException("O pacote oficial não contém deno.exe.");
                if (entry.Length is <= 0 or > 250_000_000)
                    throw new InvalidDataException("O executável Deno tem um tamanho inválido.");
                await using var entryStream = entry.Open();
                await using var output = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await entryStream.CopyToAsync(output, cancellationToken);
            }

            File.Move(partialPath, DenoPath, true);
            return DenoPath;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Não foi possível preparar o runtime do YouTube (Deno). Verifique a conexão com a internet e tente novamente.\n\n" + ex.Message, ex);
        }
        finally
        {
            TryDelete(archivePath);
            TryDelete(partialPath);
            DenoLock.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
