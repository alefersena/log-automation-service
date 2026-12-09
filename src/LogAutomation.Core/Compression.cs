using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace LogAutomation.Core;

// Compactação. Prefere o 7-Zip do caminho configurado; se o executável
// não existir, usa zip do próprio .NET e avisa no log.
public interface ICompressor
{
    // Compacta os arquivos e devolve o caminho do pacote criado.
    // packagePathWithoutExtension não tem extensão: o compressor
    // acrescenta .7z ou .zip.
    string Compress(IEnumerable<string> files, string packagePathWithoutExtension);
}

public sealed class CompressorFactory
{
    private readonly ILogger<CompressorFactory> _logger;

    public CompressorFactory(ILogger<CompressorFactory> logger)
    {
        _logger = logger;
    }

    public ICompressor Create(string sevenZipPath)
    {
        if (!string.IsNullOrWhiteSpace(sevenZipPath) && File.Exists(sevenZipPath))
            return new SevenZipCompressor(sevenZipPath, _logger);

        _logger.LogWarning(
            "7-Zip não encontrado em {Path}. Compactando com zip do .NET.",
            sevenZipPath);
        return new ZipCompressor();
    }
}

public sealed class ZipCompressor : ICompressor
{
    public string Compress(IEnumerable<string> files, string packagePathWithoutExtension)
    {
        var zipPath = packagePathWithoutExtension + ".zip";
        if (File.Exists(zipPath))
            File.Delete(zipPath);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in files)
            zip.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Optimal);

        return zipPath;
    }
}

public sealed class SevenZipCompressor : ICompressor
{
    private readonly string _sevenZipPath;
    private readonly ILogger _logger;

    public SevenZipCompressor(string sevenZipPath, ILogger logger)
    {
        _sevenZipPath = sevenZipPath;
        _logger = logger;
    }

    public string Compress(IEnumerable<string> files, string packagePathWithoutExtension)
    {
        var packagePath = packagePathWithoutExtension + ".7z";
        if (File.Exists(packagePath))
            File.Delete(packagePath);

        var start = new ProcessStartInfo
        {
            FileName = _sevenZipPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("a");
        start.ArgumentList.Add("-t7z");
        start.ArgumentList.Add("-mx=5");
        start.ArgumentList.Add(packagePath);
        foreach (var file in files)
            start.ArgumentList.Add(file);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Não foi possível iniciar o 7-Zip: {_sevenZipPath}");

        // Lê as saídas antes de esperar, para não travar se o buffer encher.
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(outputTask, errorTask);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"7-Zip saiu com código {process.ExitCode}: {errorTask.Result}");
        }

        _logger.LogDebug("7-Zip: {Output}", outputTask.Result.Trim());
        return packagePath;
    }
}

// SHA-256 do pacote, gravado num arquivo .sha256 ao lado dele,
// no mesmo formato do sha256sum: "<hash>  <nome do arquivo>".
public static class ChecksumHelper
{
    public static string Sha256Hex(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string WriteSha256File(string packagePath)
    {
        var hash = Sha256Hex(packagePath);
        var shaPath = packagePath + ".sha256";
        File.WriteAllText(shaPath, $"{hash}  {Path.GetFileName(packagePath)}{Environment.NewLine}");
        return shaPath;
    }
}
