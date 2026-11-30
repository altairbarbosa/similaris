namespace Similaris.WinUI.Models;

public enum CoreOperation
{
    Compare,
    Rename,
    Compress,
    Convert,
    Enhance,
    Settings,
    Edit
}

public sealed record CoreOperationRequest(
    CoreOperation Operation,
    string SourceFolder,
    IReadOnlyList<string> SourceFiles,
    string? OutputFolder,
    string? RenamePrefix,
    bool ConvertImages,
    bool ConvertVideos,
    string ImageFormat,
    string VideoFormat,
    int JpgQuality,
    int VideoQuality,
    int EnhancementScale,
    string EnhancementModel,
    string Sensitivity,
    string Language,
    string? ReviewManifest = null,
    string? RenameFileList = null,
    string? SimilarityModel = null,
    string? EnhancementModelDirectory = null);

public sealed record CoreProgressEvent(
    string Message,
    double? Progress,
    bool IsError = false);
