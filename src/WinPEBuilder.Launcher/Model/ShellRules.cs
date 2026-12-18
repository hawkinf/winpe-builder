#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace WinPEBuilder.Launcher.Model
{
    /// <summary>
    /// O que as regras da área de trabalho/menu Iniciar precisam saber de um programa. Dois adapters reais: <c>ProgramEntry</c>
    /// (Core, o que o usuário edita) e <c>ProgramItem</c> (launcher, o que lê do programs.json).
    /// </summary>
    public interface IShellProgram
    {
        string Id { get; }

        string Name { get; }

        string Category { get; }

        /// <summary>Caminho da pasta da área de trabalho ("A/B"); vazio = nenhuma. Já normalizado quando o adapter sabe como.</summary>
        string Folder { get; }

        bool InStartMenu { get; }
    }

    /// <summary>Um grupo do menu Iniciar: chave ("c:CATEGORIA"), nome como o usuário digitou e os itens na ordem final.</summary>
    public sealed class ShellGroup<T>
    {
        public string Key { get; set; }

        public string Name { get; set; }

        public List<T> Items { get; set; }
    }

    /// <summary>Conteúdo direto de uma pasta: subpastas (caminhos completos) e itens que estão exatamente nela.</summary>
    public sealed class ShellFolderContent<T>
    {
        public List<string> Subfolders { get; set; }

        public List<T> Items { get; set; }
    }

    /// <summary>
    /// Regras de pasta, categoria e menu Iniciar. FONTE ÚNICA: este arquivo é compilado no Core (editor visual, programs.json) e no
    /// launcher (WinPE), então o editor e o WinPE nunca divergem. Precisa compilar em C# para .NET Framework 4.8 (sem recursos novos
    /// de runtime) e com nullable desligado.
    /// </summary>
    public static class ShellRules
    {
        public const string DefaultCategory = "Programas";

        public const char FolderSeparator = '/';

        /// <summary>Níveis de um caminho de pasta ("A / B/" vira A, B): separador "/", sem espaços nas pontas e sem níveis vazios.</summary>
        public static List<string> FolderSegments(string path)
        {
            return (path ?? string.Empty).Split(FolderSeparator).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        public static string FolderTop(string path)
        {
            var segments = FolderSegments(path);
            return segments.Count == 0 ? string.Empty : segments[0];
        }

        public static string FolderParent(string path)
        {
            var segments = FolderSegments(path);
            return segments.Count <= 1 ? string.Empty : string.Join(FolderSeparator.ToString(), segments.Take(segments.Count - 1));
        }

        /// <summary>Chave estável da pasta (caixa e espaços não importam): "f:FERRAMENTAS/DISCOS".</summary>
        public static string FolderKey(string folderPath)
        {
            return "f:" + string.Join(FolderSeparator.ToString(), FolderSegments(folderPath)).ToUpperInvariant();
        }

        /// <summary>true se <paramref name="path"/> é <paramref name="folder"/> ou está dentro dela (ignora a caixa).</summary>
        public static bool FolderContains(string folder, string path)
        {
            var f = FolderSegments(folder);
            var p = FolderSegments(path);
            if (f.Count == 0 || p.Count < f.Count)
            {
                return false;
            }

            for (var i = 0; i < f.Count; i++)
            {
                if (!string.Equals(f[i], p[i], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        public static string ProgramKey(string id)
        {
            return "p:" + id;
        }

        public static string CategoryKey(string category)
        {
            return "c:" + CategoryName(category).ToUpperInvariant();
        }

        /// <summary>Nome da categoria como será mostrado: vazio vira a categoria padrão; espaços nas pontas saem.</summary>
        public static string CategoryName(string category)
        {
            return string.IsNullOrWhiteSpace(category) ? DefaultCategory : category.Trim();
        }

        /// <summary>
        /// Conteúdo de uma pasta: subpastas diretas (caminhos completos, em ordem alfabética) e itens que estão exatamente nela
        /// (em ordem alfabética pelo nome).
        /// </summary>
        public static ShellFolderContent<T> FolderContents<T>(IEnumerable<T> programs, string folderPath) where T : IShellProgram
        {
            var depth = FolderSegments(folderPath).Count;
            var subfolders = new Dictionary<string, string>(StringComparer.Ordinal);
            var direct = new List<T>();
            foreach (var program in programs)
            {
                if (!FolderContains(folderPath, program.Folder))
                {
                    continue;
                }

                var segments = FolderSegments(program.Folder);
                if (segments.Count == depth)
                {
                    direct.Add(program);
                }
                else
                {
                    var sub = string.Join(FolderSeparator.ToString(), segments.Take(depth + 1));
                    var key = FolderKey(sub);
                    if (!subfolders.ContainsKey(key))
                    {
                        subfolders[key] = sub;
                    }
                }
            }

            return new ShellFolderContent<T>
            {
                Subfolders = subfolders.Values.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Items = direct.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            };
        }

        /// <summary>
        /// Programas do menu Iniciar agrupados por categoria. A ordem vem da lista escolhida à mão (chaves "c:CATEGORIA" e "p:id");
        /// o que não estiver nela vem depois, em ordem alfabética.
        /// </summary>
        public static List<ShellGroup<T>> GroupForStartMenu<T>(IEnumerable<T> programs, IList<string> order = null) where T : IShellProgram
        {
            var position = new Dictionary<string, int>(StringComparer.Ordinal);
            if (order != null)
            {
                for (var i = 0; i < order.Count; i++)
                {
                    if (!position.ContainsKey(order[i]))
                    {
                        position[order[i]] = i;
                    }
                }
            }

            Func<string, int> pos = key =>
            {
                int index;
                return position.TryGetValue(key, out index) ? index : int.MaxValue;
            };

            return programs
                .Where(p => p.InStartMenu)
                .GroupBy(p => CategoryKey(p.Category))
                .Select(g => new ShellGroup<T>
                {
                    Key = g.Key,
                    Name = CategoryName(g.First().Category),
                    Items = g.OrderBy(p => pos(ProgramKey(p.Id))).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                })
                .OrderBy(g => pos(g.Key))
                .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }
}
