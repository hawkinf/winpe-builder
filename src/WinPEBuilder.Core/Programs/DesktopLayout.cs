using WinPEBuilder.Launcher.Model;
namespace WinPEBuilder.Core.Programs;

/// <summary>Célula da grade da área de trabalho (coluna, linha), começando em 0,0 no canto superior esquerdo.</summary>
public sealed record DesktopSlot(int Col, int Row);

/// <summary>Conteúdo de uma pasta da área de trabalho: subpastas (caminhos completos) e programas diretos.</summary>
public sealed record FolderView(string Path, IReadOnlyList<string> Subfolders, IReadOnlyList<ProgramEntry> Programs);

/// <summary>Um ícone da área de trabalho: um programa solto ou uma pasta (com os programas que ela contém).</summary>
public sealed record DesktopItem(string Key, bool IsFolder, string Label, ProgramEntry? Program, IReadOnlyList<ProgramEntry> Members);

/// <summary>
/// Grade da área de trabalho do WinPE. Tamanho de referência: tela de 1024x768 (a menor que o WinPE costuma usar),
/// descontando a barra de tarefas — assim nenhum ícone fica fora da tela em qualquer resolução maior.
/// </summary>
public static class DesktopLayoutHelper
{
    /// <summary>Lado de uma célula, em pixels (o launcher e o editor visual usam o mesmo valor).</summary>
    public const int CellSize = 80;

    public const int Columns = 12;

    public const int Rows = 9;

    /// <summary>Largura x altura de referência da tela, em pixels, e altura da barra de tarefas.</summary>
    public const int ScreenWidth = 1024;

    public const int ScreenHeight = 768;

    public const int TaskbarHeight = 42;

    public static string ProgramKey(ProgramEntry program) => ShellRules.ProgramKey(program.Id);

    /// <summary>Chave de uma pasta (pelo caminho completo; no desktop só aparecem as de primeiro nível).</summary>
    public static string FolderKey(string folderName) => FolderPath.Key(folderName);

    /// <summary>
    /// Ícones da área de trabalho na mesma ordem do launcher: pastas primeiro (alfabética), depois os programas soltos
    /// (alfabética). Um programa dentro de uma pasta só aparece como ícone solto se também marcar "área de trabalho".
    /// </summary>
    public static IReadOnlyList<DesktopItem> Items(IReadOnlyList<ProgramEntry> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var items = new List<DesktopItem>();

        var folders = programs
            .Select(p => (Program: p, Top: FolderPath.Top(FolderPath.Normalize(p.DesktopFolder))))
            .Where(x => x.Top.Length > 0)
            .GroupBy(x => FolderPath.Key(x.Top))
            .OrderBy(g => g.First().Top, comparer);
        foreach (var folder in folders)
        {
            var members = folder.Select(x => x.Program).OrderBy(p => p.Name, comparer).ToList();
            items.Add(new DesktopItem(folder.Key, true, folder.First().Top, null, members));
        }

        foreach (var program in programs.Where(p => p.ShowOnDesktop).OrderBy(p => p.Name, comparer))
        {
            items.Add(new DesktopItem(ProgramKey(program), false, program.Name, program, []));
        }

        return items;
    }

    /// <summary>Todos os caminhos de pasta existentes, inclusive os intermediários ("A/B" cria também "A"), sem repetir.</summary>
    public static IReadOnlyList<string> AllFolderPaths(IReadOnlyList<ProgramEntry> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var program in programs)
        {
            var segments = FolderPath.Segments(FolderPath.Normalize(program.DesktopFolder));
            for (var depth = 1; depth <= segments.Count; depth++)
            {
                var path = string.Join(FolderPath.Separator, segments.Take(depth));
                seen.TryAdd(FolderPath.Key(path), path);
            }
        }

        return [.. seen.Values.OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Conteúdo de uma pasta: subpastas diretas (caminhos completos) e programas que estão exatamente nela.</summary>
    public static FolderView FolderContents(IReadOnlyList<ProgramEntry> programs, string folderPath)
    {
        ArgumentNullException.ThrowIfNull(programs);
        var content = ShellRules.FolderContents(programs, folderPath);
        return new FolderView(folderPath, content.Subfolders, content.Items);
    }

    public static bool InBounds(DesktopSlot slot) =>
        slot.Col is >= 0 and < Columns && slot.Row is >= 0 and < Rows;

    /// <summary>
    /// Layout completo e consistente: mantém as posições válidas (dentro da grade, sem repetir célula), descarta chaves que
    /// não existem mais e coloca o que ficou sem posição na primeira célula livre (de cima para baixo, depois a próxima coluna).
    /// </summary>
    public static Dictionary<string, DesktopSlot> Normalize(IReadOnlyList<DesktopItem> items, IReadOnlyDictionary<string, DesktopSlot>? layout)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = new Dictionary<string, DesktopSlot>(StringComparer.Ordinal);
        var occupied = new HashSet<DesktopSlot>();

        foreach (var item in items)
        {
            if (layout is not null && layout.TryGetValue(item.Key, out var slot) && InBounds(slot) && occupied.Add(slot))
            {
                result[item.Key] = slot;
            }
        }

        foreach (var item in items)
        {
            if (result.ContainsKey(item.Key))
            {
                continue;
            }

            var free = FirstFree(occupied) ?? new DesktopSlot(Columns - 1, Rows - 1); // grade lotada: sobrepõe no canto (não perde o item)
            occupied.Add(free);
            result[item.Key] = free;
        }

        return result;
    }

