using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Similaris.WinUI.Infrastructure.AI;

internal sealed class AiModelInstallation(string directory)
{
    internal const string ComparisonModel = "dinov2-small-int8.onnx";
    internal const string RetouchModel = "lama-fp32.onnx";
    internal const string GenerationModel = "inpaint.safetensors";
    internal static readonly string GenerationEngine = Path.Combine(AppContext.BaseDirectory, "AiRuntime", "sd-cli.exe");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private static readonly Download[] Models =
    [
        new(new(ComparisonModel, 24451943, "3afdc8bc63b50558d6e5770f5b799bb82455c2311183a2de43803f343a29d917"),
            "https://huggingface.co/Xenova/dinov2-small/resolve/c2bb04a51fab207c420665f1946016107bffc701/onnx/model_quantized.onnx?download=true"),
        new(new(RetouchModel, 208044816, "1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6"),
            "https://huggingface.co/Carve/LaMa-ONNX/resolve/c3c0c9e468934d62e79c329e35d82dd09ff8c444/lama_fp32.onnx?download=true"),
        new(new(GenerationModel, 4265203873, "0ec8f8585b104417a8c34a9fbcc1e922a70b8c15490ec4553087f01c8cf33673"),
            "https://huggingface.co/webui/stable-diffusion-inpainting/resolve/c510a603e876bb6dbf72ba7abeab428d3f5104d0/sd-v1-5-inpainting.safetensors?download=true")
    ];
    private static readonly Download EnhancementArchive = new(
        new("enhancement.zip", 74718979, "caf96d62999e741194a28b514eb6202c09a39edcd9ced730e3f784c424cc0653"),
        "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.3.0/realesrgan-ncnn-vulkan-20211212-windows.zip");
    private static readonly Asset[] EnhancementModels =
    [
        new("realesrgan-x4plus.bin", 33424520, "713ee713b0353afaa27976f0563a64a5043bd70b9bd8936c2e26e25ebcdbcddf"),
        new("realesrgan-x4plus.param", 116029, "35330ececcea33b6c397a72548e788d5d53becee4734c50b7fada36e89f10a86"),
        new("realesrgan-x4plus-anime.bin", 8943500, "fe01c269cfd10cdef8e018ab66ebe750cf79c7af4d1f9c16c737e1295229bacc"),
        new("realesrgan-x4plus-anime.param", 30290, "2b8fb6e0ae4d2d85704ca08c119a2f5ea40add4f2ecd512eb7f4cd44b6127ed4")
    ];
    private static readonly long DownloadSize = Models.Sum(model => model.File.Size) + EnhancementArchive.File.Size;

    private string EnabledMarker => Path.Combine(directory, "enabled");
    // The native Real-ESRGAN runner requires a path containing "models".
    internal string EnhancementDirectory => Path.Combine(directory, "models");
    internal bool HasInstalledModels =>
        Models.All(model => HasExpectedSize(ModelPath(model.File.Name), model.File)) &&
        EnhancementModels.All(model => HasExpectedSize(Path.Combine(EnhancementDirectory, model.Name), model));
    internal bool IsEnabled => File.Exists(EnabledMarker);
    internal bool IsReady => IsEnabled && File.Exists(GenerationEngine) && HasInstalledModels;

    internal void Disable()
    {
        if (!Directory.Exists(directory))
            return;

        using var installationLock = LockInstallation();
        foreach (var download in Models.Append(EnhancementArchive))
            DeleteAsset(ModelPath(download.File.Name));
        foreach (var model in EnhancementModels)
            DeleteAsset(Path.Combine(EnhancementDirectory, model.Name));
        File.Delete(EnabledMarker);
    }

    private static void DeleteAsset(string path)
    {
        // An earlier download may have been interrupted.
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            return;
        File.Delete(path);
        File.Delete(path + ".part");
    }

    internal string ModelPath(string name) => Path.Combine(directory, name);

    internal async Task EnableAsync(IProgress<int> progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(GenerationEngine))
            throw new FileNotFoundException("The bundled AI runtime is missing.", GenerationEngine);

        Directory.CreateDirectory(directory);
        using var installationLock = LockInstallation();
        long completed = 0;
        int lastPercent = -1;
        void Report(long bytes)
        {
            var percent = (int)Math.Min(99, (completed + bytes) * 100 / DownloadSize);
            if (percent != lastPercent)
                progress.Report(lastPercent = percent);
        }

        foreach (var model in Models)
        {
            await EnsureDownloadedAsync(model, ModelPath(model.File.Name), Report, cancellationToken).ConfigureAwait(false);
            completed += model.File.Size;
            Report(0);
        }

        await EnsureEnhancementAsync(Report, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        using var marker = File.Create(EnabledMarker);
        progress.Report(100);
    }

    private FileStream LockInstallation() =>
        File.Open(Path.Combine(directory, "install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    private async Task EnsureEnhancementAsync(Action<long> report, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(EnhancementDirectory);
        var missing = new List<Asset>();
        foreach (var model in EnhancementModels)
        {
            if (!await MatchesAsync(Path.Combine(EnhancementDirectory, model.Name), model, cancellationToken).ConfigureAwait(false))
                missing.Add(model);
        }
        if (missing.Count == 0)
            return;

        var archivePath = ModelPath(EnhancementArchive.File.Name);
        await EnsureDownloadedAsync(EnhancementArchive, archivePath, report, cancellationToken).ConfigureAwait(false);
        using (var archive = ZipFile.OpenRead(archivePath))
        {
            foreach (var model in missing)
            {
                var entry = archive.Entries.Single(entry => entry.Name == model.Name);
                await using var input = entry.Open();
                await SaveVerifiedAsync(input, Path.Combine(EnhancementDirectory, model.Name), model, _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        File.Delete(archivePath);
    }

    private static async Task EnsureDownloadedAsync(Download download, string destination, Action<long> report,
        CancellationToken cancellationToken)
    {
        if (await MatchesAsync(destination, download.File, cancellationToken).ConfigureAwait(false))
            return;

        using var response = await Http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await SaveVerifiedAsync(stream, destination, download.File, report, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SaveVerifiedAsync(Stream input, string destination, Asset asset, Action<long> report,
        CancellationToken cancellationToken)
    {
        var pending = destination + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[256 * 1024];
            long written = 0;
            await using (var output = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None, 1, true))
            {
                int count;
                while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                {
                    written += count;
                    if (written > asset.Size)
                        throw new InvalidDataException($"Unexpected size for {asset.Name}.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    report(written);
                }
            }
            if (written != asset.Size || !HashMatches(hash.GetHashAndReset(), asset))
                throw new InvalidDataException($"Could not verify {asset.Name}.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    private static async Task<bool> MatchesAsync(string path, Asset asset, CancellationToken cancellationToken)
    {
        if (!HasExpectedSize(path, asset))
            return false;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return HashMatches(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false), asset);
    }

    private static bool HasExpectedSize(string path, Asset asset) =>
        new FileInfo(path) is { Exists: true } file && file.Length == asset.Size;

    private static bool HashMatches(byte[] hash, Asset asset) =>
        Convert.ToHexString(hash).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);

    private sealed record Asset(string Name, long Size, string Sha256);
    private sealed record Download(Asset File, string Url);
}
