namespace LogAutomation.Core;

// Localiza o config.json: procura no diretório atual, subindo as pastas,
// e por último na pasta do executável. Isso importa porque o diretório
// de trabalho muda conforme o jeito de rodar: `dotnet run` usa a pasta
// do projeto, o exe publicado usa a pasta dele, e um Windows Service
// começa em System32. Os caminhos relativos do config são sempre
// resolvidos a partir da pasta onde o config.json foi encontrado.
public static class ConfigLocator
{
    public static string FindConfigFile(string fileName = "config.json")
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        var exeCandidate = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(exeCandidate))
            return exeCandidate;

        // Não achou em lugar nenhum: devolve o caminho do diretório atual
        // para o erro deixar claro o que faltou.
        return Path.Combine(Directory.GetCurrentDirectory(), fileName);
    }

    // Faz os caminhos relativos do config apontarem para a pasta dele.
    public static string UseConfigDirectory(string configPath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        Directory.SetCurrentDirectory(folder);
        return configPath;
    }
}
