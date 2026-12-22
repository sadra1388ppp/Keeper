namespace Keeper.Core.Services;

public static class FileTypeDetector
{
    private static readonly IReadOnlyDictionary<string, string> KnownTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".doc"] = "Microsoft Word document",
            [".docx"] = "Microsoft Word document",
            [".xls"] = "Microsoft Excel workbook",
            [".xlsx"] = "Microsoft Excel workbook",
            [".ppt"] = "Microsoft PowerPoint presentation",
            [".pptx"] = "Microsoft PowerPoint presentation",
            [".pdf"] = "PDF document",
            [".jpg"] = "JPEG image",
            [".jpeg"] = "JPEG image",
            [".png"] = "PNG image",
            [".webp"] = "WebP image",
            [".gif"] = "GIF image",
            [".bmp"] = "Bitmap image",
            [".mp3"] = "MP3 audio",
            [".wav"] = "WAV audio",
            [".flac"] = "FLAC audio",
            [".mp4"] = "MP4 video",
            [".mkv"] = "Matroska video",
            [".mov"] = "QuickTime video",
            [".txt"] = "Text document",
            [".cs"] = "C# source code",
            [".cpp"] = "C++ source code",
            [".psd"] = "Adobe Photoshop document",
            [".zip"] = "ZIP archive",
            [".rar"] = "RAR archive",
            [".7z"] = "7-Zip archive",
            [".exe"] = "Windows executable"
        };

    public static string Describe(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return KnownTypes.TryGetValue(extension, out var description)
            ? description
            : string.IsNullOrEmpty(extension) ? "File" : extension.TrimStart('.').ToUpperInvariant() + " file";
    }
}
