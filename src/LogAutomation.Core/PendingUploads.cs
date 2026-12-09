using System.Text.Json;

namespace LogAutomation.Core;

// Pacote que não conseguiu ir para o storage (ex.: storage fora do ar).
// O job de retry lê este arquivo e tenta o envio de novo depois.
public sealed class PendingUpload
{
    public string Broker { get; set; } = string.Empty;
    public string Alias { get; set; } = string.Empty;

    // Caminho completo do pacote na pasta de backup.
    public string PackagePath { get; set; } = string.Empty;

    // Para onde ele deve ir.
    public string StorageDir { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;

    public int Attempts { get; set; }
    public string LastError { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class PendingUploadStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;

    public PendingUploadStore(string path)
    {
        _path = path;
    }

    public List<PendingUpload> Load()
    {
        lock (Gate)
        {
            return LoadLocked();
        }
    }

    public void Save(List<PendingUpload> pending)
    {
        lock (Gate)
        {
            SaveLocked(pending);
        }
    }

    public void Add(PendingUpload upload)
    {
        // Um único lock para ler, alterar e gravar: os serviços rodam em
        // paralelo e, sem ele, dois Adds ao mesmo tempo perdiam entradas.
        lock (Gate)
        {
            var pending = LoadLocked();
            var existing = pending.FirstOrDefault(p =>
                p.PackagePath == upload.PackagePath && p.StorageDir == upload.StorageDir);

            if (existing is null)
            {
                upload.Attempts = 1;
                upload.CreatedAt = DateTimeOffset.Now.ToString("o");
                pending.Add(upload);
            }
            else
            {
                existing.Attempts++;
                existing.LastError = upload.LastError;
            }

            SaveLocked(pending);
        }
    }

    public void Remove(PendingUpload upload)
    {
        lock (Gate)
        {
            var pending = LoadLocked();
            pending.RemoveAll(p =>
                p.PackagePath == upload.PackagePath && p.StorageDir == upload.StorageDir);
            SaveLocked(pending);
        }
    }

    private List<PendingUpload> LoadLocked()
    {
        if (!File.Exists(_path))
            return new List<PendingUpload>();

        try
        {
            return JsonSerializer.Deserialize<List<PendingUpload>>(File.ReadAllText(_path))
                ?? new List<PendingUpload>();
        }
        catch
        {
            // Arquivo corrompido: começa do zero em vez de travar o retry.
            return new List<PendingUpload>();
        }
    }

    private void SaveLocked(List<PendingUpload> pending)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(pending, JsonOptions));
        File.Move(temp, _path, overwrite: true);
    }
}
