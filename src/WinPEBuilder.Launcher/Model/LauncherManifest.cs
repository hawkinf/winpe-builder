#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace WinPEBuilder.Launcher.Model
{
    /// <summary>Conteúdo do programs.json gravado pelo WinPE Builder (versão 1).</summary>
    [DataContract]
    public class ManifestFile
    {
        [DataMember(Name = "version")]
        public int Version { get; set; }

        [DataMember(Name = "programs")]
        public List<ProgramItem> Programs { get; set; }

        /// <summary>Posição de cada ícone da área de trabalho (opcional; vazio = arrumação automática).</summary>
        [DataMember(Name = "layout")]
        public List<LayoutEntry> Layout { get; set; }

        /// <summary>Ordem do menu Iniciar escolhida a mao: chaves "c:CATEGORIA" e "p:id" (opcional; vazio = alfabetica).</summary>
        [DataMember(Name = "menuOrder")]
        public List<string> MenuOrder { get; set; }

        /// <summary>Papel de parede (opcional; ausente = cor padrao).</summary>
        [DataMember(Name = "wallpaper")]
        public WallpaperInfo Wallpaper { get; set; }
    }

    /// <summary>Posição de um ícone na grade da área de trabalho. key = "p:&lt;id&gt;" (programa) ou "f:&lt;NOME EM MAIÚSCULAS&gt;" (pasta).</summary>
    [DataContract]
    public class LayoutEntry
    {
        [DataMember(Name = "key")]
        public string Key { get; set; }

        [DataMember(Name = "col")]
        public int Col { get; set; }

        [DataMember(Name = "row")]
        public int Row { get; set; }
    }

    [DataContract]
    public class ProgramItem : IShellProgram
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "category")]
        public string Category { get; set; }

        /// <summary>Caminho do executável relativo à pasta Arquivos (com "\").</summary>
        [DataMember(Name = "exe")]
        public string Exe { get; set; }

        [DataMember(Name = "arguments")]
        public string Arguments { get; set; }

        [DataMember(Name = "desktop")]
        public bool Desktop { get; set; }

        [DataMember(Name = "startMenu")]
        public bool StartMenu { get; set; }

        /// <summary>Nome da pasta da área de trabalho a que pertence (vazio = nenhuma). Campo opcional do manifesto v1.</summary>
        [DataMember(Name = "folder")]
        public string Folder { get; set; }

        bool IShellProgram.InStartMenu
        {
            get { return StartMenu; }
        }
    }

    /// <summary>Papel de parede: arquivo (relativo a pasta Arquivos; vazio = so cor), modo e cor de fundo.</summary>
    [DataContract]
    public class WallpaperInfo
    {
        [DataMember(Name = "file")]
        public string File { get; set; }

        [DataMember(Name = "mode")]
        public string Mode { get; set; }

        [DataMember(Name = "color")]
        public string Color { get; set; }
    }

    /// <summary>Conteudo de uma pasta da area de trabalho.</summary>
    public class FolderContent
    {
        public List<string> Subfolders { get; set; }

        public List<ProgramItem> Programs { get; set; }
    }

    /// <summary>Lê e interpreta o programs.json. Sem dependências além do .NET Framework (roda no WinPE).</summary>
    public static class ManifestReader
    {
        public const string ManifestFileName = BootContract.ManifestFileName;
        public const string FilesFolderName = BootContract.FilesFolderName;
        public const int SupportedVersion = 1;
        public const string DefaultCategory = ShellRules.DefaultCategory;

        public static ManifestFile Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("O programs.json está vazio.");
            }

            ManifestFile manifest;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(ManifestFile));
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('﻿'))))
                {
                    manifest = (ManifestFile)serializer.ReadObject(stream);
                }
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("O programs.json está corrompido: " + ex.Message, ex);
            }

            if (manifest == null || manifest.Version < 1 || manifest.Version > SupportedVersion)
            {
                throw new InvalidDataException("Versão do programs.json não suportada: " + (manifest == null ? 0 : manifest.Version));
            }

            // Descarta entradas incompletas em vez de derrubar o launcher inteiro.
            var valid = (manifest.Programs ?? new List<ProgramItem>())
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Exe))
                .ToList();
            foreach (var p in valid)
            {
                if (string.IsNullOrWhiteSpace(p.Category))
                {
                    p.Category = DefaultCategory;
                }

                if (p.Arguments == null)
                {
                    p.Arguments = string.Empty;
                }

                p.Folder = (p.Folder ?? string.Empty).Trim();
            }

            manifest.Programs = valid;
            manifest.MenuOrder = (manifest.MenuOrder ?? new List<string>()).Where(k => !string.IsNullOrEmpty(k)).ToList();
            if (manifest.Wallpaper != null)
            {
                manifest.Wallpaper.Mode = WallpaperGeometry.NormalizeMode(manifest.Wallpaper.Mode);
                manifest.Wallpaper.File = manifest.Wallpaper.File ?? string.Empty;
                System.Drawing.Color ignored;
                if (!WallpaperGeometry.TryParseColor(manifest.Wallpaper.Color, out ignored))
                {
                    manifest.Wallpaper.Color = WallpaperGeometry.DefaultColor;
                }
            }

            manifest.Layout = (manifest.Layout ?? new List<LayoutEntry>())
                .Where(l => l != null && !string.IsNullOrEmpty(l.Key) && l.Col >= 0 && l.Row >= 0)
                .ToList();
            return manifest;
        }

        public static ManifestFile Load(string manifestPath)
        {
            return Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
        }

        /// <summary>
        /// Caminho completo do executável, ou null se o caminho do manifesto tentar sair da pasta Arquivos
        /// (rooted, "..", etc.). O manifesto é só dado: nunca confiamos nele para apontar para fora.
        /// </summary>
        public static string ResolveExe(string filesRoot, ProgramItem program)
        {
            return program == null ? null : ResolveRelative(filesRoot, program.Exe);
        }

        /// <summary>Caminho completo de um arquivo relativo a pasta Arquivos, ou null se tentar sair dela.</summary>
        public static string ResolveRelative(string filesRoot, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(filesRoot) || string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }

            string root;
            string full;
            try
            {
                root = Path.GetFullPath(filesRoot).TrimEnd('\\') + "\\";
                full = Path.GetFullPath(Path.Combine(root, relativePath));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }

            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        /// <summary>
        /// Distribui os icones na grade (colunas x linhas visiveis). Quem tem posicao no layout, dentro da grade e sem
        /// conflito, fica nela; os demais vao para as celulas livres, coluna por coluna de cima para baixo.
        /// </summary>
        public static Dictionary<string, Point> PlaceIcons(IList<string> keys, IEnumerable<LayoutEntry> layout, int columns, int rows)
        {
            columns = Math.Max(1, columns);
            rows = Math.Max(1, rows);
            var byKey = new Dictionary<string, LayoutEntry>(StringComparer.Ordinal);
            foreach (var entry in layout ?? new List<LayoutEntry>())
            {
                byKey[entry.Key] = entry;
            }

            var result = new Dictionary<string, Point>(StringComparer.Ordinal);
            var occupied = new HashSet<Point>();
            foreach (var key in keys)
            {
                LayoutEntry entry;
                if (byKey.TryGetValue(key, out entry) && entry.Col < columns && entry.Row < rows && occupied.Add(new Point(entry.Col, entry.Row)))
                {
                    result[key] = new Point(entry.Col, entry.Row);
                }
            }

            foreach (var key in keys)
            {
                if (result.ContainsKey(key))
                {
                    continue;
                }

                var cell = new Point(columns - 1, rows - 1); // grade lotada: sobrepoe no canto (nunca esconde o item)
                for (var col = 0; col < columns; col++)
                {
                    var found = false;
                    for (var row = 0; row < rows; row++)
                    {
                        if (!occupied.Contains(new Point(col, row)))
                        {
                            cell = new Point(col, row);
                            found = true;
                            break;
                        }
                    }

                    if (found)
                    {
                        break;
                    }
                }

                occupied.Add(cell);
                result[key] = cell;
            }

            return result;
        }

        public static string CategoryKey(string category)
        {
            return ShellRules.CategoryKey(category);
        }

        /// <summary>
        /// Programas do menu Iniciar agrupados por categoria. A ordem vem da lista escolhida a mao (chaves "c:CATEGORIA"
        /// e "p:id"); o que nao estiver nela vem depois, em ordem alfabetica. (Regra em <see cref="ShellRules"/>.)
        /// </summary>
        public static List<KeyValuePair<string, List<ProgramItem>>> GroupForStartMenu(IEnumerable<ProgramItem> programs, IList<string> order = null)
        {
            return ShellRules.GroupForStartMenu(programs, order)
                .Select(g => new KeyValuePair<string, List<ProgramItem>>(g.Name, g.Items))
                .ToList();
        }

        public const int CellSize = 80;

        public static string ProgramKey(ProgramItem program)
        {
            return ShellRules.ProgramKey(program.Id);
        }

        public static List<string> FolderSegments(string path)
        {
            return ShellRules.FolderSegments(path);
        }

        public static string FolderTop(string path)
        {
            return ShellRules.FolderTop(path);
        }

        public static string FolderParent(string path)
        {
            return ShellRules.FolderParent(path);
        }

        public static string FolderKey(string folderPath)
        {
            return ShellRules.FolderKey(folderPath);
        }

        /// <summary>true se <paramref name="path"/> e <paramref name="folder"/> ou esta dentro dela (ignora a caixa).</summary>
        public static bool FolderContains(string folder, string path)
        {
            return ShellRules.FolderContains(folder, path);
        }

        /// <summary>Conteudo de uma pasta: subpastas diretas (caminhos completos) e programas que estao exatamente nela.</summary>
        public static FolderContent FolderContents(IEnumerable<ProgramItem> programs, string folderPath)
        {
            var content = ShellRules.FolderContents(programs, folderPath);
            return new FolderContent { Subfolders = content.Subfolders, Programs = content.Items };
        }

        /// <summary>
        /// Posição (em pixels) de cada chave que tem entrada no layout; chaves sem entrada ficam de fora. Se alguma chave
        /// pedida não tiver posição, devolve null (o chamador usa a arrumação automática para todos).
        /// </summary>
        public static Dictionary<string, Point> PixelPositions(IEnumerable<LayoutEntry> layout, IEnumerable<string> keys)
        {
            var byKey = new Dictionary<string, LayoutEntry>(StringComparer.Ordinal);
            foreach (var entry in layout)
            {
                byKey[entry.Key] = entry;
            }

            var result = new Dictionary<string, Point>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                LayoutEntry entry;
                if (!byKey.TryGetValue(key, out entry))
                {
                    return null;
                }

                result[key] = new Point(entry.Col * CellSize, entry.Row * CellSize);
            }

            return result;
        }

        public static List<ProgramItem> ForDesktop(IEnumerable<ProgramItem> programs)
        {
            return programs.Where(p => p.Desktop).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Pastas da área de trabalho: programas agrupados pelo campo folder (ordem alfabética; vazias não aparecem).</summary>
        public static List<KeyValuePair<string, List<ProgramItem>>> DesktopFolders(IEnumerable<ProgramItem> programs)
        {
            return programs
                .Where(p => FolderTop(p.Folder).Length > 0)
                .GroupBy(p => FolderKey(FolderTop(p.Folder)))
                .Select(g => new KeyValuePair<string, List<ProgramItem>>(
                    FolderTop(g.First().Folder),
                    g.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList()))
                .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Acha a pasta Arquivos: primeiro a variável %ARQUIVOS% (definida pelo startnet.cmd), depois varre as unidades
        /// C..Z procurando Arquivos\programs.json. <paramref name="fileExists"/> existe para os testes.
        /// </summary>
        public static string FindFilesRoot(string arquivosEnv, Func<string, bool> fileExists)
        {
            if (!string.IsNullOrWhiteSpace(arquivosEnv) && fileExists(Path.Combine(arquivosEnv, ManifestFileName)))
            {
                return arquivosEnv;
            }

            for (var letter = 'C'; letter <= 'Z'; letter++)
            {
                var candidate = letter + ":\\" + FilesFolderName;
                if (fileExists(Path.Combine(candidate, ManifestFileName)))
                {
                    return candidate;
                }
            }

            return null;
        }
    }
}
