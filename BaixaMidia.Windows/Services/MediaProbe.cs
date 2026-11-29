using System.Globalization;
using System.Text.Json;

namespace BaixaMidia.Windows.Services;

public sealed record MediaInfo(double DurationSeconds, bool HasVideo, bool HasAudio, int Width, int Height, string? VideoCodec);

/// <summary>Lê a duração e as faixas de um arquivo com o FFprobe, independente do player do Windows.</summary>
public static class MediaProbe
{
    public static async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        await ToolManager.EnsureFfmpegAsync(cancellationToken);
        var result = await ProcessRunner.RunAsync(ToolManager.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", path],
            ToolManager.ToolDirectory, null, cancellationToken);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
            throw new InvalidOperationException("O arquivo não parece ser um vídeo ou áudio válido.\n\n" + YtDlpService.FormatProcessError(result));

        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        double duration = 0;
        if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var d))
            double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);

        bool hasVideo = false, hasAudio = false;
        int width = 0, height = 0;
        string? videoCodec = null;
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var type = stream.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                var isCoverArt = stream.TryGetProperty("disposition", out var disposition) &&
                                 disposition.TryGetProperty("attached_pic", out var pic) && pic.GetInt32() == 1;
                if (type == "video" && !isCoverArt && !hasVideo)
                {
                    hasVideo = true;
                    width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    videoCodec = stream.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
                }
                else if (type == "audio") hasAudio = true;

                if (duration <= 0 && stream.TryGetProperty("duration", out var sd))
                    double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            }
        }

        if (duration <= 0) throw new InvalidOperationException("Não foi possível descobrir a duração deste arquivo.");
        if (!hasVideo && !hasAudio) throw new InvalidOperationException("O arquivo não contém faixas de vídeo ou áudio.");
        return new MediaInfo(duration, hasVideo, hasAudio, width, height, videoCodec);
    }
}
