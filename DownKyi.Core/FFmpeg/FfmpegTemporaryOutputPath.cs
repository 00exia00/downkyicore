namespace DownKyi.Core.FFmpeg;

internal static class FfmpegTemporaryOutputPath
{
    public static string Create(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var fullDestination = Path.GetFullPath(destination);
        var outputDirectory = Path.GetDirectoryName(fullDestination)
            ?? throw new InvalidOperationException("The output directory is unavailable.");
        var extension = Path.GetExtension(fullDestination);
        return Path.Combine(
            outputDirectory,
            $".downkyi-{Guid.NewGuid():N}.partial{extension}");
    }
}