    /// <summary>Primeira célula livre (coluna por coluna, de cima para baixo), ou null se a grade estiver cheia.</summary>
    public static DesktopSlot? FirstFree(ISet<DesktopSlot> occupied)
    {
        for (var col = 0; col < Columns; col++)
        {
            for (var row = 0; row < Rows; row++)
            {
                var slot = new DesktopSlot(col, row);
                if (!occupied.Contains(slot))
                {
                    return slot;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Posição de TODOS os ícones segundo o modo escolhido (descarta posições manuais). Sempre devolve uma posição por item;
    /// se a grade lotar, os que sobram vão para a última célula (como em <see cref="Normalize"/>).
    /// </summary>
    public static Dictionary<string, DesktopSlot> Arrange(IReadOnlyList<DesktopItem> items, ArrangeMode mode)
    {
        ArgumentNullException.ThrowIfNull(items);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var result = new Dictionary<string, DesktopSlot>();
        var last = new DesktopSlot(Columns - 1, Rows - 1);
        switch (mode)
        {
            case ArrangeMode.NameByColumns:
                return Normalize(items, new Dictionary<string, DesktopSlot>());

            case ArrangeMode.NameByRows:
                {
                    var index = 0;
                    foreach (var item in items)
                    {
                        result[item.Key] = index < Columns * Rows ? new DesktopSlot(index % Columns, index / Columns) : last;
                        index++;
                    }

                    return result;
                }

            case ArrangeMode.CategoryByColumns:
                {
                    var ordered = items
                        .OrderBy(i => i.IsFolder ? 0 : 1)
                        .ThenBy(i => i.IsFolder ? string.Empty : (i.Program?.Category ?? string.Empty), comparer)
                        .ThenBy(i => i.Label, comparer)
                        .ToList();
                    var col = 0;
                    var row = 0;
                    string? previous = null;
                    foreach (var item in ordered)
                    {
                        var group = item.IsFolder ? string.Empty : "p:" + (item.Program?.Category ?? string.Empty).Trim().ToUpperInvariant();
                        if (previous is not null && group != previous && row > 0)
                        {
                            col++;
                            row = 0;
                        }

                        previous = group;
                        if (col >= Columns)
                        {
                            result[item.Key] = last;
                            continue;
                        }

                        result[item.Key] = new DesktopSlot(col, row);
                        row++;
                        if (row >= Rows)
                        {
                            row = 0;
                            col++;
                        }
                    }

                    return result;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Modo de arrumação desconhecido.");
        }
    }

    /// <summary>Célula sob um ponto (em pixels, relativo ao canto da área de ícones), limitada à grade.</summary>
    public static DesktopSlot SlotAt(double x, double y) => new(
        Math.Clamp((int)Math.Floor(x / CellSize), 0, Columns - 1),
        Math.Clamp((int)Math.Floor(y / CellSize), 0, Rows - 1));
}

/// <summary>Como arrumar todos os ícones da área de trabalho de uma vez.</summary>
public enum ArrangeMode
{
    /// <summary>Pastas primeiro e depois os programas, em ordem alfabética, preenchendo coluna por coluna (o padrão).</summary>
    NameByColumns,

    /// <summary>A mesma ordem alfabética, preenchendo linha por linha (da esquerda para a direita).</summary>
    NameByRows,

    /// <summary>Pastas primeiro; os programas agrupados por categoria (cada categoria começa numa coluna nova), alfabética dentro.</summary>
    CategoryByColumns,
}

/// <summary>Grupo do menu Iniciar: categoria (nome como o usuário digitou na primeira ocorrência) e seus programas, já na ordem final.</summary>
public sealed record StartMenuGroup(string Category, IReadOnlyList<ProgramEntry> Programs)
{
    public string Key => StartMenuModel.CategoryKey(Category);
}

/// <summary>
/// Menu Iniciar: só quem marcou "menu Iniciar", agrupado por categoria. A ordem é a escolhida à mão (lista de chaves
/// "c:CATEGORIA" e "p:id"); o que não estiver na lista vem depois, em ordem alfabética.
/// </summary>
public static class StartMenuModel
{
    public static string CategoryKey(string? category) => ShellRules.CategoryKey(category);

    public static IReadOnlyList<StartMenuGroup> Build(IReadOnlyList<ProgramEntry> programs, IReadOnlyList<string>? order = null)
    {
        ArgumentNullException.ThrowIfNull(programs);
        return ShellRules.GroupForStartMenu(programs, order is null ? null : [.. order])
            .Select(g => new StartMenuGroup(g.Name, g.Items))
            .ToList();
    }

    /// <summary>Lista completa e explícita (todas as categorias e programas atuais, na ordem final) para gravar.</summary>
    public static IReadOnlyList<string> Flatten(IReadOnlyList<StartMenuGroup> groups)
    {
        var list = new List<string>();
        foreach (var group in groups)
        {
            list.Add(group.Key);
            list.AddRange(group.Programs.Select(DesktopLayoutHelper.ProgramKey));
        }

        return list;
    }
}
