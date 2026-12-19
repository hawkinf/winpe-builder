namespace WinPEBuilder.Core.Programs;

/// <summary>Uma linha escolhida pelo usuário ao importar uma pasta de programas.</summary>
public sealed record IntakeRow(string FullPath, string Name, bool Desktop, bool StartMenu);

/// <summary>O que o usuário preencheu ao adicionar ou editar UM programa.</summary>
public sealed record ProgramForm(
    string Name,
    string Category,
    string SourceExe,
    string Arguments,
    bool CopyFolder,
    string SourceRoot,
    string DesktopFolder,
    bool Desktop,
    bool StartMenu);

/// <summary>Programas prontos para entrar na lista, ou as mensagens amigáveis do que está errado.</summary>
public sealed record IntakeResult(IReadOnlyList<ProgramEntry> Entries, IReadOnlyList<string> Problems)
{
    public bool IsOk => Problems.Count == 0;
}

/// <summary>
/// Admissão de programas: transforma o que o usuário escolheu (um arquivo, um formulário ou uma pasta inteira) em
/// <see cref="ProgramEntry"/> válidos. As janelas só mostram o resultado e perguntam "adicionar mesmo assim?".
/// </summary>
public static class ProgramIntake
{
    /// <summary>true se o caminho é um arquivo existente de um tipo que o WinPE executa (.exe, .cmd, .bat, .com).</summary>
    public static bool IsProgramFile(string path) => File.Exists(path) && ProgramEntry.HasAllowedExtension(path);

    /// <summary>Monta (e valida) o programa de um formulário. <paramref name="existing"/> mantém o id ao editar.</summary>
    /// <param name="otherIds">Ids dos OUTROS programas (para gerar um id único ao adicionar).</param>
    public static IntakeResult FromForm(ProgramForm form, ProgramEntry? existing, IEnumerable<string> otherIds)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(otherIds);
        var name = form.Name.Trim();
        var entry = new ProgramEntry
        {
            Id = existing?.Id ?? ProgramEntry.MakeId(name, otherIds),
            Name = name,
            Category = string.IsNullOrWhiteSpace(form.Category) ? ProgramEntry.DefaultCategory : form.Category.Trim(),
            SourceExe = form.SourceExe.Trim(),
            Arguments = form.Arguments.Trim(),
            CopyFolder = form.CopyFolder,
            SourceRoot = form.SourceRoot,
            DesktopFolder = form.DesktopFolder.Trim(),
            ShowOnDesktop = form.Desktop,
            ShowInStartMenu = form.StartMenu,
        };

        var problems = ProgramEntry.Validate([entry]);
        return problems.Count > 0 ? new IntakeResult([], problems) : new IntakeResult([entry], []);
    }

    /// <summary>
    /// Monta (e valida) os programas escolhidos numa importação de pasta; todos copiam a pasta inteira (cópia única).
    /// </summary>
    /// <param name="rows">Só as linhas marcadas pelo usuário.</param>
    /// <param name="sourceRoot">A pasta importada.</param>
    /// <param name="desktopFolder">Nome da pasta da área de trabalho; null = não criar pasta; vazio = faltou o nome.</param>
    /// <param name="existingIds">Ids já usados pelos programas da lista.</param>
    /// <param name="keepSubfolders">true = cada .exe vai para a subpasta da área de trabalho que espelha a subpasta onde está na origem.</param>
    public static IntakeResult FromFolder(
        IReadOnlyList<IntakeRow> rows,
        string sourceRoot,
        string category,
        string? desktopFolder,
        IEnumerable<string> existingIds,
        bool keepSubfolders = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(existingIds);
        if (string.IsNullOrEmpty(sourceRoot))
        {
            return Fail("Escolha primeiro uma pasta válida.");
        }

        if (rows.Count == 0)
        {
            return Fail("Marque pelo menos um programa.");
        }

        var folderName = desktopFolder?.Trim();
        if (folderName is not null && folderName.Length == 0)
        {
            return Fail("Informe o nome da pasta que aparecerá na área de trabalho.");
        }

        var finalCategory = string.IsNullOrWhiteSpace(category) ? ProgramEntry.DefaultCategory : category.Trim();
        var ids = existingIds.ToList();
        var entries = new List<ProgramEntry>();
        foreach (var row in rows)
        {
            var name = row.Name.Trim();
            var id = ProgramEntry.MakeId(name, ids);
            ids.Add(id);
            entries.Add(new ProgramEntry
            {
                Id = id,
                Name = name,
                Category = finalCategory,
                SourceExe = row.FullPath,
                SourceRoot = sourceRoot,
                CopyFolder = true,
                ShowOnDesktop = row.Desktop,
                ShowInStartMenu = row.StartMenu,
                DesktopFolder = folderName is not null && keepSubfolders
                    ? MirroredFolder(folderName, sourceRoot, row.FullPath)
                    : folderName ?? string.Empty,
            });
        }

        // Ids já são únicos (MakeId); a validação cobre nome, categoria, tamanhos de texto, lugar de exibição e pasta protegida.
        var problems = ProgramEntry.Validate(entries).Distinct().ToList();
        return problems.Count > 0 ? new IntakeResult([], problems) : new IntakeResult(entries, []);
    }

    /// <summary>Pasta da área de trabalho que espelha a subpasta do .exe dentro da pasta importada.</summary>
    private static string MirroredFolder(string desktopFolder, string sourceRoot, string exePath)
    {
        var relative = Path.GetRelativePath(sourceRoot, Path.GetDirectoryName(exePath)!);
        var segments = relative == "." ? [] : relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Níveis além do limite (profundidade ou tamanho total) ficam no último nível permitido.
        var folder = desktopFolder;
        foreach (var segment in segments)
        {
            var name = segment.Trim();
            var next = FolderPath.Normalize(FolderPath.Combine(folder, name[..Math.Min(name.Length, FolderPath.MaxSegmentLength)]));
            if (next is null)
            {
                break;
            }

            folder = next;
        }

        return folder;
    }

    private static IntakeResult Fail(string message) => new([], [message]);
}
