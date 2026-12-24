using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DockHub;

public class Game
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string OriginalName { get; set; } = ""; // linha abaixo do nome, igual ao relatório Software
    public string ExePath { get; set; } = "";
    public string RecompFolderPath { get; set; } = ""; // pasta do recomp selecionada no Editar (tamanho/reescanear mandam nela, não na subpasta do exe)
    public string SavePath { get; set; } = "";
    public string CoverPath { get; set; } = "";   // arquivo do usuário ou "asset:nome.jpg"
    public string LastPlayed { get; set; } = "";
    public string GithubRepo { get; set; } = "";        // "owner/repo" ou URL do GitHub
    public string InstalledVersion { get; set; } = "";  // versão do RECOMP instalada (comparada ao GitHub)
    public string GameVersion { get; set; } = "";       // versão do JOGO original, separada, nunca comparada
    public string LatestTag { get; set; } = "";         // última release vista no GitHub
    public string LatestName { get; set; } = "";
    public string LatestNotes { get; set; } = "";
    public string LatestDate { get; set; } = "";
    public string LatestPageUrl { get; set; } = "";
    public string LatestAssetUrl { get; set; } = "";
    public string LatestAssetName { get; set; } = "";
    public long LatestAssetSize { get; set; }      // tamanho do zip da release (aba Download)
    public string LatestAssetDigest { get; set; } = ""; // sha256 do asset, quando a API manda
    public string LastChecked { get; set; } = "";
    public bool Favorite { get; set; }
    public long PlaySeconds { get; set; }
    public string LaunchArgs { get; set; } = "";
    public long FolderSizeBytes { get; set; }            // tamanho da pasta do RECOMP selecionada, medido ao escanear/abrir a ficha
    public string IgnoredVersion { get; set; } = "";  // tag que o usuário mandou ignorar
    public string PinnedVersion { get; set; } = "";   // versão fixada: não sinaliza acima dela

    // Sem jogo instalado não há atualização: há download. Selo de
    // atualização só com executável ligado ou versão instalada conhecida.
    public bool HasUpdate =>
        (!string.IsNullOrWhiteSpace(ExePath) || !string.IsNullOrWhiteSpace(InstalledVersion)) &&
        !string.IsNullOrWhiteSpace(LatestTag) &&
        GitHub.CompareVersions(LatestTag, IgnoredVersion) != 0 &&
        (string.IsNullOrWhiteSpace(PinnedVersion) || GitHub.CompareVersions(LatestTag, PinnedVersion) <= 0) &&
        (string.IsNullOrWhiteSpace(InstalledVersion) || GitHub.IsNewer(LatestTag, InstalledVersion));
}

public static class Store
{
    // Pasta do launcher: onde o .exe está (instalado ou portátil), com
    // Jogos/, Backups/ e Dados/ dentro dela. Se não der pra escrever ali
    // (ex.: Program Files), cai para %LocalAppData%\DockHub.
    static string? _home;
    public static string Home => _home ??= ResolveHome();
    static string ResolveHome()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var candidate in new[] { baseDir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub") })
        {
            try { EnsureStructure(candidate); return candidate; } catch { }
        }
        return baseDir;
    }
    public static void EnsureStructure(string home)
    {
        Directory.CreateDirectory(Path.Combine(home, "Jogos"));
        // Pasta Recomp com R maiúsculo: renomeia a antiga "recomp"
        // (renomear só a caixa no Windows passa por nome temporário).
        try
        {
            var recompDir = Path.Combine(home, "Recomp");
            var actual = Directory.GetDirectories(home)
                .FirstOrDefault(d => Path.GetFileName(d).Equals("recomp", StringComparison.OrdinalIgnoreCase));
            if (actual != null && Path.GetFileName(actual) != "Recomp")
            {
                var tmp = Path.Combine(home, ".recomp-renomeando");
                if (!Directory.Exists(tmp)) { Directory.Move(actual, tmp); Directory.Move(tmp, recompDir); }
            }
        }
        catch { }
        Directory.CreateDirectory(Path.Combine(home, "Recomp"));
        Directory.CreateDirectory(Path.Combine(home, "Backups"));
        Directory.CreateDirectory(Path.Combine(home, "Dados"));
        // teste de escrita
        var probe = Path.Combine(home, "Dados", ".escrita-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllText(probe, "ok"); File.Delete(probe);
    }
    public static string GamesRoot => Path.Combine(Home, "Jogos");
    // Raiz dos downloads: pasta "Recomp" na raiz do DockHub, ao lado
    // de Jogos/Backups/Dados. Cada recomp extraído mora numa subpasta
    // com o nome do jogo (Recomp\<jogo>) pra os 7 não se misturarem;
    // o "Abrir pasta recomp" da aba Download leva direto pra esta raiz.
    public static string RecompRoot => Path.Combine(Home, "Recomp");
    public static string BackupRoot => Path.Combine(Home, "Backups");
    public static string Root => Path.Combine(Home, "Dados");
    public static string JsonPath => Path.Combine(Root, "biblioteca.json");
    public static string SettingsPath => Path.Combine(Root, "config.json");
    // Pastas das versões anteriores (nome antigo), para migração sem perda.
    public static string[] LegacyHomes => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LauncherRecomps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LauncherRecomps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LauncherRecomps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Dockhub"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dockhub"),
    };

    public static string SanitizeFolder(string name)
    {
        var clean = string.Join("", (name ?? "").Select(c =>
            Path.GetInvalidFileNameChars().Contains(c) || "<>:\"/\\|?*".Contains(c) ? '-' : c)).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(clean) ? "Jogo" : clean;
    }
    // Pasta em Jogos\ leva o nome do jogo original, não do recomp
    // (ex.: "The Legend of Zelda Breath of the Wild").
    public static string FolderName(Game g) =>
        SanitizeFolder((string.IsNullOrWhiteSpace(g.OriginalName) ? g.Name : g.OriginalName).Replace(": ", " "));
    public static string GameFolder(Game g) => Path.Combine(GamesRoot, FolderName(g));
    // Pasta do recomp que manda no tamanho/reescanear/abrir pasta:
    // a selecionada no Editar fica guardada (RecompFolderPath) — o
    // executável pode morar numa subpasta dela (Longshot: exe numa
    // subpasta e ROM/assets na pasta-mãe; medir só a do exe marcava
    // 2,8 MB em vez da pasta inteira). Registro antigo sem o campo:
    // exe dentro de Jogos\<jogo> usa essa raiz; senão sobe até o
    // ancestral com nome do recomp/jogo (Longshot/Ocarina of Time).
    public static string RecompFolder(Game g)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(g.RecompFolderPath) && Directory.Exists(g.RecompFolderPath.Trim()))
                return Path.GetFullPath(g.RecompFolderPath.Trim());
            var exeDir = Path.GetDirectoryName(g.ExePath);
            if (string.IsNullOrWhiteSpace(exeDir)) return GameFolder(g);
            exeDir = Path.GetFullPath(exeDir);
            bool SameOrInside(string root)
            {
                root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(exeDir, root, StringComparison.OrdinalIgnoreCase) ||
                       exeDir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            foreach (var root in new[] { Path.Combine(RecompRoot, FolderName(g)), GameFolder(g), Path.Combine(GamesRoot, SanitizeFolder(g.Name)) })
                if (SameOrInside(root)) return Path.GetFullPath(root);
            string Squash(string? v) => string.Join("", Normalize(v).Where(char.IsLetterOrDigit));
            var originalKeys = new List<string> { Squash(g.OriginalName), Squash(FolderName(g)) };
            // Nome curto da pasta do jogo ("Zelda Ocarina", "Zelda
            // TotK", "Zelda BotW") também é a raiz do recomp.
            var shortOriginalKeys = new List<string>();
            var recompKeys = new List<string> { Squash(g.Name) };
            if (KnownRecompFor(g) is { } known)
            {
                recompKeys.Add(Squash(known));
                if (OriginalNames.TryGetValue(known, out var orig)) originalKeys.Add(Squash(orig));
                foreach (var (recomp, knownKeys) in KnownKeys)
                    if (recomp == known) recompKeys.AddRange(knownKeys);
                shortOriginalKeys.AddRange(known switch
                {
                    "Longshot" => new[] { "ocarina" },
                    "Savage Wind Recomp" => new[] { "botw", "breathofthewild" },
                    "TotK Recomp" => new[] { "totk", "tearsofthekingdom" },
                    "MKW Recomp" => new[] { "mariokart" },
                    _ => Array.Empty<string>(),
                });
            }
            originalKeys = originalKeys.Where(k => k.Length >= 5).Distinct().ToList();
            recompKeys = recompKeys.Where(k => k.Length >= 5).Distinct().ToList();
            string? best = null;
            int climbed = 0;
            for (var d = new DirectoryInfo(exeDir); d != null && d.Parent != null && climbed < 5; d = d.Parent, climbed++)
            {
                var leaf = Squash(d.Name);
                if (leaf is "jogos" or "games" or "recomp" or "recomps" or "downloads") break;
                // Pasta com nome do jogo original é a raiz selecionada:
                // para nela (não sobe pra ancestral que só cita o recomp).
                // Nome curto só vale acima da subpasta do exe: ela pode
                // se chamar "Longshot"/"TotK" e não ser a raiz.
                if (originalKeys.Any(k => leaf.Contains(k))) return d.FullName;
                if (climbed > 0 && shortOriginalKeys.Any(k => leaf.Contains(k))) return d.FullName;
                // Nome do recomp: fica a primeira subindo (a mais perto
                // do exe); só continua pra achar a do jogo original.
                if (best == null && recompKeys.Any(k => leaf.Contains(k))) best = d.FullName;
            }
            return best ?? exeDir;
        }
        catch { return Path.GetDirectoryName(g.ExePath) ?? GameFolder(g); }
    }
    // Título sempre o nome oficial do jogo; recomp só na descrição.
    public static string DisplayTitle(Game g) => string.IsNullOrWhiteSpace(g.OriginalName) ? g.Name : g.OriginalName;
    public static string RecompLabel(Game g) =>
        string.IsNullOrWhiteSpace(g.OriginalName) || Normalize(g.OriginalName) == Normalize(g.Name) ? "Recomp" : g.Name;
    // Editar jogo: o campo Nome mostra SEMPRE o nome oficial do jogo,
    // nunca o do recomp (ex.: "The Legend of Zelda: Tears of the
    // Kingdom", não "TotK Recomp") — mesmo se o registro antigo estiver
    // sem nome original gravado. Salvar grava no nome oficial e preserva
    // o nome do recomp, que continua só na descrição.
    public static string EditName(Game g) =>
        KnownRecompFor(g) is { } known && OriginalNames.TryGetValue(known, out var official)
            ? official : DisplayTitle(g);
    public static void ApplyEditedName(Game g, string? typed, bool isNew = false)
    {
        var name = typed?.Trim() ?? "";
        if (name.Length == 0) return;
        var known = KnownRecompFor(g);
        if (known == null)
            foreach (var (recomp, official) in OriginalNames)
                if (Normalize(recomp) == Normalize(name) || Normalize(official) == Normalize(name) ||
                    Normalize(official.Replace(": ", " ")) == Normalize(name))
                { known = recomp; break; }
        if (known != null) g.Name = known;
        if (isNew && known == null) { g.Name = name; g.OriginalName = ""; return; }
        if (string.IsNullOrWhiteSpace(g.Name)) g.Name = name;
        g.OriginalName = name;
    }
    // Cria a pasta do nome original e renomeia a antiga (nome do recomp)
    // sem perder arquivos: move se o destino não existe; se os dois
    // existem, copia o que falta e mantém a antiga intacta. Caminhos da
    // biblioteca que apontavam pra pasta antiga são atualizados.
    // Devolve true se algum caminho mudou (pra regravar a biblioteca).
    public static bool EnsureGameFolders(IEnumerable<Game> games)
    {
        EnsureStructure(Home);
        bool changed = false;
        foreach (var g in games)
        {
            var target = GameFolder(g);
            var legacy = Path.Combine(GamesRoot, SanitizeFolder(g.Name));
            try
            {
                if (!string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                {
                    if (!Directory.Exists(target)) Directory.Move(legacy, target);
                    else { CopyMissing(legacy, target); RemoveMigratedFolder(legacy, target); }
                    string Remap(string path) =>
                        !string.IsNullOrWhiteSpace(path) && !path.StartsWith("asset:") &&
                        (string.Equals(path, legacy, StringComparison.OrdinalIgnoreCase) ||
                         path.StartsWith(legacy + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        ? target + path[legacy.Length..] : path;
                    // Remapeia TODOS os jogos que apontavam pra pasta
                    // antiga, não só o dono dela.
                    foreach (var other in games)
                    {
                        var exe = Remap(other.ExePath); var save = Remap(other.SavePath); var cover = Remap(other.CoverPath);
                        var recompFolder = Remap(other.RecompFolderPath);
                        if (exe != other.ExePath || save != other.SavePath || cover != other.CoverPath || recompFolder != other.RecompFolderPath)
                        { other.ExePath = exe; other.SavePath = save; other.CoverPath = cover; other.RecompFolderPath = recompFolder; changed = true; }
                    }
                }
            }
            catch { /* renomear nunca derruba a abertura */ }
            try { Directory.CreateDirectory(target); } catch { }
        }
        // Varredura: pasta antiga com nome de recomp só sai se estiver
        // 100% vazia; com qualquer arquivo dentro, fica intacta.
        foreach (var (recomp, original) in OriginalNames)
        {
            try
            {
                var legacy = Path.Combine(GamesRoot, SanitizeFolder(recomp));
                var target = Path.Combine(GamesRoot, SanitizeFolder(original.Replace(": ", " ")));
                if (string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(legacy) && Directory.Exists(target)) RemoveMigratedFolder(legacy, target);
            }
            catch { }
        }
        return changed;
    }
    // GARANTIA: atualização/abertura nunca apaga arquivo dentro de
    // Jogos/, Backups/ ou Dados/. A pasta antiga de recomp só sai se
    // estiver 100% vazia (nenhum arquivo, em nenhum nível); tendo
    // qualquer arquivo — mesmo duplicado na pasta original — fica
    // intacta pra sempre. Quem apaga é só o usuário, na mão.
    public static void RemoveMigratedFolder(string legacy, string target)
    {
        try
        {
            if (Directory.GetFiles(legacy, "*", SearchOption.AllDirectories).Length > 0) return;
            Directory.Delete(legacy, true); // só subpastas vazias
        }
        catch { }
    }
    // Migração das versões anteriores (LauncherRecomps em Documentos,
    // %LocalAppData% ou %AppData%): copia biblioteca/config, Jogos/ e
    // Backups/ para a pasta nova sem sobrescrever nada e sem apagar a
    // antiga — biblioteca e backups não se perdem na renomeação.

    // Limpeza segura da pasta Dados, toda abertura: marcador antigo,
    // temporários e .bak/.corrompido velhos só saem quando o arquivo
    // principal existe e está íntegro — recuperação recente fica.
    public static void CleanDados()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var name in new[] { ".migrou-legado", ".escrita" })
                try { File.Delete(Path.Combine(Root, name)); } catch { }
            var limit = DateTime.Now.AddDays(-30);
            foreach (var f in Directory.GetFiles(Root))
            {
                try
                {
                    var name = Path.GetFileName(f);
                    bool tmp = name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
                    bool bak = name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase);
                    bool corrompido = name.Contains(".corrompido-");
                    if (!tmp && !bak && !corrompido) continue;
                    if (File.GetLastWriteTime(f) > limit && !tmp) continue;
                    if (tmp && File.GetLastWriteTime(f) > DateTime.Now.AddDays(-1)) continue;
                    if (bak)
                    {
                        var main = f[..^4];
                        if (!File.Exists(main)) continue;
                        try { using var doc = JsonDocument.Parse(File.ReadAllText(main)); }
                        catch { continue; } // principal ruim: .bak fica pra recuperar
                    }
                    File.Delete(f);
                }
                catch { }
            }
        }
        catch { }
    }
    public static void MigrateLegacy()
    {
        try
        {
            EnsureStructure(Home);
            var marker = Path.Combine(Root, ".migrou-legado");
            var cfg = LoadSettings();
            if (cfg.MigratedLegacy || File.Exists(marker))
            {
                if (!cfg.MigratedLegacy) { cfg.MigratedLegacy = true; SaveSettings(cfg); }
                try { File.Delete(marker); } catch { }
                return;
            }
            foreach (var legacy in LegacyHomes)
            {
                if (!Directory.Exists(legacy)) continue;
                if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(Home), StringComparison.OrdinalIgnoreCase)) continue;
                // biblioteca/config: em Dados/ (instalado) ou na raiz (versão antiga %AppData%)
                foreach (var f in new[] { "biblioteca.json", "config.json" })
                {
                    var dst = Path.Combine(Root, f);
                    foreach (var src in new[] { Path.Combine(legacy, "Dados", f), Path.Combine(legacy, f) })
                        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst);
                }
                var oldGames = Path.Combine(legacy, "Jogos");
                if (Directory.Exists(oldGames)) CopyMissing(oldGames, GamesRoot);
                var oldBackups = Path.Combine(legacy, "Backups");
                if (Directory.Exists(oldBackups)) CopyMissing(oldBackups, BackupRoot);
            }
            // Só marca depois de copiar tudo: falha no meio tenta de
            // novo na próxima abertura, sem perder a migração.
            // Relê a config: se a antiga foi copiada agora, marca nela
            // sem sobrescrever as preferências migradas com padrões.
            cfg = LoadSettings();
            cfg.MigratedLegacy = true; SaveSettings(cfg);
            try { File.Delete(marker); } catch { }
        }
        catch { }
    }
    static void CopyMissing(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            var target = Path.Combine(dst, Path.GetFileName(f));
            if (!File.Exists(target)) File.Copy(f, target);
        }
        foreach (var d in Directory.GetDirectories(src))
        {
            try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
            CopyMissing(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }
    // Identifica a versão instalada pelo executável/pasta, nesta ordem:
    // metadados do .exe, nome do .exe ancorado, arquivos de versão da
    // pasta (e da pasta pai, p/ exe em subpasta tipo bin/), nome da
    // pasta ancorado, changelog/release versionado e metadados da DLL
    // principal. Readme genérico nunca entra (falso-positivo clássico).
    // Null = não deu pra identificar.
    public static string? DetectInstalledVersion(Game g)
    {
        if (string.IsNullOrWhiteSpace(g.ExePath) || !File.Exists(g.ExePath)) return null;
        var dir = Path.GetDirectoryName(g.ExePath) ?? "";
        // Bloodborne: bbport-files.json ao lado do exe é a fonte
        // oficial da versão do pacote ({"version":"1.9.9",...}).
        // README/log/config podem ser de versão antiga e as strings
        // do exe (PyInstaller) nem sempre trazem a tag em claro.
        var fromManifest = VersionFromBbportManifest(dir)
            ?? VersionFromBbportManifest(Path.GetDirectoryName(dir));
        if (fromManifest != null) return fromManifest;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(g.ExePath);
            var fromExe = CleanVersion(info.ProductVersion) ?? CleanVersion(info.FileVersion);
            if (fromExe != null && fromExe != "1.0.0.0" && fromExe != "1.0.0" && fromExe != "1.0") return fromExe;
        }
        catch { }
        var fromName = AnchoredVersion(Path.GetFileNameWithoutExtension(g.ExePath));
        if (fromName != null) return fromName;
        // Bloodborne.exe/mkw.exe: nome e metadados sem versão, mas a
        // tag da release vai embutida nas strings do executável
        // (ex.: "windows-v1.9.9", "mkw-recomp 0.1.25").
        var fromStrings = VersionFromExeStrings(g.ExePath);
        if (fromStrings != null) return fromStrings;
        return DetectVersionInFolder(dir, Path.GetFileNameWithoutExtension(g.ExePath));
    }
    // Versão só pela pasta (sem precisar do exe): serve quando ele
    // aponta a pasta do recomp no Editar e o exe ainda não foi achado.
    public static string? DetectVersionInFolder(string? folder, string? exeBaseName = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        // Pasta do exe + até 2 pais (exe em bin/, win64/ etc.).
        var dirs = new List<string>();
        for (var d = new DirectoryInfo(folder); d != null && dirs.Count < 3; d = d.Parent)
            dirs.Add(d.FullName);
        // 0) Bloodborne: manifesto do pacote na pasta escolhida, numa
        // subpasta imediata (zip extraído: bbport-windows\) ou num pai.
        foreach (var d in dirs)
        {
            var v = VersionFromBbportManifest(d);
            if (v != null) return v;
        }
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dirs[0]).Take(80))
            {
                // Só subpasta que é o pacote do Bloodborne (não pega
                // manifesto de outro jogo ao apontar a pasta Jogos\).
                var subName = new DirectoryInfo(sub).Name;
                if (!Regex.IsMatch(subName, "(?i)bbport|bloodborne") &&
                    !File.Exists(Path.Combine(sub, "Bloodborne.exe"))) continue;
                var v = VersionFromBbportManifest(sub);
                if (v != null) return v;
            }
        }
        catch { }
        // 1) Arquivo de versão dedicado em qualquer nível.
        foreach (var d in dirs)
            foreach (var n in new[] { "bbport-files.json", "version.txt", "VERSION.txt", "VERSION", "version.json", "build-version.txt", "build_version.txt" })
            {
                var f = Path.Combine(d, n);
                if (!File.Exists(f)) continue;
                var v = VersionFromFile(f);
                if (v != null) return v;
            }
        // 2) Nome da pasta ancorado (ex.: "TotK Recomp v0.5.2",
        // "mkw-recomp-0.1.25-windows-x64" — sufixos de plataforma em
        // cadeia, que era o que quebrava o Mario Kart World).
        foreach (var d in dirs)
        {
            var v = AnchoredVersion(new DirectoryInfo(d).Name);
            if (v != null) return v;
        }
        // 2b) Subpasta versionada dentro da pasta escolhida (zip
        // extraído dentro de Jogos\<jogo>\): só nome com "recomp" ou
        // sufixo de plataforma, pra pasta do dump (ex.: "1.8.0") não
        // virar versão do recomp.
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dirs[0]).Take(300))
            {
                var name = new DirectoryInfo(sub).Name;
                if (!Regex.IsMatch(name, "(?i)recomp|windows|win64|x64|noavx2")) continue;
                var v = AnchoredVersion(name);
                if (v != null) return v;
            }
        }
        catch { }
        // 3) Changelog/release/build versionado no topo da pasta do
        // exe — pelo nome ou pelo conteúdo (CHANGELOG.md com a
        // versão da release no título, como o do mkw-recomp).
        try
        {
            foreach (var f in Directory.EnumerateFiles(dirs[0]).Take(300))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (!Regex.IsMatch(name, "(?i)changelog|release|version|build")) continue;
                var v = AnchoredVersion(name) ?? (Regex.IsMatch(name, "(?i)^(?:changelog|release|version|build)[-_ ]") ? CleanVersion(name) : null)
                        ?? VersionFromChangelog(f);
                if (v != null) return v;
            }
        }
        catch { }
        // 3b) Arquivo do pacote esquecido na pasta (o .zip da
        // release, ex.: "mkw-recomp-0.1.25-windows-x64.zip").
        try
        {
            foreach (var f in Directory.EnumerateFiles(dirs[0]).Take(300))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (!name.Contains("recomp", StringComparison.OrdinalIgnoreCase)) continue;
                var v = AnchoredVersion(name);
                if (v != null) return v;
            }
        }
        catch { }
        // 3c) Log/config do recomp (mkw.exe não traz versão no nome
        // nem nos metadados): banner do logs/*.log citando o recomp
        // e a versão, ou chave de versão no .ini/.cfg da pasta.
        try
        {
            var texts = new List<string>();
            // Raiz do pacote primeiro; logs e user\ por último, porque
            // log/config antigo pode citar a versão anterior. A versão
            // do dump (1.09, 2 partes) nunca casa com o padrão de 3+.
            foreach (var sub in new[] { dirs[0], Path.Combine(dirs[0], "logs"), Path.Combine(dirs[0], "user") })
            {
                if (!Directory.Exists(sub)) continue;
                foreach (var pat in new[] { "*.ini", "*.cfg", "*.json", "*.txt", "*.md", "*.log" })
                    texts.AddRange(Directory.EnumerateFiles(sub, pat).Take(50));
            }
            foreach (var f in texts)
            {
                var v = VersionFromLogOrConfig(f);
                if (v != null) return v;
            }
        }
        catch { }
        // 4) Metadados da DLL principal (mesmo nome do exe ou *recomp*).
        try
        {
            var dlls = Directory.EnumerateFiles(dirs[0], "*.dll").Take(300)
                .Where(f =>
                {
                    var n = Path.GetFileNameWithoutExtension(f);
                    return (!string.IsNullOrWhiteSpace(exeBaseName) && exeBaseName.Length >= 3 &&
                            n.StartsWith(exeBaseName, StringComparison.OrdinalIgnoreCase)) ||
                           n.Contains("recomp", StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(f => string.Equals(Path.GetFileNameWithoutExtension(f), exeBaseName, StringComparison.OrdinalIgnoreCase));
            foreach (var dll in dlls)
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(dll);
                    var v = CleanVersion(info.ProductVersion) ?? CleanVersion(info.FileVersion);
                    if (v is "1.0.0.0" or "1.0.0" or "1.0") v = null;
                    if (v != null && v != "1.0.0" && v != "1.0") return v;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }
    static string? CleanVersion(string? v)
    {
        var m = Regex.Match(v ?? "", @"\d+(?:\.\d+){1,3}(?:[-_](?:alpha|beta|rc)\.?\d*)?", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var parts = GitHub.VersionParts(m.Value);
        if (parts.Length == 0 || parts.All(x => x == 0) || parts[0] > 99) return null;
        return m.Value.Replace('_', '-');
    }
    // Versão ancorada no fim do nome (ou nome só de versão), com
    // sufixo de plataforma opcional. Nome solto com número no meio
    // (ex.: "Jogo 2") não conta.
    static string? AnchoredVersion(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var m = Regex.Match(name.Trim(),
            @"(?i)(?:^|[-_ (])v?(\d+\.\d+(?:\.\d+){0,2}(?:[-_](?:alpha|beta|rc)\.?\d*)?)\)?(?:[-_ ](?:windows|win64|win32|x64|x86_64|x86|pc|noavx2|avx2|linux))*$");
        return m.Success ? CleanVersion(m.Groups[1].Value) : null;
    }
    // Manifesto do pacote do Bloodborne (bbport-files.json), gravado
    // pelo próprio projeto ao lado do Bloodborne.exe com a versão da
    // release. É a fonte mais confiável da pasta — vence README, log,
    // config e strings do exe.
    public static string? VersionFromBbportManifest(string? dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var f = Path.Combine(dir, "bbport-files.json");
            if (!File.Exists(f)) return null;
            var text = ReadHead(f, 16384);
            if (text == null) return null;
            var m = Regex.Match(text, @"""version""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
            return m.Success ? CleanVersion(m.Groups[1].Value) : null;
        }
        catch { return null; }
    }
    static string? VersionFromFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[Math.Min(2048, fs.Length)];
            fs.ReadExactly(buf);
            var text = Encoding.UTF8.GetString(buf);
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(text, @"""(?:version|versao|build)""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
                if (m.Success) return CleanVersion(m.Groups[1].Value);
            }
            return CleanVersion(text);
        }
        catch { return null; }
    }
    static string? ReadHead(string path, int bytes = 8192)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[Math.Min(bytes, fs.Length)];
            fs.ReadExactly(buf);
            return Encoding.UTF8.GetString(buf);
        }
        catch { return null; }
    }
    // CHANGELOG.md da release: primeira seção é a versão do pacote
    // (ex.: "## 0.1.25" ou "## [v0.1.25]").
    static string? VersionFromChangelog(string path)
    {
        var text = ReadHead(path);
        if (text == null) return null;
        var m = Regex.Match(text, @"(?m)^#{1,3}\s*\[?v?(\d+\.\d+(?:\.\d+){0,2}(?:[-_](?:alpha|beta|rc)\.?\d*)?)\]?");
        return m.Success ? CleanVersion(m.Groups[1].Value) : null;
    }
    // Banner de log citando o recomp + versão, ou chave de versão
    // explícita no .ini/.cfg. Versão do dump do jogo sozinha no log
    // não conta (precisa do "recomp"/"launcher" na mesma linha).
    static string? VersionFromLogOrConfig(string path)
    {
        var text = ReadHead(path);
        if (text == null) return null;
        var m = Regex.Match(text, @"(?i)windows-v(\d+\.\d+\.\d+(?:\.\d+)?)");
        if (m.Success) return CleanVersion(m.Groups[1].Value);
        m = Regex.Match(text,
            @"(?im)^[^\r\n]*(?:recomp|launcher|bloodborne)[^\r\n]{0,40}?v?(\d+\.\d+\.\d+(?:\.\d+)?(?:[-_](?:alpha|beta|rc)\.?\d*)?)");
        if (m.Success) return CleanVersion(m.Groups[1].Value);
        m = Regex.Match(text,
            @"(?im)^\s*(?:version|versao|installed_version|recomp_version)\s*=\s*""?v?(\d+\.\d+\.\d+(?:\.\d+)?)");
        return m.Success ? CleanVersion(m.Groups[1].Value) : null;
    }
    static readonly Dictionary<string, string?> _exeStringVersionCache = new();
    // Tag da release embutida nas strings do exe (ASCII ou UTF-16):
    // "windows-v1.9.9" (Bloodborne) ou "<nome>-recomp v0.1.25" (MKW).
    // Cache por caminho+data+tamanho: o Editar reverifica a cada tecla.
    public static string? VersionFromExeStrings(string? exePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return null;
            var info = new FileInfo(exePath);
            if (info.Length > 400_000_000) return null;
            var key = exePath + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
            lock (_exeStringVersionCache)
                if (_exeStringVersionCache.TryGetValue(key, out var hit)) return hit;
            // Streaming em blocos com overlap: exe grande não vira duas
            // strings gigantes na RAM (pico antigo de centenas de MB).
            string? found = null;
            var patterns = new[]
            {
                new Regex(@"(?i)windows-v(\d+\.\d+\.\d+(?:\.\d+)?)"),
                new Regex(@"(?i)[a-z0-9]+-recomp[ \-_]?v?(\d+\.\d+\.\d+(?:\.\d+)?)"),
            };
            using (var fs = File.OpenRead(exePath))
            {
                var buffer = new byte[1 << 20];
                var tail = Array.Empty<byte>();
                int read;
                while (found == null && (read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var chunk = new byte[tail.Length + read];
                    tail.CopyTo(chunk, 0);
                    buffer.AsSpan(0, read).CopyTo(chunk.AsSpan(tail.Length));
                    foreach (var text in new[] { Encoding.Latin1.GetString(chunk), Encoding.Unicode.GetString(chunk) })
                    {
                        foreach (var rx in patterns)
                        {
                            var m = rx.Match(text);
                            if (m.Success) { found = CleanVersion(m.Groups[1].Value); if (found != null) break; }
                        }
                        if (found != null) break;
                    }
                    int keep = Math.Min(4096, chunk.Length);
                    tail = chunk[^keep..];
                }
            }
            lock (_exeStringVersionCache)
            {
                if (_exeStringVersionCache.Count > 64) _exeStringVersionCache.Clear();
                _exeStringVersionCache[key] = found;
            }
            return found;
        }
        catch { return null; }
    }
    // Grava a versão detectada: preenche se estava vazia, sobe se a
    // detectada é maior, ou força quando o executável acabou de mudar.
    public static bool ApplyDetectedVersion(Game g, bool force = false)
    {
        var detected = DetectInstalledVersion(g);
        if (detected == null) return false;
        if (!force && !string.IsNullOrWhiteSpace(g.InstalledVersion) &&
            GitHub.CompareVersions(detected, g.InstalledVersion) <= 0) return false;
        if (string.Equals(detected, g.InstalledVersion, StringComparison.OrdinalIgnoreCase)) return false;
        g.InstalledVersion = detected;
        return true;
    }
    // Retenção de backups por jogo (regra única nas Opções: 2/5/10/20/30;
    // fixados e o protegido ficam fora da conta). Padrão 2.
    // Erro explicado em português: mensagem nossa (já em pt-BR)
    // passa direto; erro do sistema em inglês vira frase clara,
    // sem vazar "Error:"/"Access denied" na tela. Detalhe fica no log.
    public static string FriendlyError(Exception ex)
    {
        var m = (ex.Message ?? "").Trim();
        var low = m.ToLowerInvariant();
        if (low.Contains("access") && low.Contains("denied") || low.Contains("unauthorized") ||
            low.Contains("permission denied"))
            return "o Windows negou o acesso ao arquivo ou pasta";
        if (low.Contains("being used by another process") || low.Contains("sharing violation"))
            return "o arquivo está em uso por outro programa";
        if (low.Contains("could not find file") || low.Contains("file not found") ||
            low.Contains("could not find a part of the path") || low.Contains("directory not found"))
            return "arquivo ou pasta não encontrado";
        if (low.Contains("not enough space") || low.Contains("disk full") || low.Contains("no space"))
            return "sem espaço livre no disco";
        if (low.Contains("timed out") || low.Contains("timeout") || low.Contains("task was canceled"))
            return "demorou demais e foi cancelado";
        if (low.Contains("no such host") || low.Contains("name or service not known") ||
            low.Contains("connection") || low.Contains("network") || low.Contains("socket"))
            return "falha de rede — confira a internet e tente de novo";
        if (low.Contains("403") || low.Contains("429") || low.Contains("rate limit"))
            return "o GitHub limitou as consultas por um tempo — tente daqui a pouco";
        if (low.Contains("path too long") || low.Contains("too long"))
            return "caminho longo demais pro Windows";
        // Já é português (nossas mensagens): mostra como está.
        if (Regex.IsMatch(m, "[çãõáéíóúâêôà]") ||
            Regex.IsMatch(low, @"\b(não|pasta|arquivo|backup|save|jogo|download|manifesto|versão|segurança)\b"))
            return m;
        return "algo deu errado (detalhes no log de erro, nas Opções)";
    }

    // Largura de decodificação da capa pelo tamanho REAL do card:
    // largura em DIP × escala da tela × 1,02 do hover × folga de
    // nitidez, encaixada numa faixa (bucket) pra P/M/G e ficha
    // reaproveitarem o mesmo cache sem decodificar de novo a cada
    // troca. Card maior que o cache pede faixa maior; miniatura
    // nunca força decode grande sozinha.
    public static int CoverBucketWidth(double dipWidth, double scaling)
    {
        double need = Math.Max(1, dipWidth) * Math.Clamp(scaling, .5, 3) * 1.02 * 1.6;
        foreach (var b in new[] { 256, 384, 512, 768, 1024, 1536 })
            if (need <= b) return b;
        return 1536;
    }
    // Hero do banner: largura da janela × escala, com folga curta
    // (é fundo com véu, não precisa do dobro da capa).
    public static int HeroBucketWidth(double dipWidth, double scaling)
    {
        double need = Math.Max(1, dipWidth) * Math.Clamp(scaling, .5, 3) * 1.1;
        foreach (var b in new[] { 960, 1280, 1600, 1920, 2560 })
            if (need <= b) return b;
        return 2560;
    }
    static int _maxBackups = 2; // nasce no padrão 2 (config pode mudar depois)
    // Regra única: só 2/5/10/20/30 (padrão 2); valor fora da lista
    // encaixa no degrau de cima. Fixados sempre fora da conta.
    public static int NormalizeMaxBackups(int v) => v <= 2 ? 2 : v <= 5 ? 5 : v <= 10 ? 10 : v <= 20 ? 20 : 30;
    public static int MaxBackups { get => _maxBackups; set => _maxBackups = NormalizeMaxBackups(value); }
    // Pasta de save segura pra backup/restauração: nunca a raiz, a
    // pasta do DockHub, Jogos/Backups/Dados em si, dentro de Backups/
    // ou Dados/, nem pasta que contém o DockHub — restaurar move a
    // pasta inteira, então alvo errado apagaria árvore demais.
    // Save dentro de Jogos\\<jogo>\\saves continua valendo.
    // Resolve junction/symlink componente a componente (ancestral
    // existente + restante que ainda não existe): caminho lexical
    // bonito apontando pra dentro do DockHub/Windows não passa.
    public static string ResolveFinalPath(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full) ?? "";
        var parts = full[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        var cur = root;
        foreach (var part in parts)
        {
            cur = Path.Combine(cur, part);
            try
            {
                FileSystemInfo? info = Directory.Exists(cur) ? new DirectoryInfo(cur)
                    : File.Exists(cur) ? new FileInfo(cur) : null;
                var target = info?.ResolveLinkTarget(true);
                if (target != null) cur = target.FullName;
            }
            catch { }
        }
        return cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
    public static bool IsSafeSavePath(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var full = ResolveFinalPath(path);
            if (full.Length <= 3) return false; // raiz de disco
            string Norm(string? v) => string.IsNullOrWhiteSpace(v) ? "" : ResolveFinalPath(v);
            bool Same(string root) => root.Length > 0 &&
                string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
            bool Inside(string root) => root.Length > 0 &&
                full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            bool Contains(string root) => root.Length > 0 &&
                root.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            var home = Norm(Home); var games = Norm(GamesRoot); var recomp = Norm(RecompRoot);
            var backups = Norm(BackupRoot); var dados = Norm(Root);
            var profile = Norm(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var docs = Norm(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            var desktop = Norm(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            var windows = Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var programFiles = Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            var programFilesX86 = Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            var system = Norm(Environment.GetFolderPath(Environment.SpecialFolder.System));
            // Nunca dentro de Backups/Dados/Windows/Program Files/System.
            if (Same(backups) || Inside(backups) || Same(dados) || Inside(dados)) return false;
            if (Same(windows) || Inside(windows) || Same(programFiles) || Inside(programFiles) ||
                Same(programFilesX86) || Inside(programFilesX86) || Same(system) || Inside(system)) return false;
            // Nunca a própria pasta ampla (DockHub, Jogos, perfil,
            // Documentos, Área de Trabalho) nem ancestral delas:
            // restaurar move a pasta inteira.
            foreach (var root in new[] { home, games, recomp, profile, docs, desktop, windows, programFiles, programFilesX86 })
                if (Same(root) || Contains(root)) return false;
            // Subpasta legítima continua valendo: Jogos\\<jogo>\\saves,
            // Documentos\\<jogo>\\saves, perfil\\<jogo>\\saves etc.
            return true;
        }
        catch { return false; }
    }

    // Save no contexto do jogo: nunca a pasta do recomp/exe nem
    // ancestral dela — restaurar moveria a instalação inteira.
    public static bool IsSafeSavePathForGame(Game g, string? path)
    {
        if (!IsSafeSavePath(path)) return false;
        try
        {
            var save = ResolveFinalPath(path!);
            foreach (var rootRaw in new[] { RecompFolder(g), string.IsNullOrWhiteSpace(g.ExePath) ? "" : Path.GetDirectoryName(g.ExePath) ?? "" })
            {
                if (string.IsNullOrWhiteSpace(rootRaw)) continue;
                var root = ResolveFinalPath(rootRaw);
                if (string.Equals(save, root, StringComparison.OrdinalIgnoreCase)) return false;
                if (root.StartsWith(save + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch { return false; }
    }
    // Impressão do save pelo CONTEÚDO: caminho relativo + tamanho +
    // bytes de cada arquivo (hash incremental, sem carregar tudo na
    // memória). Tamanho+data iguais com conteúdo diferente NÃO passa
    // mais como "save igual"; só tocar a data não gera cópia nova.
    public static string SaveFingerprint(string dir)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var pending = new Stack<string>(); pending.Push(dir);
        var files = new List<string>();
        while (pending.Count > 0)
        {
            var cur = pending.Pop();
            foreach (var f in Directory.GetFiles(cur)) files.Add(f);
            foreach (var d in Directory.GetDirectories(cur))
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("pasta de save contém link/junction (" + Path.GetFileName(d) + ") — backup cancelado pra não nascer incompleto");
                pending.Push(d);
            }
        }
        foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(dir, f);
            // Marcadores do DockHub na raiz da cópia não são save:
            // fora da impressão.
            if (!rel.Contains(Path.DirectorySeparatorChar) &&
                (rel.StartsWith(".dockhub-", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(rel, "LEIAME.txt", StringComparison.OrdinalIgnoreCase))) continue;
            var fi = new FileInfo(f);
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("save contém arquivo link (" + fi.Name + ") — backup cancelado pra não nascer incompleto");
            hash.AppendData(Encoding.UTF8.GetBytes(rel.Replace('\\', '/') + "|" + fi.Length + "|"));
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            {
                var buf = new byte[1 << 20]; int read;
                while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                    hash.AppendData(buf.AsSpan(0, read));
            }
            hash.AppendData(new byte[] { 10 });
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public static bool IsPinnedBackup(string dir) => File.Exists(Path.Combine(dir, ".dockhub-fixado"));
    public static void SetPinnedBackup(string dir, bool pinned)
    {
        var marker = Path.Combine(dir, ".dockhub-fixado");
        if (pinned) WriteAtomic(marker, "fixado pelo usuário — fora da limpeza automática", preserveBak: true);
        else if (File.Exists(marker)) File.Delete(marker);
    }
    // Exportar o DockHub inteiro num zip: biblioteca, config e
    // backups (sem Jogos — ROM/recomp não entra). Sobrevive à
    // formatação sem nuvem nem conta.
    public static void ExportAllZip(string zipPath)
    {
        var tmp = zipPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                void Add(string src, string entry)
                { if (File.Exists(src)) zip.CreateEntryFromFile(src, entry, CompressionLevel.Optimal); }
                Add(JsonPath, "Dados/biblioteca.json");
                Add(SettingsPath, "Dados/config.json");
                if (Directory.Exists(BackupRoot))
                    foreach (var f in Directory.EnumerateFiles(BackupRoot, "*", SearchOption.AllDirectories))
                    {
                        if (f.Contains(".parcial-")) continue;
                        zip.CreateEntryFromFile(f, "Backups/" + Path.GetRelativePath(BackupRoot, f).Replace('\\', '/'), CompressionLevel.Optimal);
                    }
                var readme = zip.CreateEntry("LEIAME.txt");
                using var w = new StreamWriter(readme.Open());
                w.WriteLine("DockHub — exportação completa");
                w.WriteLine("Versão: " + LauncherUpdate.Version);
                w.WriteLine("Data: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
                w.WriteLine("Contém biblioteca, configurações e backups de save. Jogos/ROMs não entram.");
                w.WriteLine("Pra voltar: no DockHub, Opções → Importar exportação (não sobrescreve save atual nem cópia existente).");
            }
            File.Move(tmp, zipPath, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
    // Saúde do jogo em 1 clique: checklist honesto, sem "reparar"
    // baixando arquivo. (ok, texto) por item.
    public static List<(bool Ok, string Text)> GameHealth(Game g)
    {
        var list = ListBackups(g);
        var health = BackupHealth(g, list);
        bool exe = File.Exists(g.ExePath);
        bool save = !string.IsNullOrWhiteSpace(g.SavePath) && Directory.Exists(g.SavePath);
        return new()
        {
            (exe, exe ? "Executável encontrado" : "Executável não configurado — Editar"),
            (!string.IsNullOrWhiteSpace(g.InstalledVersion),
                string.IsNullOrWhiteSpace(g.InstalledVersion) ? "Versão do recomp não identificada — Reescanear" : $"Versão do recomp: {g.InstalledVersion}"),
            (!g.HasUpdate, g.HasUpdate ? $"Atualização disponível: {g.LatestTag}" : "Recomp atualizado (ou sem aviso)"),
            (save || list.Count > 0, save ? "Pasta de save encontrada" : list.Count > 0 ? $"Sem save atual ainda — {list.Count} cópias guardadas" : "Pasta de save não configurada — Editar"),
            (health.Level == 2, $"Backup: {health.Label} — {health.Detail}"),
            (g.FolderSizeBytes > 0, g.FolderSizeBytes > 0 ? $"Tamanho da pasta do recomp: {FormatSize(g.FolderSizeBytes)}" : "Tamanho da pasta ainda não medido"),
        };
    }

    // Espaço livre no disco do caminho (-1 = não deu pra saber).
    public static long FreeBytesFor(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return -1;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) { Program.LogError(ex); return -1; }
    }
    // Antes de baixar/extrair: confere espaço com folga (100 MB ou 5%,
    // o maior). Sem espaço, para ANTES com o número na tela — não no
    // meio da extração com a instalação pela metade.
    public static void EnsureFreeSpace(string path, long neededBytes, string what)
    {
        if (neededBytes <= 0) return;
        long margin = Math.Max(100L << 20, neededBytes / 20);
        long free = FreeBytesFor(path);
        if (free >= 0 && free < neededBytes + margin)
            throw new InvalidOperationException(
                $"sem espaço livre pra {what}: precisa de {FormatSize(neededBytes + margin)} (com folga) " +
                $"e só tem {FormatSize(free)} livres — libere espaço e tente de novo");
    }

    // Leitura com timeout de INATIVIDADE: download que para de
    // receber dados cancela com aviso claro em vez de ficar travado
    // pra sempre na barra. Cancelamento do usuário passa direto.
    public const int DownloadInactivitySeconds = 60;
    public static string InactivityMessage(int seconds) =>
        $"download travado: sem receber dados há {seconds}s — cancelado, confira a internet e tente de novo";
    public static async Task<int> ReadWithInactivityAsync(Stream src, Memory<byte> buf,
        CancellationToken ct, int seconds = DownloadInactivitySeconds)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { return await src.ReadAsync(buf, linked.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new InvalidOperationException(InactivityMessage(seconds)); }
    }
    public static async Task<HttpResponseMessage> GetWithInactivityAsync(HttpClient http, string url,
        CancellationToken ct, int seconds = DownloadInactivitySeconds)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { return await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linked.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new InvalidOperationException(InactivityMessage(seconds)); }
    }

    // Saúde geral: os 7 jogos de uma vez, reusando o GameHealth de
    // cada um. (jogo, itens ok, total, avisos)
    public static List<(Game Game, int Ok, int Total, List<string> Warnings)> AllGamesHealth(IEnumerable<Game> games) =>
        games.Select(g =>
        {
            var h = GameHealth(g);
            return (g, h.Count(x => x.Ok), h.Count,
                h.Where(x => !x.Ok).Select(x => x.Text).ToList());
        }).ToList();

    // Importar a exportação do "Exportar tudo" (guiado nas Opções).
    // Regras que não quebram nada: save ATUAL nunca é tocado (nem se a
    // cópia importada for mais nova — restaurar continua sendo escolha
    // manual na ficha); cópia de backup que já existe não é
    // sobrescrita; biblioteca funde por Id mantendo o que já está aqui
    // (só preenche campo vazio e soma jogo que falta); config atual
    // fica (importada só entra se não houver config).
    public record ImportSummary(int GamesInZip, int GamesAdded, int BackupCopies,
        int CopiesAdded, int CopiesSkipped, bool ConfigKept);
    static List<string> ValidateImportEntries(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > 200_000)
            throw new InvalidOperationException("zip com arquivos demais — importação cancelada");
        long total = zip.Entries.Sum(e => e.Length);
        if (total > RecompInstaller.MaxExtractedBytes)
            throw new InvalidOperationException("o conteúdo do zip passa do teto de segurança — importação cancelada");
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var name = e.FullName.Replace('\\', '/');
            if (name.Length == 0) continue;
            RecompInstaller.ValidateZipEntryName(name);
            if (!seen.Add(name.TrimEnd('/')))
                throw new InvalidOperationException($"zip com arquivo duplicado ({name}) — importação cancelada");
            bool allowed = name.Equals("LEIAME.txt", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Dados/biblioteca.json", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Dados/config.json", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase);
            if (!allowed)
                throw new InvalidOperationException(
                    $"esse zip não é uma exportação do DockHub (arquivo inesperado: {name}) — nada foi importado");
            names.Add(name);
        }
        if (!names.Any(n => n.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase)) &&
            !names.Any(n => n.Equals("Dados/biblioteca.json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("esse zip não é uma exportação do DockHub — nada foi importado");
        return names;
    }
    // Prévia pra confirmação guiada: conta sem aplicar nada.
    public static ImportSummary InspectImportZip(string zipPath, string? homeRoot = null)
    {
        var home = homeRoot ?? Home;
        var names = ValidateImportEntries(zipPath);
        int games = 0;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var lib = zip.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').Equals("Dados/biblioteca.json", StringComparison.OrdinalIgnoreCase));
            if (lib != null)
            {
                using var r = new StreamReader(lib.Open());
                games = (JsonSerializer.Deserialize<List<Game>>(r.ReadToEnd()) ?? new()).Count;
            }
        }
        var copies = names
            .Where(n => n.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Split('/'))
            .Where(p => p.Length >= 4)
            .Select(p => p[1] + "/" + p[2])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int existing = copies.Count(c => Directory.Exists(
            Path.Combine(home, "Backups", c.Split('/')[0], c.Split('/')[1])));
        return new ImportSummary(games, 0, copies.Count, copies.Count - existing, existing,
            File.Exists(Path.Combine(home, "Dados", "config.json")));
    }
    public static ImportSummary ApplyImportZip(string zipPath, string? homeRoot = null)
    {
        var home = homeRoot ?? Home;
        ValidateImportEntries(zipPath);
        EnsureFreeSpace(home, new FileInfo(zipPath).Length * 2, "importar a exportação");
        var staging = Path.Combine(home, ".dockhub-importando-" + Guid.NewGuid().ToString("N")[..8]);
        int gamesInZip = 0, gamesAdded = 0, copies = 0, added = 0, skipped = 0;
        bool configKept = File.Exists(Path.Combine(home, "Dados", "config.json"));
        try
        {
            RecompInstaller.ExtractZipSafely(zipPath, staging);
            // Backups: só entra cópia que ainda não existe.
            var backupsSrc = Path.Combine(staging, "Backups");
            if (Directory.Exists(backupsSrc))
                foreach (var gameDir in Directory.GetDirectories(backupsSrc))
                    foreach (var copy in Directory.GetDirectories(gameDir))
                    {
                        copies++;
                        var dest = Path.Combine(home, "Backups",
                            Path.GetFileName(gameDir), Path.GetFileName(copy));
                        if (Directory.Exists(dest)) { skipped++; continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        var tmpCopy = dest + ".importando-" + Guid.NewGuid().ToString("N")[..6];
                        try { CopyDir(copy, tmpCopy); Directory.Move(tmpCopy, dest); added++; }
                        finally { try { if (Directory.Exists(tmpCopy)) Directory.Delete(tmpCopy, true); } catch { } }
                    }
            // Biblioteca: funde por Id sem sobrescrever o atual.
            var libSrc = Path.Combine(staging, "Dados", "biblioteca.json");
            if (File.Exists(libSrc))
            {
                var imported = JsonSerializer.Deserialize<List<Game>>(File.ReadAllText(libSrc)) ?? new();
                gamesInZip = imported.Count;
                var libDest = Path.Combine(home, "Dados", "biblioteca.json");
                Directory.CreateDirectory(Path.GetDirectoryName(libDest)!);
                if (!File.Exists(libDest))
                {
                    File.Copy(libSrc, libDest);
                    gamesAdded = imported.Count;
                }
                else
                {
                    var current = JsonSerializer.Deserialize<List<Game>>(File.ReadAllText(libDest)) ?? new();
                    foreach (var imp in imported)
                    {
                        var cur = current.FirstOrDefault(g =>
                            string.Equals(g.Id, imp.Id, StringComparison.OrdinalIgnoreCase));
                        if (cur == null) { current.Add(imp); gamesAdded++; continue; }
                        // Só preenche vazio: caminho/save/tempo atuais mandam.
                        if (string.IsNullOrWhiteSpace(cur.ExePath)) cur.ExePath = imp.ExePath;
                        if (string.IsNullOrWhiteSpace(cur.SavePath)) cur.SavePath = imp.SavePath;
                        if (string.IsNullOrWhiteSpace(cur.RecompFolderPath)) cur.RecompFolderPath = imp.RecompFolderPath;
                        if (string.IsNullOrWhiteSpace(cur.InstalledVersion)) cur.InstalledVersion = imp.InstalledVersion;
                        if (cur.PlaySeconds == 0) cur.PlaySeconds = imp.PlaySeconds;
                        if (string.IsNullOrWhiteSpace(cur.LastPlayed)) cur.LastPlayed = imp.LastPlayed;
                    }
                    WriteAtomic(libDest, JsonSerializer.Serialize(current, JsonOpts));
                }
            }
            // Config: atual fica; importada só se não houver nenhuma.
            var cfgSrc = Path.Combine(staging, "Dados", "config.json");
            var cfgDest = Path.Combine(home, "Dados", "config.json");
            if (File.Exists(cfgSrc) && !configKept)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cfgDest)!);
                File.Copy(cfgSrc, cfgDest);
            }
            return new ImportSummary(gamesInZip, gamesAdded, copies, added, skipped, configKept);
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
    }

    // Pacote de diagnóstico em 1 clique: zip com resumo, cauda do log
    // e config — SEM segredo e sem caminho pessoal (perfil do Windows
    // e pasta do DockHub viram marcadores). Biblioteca entra resumida,
    // sem caminho de exe/save.
    public static string RedactPersonalPaths(string text)
    {
        var t = text ?? "";
        foreach (var (path, mark) in new[]
        {
            (Home, "<DockHub>"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "%DOCUMENTOS%"),
        })
            if (!string.IsNullOrWhiteSpace(path))
                t = t.Replace(path, mark, StringComparison.OrdinalIgnoreCase);
        return t;
    }
    public static void ExportDiagnosticZip(string zipPath, IEnumerable<Game> games, Settings cfg)
    {
        var tmp = zipPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                void AddText(string entry, string text)
                {
                    var e = zip.CreateEntry(entry, CompressionLevel.Optimal);
                    using var w = new StreamWriter(e.Open());
                    w.Write(RedactPersonalPaths(text));
                }
                var sb = new StringBuilder();
                sb.AppendLine("DockHub — pacote de diagnóstico");
                sb.AppendLine("Versão: " + LauncherUpdate.Version);
                sb.AppendLine("Data: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
                sb.AppendLine("Sistema: " + Environment.OSVersion.VersionString);
                sb.AppendLine(".NET: " + Environment.Version);
                long free = FreeBytesFor(Home);
                sb.AppendLine("Espaço livre no disco do DockHub: " + (free < 0 ? "não deu pra saber" : FormatSize(free)));
                sb.AppendLine($"Backups por jogo (teto): {cfg.MaxBackupsPerGame}");
                sb.AppendLine();
                foreach (var g in games)
                {
                    var list = ListBackups(g);
                    sb.AppendLine($"{DisplayTitle(g)} ({RecompLabel(g)})");
                    sb.AppendLine($"  exe configurado: {(File.Exists(g.ExePath) ? "sim" : "não")} · save configurado: {(!string.IsNullOrWhiteSpace(g.SavePath) && Directory.Exists(g.SavePath) ? "sim" : "não")}");
                    sb.AppendLine($"  versão instalada: {(string.IsNullOrWhiteSpace(g.InstalledVersion) ? "não identificada" : g.InstalledVersion)} · última vista: {(string.IsNullOrWhiteSpace(g.LatestTag) ? "—" : g.LatestTag)}");
                    sb.AppendLine($"  backups: {list.Count} cópias · tempo jogado: {FormatPlayTime(g.PlaySeconds)}");
                }
                AddText("diagnostico.txt", sb.ToString());
                var tail = Program.ReadErrorLogTail();
                AddText("erro.log", tail == "" ? "(sem log de erro)" : tail);
                AddText("config.json", JsonSerializer.Serialize(cfg, JsonOpts));
            }
            File.Move(tmp, zipPath, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    // Repositórios oficiais confirmados. Longshot vive no Forgejo
    // git.magicbean.dev (URL completa); os demais, no GitHub.
    public static readonly Dictionary<string, string> KnownRepos = new()
    {
        ["Donkey Kong Bananza PC"] = "Lucas-blip-png/dkb-pc-recomp",
        ["Super Odyssey PC"] = "Simon3Sarkis/super-odyssey-pc-recomp",
        ["Savage Wind Recomp"] = "Revivedx/SavageWindRecomp",
        ["Bloodborne PC"] = "Supermedo/bloodborne_pc",
        ["TotK Recomp"] = "valentderah/totk-pc-recomp",
        ["MKW Recomp"] = "adriadam10/mkw-recomp",
        ["Longshot"] = "https://git.magicbean.dev/MagicBeanDev/Longshot",
    };

    public static readonly Dictionary<string, string> OriginalNames = new()
    {
        ["Donkey Kong Bananza PC"] = "Donkey Kong Bananza",
        ["Super Odyssey PC"] = "Super Mario Odyssey",
        ["Savage Wind Recomp"] = "The Legend of Zelda: Breath of the Wild",
        ["Longshot"] = "The Legend of Zelda: Ocarina of Time",
        ["Bloodborne PC"] = "Bloodborne",
        ["TotK Recomp"] = "The Legend of Zelda: Tears of the Kingdom",
        ["MKW Recomp"] = "Mario Kart World",
    };

    // Capa oficial embutida de cada pré-cadastrado: SEMPRE prevalece.
    // Colocar o jogo na pasta, arrastar ou editar nunca troca
    // nem apaga a capa de dentro do card; imagem achada na pasta do
    // jogo só entra em jogo novo desconhecido, sem capa oficial.
    public static readonly Dictionary<string, string> OfficialCovers = new()
    {
        ["Donkey Kong Bananza PC"] = "asset:donkey-kong.jpg",
        ["Super Odyssey PC"] = "asset:super-odyssey.jpg",
        ["Savage Wind Recomp"] = "asset:savage-wind.jpg",
        ["Longshot"] = "asset:longshot.jpg",
        ["Bloodborne PC"] = "asset:bloodborne.jpg",
        ["TotK Recomp"] = "asset:totk.jpg",
        ["MKW Recomp"] = "asset:mkw.jpg",
    };
    public static string? OfficialCoverFor(string? name, string? original = null)
    {
        foreach (var cand in new[] { name, original })
        {
            if (string.IsNullOrWhiteSpace(cand)) continue;
            foreach (var (recomp, asset) in OfficialCovers)
                if (Normalize(recomp) == Normalize(cand) ||
                    (OriginalNames.TryGetValue(recomp, out var o) &&
                     (Normalize(o) == Normalize(cand) ||
                      Normalize(o.Replace(": ", " ")) == Normalize(cand))))
                    return asset;
        }
        return null;
    }
    // Capa que o card mostra: oficial embutida se existir; senão a
    // gravada. Fallback nunca apaga: arquivo sumido/inválido de jogo
    // conhecido volta pra oficial na hora de desenhar.
    public static string EffectiveCover(Game g) =>
        OfficialCoverFor(g.Name, g.OriginalName) ?? g.CoverPath ?? "";
    public static bool RestoreOfficialCover(Game g)
    {
        var official = OfficialCoverFor(g.Name, g.OriginalName);
        if (official == null || g.CoverPath == official) return false;
        g.CoverPath = official; return true;
    }

    // Recomp conhecido de um registro (nome, nome original ou repo),
    // ou null se for jogo desconhecido.
    public static string? KnownRecompFor(Game g)
    {
        foreach (var cand in new[] { g.Name, g.OriginalName })
        {
            if (string.IsNullOrWhiteSpace(cand)) continue;
            foreach (var (recomp, orig) in OriginalNames)
                if (Normalize(recomp) == Normalize(cand) || Normalize(orig) == Normalize(cand) ||
                    Normalize(orig.Replace(": ", " ")) == Normalize(cand))
                    return recomp;
        }
        var repo = GitHub.ParseRepo(g.GithubRepo);
        if (repo != null)
            foreach (var (recomp, known) in KnownRepos)
                if (string.Equals(known, repo, StringComparison.OrdinalIgnoreCase)) return recomp;
        return null;
    }
    // Dedupe da biblioteca: o mesmo jogo pode ter entrado duas vezes
    // (pré-cadastrado + adicionado/arrastado e reconhecido depois, ex.:
    // Super Odyssey PC duplicado). Funde os registros repetidos num só,
    // mantendo o que tem tempo jogado, sem apagar pasta/save/backup:
    // exe/save só preenchem o que falta (ou apontam pro caminho que
    // existe), tempos somam, última vez é a mais recente e backups do
    // registro removido são COPIADOS pro que fica (original intacto).
    // Devolve quantos registros repetidos saíram.
    public static int DedupeGames(List<Game> games)
    {
        if (games.Count < 2) return 0;
        string Squash(string? v) => string.Join("", Normalize(v).Where(char.IsLetterOrDigit));
        IEnumerable<string> Keys(Game g)
        {
            if (!string.IsNullOrWhiteSpace(g.Id)) yield return "id:" + g.Id.ToLowerInvariant();
            var known = KnownRecompFor(g);
            if (known != null) yield return "known:" + Squash(known);
            // Título/repo/exe isolados NÃO fundem: variantes e jogos
            // distintos com mesmo repo/original continuam separados.
            // Só id igual ou o mesmo recomp conhecido dos 7 fixos.
        }
        var parent = Enumerable.Range(0, games.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        var firstByKey = new Dictionary<string, int>();
        for (int i = 0; i < games.Count; i++)
            foreach (var k in Keys(games[i]))
            {
                if (firstByKey.TryGetValue(k, out var j)) parent[Find(i)] = Find(j);
                else firstByKey[k] = i;
            }
        var groups = games.Select((g, i) => (g, i)).GroupBy(x => Find(x.i)).ToList();
        if (groups.All(gr => gr.Count() == 1)) return 0;
        int Score(Game g) =>
            (File.Exists(g.ExePath) ? 4 : 0) + (Directory.Exists(g.SavePath) ? 2 : 0) +
            (!string.IsNullOrWhiteSpace(g.ExePath) ? 1 : 0) + (!string.IsNullOrWhiteSpace(g.SavePath) ? 1 : 0) +
            (!string.IsNullOrWhiteSpace(g.InstalledVersion) ? 1 : 0) + (!string.IsNullOrWhiteSpace(g.LatestTag) ? 1 : 0);
        var keep = new List<Game>();
        int removed = 0;
        foreach (var group in groups)
        {
            var members = group.Select(x => x.g).ToList();
            if (members.Count == 1) { keep.Add(members[0]); continue; }
            // Fica o que tem tempo jogado; desempate: última vez, caminho válido.
            var survivor = members
                .OrderByDescending(g => g.PlaySeconds)
                .ThenByDescending(g => ParsePlayed(g.LastPlayed))
                .ThenByDescending(Score)
                .First();
            foreach (var other in members.Where(g => !ReferenceEquals(g, survivor)))
            {
                removed++;
                survivor.PlaySeconds += other.PlaySeconds;
                if (ParsePlayed(other.LastPlayed) > ParsePlayed(survivor.LastPlayed))
                    survivor.LastPlayed = other.LastPlayed;
                if (!File.Exists(survivor.ExePath) && File.Exists(other.ExePath)) survivor.ExePath = other.ExePath;
                else if (string.IsNullOrWhiteSpace(survivor.ExePath)) survivor.ExePath = other.ExePath;
                if (!Directory.Exists(survivor.RecompFolderPath) && Directory.Exists(other.RecompFolderPath)) survivor.RecompFolderPath = other.RecompFolderPath;
                else if (string.IsNullOrWhiteSpace(survivor.RecompFolderPath)) survivor.RecompFolderPath = other.RecompFolderPath;
                if (!Directory.Exists(survivor.SavePath) && Directory.Exists(other.SavePath)) survivor.SavePath = other.SavePath;
                else if (string.IsNullOrWhiteSpace(survivor.SavePath)) survivor.SavePath = other.SavePath;
                if (string.IsNullOrWhiteSpace(survivor.OriginalName)) survivor.OriginalName = other.OriginalName;
                if (string.IsNullOrWhiteSpace(survivor.GithubRepo)) survivor.GithubRepo = other.GithubRepo;
                if (string.IsNullOrWhiteSpace(survivor.CoverPath)) survivor.CoverPath = other.CoverPath;
                if (string.IsNullOrWhiteSpace(survivor.LaunchArgs)) survivor.LaunchArgs = other.LaunchArgs;
                if (string.IsNullOrWhiteSpace(survivor.GameVersion)) survivor.GameVersion = other.GameVersion;
                if (string.IsNullOrWhiteSpace(survivor.IgnoredVersion)) survivor.IgnoredVersion = other.IgnoredVersion;
                if (string.IsNullOrWhiteSpace(survivor.PinnedVersion)) survivor.PinnedVersion = other.PinnedVersion;
                survivor.Favorite |= other.Favorite;
                if (!string.IsNullOrWhiteSpace(other.InstalledVersion) &&
                    (string.IsNullOrWhiteSpace(survivor.InstalledVersion) ||
                     GitHub.CompareVersions(other.InstalledVersion, survivor.InstalledVersion) > 0))
                    survivor.InstalledVersion = other.InstalledVersion;
                // Relato de atualização anda em conjunto: fica o mais novo.
                if (!string.IsNullOrWhiteSpace(other.LatestTag) &&
                    (string.IsNullOrWhiteSpace(survivor.LatestTag) ||
                     GitHub.CompareVersions(other.LatestTag, survivor.LatestTag) > 0 ||
                     ParsePlayed(other.LastChecked) > ParsePlayed(survivor.LastChecked)))
                {
                    survivor.LatestTag = other.LatestTag; survivor.LatestName = other.LatestName;
                    survivor.LatestNotes = other.LatestNotes; survivor.LatestDate = other.LatestDate;
                    survivor.LatestPageUrl = other.LatestPageUrl; survivor.LatestAssetUrl = other.LatestAssetUrl;
                    survivor.LatestAssetName = other.LatestAssetName; survivor.LatestAssetSize = other.LatestAssetSize;
                    survivor.LatestAssetDigest = other.LatestAssetDigest; survivor.LastChecked = other.LastChecked;
                }
                // Backups do removido copiados pro que fica; nada é apagado.
                try
                {
                    var src = Path.Combine(BackupRoot, other.Id);
                    if (!string.Equals(other.Id, survivor.Id, StringComparison.OrdinalIgnoreCase) && Directory.Exists(src))
                        CopyMissing(src, Path.Combine(BackupRoot, survivor.Id));
                }
                catch { /* backup nunca derruba a abertura */ }
            }
            var known = KnownRecompFor(survivor) ?? members.Select(KnownRecompFor).FirstOrDefault(k => k != null);
            if (known != null)
            {
                survivor.Name = known;
                if (OriginalNames.TryGetValue(known, out var orig)) survivor.OriginalName = orig;
                if (string.IsNullOrWhiteSpace(survivor.GithubRepo) && KnownRepos.TryGetValue(known, out var repo))
                    survivor.GithubRepo = repo;
                RestoreOfficialCover(survivor);
            }
            keep.Add(survivor);
        }
        games.Clear(); games.AddRange(keep);
        return removed;
    }

    // Auto-reconhecimento embutido: SÓ depois que o Kawan seleciona a
    // pasta/exe (editar, adicionar ou arrastar). Nada varre Jogos/ sozinho
    // antes. Reconhece pelo nome, pasta ou exe e liga nome original,
    // repo, capa/banner oficiais e versão instalada — sem mexer na capa.
    static readonly (string Recomp, string[] Keys)[] KnownKeys =
    {
        ("Donkey Kong Bananza PC", new[]{"donkeykongbananza","dkb"}),
        ("Super Odyssey PC", new[]{"superodyssey","supermarioodyssey"}),
        ("Savage Wind Recomp", new[]{"savagewind","breathofthewild","botw"}),
        ("Longshot", new[]{"longshot","ocarinaoftime","ocarina"}),
        ("Bloodborne PC", new[]{"bloodborne"}),
        ("TotK Recomp", new[]{"totk","tearsofthekingdom"}),
        ("MKW Recomp", new[]{"mkw","mariokartworld"}),
    };
    public static bool RecognizeKnown(Game g)
    {
        string Squash(string? v) => string.Join("", Normalize(v).Where(char.IsLetterOrDigit));
        var hints = new List<string?>();
        if (KnownRecompFor(g) != null) { hints.Add(g.Name); hints.Add(g.OriginalName); }
        if (!string.IsNullOrWhiteSpace(g.ExePath))
            hints.Add(Path.GetFileNameWithoutExtension(g.ExePath));
        var squashed = hints.Select(Squash).Where(h => h.Length >= 3).ToList();
        foreach (var (recomp, keys) in KnownKeys)
        {
            if (!squashed.Any(h => keys.Any(k => h.Contains(k)))) continue;
            bool changed = false;
            if (Normalize(g.Name) != Normalize(recomp) &&
                (string.IsNullOrWhiteSpace(g.Name) || OfficialCoverFor(g.Name, g.OriginalName) != null ||
                 squashed.Any(h => keys.Any(k => h == k))))
            { g.Name = recomp; changed = true; }
            if (OriginalNames.TryGetValue(recomp, out var orig) && g.OriginalName != orig)
            { g.OriginalName = orig; changed = true; }
            if (KnownRepos.TryGetValue(recomp, out var repo) && string.IsNullOrWhiteSpace(g.GithubRepo))
            { g.GithubRepo = repo; changed = true; }
            if (RestoreOfficialCover(g)) changed = true;
            if (ApplyDetectedVersion(g, force: true)) changed = true;
            return changed;
        }
        return RestoreOfficialCover(g);
    }

    public class Settings
    {
        public string Search { get; set; } = "";
        public string Sort { get; set; } = "recente"; // recente | tempo
        public string Filter { get; set; } = "todos"; // todos | instalados | atualizacao | favoritos
        public int GridSize { get; set; } = 200; // largura da capa: 160 | 200 | 240
        public double WindowWidth { get; set; } = 1280;
        public double WindowHeight { get; set; } = 800;
        public bool ReducedMotion { get; set; }
        public bool TrayOnPlay { get; set; } = true; // recomp abriu -> DockHub vai pra bandeja
        public bool CloseToTray { get; set; } = true; // fechar no X -> bandeja, sem sair (sair só pelo menu da bandeja)
        public bool MigratedLegacy { get; set; } // migração antiga já feita (sem arquivo marcador)
        public double WindowX { get; set; } = -1; // posição lembrada (-1 = centralizar)
        public double WindowY { get; set; } = -1;
        public bool WindowMaximized { get; set; }
        public int MaxBackupsPerGame { get; set; } = 2; // retenção padrão: só 2 cópias não fixadas por jogo
        public bool BackupCap2Migrated { get; set; } // teto padrão 2 aplicado uma vez (1.9.15)
    }
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    public static Settings LoadSettings()
    {
        // Config corrompido: guarda cópia .corrompido-<data>, tenta o
        // .bak e só então volta ao padrão — nunca sobrescreve em silêncio.
        foreach (var path in new[] { SettingsPath, SettingsPath + ".bak" })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
                if (cfg != null)
                {
                    if (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                        try { WriteAtomic(SettingsPath, JsonSerializer.Serialize(cfg, JsonOpts), preserveBak: true); } catch { }
                    cfg.MaxBackupsPerGame = NormalizeMaxBackups(cfg.MaxBackupsPerGame);
                    MaxBackups = cfg.MaxBackupsPerGame;
                    return cfg;
                }
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                try
                {
                    if (File.Exists(path) && !path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                        File.Copy(path, path + ".corrompido-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
                }
                catch { }
            }
        }
        return new();
    }
    public static bool SaveSettings(Settings s)
    {
        s.MaxBackupsPerGame = NormalizeMaxBackups(s.MaxBackupsPerGame);
        MaxBackups = s.MaxBackupsPerGame;
        try { WriteAtomic(SettingsPath, JsonSerializer.Serialize(s, JsonOpts)); return true; }
        catch (Exception ex) { Program.LogError(ex); return false; }
    }
    // Escrita atômica: grava em .tmp com flush em disco, mantém .bak da
    // versão anterior e só então troca — queda de energia no meio não
    // corrompe biblioteca/config.
    public static void WriteAtomic(string path, string content, bool preserveBak = false)
    {
        // Só a pasta do destino: EnsureStructure inteiro a cada escrita
        // disputava o arquivo de prova entre gravações concorrentes.
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            if (!preserveBak && File.Exists(path)) { try { File.Copy(path, path + ".bak", true); } catch (Exception ex) { Program.LogError(ex); } }
            File.Move(tmp, path, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
    public static string Normalize(string? v)
    {
        var formD = (v ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in formD)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    // Sem ordenação por nome: último jogado (padrão) ou tempo
    // jogado; nome só desempata. Config antiga "nome" cai no padrão.
    public static List<Game> SortGames(IEnumerable<Game> games, string sort) => sort switch
    {
        "tempo" => games.OrderByDescending(g => g.PlaySeconds).ThenBy(g => g.Name).ToList(),
        _ => games.OrderByDescending(g => ParsePlayed(g.LastPlayed)).ThenBy(g => g.Name).ToList(),
    };
    public static DateTime ParsePlayed(string? v) =>
        DateTime.TryParseExact(v, "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
    public static string FormatPlayTime(long seconds)
    {
        if (seconds < 60) return seconds <= 0 ? "nunca" : $"{seconds}s";
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}min";
        return $"{t.Minutes}min";
    }
    public static void ExportBackupZip(string backupDir, string zipPath)
    {
        // Gera ao lado e só troca no fim: se falhar no meio, o .zip
        // anterior no destino continua intacto.
        var tmp = zipPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            ZipFile.CreateFromDirectory(backupDir, tmp, CompressionLevel.Optimal, includeBaseDirectory: false);
            File.Move(tmp, zipPath, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    static void NormalizeGames(List<Game> games)
    {
        games.RemoveAll(g => g == null);
        foreach (var g in games)
        {
            g.Name ??= ""; g.OriginalName ??= ""; g.ExePath ??= ""; g.RecompFolderPath ??= ""; g.SavePath ??= "";
            g.CoverPath ??= ""; g.GithubRepo ??= ""; g.InstalledVersion ??= ""; g.GameVersion ??= "";
            g.LatestTag ??= ""; g.LatestName ??= ""; g.LatestNotes ??= ""; g.LatestDate ??= "";
            g.LatestPageUrl ??= ""; g.LatestAssetName ??= ""; g.LatestAssetUrl ??= ""; g.LatestAssetDigest ??= ""; g.LastChecked ??= "";
            g.LastPlayed ??= ""; g.LaunchArgs ??= "";
            if (string.IsNullOrWhiteSpace(g.Id) || g.Id.Any(c => !char.IsLetterOrDigit(c) && c != '-'))
                g.Id = KnownRecompFor(g) is { } known ? SeedId(known) : Guid.NewGuid().ToString("N");
            g.ExePath = ToAbsolute(g.ExePath);
            g.RecompFolderPath = ToAbsolute(g.RecompFolderPath);
            g.SavePath = ToAbsolute(g.SavePath);
            g.CoverPath = ToAbsolute(g.CoverPath);
        }
    }
    // Recuperação de restauração interrompida: save sumiu e sobrou
    // .anterior-* ao lado = volta o anterior. Parcial de backup
    // interrompido também sai (nunca foi cópia válida).
    static void RecoverInterrupted(List<Game> games)
    {
        try
        {
            foreach (var g in games)
            {
                if (string.IsNullOrWhiteSpace(g.SavePath) || Directory.Exists(g.SavePath)) continue;
                var parent = Path.GetDirectoryName(g.SavePath.TrimEnd(Path.DirectorySeparatorChar));
                var leaf = Path.GetFileName(g.SavePath.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) continue;
                var orphan = Directory.GetDirectories(parent, leaf + ".anterior-*")
                    .OrderByDescending(d => d).FirstOrDefault();
                if (orphan != null) { try { Directory.Move(orphan, g.SavePath); } catch { } }
            }
            if (Directory.Exists(BackupRoot))
                foreach (var gameDir in Directory.GetDirectories(BackupRoot))
                    foreach (var partial in Directory.GetDirectories(gameDir, "*.parcial-*")
                        .Concat(Directory.GetDirectories(gameDir, "*.importando-*")))
                        try { Directory.Delete(partial, true); } catch (Exception ex) { Program.LogError(ex); }
            // Troca de pasta interrompida (queda/kill entre mover a
            // anterior e mover a nova): destino faltando + anterior
            // presente = restaura; destino presente = órfão sai.
            // Recomp: destino conhecido pela biblioteca; um único
            // órfão + um único destino ausente = restaura sem chute.
            if (Directory.Exists(RecompRoot))
            {
                var orphans = Directory.GetDirectories(RecompRoot, ".dockhub-recomp-anterior-*");
                var missing = games.Select(g => Path.Combine(RecompRoot, FolderName(g)))
                    .Where(d => !Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (orphans.Length == 1 && missing.Count == 1)
                    try { Directory.Move(orphans[0], missing[0]); } catch (Exception ex) { Program.LogError(ex); }
            }
            RecoverSwapOrphans(RecompRoot, ".dockhub-recomp-anterior-", ".dockhub-recomp-novo-");
            RecoverSwapOrphans(Path.Combine(Home, "Emuladores"), ".dockhub-azahar-anterior-", null, "Azahar");
            foreach (var root in new[] { RecompRoot, Path.Combine(Home, "Emuladores") })
                if (Directory.Exists(root))
                    foreach (var tmp in Directory.GetDirectories(root, ".dockhub-*extraindo-*"))
                        try { Directory.Delete(tmp, true); } catch { }
        }
        catch (Exception ex) { Program.LogError(ex); }
    }
    static void RecoverSwapOrphans(string root, string oldPrefix, string? newPrefix, string? fixedDest = null)
    {
        if (!Directory.Exists(root)) return;
        foreach (var orphan in Directory.GetDirectories(root, oldPrefix + "*"))
        {
            try
            {
                // Recomp: anterior mora ao lado do destino, mas o nome
                // não diz de qual jogo é — só restaura se houver um
                // único destino ausente conhecido? Sem certeza, não
                // apaga: pasta com save não some no chute. Azahar tem
                // destino fixo e restaura direto.
                if (fixedDest != null)
                {
                    var dest = Path.Combine(root, fixedDest);
                    if (!Directory.Exists(dest)) Directory.Move(orphan, dest);
                    else Directory.Delete(orphan, true);
                }
            }
            catch (Exception ex) { Program.LogError(ex); }
        }
        if (newPrefix != null)
            foreach (var staged in Directory.GetDirectories(root, newPrefix + "*"))
                try { Directory.Delete(staged, true); } catch { }
    }
    public static List<Game> Load()
    {
        MigrateLegacy();
        CleanDados();
        try
        {
            if (File.Exists(JsonPath))
            {
                var games = JsonSerializer.Deserialize<List<Game>>(File.ReadAllText(JsonPath)) ?? Seed();
                NormalizeGames(games);
                RecoverInterrupted(games);
                // Migração: funde duplicados (ex.: Super Odyssey PC duas
                // vezes) mantendo o com tempo jogado, sem apagar pasta/save.
                var changed = DedupeGames(games) > 0;
                // Migração: liga o repo oficial nos pré-cadastrados que ainda não têm,
                // sem tocar em executável, save, capa nem no que o usuário editou.
                foreach (var g in games)
                {
                    if (string.IsNullOrWhiteSpace(g.GithubRepo) && KnownRepos.TryGetValue(g.Name, out var repo))
                    { g.GithubRepo = repo; changed = true; }
                    if (string.IsNullOrWhiteSpace(g.OriginalName) && OriginalNames.TryGetValue(g.Name, out var orig))
                    { g.OriginalName = orig; changed = true; }
                    if (RestoreOfficialCover(g)) changed = true; // capa oficial sempre volta
                }
                try { if (EnsureGameFolders(games)) changed = true; } catch (Exception ex) { Program.LogError(ex); }
                // Falha ao GRAVAR não é biblioteca corrompida: não cai
                // pro .bak antigo por cima da biblioteca boa.
                if (changed) try { Save(games); } catch (Exception ex) { Program.LogError(ex); }
                return games;
            }
        }
        catch (Exception ex)
        {
            // Biblioteca corrompida NUNCA é sobrescrita em silêncio: guarda
            // cópia .corrompido-<data>, tenta o .bak e só então semeia.
            Program.LogError(ex);
            try
            {
                if (File.Exists(JsonPath))
                    File.Copy(JsonPath, JsonPath + ".corrompido-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
                if (File.Exists(JsonPath + ".bak"))
                {
                    var bak = JsonSerializer.Deserialize<List<Game>>(File.ReadAllText(JsonPath + ".bak"));
                    if (bak != null) { NormalizeGames(bak); RecoverInterrupted(bak); DedupeGames(bak);
                        try { EnsureGameFolders(bak); } catch (Exception ex3) { Program.LogError(ex3); }
                        try { Save(bak, preserveBak: true); } catch (Exception ex2) { Program.LogError(ex2); }
                        return bak; }
                }
            }
            catch { }
        }
        var seed = Seed();
        RecoverSeedBackups(seed);
        // JSON existia mas não deu pra ler e sem .bak bom: NÃO sobrescreve
        // o original (fica pra recuperar na mão); seed só em memória.
        if (!File.Exists(JsonPath))
            try { Save(seed); EnsureGameFolders(seed); } catch (Exception ex) { Program.LogError(ex); }
        return seed;
    }
    // Caminhos dentro da pasta do DockHub são gravados relativos no JSON
    // (mover a pasta inteira não quebra a biblioteca); em memória ficam
    // absolutos. Fora da pasta, ficam absolutos mesmo.
    public static string ToRelative(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("asset:")) return path;
            var rel = Path.GetRelativePath(Home, Path.GetFullPath(path));
            return rel.StartsWith("..") ? path : rel;
        }
        catch { return path; }
    }
    public static string ToAbsolute(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("asset:") || Path.IsPathRooted(path)) return path;
            return Path.GetFullPath(Path.Combine(Home, path));
        }
        catch { return path; }
    }
    public static void Save(List<Game> games, bool preserveBak = false)
    {
        var clones = JsonSerializer.Deserialize<List<Game>>(JsonSerializer.Serialize(games)) ?? games;
        foreach (var g in clones)
        {
            RestoreOfficialCover(g); // capa/banner fixos do Muse no JSON também
            g.ExePath = ToRelative(g.ExePath);
            g.RecompFolderPath = ToRelative(g.RecompFolderPath);
            g.SavePath = ToRelative(g.SavePath);
            g.CoverPath = ToRelative(g.CoverPath);
        }
        WriteAtomic(JsonPath, JsonSerializer.Serialize(clones, JsonOpts), preserveBak);
    }
    // IDs fixos dos pré-cadastrados: se a biblioteca se perder sem
    // .bak, o seed nasce com os mesmos IDs e os backups voltam a
    // pertencer ao jogo certo em vez de ficarem órfãos.
    public static string SeedId(string recomp) => "dockhub-" + string.Join("-",
        Normalize(recomp).Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries));
    static List<Game> Seed() => new()
    {
        new(){Id=SeedId("Donkey Kong Bananza PC"),Name="Donkey Kong Bananza PC",OriginalName="Donkey Kong Bananza",CoverPath="asset:donkey-kong.jpg",GithubRepo="Lucas-blip-png/dkb-pc-recomp"},
        new(){Id=SeedId("Super Odyssey PC"),Name="Super Odyssey PC",OriginalName="Super Mario Odyssey",CoverPath="asset:super-odyssey.jpg",GithubRepo="Simon3Sarkis/super-odyssey-pc-recomp"},
        new(){Id=SeedId("Savage Wind Recomp"),Name="Savage Wind Recomp",OriginalName="The Legend of Zelda: Breath of the Wild",CoverPath="asset:savage-wind.jpg",GithubRepo="Revivedx/SavageWindRecomp"},
        new(){Id=SeedId("Longshot"),Name="Longshot",OriginalName="The Legend of Zelda: Ocarina of Time",CoverPath="asset:longshot.jpg",GithubRepo="https://git.magicbean.dev/MagicBeanDev/Longshot"},
        new(){Id=SeedId("Bloodborne PC"),Name="Bloodborne PC",OriginalName="Bloodborne",CoverPath="asset:bloodborne.jpg",GithubRepo="Supermedo/bloodborne_pc"},
        new(){Id=SeedId("TotK Recomp"),Name="TotK Recomp",OriginalName="The Legend of Zelda: Tears of the Kingdom",CoverPath="asset:totk.jpg",GithubRepo="valentderah/totk-pc-recomp"},
        new(){Id=SeedId("MKW Recomp"),Name="MKW Recomp",OriginalName="Mario Kart World",CoverPath="asset:mkw.jpg",GithubRepo="adriadam10/mkw-recomp"},
    };
    // Biblioteca perdida: backups antigos (ID GUID) com marcador do
    // jogo são copiados pro ID fixo do seed — original intacto, nada
    // é movido nem apagado.
    static void RecoverSeedBackups(List<Game> seed)
    {
        try
        {
            if (!Directory.Exists(BackupRoot)) return;
            foreach (var dir in Directory.GetDirectories(BackupRoot))
            {
                var marker = Path.Combine(dir, "dockhub-jogo.txt");
                if (!File.Exists(marker)) continue;
                var name = File.ReadAllText(marker).Trim();
                var game = seed.FirstOrDefault(g =>
                    Normalize(g.Name) == Normalize(name) || Normalize(g.OriginalName) == Normalize(name));
                if (game == null) continue;
                var dst = Path.Combine(BackupRoot, game.Id);
                if (!string.Equals(Path.GetFullPath(dir), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                    CopyMissing(dir, dst);
            }
        }
        catch { }
    }

    // Teto de verdade: no máximo MaxBackups cópias NÃO fixadas por
    // jogo (fixadas fora da conta). Vale ao criar, ao substituir o
    // mesmo save, ao mudar o teto nas Opções e na abertura — cópia
    // antiga acima do teto não fica pra sempre. protectDir (cópia
    // sendo restaurada) nunca é apagada aqui.
    public static int PruneBackups(Game g, string? protectDir = null)
    {
        int deleted = 0, kept = 0;
        var seen = new HashSet<string>();
        foreach (var old in ListBackups(g))
        {
            if (IsPinnedBackup(old)) continue;
            bool protect = protectDir != null &&
                string.Equals(old, protectDir, StringComparison.OrdinalIgnoreCase);
            string fp = "";
            try { var m = Path.Combine(old, ".dockhub-impressao"); if (File.Exists(m)) fp = File.ReadAllText(m).Trim(); } catch { }
            bool duplicate = fp.Length > 0 && !seen.Add(fp);
            if (!protect) kept++; // protegido fica fora da conta do teto
            if (!protect && (duplicate || kept > MaxBackups))
            { try { Directory.Delete(old, true); deleted++; kept--; } catch { } }
        }
        return deleted;
    }
    public static string? MakeBackup(Game g, string motivo, string? protectDir = null)
    {
        if (string.IsNullOrWhiteSpace(g.SavePath)) return null; // sem save configurado: sem backup, sem erro
        if (!IsSafeSavePathForGame(g, g.SavePath))
            throw new InvalidOperationException("pasta de save insegura — confira em Editar (não pode ser a pasta do jogo/recomp, do DockHub, Jogos, Backups ou Dados)");
        if (!Directory.Exists(g.SavePath)) return null;
        // Save vazio não vira backup nem poda os bons.
        if (!Directory.EnumerateFiles(g.SavePath, "*", SearchOption.AllDirectories).Any()) return null;
        // Backup substitui o mesmo: impressão igual à da cópia mais
        // recente não cria outra — substitui aquela mesma cópia
        // (data/motivo frescos, contagem igual, sem pilha de iguais).
        // Fixado nunca é substituído. Manual e antes-de-restaurar
        // sempre copiam uma nova.
        var fingerprint = SaveFingerprint(g.SavePath);
        if (motivo is "antes-de-jogar" or "ao-fechar")
        {
            var latest = ListBackups(g).FirstOrDefault();
            if (latest != null && !IsPinnedBackup(latest) &&
                !string.Equals(latest, protectDir, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var marker = Path.Combine(latest, ".dockhub-impressao");
                    if (File.Exists(marker) && File.ReadAllText(marker).Trim() == fingerprint)
                    {
                        var renamed = Path.Combine(BackupRoot, g.Id,
                            DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" + motivo);
                        if (string.Equals(renamed, latest, StringComparison.OrdinalIgnoreCase))
                            return latest;
                        if (Directory.Exists(renamed)) renamed += "-" + Guid.NewGuid().ToString("N")[..6];
                        Directory.Move(latest, renamed);
                        try
                        {
                            WriteAtomic(Path.Combine(renamed, ".dockhub-leiame.txt"),
                                $"{DisplayTitle(g)} — backup de save do DockHub\r\nData: {DateTime.Now:dd/MM/yyyy HH:mm}\r\nMotivo: {motivo}\r\nVersão do recomp: {(string.IsNullOrWhiteSpace(g.InstalledVersion) ? "não identificada" : g.InstalledVersion)}\r\nRestaurável até sem o DockHub: copie o conteúdo desta pasta pra pasta de save do jogo.", preserveBak: true);
                        }
                        catch { }
                        PruneBackups(g, protectDir);
                        return renamed;
                    }
                }
                catch { return null; } // não deu pra substituir: cópia antiga intacta
            }
            else if (latest != null)
            {
                // Mais recente fixado/protegido com o mesmo save: nada a fazer.
                try
                {
                    var marker = Path.Combine(latest, ".dockhub-impressao");
                    if (File.Exists(marker) && File.ReadAllText(marker).Trim() == fingerprint)
                        return null;
                }
                catch { }
            }
        }
        var dir = Path.Combine(BackupRoot, g.Id,
            DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" + motivo);
        if (Directory.Exists(dir)) dir += "-" + Guid.NewGuid().ToString("N")[..6];
        bool hadLeiame = File.Exists(Path.Combine(g.SavePath, "LEIAME.txt"));
        var partial = dir + ".parcial-" + Guid.NewGuid().ToString("N")[..6];
        try { CopyDir(g.SavePath, partial); Directory.Move(partial, dir); }
        catch { try { if (Directory.Exists(partial)) Directory.Delete(partial, true); } catch { } throw; }
        try { WriteAtomic(Path.Combine(BackupRoot, g.Id, "dockhub-jogo.txt"), g.Name, preserveBak: true); } catch { }
        try
        {
            WriteAtomic(Path.Combine(dir, ".dockhub-impressao"), fingerprint, preserveBak: true);
            // LEIAME do próprio jogo nunca é sobrescrito: o nosso vai
            // no marcador; LEIAME.txt legível só nasce se não havia um.
            WriteAtomic(Path.Combine(dir, hadLeiame ? ".dockhub-leiame.txt" : "LEIAME.txt"),
                $"{DisplayTitle(g)} — backup de save do DockHub\r\nData: {DateTime.Now:dd/MM/yyyy HH:mm}\r\nMotivo: {motivo}\r\nVersão do recomp: {(string.IsNullOrWhiteSpace(g.InstalledVersion) ? "não identificada" : g.InstalledVersion)}\r\nRestaurável até sem o DockHub: copie o conteúdo desta pasta pra pasta de save do jogo.", preserveBak: true);
        }
        catch { }
        PruneBackups(g, protectDir);
        return dir;
    }
    public static List<string> ListBackups(Game g)
    {
        var root = Path.Combine(BackupRoot, g.Id);
        if (!Directory.Exists(root)) return new();
        // .parcial- de backup interrompido (queda de energia) não é
        // cópia válida: não conta na lista/saúde nem pode ser restaurado.
        return Directory.GetDirectories(root)
            .Where(d => !Path.GetFileName(d).Contains(".parcial-", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(d).Contains(".importando-", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d).ToList();
    }
    // Saúde do backup (ideia do Matrix): protegendo de verdade ou só
    // fingindo? Sem save/sem cópia = exposto; 1 cópia ou velha = atenção.
    public static DateTime? BackupDate(string dir)
    {
        var name = Path.GetFileName(dir);
        if (name.Length >= 19 && DateTime.TryParseExact(name[..19], "yyyy-MM-dd_HH-mm-ss",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var dt)) return dt;
        try { return Directory.GetLastWriteTime(dir); } catch { return null; }
    }
    // Nome legível da cópia: data + motivo em pt-BR, sem nome cru.
    public static (string When, string Reason) BackupLabel(string dir)
    {
        var name = Path.GetFileName(dir);
        var date = BackupDate(dir);
        string when = date == null ? name
            : date.Value.Date == DateTime.Today ? $"Hoje · {date.Value:HH:mm}"
            : date.Value.Date == DateTime.Today.AddDays(-1) ? $"Ontem · {date.Value:HH:mm}"
            : date.Value.ToString("dd/MM/yyyy · HH:mm");
        var cut = name.IndexOf('_', 20);
        var reason = cut >= 0 && cut + 1 < name.Length ? name[(cut + 1)..] : "";
        reason = reason switch
        {
            "antes-de-jogar" => "Antes de jogar",
            "ao-fechar" => "Ao fechar",
            "manual" => "Manual",
            "antes-de-restaurar" => "Antes de restaurar",
            "" => "Cópia",
            _ => char.ToUpperInvariant(reason[0]) + reason[1..].Replace('-', ' '),
        };
        return (when, reason);
    }
    public static (string Label, string Detail, int Level) BackupHealth(Game g, List<string> list, DateTime? now = null)
    {
        // Level: 0 exposto, 1 atenção, 2 protegido
        if (string.IsNullOrWhiteSpace(g.SavePath) || !Directory.Exists(g.SavePath))
        {
            // Sem save ATUAL é esperado em jogo ainda não jogado
            // (ex.: Bloodborne): não é "sem backup" se há cópias.
            string why = string.IsNullOrWhiteSpace(g.SavePath)
                ? "pasta de save não configurada" : "ainda sem save atual (não jogado ainda)";
            return list.Count > 0
                ? ("Sem save atual", $"{why} · {list.Count} {(list.Count == 1 ? "cópia guardada" : "cópias guardadas")}", 1)
                : ("Sem save atual", why + " · nenhuma cópia ainda", 1);
        }
        if (list.Count == 0) return ("Exposto", "nenhuma cópia ainda", 0);
        var latest = BackupDate(list[0]);
        var age = latest == null ? TimeSpan.MaxValue : (now ?? DateTime.Now) - latest.Value;
        string when = age.TotalHours < 1 ? "agora há pouco"
            : age.TotalHours < 24 ? $"há {(int)age.TotalHours}h"
            : age.TotalDays < 2 ? "ontem" : $"há {(int)age.TotalDays} dias";
        if (list.Count == 1) return ("Atenção", $"só 1 cópia · última {when}", 1);
        if (age.TotalDays > 7) return ("Atenção", $"última cópia {when}", 1);
        return ("Protegido", $"{list.Count} cópias · última {when}", 2);
    }
    public static void Restore(Game g, string backup)
    {
        if (!Directory.Exists(backup)) throw new DirectoryNotFoundException("backup não encontrado");
        if (!IsSafeSavePathForGame(g, g.SavePath))
            throw new InvalidOperationException("pasta de save insegura — confira em Editar antes de restaurar");
        // Backup de dentro da própria pasta de save também não vale.
        var backupFull = Path.GetFullPath(backup).TrimEnd(Path.DirectorySeparatorChar);
        var saveFull = Path.GetFullPath(g.SavePath).TrimEnd(Path.DirectorySeparatorChar);
        if (backupFull.StartsWith(saveFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            saveFull.StartsWith(backupFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("backup e pasta de save se contêm — restauração cancelada por segurança");
        MakeBackup(g, "antes-de-restaurar", protectDir: backup);
        // Restauração em etapas: copia pra pasta temporária ao lado e só
        // troca no fim — se a cópia falhar, o save atual continua intacto.
        var staged = g.SavePath.TrimEnd(Path.DirectorySeparatorChar) + ".restaurando-" + Guid.NewGuid().ToString("N")[..6];
        var old = g.SavePath.TrimEnd(Path.DirectorySeparatorChar) + ".anterior-" + Guid.NewGuid().ToString("N")[..6];
        try
        {
            CopyDir(backup, staged, skipMarkers: true);
            if (Directory.Exists(g.SavePath)) Directory.Move(g.SavePath, old);
            try { Directory.Move(staged, g.SavePath); }
            catch { if (Directory.Exists(old) && !Directory.Exists(g.SavePath)) Directory.Move(old, g.SavePath); throw; }
            // Troca já feita: falhar apagando o anterior não desfaz a
            // restauração (fica .anterior-* pra limpar na mão/abertura).
            try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (Exception ex) { Program.LogError(ex); }
        }
        finally { try { if (Directory.Exists(staged)) Directory.Delete(staged, true); } catch { } }
    }
    static readonly Dictionary<string, (DateTime Stamp, long Size)> _sizeCache = new();
    // Tamanho lógico da pasta inteira (igual ao Explorer), somando
    // todas as subpastas — inclusive arquivo/pasta oculto e de
    // sistema, que a enumeração padrão do .NET pula e o Explorer
    // conta (era peso faltando na pasta do Zelda). Arquivo/pasta
    // inacessível ou link não zera a conta inteira. fresh=true
    // ignora o cache: o mtime da raiz não muda quando arquivo entra
    // numa subpasta (ROM/assets do Longshot), e era isso que
    // deixava o tamanho velho na faixa.
    public static long DirSize(string dir, bool fresh = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
            var stamp = Directory.GetLastWriteTimeUtc(dir);
            if (!fresh)
                lock (_sizeCache)
                    if (_sizeCache.TryGetValue(dir, out var hit) && hit.Stamp == stamp) return hit.Size;
            long size = 0;
            var opts = new EnumerationOptions { AttributesToSkip = 0,
                IgnoreInaccessible = true, RecurseSubdirectories = false };
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                var cur = pending.Pop();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(cur, "*", opts))
                        try { size += new FileInfo(f).Length; } catch { }
                }
                catch { }
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(cur, "*", opts))
                    {
                        try
                        {
                            // Link/junction não entra: evita loop e
                            // contar pasta de fora como se fosse do jogo.
                            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch { continue; }
                        pending.Push(d);
                    }
                }
                catch { }
            }
            lock (_sizeCache) { if (_sizeCache.Count > 256) _sizeCache.Clear(); _sizeCache[dir] = (stamp, size); }
            return size;
        }
        catch { return 0; }
    }
    public static string FormatSize(long bytes)
    {
        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        return bytes switch
        {
            >= 1L << 30 => (bytes / 1073741824.0).ToString("0.0", pt) + " GB",
            >= 1 << 20 => (bytes / 1048576.0).ToString("0.0", pt) + " MB",
            >= 1 << 10 => (bytes / 1024.0).ToString("0.0", pt) + " KB",
            _ => $"{bytes} B",
        };
    }
    static void CopyDir(string src, string dst, bool skipMarkers = false)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            var name = Path.GetFileName(f);
            // Marcadores do DockHub só existem na raiz do backup e só
            // saem na restauração; LEIAME.txt do próprio jogo (raiz ou
            // subpasta) é arquivo do save e copia sempre.
            if (skipMarkers && (name.StartsWith(".dockhub-") || name == "LEIAME.txt")) continue;
            File.Copy(f, Path.Combine(dst, name), true);
        }
        foreach (var d in Directory.GetDirectories(src))
        {
            // Junction/symlink dentro do save: aborta em vez de
            // gerar cópia incompleta em silêncio.
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("pasta contém link/junction (" + Path.GetFileName(d) + ") — cópia cancelada pra não nascer incompleta");
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }

    // ---- Detecção automática na pasta Jogos/ ----
    static readonly string[] ExeBlacklist = { "uninstall", "unins", "setup", "installer", "crash", "updater", "update", "redist", "vcredist", "dxsetup", "dotnet", "helper", "report" };
    public static int ScoreExe(string exePath, string folderName)
    {
        var name = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
        if (ExeBlacklist.Any(b => name.Contains(b))) return -1;
        int score = 10;
        var folder = Normalize(folderName).Replace(" ", "").Replace("-", "");
        var flat = Normalize(name).Replace(" ", "").Replace("-", "").Replace("_", "");
        if (flat.Length >= 3 && folder.Contains(flat)) score += 40;
        if (name.Contains("recomp") || name.Contains("pc")) score += 10;
        try { if (new FileInfo(exePath).Length > 5_000_000) score += 10; } catch { }
        var depth = exePath.Split(Path.DirectorySeparatorChar).Length;
        score -= Math.Max(0, depth - 6);
        return score;
    }
    public static string? FindExe(string gameDir)
    {
        try
        {
            if (!Directory.Exists(gameDir)) return null;
            return Directory.EnumerateFiles(gameDir, "*.exe", SearchOption.AllDirectories)
                .Select(e => (Exe: e, Score: ScoreExe(e, Path.GetFileName(gameDir.TrimEnd(Path.DirectorySeparatorChar)))))
                .Where(x => x.Score >= 0)
                .OrderByDescending(x => x.Score).ThenBy(x => x.Exe.Length)
                .Select(x => x.Exe).FirstOrDefault();
        }
        catch { return null; }
    }
    public static string? FindCover(string gameDir)
    {
        try
        {
            if (!Directory.Exists(gameDir)) return null;
            foreach (var n in new[] { "cover", "capa", "poster", "boxart", "folder" })
                foreach (var ext in new[] { ".jpg", ".png", ".webp" })
                {
                    var f = Path.Combine(gameDir, n + ext);
                    if (File.Exists(f)) return f;
                }
            return Directory.EnumerateFiles(gameDir)
                .FirstOrDefault(f => new[] { ".jpg", ".png", ".webp" }.Contains(Path.GetExtension(f).ToLowerInvariant()));
        }
        catch { return null; }
    }
    public static string? FindSaveDir(string gameDir)
    {
        try
        {
            foreach (var n in new[] { "save", "saves", "savedata", "save-data" })
            {
                var d = Path.Combine(gameDir, n);
                if (Directory.Exists(d)) return d;
            }
        }
        catch { }
        return null;
    }
    // Reescaneia a pasta já selecionada do recomp: redescobre
    // executável e save nela e força a versão instalada de novo
    // (exe primeiro, pasta como reserva). Não apaga nada: só
    // atualiza os caminhos/versão do registro.
    public static (bool Ok, string? Version) RescanFolder(Game g, string? folder, bool computeSize = true)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder.Trim())) return (false, null);
            var dir = Path.GetFullPath(folder.Trim());
            g.RecompFolderPath = dir; // pasta selecionada fica guardada
            // Instalação antiga da aba Download morava em
            // Jogos\<jogo>\recomp: escaneando a pasta do jogo, o exe de
            // lá manda, não um exe velho solto. A nova mora em
            // Recomp\<jogo> na raiz e é escaneada direto.
            var recompDir = Path.Combine(dir, "Recomp");
            var exe = (Directory.Exists(recompDir) ? FindExe(recompDir) : null) ?? FindExe(dir);
            if (exe != null) g.ExePath = exe;
            // Tamanho da pasta do recomp selecionada (inteira, com
            // subpastas), medido de verdade no escaneamento.
            if (computeSize) g.FolderSizeBytes = DirSize(dir, fresh: true);
            var save = FindSaveDir(dir);
            if (save != null) g.SavePath = save;
            RecognizeKnown(g);
            // Pasta manda (manifesto do Bloodborne); exe é reserva.
            if (DetectVersionInFolder(dir) is { } folderVersion)
                g.InstalledVersion = folderVersion;
            else ApplyDetectedVersion(g, force: true);
            RestoreOfficialCover(g); // reescanear nunca troca capa/banner
            return (true, string.IsNullOrWhiteSpace(g.InstalledVersion) ? null : g.InstalledVersion);
        }
        catch { return (false, null); }
    }
}

public static class AppsCatalog
{
    // Mesmos 7 apps da seção "Apps para baixar" do relatório Software,
    // ícones oficiais reaproveitados de lá; clique abre o site oficial.
    // Sem domínio no card (pedido do Kawan): só nome + instalado/baixar.
    public static readonly (string Name, string Icon, string Url)[] Apps =
    {
        ("Brave", "app-brave.png", "https://brave.com/download/"),
        ("WinRAR", "app-winrar.png", "https://www.win-rar.com/download.html"),
        ("Steam", "app-steam.png", "https://store.steampowered.com/about/"),
        ("MSI Afterburner", "app-afterburner.png", "https://www.msi.com/Landing/afterburner/graphics-cards"),
        ("Recomp Launcher", "app-recomp.png", "https://github.com/elripalda/RecompLauncher"),
        ("Windhawk", "app-windhawk.png", "https://windhawk.net/"),
        ("Revo Uninstaller", "app-revo.png", "https://www.revouninstaller.com/revo-uninstaller-free-download/"),
    };
    // Notas do relatório Software, trazidas pro app pra ele poder sair:
}

public static class PcCatalog
{
    // Aba Meu PC: mesmas 11 peças, fotos e textos do relatório Meu PC.
    public record Part(string Name, string Cat, string Group, string Desc, string Img, string Badge = "");
    public static readonly Part[] Parts =
    {
        new("AMD Ryzen 7 9800X3D", "Processador", "nucleo", "96 MB 3D V-Cache · até 5,2 GHz", "pc-cpu.jpg", "Coração"),
        new("RTX 5070 Aorus Master 12G", "Placa de vídeo", "nucleo", "Gigabyte · 12 GB GDDR7 · 192 bits", "pc-gpu.jpg", "Força"),
        new("Aorus X870 Elite WiFi 7", "Placa-mãe", "nucleo", "Gigabyte · AM5 · DDR5", "pc-placa-mae.jpg"),
        new("Kingston Fury DDR5", "Memória RAM", "nucleo", "2×8 GB · 6000 MHz · CL30 · EXPO", "pc-ram.jpg"),
        new("SSD Kingston NVMe", "Armazenamento", "armazenamento", "2 TB · M.2", "pc-ssd-kingston.jpg"),
        new("SSD Patriot NVMe", "Armazenamento", "armazenamento", "500 GB · M.2", "pc-ssd-patriot.png"),
        new("Phantom Spirit 120 Evo", "Cooler", "nucleo", "Thermalright · torre dupla", "pc-cooler.jpg"),
        new("Corsair RM1200e", "Fonte", "nucleo", "1200 W · modular", "pc-fonte.jpg"),
        new("Alienware AW2725DM", "Monitor", "perifericos", "27\" QHD · 180 Hz · Fast IPS", "pc-monitor.jpg"),
        new("Logitech G Pro X Superlight 2", "Mouse", "perifericos", "Sem fio · Lightspeed", "pc-mouse.jpg"),
        new("Logitech G915 X Lightspeed", "Teclado", "perifericos", "Mecânico · Lightspeed", "pc-teclado.jpg"),
    };
}

public static class LauncherUpdate
{
    // Versão lida da própria build (fonte única: Directory.Build.props).
    // Nada de número à mão aqui: era assim que app/instalador/manifesto
    // dessincronizavam.
    public static readonly string Version = ReadOwnVersion();
    static string ReadOwnVersion()
    {
        try
        {
            var info = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var m = Regex.Match(info ?? "", @"\d+\.\d+\.\d+");
            if (m.Success) return m.Value;
        }
        catch (Exception ex) { Program.LogError(ex); }
        try
        {
            var fv = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion;
            var m = Regex.Match(fv ?? "", @"\d+\.\d+\.\d+");
            if (m.Success) return m.Value;
        }
        catch (Exception ex) { Program.LogError(ex); }
        return "0.0.0";
    }
    static readonly HttpClient DownloadHttp = CreateHttp(Timeout.InfiniteTimeSpan); // inatividade manda, não relógio total
    static readonly HttpClient CheckHttp = CreateHttp(TimeSpan.FromSeconds(15), noCache: true);
    static HttpClient CreateHttp(TimeSpan timeout, bool noCache = false)
    {
        var c = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = timeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub/" + Version);
        if (noCache)
        {
            c.DefaultRequestHeaders.CacheControl =
                new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
            c.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");
        }
        return c;
    }
    // Manifesto JSON remoto: { "versao": "1.9.8", "data": "2026-12-14",
    // "novidades": "...", "link": "https://github.com/Kawanwn/DockHub",
    // "download": "https://.../Instalar-DockHub.exe",
    // "sha256": "<hex do instalador>", "tamanho": 12345678 }
    // Com "download" (https), clicar em Atualização baixa o instalador,
    // confere tamanho/SHA-256, instala em silêncio e reabre atualizado.
    // Sem "download" (ou se algo falhar), abre o "link" pra baixar na mão.
    // Manifesto hospedado no repo público Kawanwn/DockHub. A cada versão nova,
    // atualizar o atualizacao.json lá no GitHub. Fonte é só a oficial:
    // override em config.json é ignorado (manifesto+download+sha da
    // mesma fonte não-oficial seria o caminho do atacante).
    public const string ManifestUrl = "https://raw.githubusercontent.com/Kawanwn/DockHub/main/atualizacao.json";
    public record Manifest(string Versao, string Data, string Novidades, string Link,
        string Download = "", string Sha256 = "", long Tamanho = 0);
    public static Manifest? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string Get(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
            long tamanho = 0;
            if (r.TryGetProperty("tamanho", out var t))
            {
                if (t.ValueKind == JsonValueKind.Number) t.TryGetInt64(out tamanho);
                else if (t.ValueKind == JsonValueKind.String) long.TryParse(t.GetString(), out tamanho);
            }
            var m = new Manifest(Get("versao"), Get("data"), Get("novidades"), Get("link"),
                Get("download").Trim(), NormalizeSha(Get("sha256")), tamanho);
            return string.IsNullOrWhiteSpace(m.Versao) ? null : m;
        }
        catch { return null; }
    }
    public static bool IsAvailable(Manifest? m) => m != null && GitHub.IsNewer(m.Versao, Version);

    // Auto-atualização só de URL https absoluta (nunca http/file/outro esquema).
    public static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    // Hosts oficiais do download: SÓ GitHub (release/raw/CDN). Host
    // temporário de arquivo nunca entra: auto-update executa o que
    // baixa, então a confiança é só da release oficial.
    public const long MaxInstallerBytes = 250L * 1024 * 1024;
    public static bool IsAllowedDownloadUrl(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;
        var host = uri.Host.ToLowerInvariant();
        return host is "github.com" or "raw.githubusercontent.com" or "api.github.com"
            || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }
    public static bool CanAutoUpdate(Manifest? m) => m != null && IsAllowedDownloadUrl(m.Download)
        && m.Tamanho > 0 && m.Tamanho <= MaxInstallerBytes
        && m.Sha256.Length == 64 && m.Sha256.All(Uri.IsHexDigit);
    // Falha de integridade/confiança: nunca cai pro link do manifesto.
    public sealed class IntegrityException(string message) : Exception(message);

    public static string NormalizeSha(string? sha) =>
        new string((sha ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    // Integridade: arquivo existe, tamanho bate (se o manifesto trouxer) e
    // SHA-256 bate (se trouxer; hash malformado também reprova).
    public static bool VerifyFile(string path, Manifest m)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) return false;
            if (m.Tamanho > 0 && info.Length != m.Tamanho) return false;
            if (!string.IsNullOrWhiteSpace(m.Sha256))
            {
                if (m.Sha256.Length != 64 || !m.Sha256.All(Uri.IsHexDigit)) return false;
                if (!string.Equals(ComputeSha256(path), m.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    // Textos curtos do card de download (pt-BR, vírgula decimal).
    static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
    public static string FormatMb(long bytes) => (bytes / 1048576.0).ToString("0.0", PtBr) + " MB";
    public static string FormatSpeed(double bytesPerSecond) =>
        bytesPerSecond >= 1048576 ? (bytesPerSecond / 1048576.0).ToString("0.0", PtBr) + " MB/s"
        : Math.Max(0, bytesPerSecond / 1024.0).ToString("0", PtBr) + " KB/s";

    public static string InstallerFileName(string versao) =>
        "Instalar-DockHub-" + Store.SanitizeFolder(versao) + ".exe";
    // /S instala sem perguntar, /esperar-pid espera este processo fechar
    // (senão o DockHub.exe aberto trava a sobrescrita), /D= atualiza na
    // pasta atual e /reabrir abre o DockHub novo no fim.
    public static string BuildInstallerArgs(string home, int pid) =>
        $"/S /reabrir /esperar-pid={pid} \"/D={home}\"";

    // Baixa o instalador com progresso (bytes baixados, total se conhecido),
    // confere tamanho/SHA-256 e só então promove o .part a arquivo final.
    // Qualquer falha apaga o parcial e lança — quem chama cai pro link manual.
    public static async Task DownloadAsync(Manifest m, string destPath, Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        if (!CanAutoUpdate(m)) throw new IntegrityException("manifesto sem download oficial conferível");
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        Store.EnsureFreeSpace(destPath, m.Tamanho, "baixar a atualização do DockHub");
        var part = destPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            using var resp = await Store.GetWithInactivityAsync(DownloadHttp, m.Download, ct);
            resp.EnsureSuccessStatusCode();
            // Host final depois de redirect também precisa ser oficial.
            var finalUrl = resp.RequestMessage?.RequestUri?.ToString();
            if (!IsAllowedDownloadUrl(finalUrl))
                throw new IntegrityException("o download redirecionou pra fora dos hosts oficiais");
            long? total = resp.Content.Headers.ContentLength ?? (m.Tamanho > 0 ? m.Tamanho : null);
            if (total is > MaxInstallerBytes)
                throw new IntegrityException("download maior que o teto de segurança");
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(part))
            {
                var buffer = new byte[81920];
                long done = 0; int read;
                while ((read = await Store.ReadWithInactivityAsync(src, buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (done > MaxInstallerBytes || (m.Tamanho > 0 && done > m.Tamanho))
                        throw new IntegrityException("download maior que o tamanho do manifesto");
                    progress?.Invoke(done, total);
                }
                await dst.FlushAsync(ct);
            }
            if (!await Task.Run(() => VerifyFile(part, m), ct))
                throw new IntegrityException("o instalador baixado não conferiu (tamanho/SHA-256)");
            // O instalador baixado precisa ser exatamente a versão do
            // manifesto (FileVersion), não outro arquivo com hash batendo.
            try
            {
                var fv = FileVersionInfo.GetVersionInfo(part).FileVersion;
                if (GitHub.CompareVersions(fv, m.Versao) != 0)
                    throw new IntegrityException($"o instalador baixado é a versão {fv}, não {m.Versao}");
            }
            catch (IntegrityException) { throw; }
            catch { throw new IntegrityException("não deu pra conferir a versão do instalador baixado"); }
            // Re-hash imediatamente antes de promover/executar.
            if (!await Task.Run(() => VerifyFile(part, m), ct))
                throw new IntegrityException("o instalador mudou depois da conferência");
            File.Move(part, destPath, true);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    // URL da conferência sempre com quebra de cache: o raw do GitHub/CDN
    // pode servir o manifesto velho por minutos e o aviso ficava preso.
    public static string CacheBustedUrl(string url, long stamp) =>
        url + (url.Contains('?') ? "&" : "?") + "v=" + stamp;

    // Segunda via do manifesto oficial: API do GitHub com o conteúdo cru.
    // O raw/CDN já serviu versão velha mesmo com cache-bust; se ele não
    // trouxer nada mais novo, a API confirma na hora (também sem cache).
    public const string ManifestApiUrl =
        "https://api.github.com/repos/Kawanwn/DockHub/contents/atualizacao.json?ref=main";
    public static Manifest? NewerManifest(Manifest? a, Manifest? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        int cmp = GitHub.CompareVersions(b.Versao, a.Versao);
        if (cmp != 0) return cmp > 0 ? b : a;
        return CanAutoUpdate(b) && !CanAutoUpdate(a) ? b : a;
    }
    static Manifest? _lastApiManifest;
    static async Task<Manifest?> FetchManifestAsync(string url, bool githubRaw = false)
    {
        try
        {
            if (githubRaw)
            {
                // API do GitHub entra na mesma fila dos recomps, com
                // ETag e sem cache-bust (URL estável): 304 = manifesto
                // igual ao da última vez, sem baixar de novo. Em pausa
                // por limite, nem consulta — o raw já foi tentado.
                using var resp = await GitHub.SendQueuedAsync(url.Trim(), CheckHttp,
                    req => req.Headers.Accept.ParseAdd("application/vnd.github.raw+json"));
                if (resp == null) return _lastApiManifest; // 304: igual ao anterior
                if (!resp.IsSuccessStatusCode) return null;
                return _lastApiManifest = Parse(await resp.Content.ReadAsStringAsync());
            }
            var fresh = CacheBustedUrl(url.Trim(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            using var req = new HttpRequestMessage(HttpMethod.Get, fresh);
            req.Headers.CacheControl =
                new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
            req.Headers.Pragma.ParseAdd("no-cache");
            using var resp2 = await CheckHttp.SendAsync(req);
            if (!resp2.IsSuccessStatusCode) return null;
            return Parse(await resp2.Content.ReadAsStringAsync());
        }
        catch { return null; } // erro de rede/limite não quebra nada
    }
    public static async Task<Manifest?> CheckAsync()
    {
        // Manifesto só do repo oficial, sem override de config.
        var first = await FetchManifestAsync(ManifestUrl);
        if (IsAvailable(first) && CanAutoUpdate(first)) return first;
        // Não apareceu nada novo no raw: confirma pela API antes de
        // dizer "atualizado" (cache velho não esconde a atualização).
        var api = await FetchManifestAsync(ManifestApiUrl, githubRaw: true);
        return NewerManifest(first, api);
    }
}

// Log de novidades do DockHub, embutido no app e visualizável em
// Opções → Novidades. A primeira entrada é sempre a versão atual;
// ao fechar uma versão nova, entra uma entrada nova no topo.
public static class DockHubChangelog
{
    public record Entry(string Versao, string Data, string[] Itens);
    public static readonly Entry[] Entries =
    {
        new("1.9.45", "23/12/2026", new[]
        {
            "Capricho visual escolhido: nome do jogo aparece no hover/foco do card, acima do tempo e da versão; botão Jogar da ficha preenchido no azul do Windows 11; item ativo da lateral em pílula tingida de azul igual à dos menus.",
            "Controle mais redondo: nas Opções, a linha inteira acende quando o interruptor está focado; aviso na tela não entra mais na navegação do D-pad — a ação dele é pelo R3 (ou mouse).",
        }),
        new("1.9.44", "23/12/2026", new[]
        {
            "Auditoria profunda setor por setor: instalador nunca fecha o Azahar com jogo aberto (pula a etapa dele e avisa), troca de arquivos com staging e rollback, e pacote single-file conferido de verdade antes de instalar — bundle quebrado não passa mais.",
            "Download e atualização mais seguros: tamanho divergente da release cancela, zip só apaga com a instalação concluída, arquivos que só existiam na instalação anterior atravessam a atualização e a versão instalada é a do zip que entrou.",
            "Backups e conferências sem travar: poda respeita a trava, backup protegido fora da conta do teto, LEIAME do jogo preservado e recuperação de troca interrompida. Controle nos diálogos, foco e rolagem preservados ao remontar telas.",
        }),
        new("1.9.43", "22/12/2026", new[]
        {
            "Menus e submenus no padrão das fotos: menu do jogo agrupado com separadores (jogar/ficha, pastas e backup, copiar caminho em submenu, atualização e editar), item pressionado/desativado no mesmo tom azul e separador discreto em todo menu.",
            "Teclado mais redondo: Esc fecha Opções, Novidades, Editar e Saúde; confirmação destrutiva nasce com foco no Cancelar e Enter não apaga nada; F1 mostra os atalhos igual ao ?.",
            "Avisos sem empilhar repetido e ação do aviso fecha o aviso ao clicar; pílula de estado saiu de cima da lateral e mora sobre a folha. Ícone de Apps virou grade de pontinhos, diferente do da Biblioteca, e card de console acende a borda também no foco de teclado/controle.",
        }),
        new("1.9.42", "22/12/2026", new[]
        {
            "Correção do instalador: o da 1.9.41 saiu com o pacote single-file sem o ponteiro do bundle gravado e nem abria janela ao clicar. Este instalador foi republicado pelo caminho comprovado, com o pacote conferido byte a byte antes de entregar, e mostra a versão logo na primeira linha.",
            "Instalação por cima igual às versões que abriam: fecha o DockHub aberto (inclusive na bandeja) antes de trocar o arquivo, mostra o progresso na janela e reabre o DockHub no fim; se algo falhar, o erro aparece na tela em vez de sumir em silêncio.",
        }),
        new("1.9.41", "22/12/2026", new[]
        {
            "Auditoria tela a tela: mensagens de estado que sumiam agora aparecem numa pílula discreta no canto (conferindo, instalando, erro); Ctrl+1..6 segue a ordem da lateral incluindo Emuladores e o analógico direito rola também nos Emuladores.",
            "Mais limpo igual ao Claude: Backups sem os 4 cards de número (resumo numa linha só), Opções agrupadas por seção, abas da ficha em cápsula segmentada, busca com botão de limpar e biblioteca vazia explicando o arrastar-e-soltar.",
            "Consistência: ícone de Apps diferente do Download, degradês quentes antigos esfriados pro azul, título do Meu PC no mesmo tamanho das outras telas, margens do topo iguais e confirmações com o nome da ação (Remover/Restaurar/Apagar).",
            "Sem perder lugar: Download e Backups remontam mantendo a rolagem, Emuladores não remonta à toa e Baixar de novo virou ação discreta quando já está em dia.",
            "Logo da sidebar só ícone + DockHub, sem o subtítulo debaixo.",
            "Sidebar sem o botão Mais: Jogos, Backups e Opções ficam direto visíveis no rodapé, sem abrir nada pra chegar neles.",
        }),
        new("1.9.40", "22/12/2026", new[]
        {
            "Cor de destaque nova: o laranja do Claude saiu e entrou o azul do Windows 11 — claro no detalhe sobre o preto (item ativo, logo, foco, bordas) e profundo onde preenche (interruptor ligado, barra de progresso). Os neutros esfriaram junto pra combinar; arquitetura, layout e comportamento intactos, e o feixe na cor de cada jogo continua o mesmo.",
            "Capricho a mais no mesmo padrão: recarregar sempre visível junto do botão de ocultar no topo da Biblioteca e do Download, numa cápsula segmentada discreta; menu do clique direito em folha bem arredondada com item tingido de azul; Opções com cantos mais arredondados e respiro maior.",
            "Ícone Vidro modernizado: squircle azul do Windows 11 pro roxo, 4 tiles limpos sem brilho exagerado, nítido também pequeno — igual em instalador, atalho, barra de tarefas, bandeja e dentro do app.",
            "Iniciar com o Windows removido: a opção saiu das Opções e o DockHub não se registra mais pra abrir sozinho — se uma versão antiga tinha ligado isso, a entrada é limpa ao atualizar/abrir.",
        }),
        new("1.9.39", "22/12/2026", new[]
        {
            "Capricho estilo Claude de verdade: o conteúdo agora mora numa folha quente arredondada sobre o preto limpo (sidebar mínima no preto, ficha do jogo segue tela cheia), títulos de página em serifada calma, menu lateral só com ícone de traço — sem caixinha — e o terracota só no item ativo e nos detalhes.",
            "Topo mínimo com botões circulares de verdade: ajustes, conferir e o ⋯ viraram ícones vetoriais discretos; busca em pílula escura larga, menu do clique direito quente e arredondado, avisos em pílula e Opções/Novidades/Saúde/Editar no mesmo padrão serifado. Nada de função saiu nem mudou de lugar — jogos, Azahar, saves e backups intactos.",
        }),
        new("1.9.38", "22/12/2026", new[]
        {
            "Tela principal limpa: Biblioteca só com título e grade — filtros, busca, ordenação, tamanho e conferir ficam atrás do botão discreto no topo (Ctrl+F revela a busca; filtro ativo já abre revelado). Na lateral, Jogos/Backups/Opções ficam atrás do Mais; Emuladores, Download e Backups escondem pastas/conferir/exportar atrás do ⋯. Nada de função saiu, só saiu da frente.",
            "Visual novo estilo Claude: fundo preto limpo, muito respiro, texto claro quente, pílulas escuras e ícones de traço discreto — o terracota aparece só no detalhe (logo, item ativo, foco e interruptor ligado). Biblioteca, ficha, Emuladores, Download, Meu PC e Opções no mesmo padrão, sem mudar comportamento, jogos nem saves.",
        }),
        new("1.9.37", "19/12/2026", new[]
        {
            "Omega Ruby fechando ao abrir: limpeza profunda uma vez no Azahar — cache de shader gerado sob o perfil da 1.9.33 sai pra backup (regenera sozinho), o MSAA experimental sai do config global e a config por jogo continua fora. Saves e o resto das configurações ficam.",
        }),
        new("1.9.36", "19/12/2026", new[]
        {
            "Omega Ruby: o instalador tira de vez qualquer configuração por jogo dele no Azahar (guardando cópia ao lado), sem depender do marcador da 1.9.33 — o jogo volta a abrir só com a configuração global nativa. Saves e o resto ficam.",
        }),
        new("1.9.35", "19/12/2026", new[]
        {
            "Revertido o perfil do Omega Ruby da 1.9.33: o instalador remove o perfil por jogo que ele tinha aplicado (restaurando o backup, se tinha) e o Omega volta a abrir com a configuração global do Azahar, do jeito que estava antes. Saves e o resto ficam.",
        }),
        new("1.9.34", "19/12/2026", new[]
        {
            "Download: botões de pasta saíram da linha do Azahar — Pasta Emuladores fica no topo, junto da Pasta Recomp.",
            "Emuladores: grade de consoles com o Azahar primeiro (clique abre o emulador; os outros abrem a pasta de ROMs deles) e Pasta ROMs/Pasta Emuladores no canto superior direito, igual ao Download.",
        }),
        new("1.9.33", "19/12/2026", new[]
        {
            "Omega Ruby sem tela preta: perfil estável só pra ele no Azahar (Vulkan 6x, Anime4K, MSAA 4x, sem compilação assíncrona/cache de shader em disco) e cache dele limpo uma vez — config global e saves ficam.",
        }),
        new("1.9.32", "19/12/2026", new[]
        {
            "Azahar na aba Download: confere a última versão oficial no GitHub e atualiza o emulador embutido quando precisar, preservando saves e configurações.",
            "Botões Pasta Emuladores e Pasta ROMs (subpastas NDS, 3DS, Switch, GBA, PSP, PS2 e N64) na aba Emuladores e na linha do Azahar no Download.",
            "Meu PC só exposição das peças: barra de contagens e filtros saíram.",
            "Pasta dos recomps agora é Recomp, com R maiúsculo (renomeia sozinha).",
            "Aba Emuladores com identidade própria: hero do Azahar em gradiente, versão e botão de abrir — sem selo de instalado.",
        }),
        new("1.9.31", "19/12/2026", new[]
        {
            "Clicar no Azahar na aba Emuladores abre o emulador direto, sem esconder o DockHub e sem tela intermediária.",
        }),
        new("1.9.30", "19/12/2026", new[]
        {
            "Azahar abre de verdade: instalador fecha o Azahar aberto antes de extrair (arquivo travado deixava o pacote parcial), confere o executável extraído e limpa config/cache herdados que impediam a abertura — saves ficam.",
            "Pasta 3DS antiga removida da pasta do DockHub: saves e jogos dela migram pra Emuladores\\Azahar antes de apagar, com conferência de tamanho.",
        }),
        new("1.9.29", "19/12/2026", new[]
        {
            "Aba Emuladores só com o Azahar em formato de ícone oficial, igual aos apps — jogos e configurações saíram da aba.",
            "Azahar limpo do GitHub dentro da pasta do DockHub (Emuladores\\Azahar), abrindo normal com as configurações nativas dele, sem preset forçado nosso.",
        }),
        new("1.9.28", "19/12/2026", new[]
        {
            "Aba 3DS virou Emuladores: só o Azahar pra clicar e abrir, sem configurações na aba; os jogos seguem abrindo direto pela capa.",
            "Removido o FPS nosso por cima do jogo — fica só o FPS do próprio Azahar, na barra de status dele.",
            "Jogo abre uma vez, estável: sem escada de reabertura e sem apagar a config do Azahar a cada abertura (língua e ajustes dele ficam).",
        }),
        new("1.9.27", "19/12/2026", new[]
        {
            "3DS: corrigido o Azahar abrir e fechar depois de alguns segundos — config limpa gerada a cada abertura (backup da antiga guardado), pasta de dados conferida gravável e cache de shader limpo.",
            "Se o motor gráfico cair na abertura, tenta o outro motor e depois perfil seguro sozinho, em vez de fechar; a queda fica registrada em 3DS\\azahar-launch.log com código de saída e fim do log do Azahar.",
            "Tudo do Azahar portátil dentro da pasta do DockHub: emulador, jogos, capas, saves e configs em 3DS\\Azahar\\user, sem depender de AppData.",
        }),
        new("1.9.26", "19/12/2026", new[]
        {
            "3DS sem emulador nosso: o Azahar oficial do GitHub (2127.1.1) mora dentro do DockHub e a capa do jogo abre direto nele, igual aos recomps.",
            "Configurações rápidas do Azahar na aba 3DS: resolução, Anime4K, MSAA, motor gráfico, turbo, FPS e DualSense — padrão do teu setup, valem na próxima abertura.",
            "Saves e configs antigos migrados pra pasta do Azahar; o emulador nosso foi removido na instalação.",
        }),
        new("1.9.25", "19/12/2026", new[]
        {
            "3DS igual aos recomps: o Azahar mesmo mora dentro do DockHub e abre direto pela capa do jogo, sem biblioteca intermediária — configs do setup, FPS e reboot da língua mantidos.",
            "Capas dos recomps, apps e 3DS alinhadas à esquerda em grade, sem centralizar.",
            "DockHub sempre abre maximizado no tamanho da tela (1440p), inclusive voltando da bandeja e ao fechar o jogo.",
        }),
        new("1.9.24", "19/12/2026", new[]
        {
            "Aba 3DS nova: o emulador de 3DS mora dentro do DockHub, tudo num lugar só — capa pura, clique abre o jogo direto.",
            "Visual dos menus e configurações do 3DS no nosso padrão, FPS no canto inferior esquerdo e reboot depois de selecionar a língua continua no jogo.",
        }),
        new("1.9.23", "15/12/2026", new[]
        {
            "Janela e diálogos nunca abrem maiores que a área útil do monitor; em tela grande nada muda.",
            "Barra da Biblioteca sem cortar o filtro Atualização; a busca ocupa o resto da largura.",
            "Janela baixa não esconde Jogos, Backups e Opções da lateral; a lista de atualizações encolhe antes.",
            "Ficha do jogo: as pílulas de informação quebram pra outra linha em janela estreita, sem cortar texto.",
            "Download sem resposta do GitHub mostra o erro com Tentar de novo, sem ficar em conferindo pra sempre.",
            "Selo de atualização só em jogo instalado; sem instalar, o Download mostra Baixar.",
            "Apps sem card sozinho na segunda fileira e margens iguais nas telas; textos miúdos mais legíveis.",
        }),
        new("1.9.22", "15/12/2026", new[]
        {
            "Reiniciar depois de erro repetido funciona de verdade mesmo com Fechar pra bandeja ligado.",
            "Instalador manual nunca mata o DockHub: pede pra sair, espera o jogo fechar com backup e, se não der, cancela avisando sem alterar nada.",
            "Bandeja viva: menu reconstruído com Continuar no jogo certo, jogo rodando e atualização clicável; tooltip mostra o estado.",
            "Download confere espaço livre antes de baixar/extrair e avisa se ficar travado sem receber dados.",
            "Backup reconhece save mudado pelo conteúdo, não só por tamanho e data.",
            "Zip com nome problemático pro Windows ou arquivo duplicado é recusado na extração.",
            "Arrastar o .zip do recomp oferece instalar pelo fluxo seguro; zip desconhecido avisa em vez de ignorar.",
            "Opções mais larga, linha inteira clicável, Importar exportação guiado, Saúde dos jogos e Pacote de diagnóstico.",
            "Atualização automática só baixa da release oficial no GitHub.",
        }),
        new("1.9.21", "14/12/2026", new[]
        {
            "Apps sem foco preso de verdade: clicar num ícone (Brave e os outros) e tirar o mouse apaga o destaque na hora, mesmo voltando do navegador; destaque só no hover, teclado e controle.",
        }),
        new("1.9.20", "14/12/2026", new[]
        {
            "Correção do foco preso: clicar num jogo ou num app não deixa mais o card aceso depois de tirar o mouse; o destaque de foco fica só no teclado e no controle.",
            "Biblioteca sem fundo ambiente no hover: passar o mouse num jogo mantém o fundo normal da tela.",
            "Fechar no X volta pra bandeja de verdade: ícone registrado no relógio do Windows, com Abrir e Sair no menu.",
        }),
        new("1.9.19", "14/12/2026", new[]
        {
            "Ícone igual ao do app Android: squircle azul e roxo com os 4 tiles de vidro e o branco pérola, redesenhado um a um em 16, 20, 24, 32, 40, 48, 64 e 256px pra barra de tarefas ficar nítida sem virar mancha.",
        }),
        new("1.9.18", "14/12/2026", new[]
        {
            "Ícone antigo de volta, redesenhado pra tamanho pequeno: D verde com play branco no círculo escuro, desenhado um a um em 24, 32, 40 e 48px pra barra de tarefas ficar nítida.",
        }),
        new("1.9.17", "14/12/2026", new[]
        {
            "Ícone de vidro refinado redesenhado pra tamanho pequeno: placa e 4 tiles grandes e coloridos, desenhados um a um em 24, 32, 40 e 48px pra barra de tarefas ficar nítida sem virar mancha.",
        }),
        new("1.9.16", "14/12/2026", new[]
        {
            "Ícone multitamanhos de verdade: em tamanho pequeno (barra de tarefas) vai só o símbolo de 4 tiles, nítido a 32px, sem virar mancha.",
            "Correção do instalador: ele lia uma versão antiga fixa e cancelava a atualização sem trocar o programa; agora lê a versão da própria build e atualiza por cima de verdade, mantendo Jogos, recomp, Backups e Dados.",
        }),
        new("1.9.15", "14/12/2026", new[]
        {
            "Teto de backups segurando de verdade, padrão só 2 cópias por jogo: acima do limite sai ao criar, ao mudar o teto e na abertura; fixadas continuam fora da conta.",
            "Jogo ainda não jogado mostra Sem save atual, separado das cópias já guardadas.",
            "Aba Arquivos com pasta, executável, save, tamanho e versão; Apps alinhado ao topo igual às outras telas.",
            "Meu PC sem o rótulo errado de núcleo, numerais alinhados; apagar backup afastado dos outros botões e novidades sem tradução misturada.",
        }),
        new("1.9.14", "14/12/2026", new[]
        {
            "Consultas ao GitHub em fila: uma de cada vez, com intervalo entre elas e ETag guardado, pra não estourar o limite de consultas.",
            "Se o GitHub limitar, o DockHub espera o horário que ele mandar e avisa quando volta, sem ficar tentando à toa.",
            "Capas em cache no tamanho do card, com folga pro hover ficar nítido e a mesma animação de sempre; trocar P/M/G reaproveita a capa maior já decodificada.",
        }),
        new("1.9.13", "14/12/2026", new[]
        {
            "Espaçamento único em todas as telas: margens, respiros e alinhamentos na mesma escala, sem tela deslocada das outras.",
            "Contexto sem poluir: frase curta em cada linha das Opções, caminho do save ao passar o mouse no backup e nome do arquivo no Download ao passar o mouse ou se der erro.",
            "Ícone da bandeja redesenhado pra ler bem pequeno, sem virar mancha.",
            "Textos sem inglês vazando: erro do sistema agora aparece explicado em português.",
            "Backups por jogo com regra única: 5, 10, 20 ou 30 cópias, fixadas fora da conta.",
            "DualSense completo: Options abre as Opções, Triângulo abre o menu do card, Create foca a busca, analógico direito rola a tela e L2/R2 rolam a página.",
        }),
        new("1.9.12", "14/12/2026", new[]
        {
            "Ícone novo de vidro refinado em tudo: janela, barra de tarefas, bandeja, atalhos e instalador, nítido também em tamanho pequeno.",
        }),
        new("1.9.11", "14/12/2026", new[]
        {
            "Correção de abertura: se uma instância antiga ficar presa na bandeja sem responder, clicar de novo abre o DockHub em vez de não acontecer nada.",
            "Voltar da bandeja força a janela visível na frente; instalador fecha processo travado da pasta antes de atualizar.",
        }),
        new("1.9.10", "14/12/2026", new[]
        {
            "Telas redistribuídas na largura toda, sem faixa vazia concentrada num lado: Biblioteca, Download, Backups, Meu PC e ficha aproveitam a janela inteira.",
            "Visual mais limpo: sem númerozinho nas atualizações da lateral, Download sem nome de arquivo e sem versão repetida nas linhas.",
            "Ficha enxuta: Atualizações sem pílulas e linhas repetidas e Saves sem selo duplicado.",
            "Backups com botões no topo alinhados ao título e ação principal única; Meu PC sem linha de specs nem contagem repetida.",
            "Teclado completo: setas navegam igual ao controle, Ctrl+F busca, Ctrl+1..5 troca de aba, Esc fecha e o foco volta pro card ao fechar a ficha.",
        }),
        new("1.9.8", "14/12/2026", new[]
        {
            "Meu PC sem a faixa de uso ao vivo: só as peças, direto ao ponto.",
            "Download sem nome do recomp nas linhas e título Aplicativos alinhado à esquerda.",
            "Backups sem frases pequenas nos cartões e Opções sem descrições nas linhas.",
            "Biblioteca sem ordenação por nome: fica último jogado ou tempo jogado.",
        }),
        new("1.9.7", "14/12/2026", new[]
        {
            "Motor visual novo: Avalonia 12.2.1, mais rápido e moderno por dentro.",
            "Download de recomp com checksum conferido: arquivo diferente do esperado não instala.",
            "Backups por jogo configurável nas Opções (5, 10 ou 20 cópias; fixados ficam).",
            "Arquivos internos com escrita atômica e checklist de regressão pós-update.",
        }),
        new("1.9.6", "14/12/2026", new[]
        {
            "Ficha com faixa única consolidada: status, tempo, última vez, versão do recomp, atualização, backup e tamanho juntos no pé do banner.",
            "Copiar log nas Opções: copia o log de erro pra mandar quando algo der errado.",
            "Biblioteca com respiro entre as capas, sem ficar colado.",
            "Bandeja dormindo de verdade enquanto joga: sem timer sondando e sem renderizar.",
        }),
        new("1.9.5", "14/12/2026", new[]
        {
            "Log de novidades em Opções → Novidades: o que mudou em cada versão, com a atual marcada.",
            "Meu PC com clock ao vivo da CPU e da GPU junto do uso.",
            "Telas mais limpas: Biblioteca só de capa pura (sem nome embaixo, sem stats), sem barra de status no rodapé, Download sem subtítulo, ficha sem nome do recomp abaixo do título (capa fica), título Aplicativos, Meu PC sem linha de specs, Backups sem caminho e Opções sem subtítulo.",
        }),
        new("1.9.4", "14/12/2026", new[]
        {
            "Download: botão Abrir pasta ao lado do baixar, direto na pasta extraída do recomp; linhas sem textos repetidos e botões do topo na direita.",
            "Atualizações na sidebar só aparecem quando tem versão nova.",
            "Meu PC com uso ao vivo no topo: CPU, GPU, RAM e VRAM.",
            "Biblioteca limpa: só o nome oficial abaixo da capa, P/M/G em pílula única, fundo do hover mais suave e estado vazio centralizado.",
            "Novidades das releases traduzidas em pt-BR e linhas elegantes de divisão em degradê.",
            "Apps sem subtítulo e Backups sem textos repetidos.",
        }),
        new("1.9.3", "14/12/2026", new[]
        {
            "Aba Download na raiz do DockHub: o zip baixa, extrai na pasta recomp e se apaga; save e configurações ficam.",
            "Steam removida do app (fica só o app Steam na aba Apps).",
            "Atualização do DockHub dentro das Opções, com barra ao baixar.",
            "Atualizações acima do SISTEMA, minimalistas, com mini capa de cada recomp.",
        }),
        new("1.9.2", "13/12/2026", new[]
        {
            "Aba de download dos recomps e ícone refinado na logo e na barra de tarefas.",
            "Meu PC sem outra tela: tudo direto nos cards.",
            "Backup substitui o mesmo quando o save não muda, sem empilhar cópia.",
            "Iniciar minimizado com o Windows em uma opção só.",
            "Animações leves ao alternar abas, nos cards, na ficha e nos avisos.",
        }),
        new("1.9.1", "13/12/2026", new[]
        {
            "Ficha larga alinhada à capa e Opções sem vazio embaixo.",
            "Peso real da pasta do Zelda igual ao Explorer.",
            "Varredura de erros: backup, auto-update, manifesto, controle e estado vazio corrigidos.",
        }),
        new("1.9.0", "13/12/2026", new[]
        {
            "Backup só quando o save muda de verdade, com opção de fixar a cópia.",
            "Saúde do jogo em 1 clique e Exportar tudo (.zip) na aba Backups.",
            "Continuar o último jogo pelo menu da bandeja.",
            "Apps, Meu PC, Atualizações e Saves centralizados e mais limpos.",
        }),
        new("1.8.1", "13/12/2026", new[]
        {
            "Tamanho da pasta do Zelda corrigido, somando a pasta inteira.",
            "Longshot ligado ao projeto dele, mostrando a última release estável.",
        }),
        new("1.8.0", "13/12/2026", new[]
        {
            "Auditoria completa: erros corrigidos e otimizações aplicadas.",
            "Ficha com arte do jogo no fundo e fundo ambiente sem piscada.",
            "Saves e Atualizações em pílulas modernas e minimalistas.",
        }),
    };
}

public static class GitHub
{
    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub/" + LauncherUpdate.Version);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    // Aceita "owner/repo", URL do GitHub ou URL de releases; devolve "owner/repo" ou null.
    public static string? ParseRepo(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim();
        var m = Regex.Match(s, @"github\.com[/:]([\w.-]+)/([\w.-]+)", RegexOptions.IgnoreCase);
        if (m.Success) return Clean(m.Groups[1].Value, m.Groups[2].Value);
        m = Regex.Match(s, @"^([\w.-]+)/([\w.-]+)$");
        if (m.Success) return Clean(m.Groups[1].Value, m.Groups[2].Value);
        return null;
        static string Clean(string o, string r) => $"{o}/{(r.TrimEnd('/').EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? r.TrimEnd('/')[..^4] : r.TrimEnd('/'))}";
    }

    // Longshot: Forgejo em git.magicbean.dev. Aceita a URL do projeto
    // (com ou sem /releases) e devolve "owner/repo" daquele servidor.
    public static string? ParseForgejoRepo(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var m = Regex.Match(input.Trim(), @"git\.magicbean\.dev[/:]([\w.-]+)/([\w.-]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var repo = m.Groups[2].Value.TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        return $"{m.Groups[1].Value}/{repo}";
    }
    public static bool HasRepo(Game g) => ParseRepo(g.GithubRepo) != null || ParseForgejoRepo(g.GithubRepo) != null;
    // Estável de verdade: sem rascunho, sem pré-release e sem tag
    // nightly/rc/beta/alpha — Longshot publica nightly toda hora.
    public static bool IsStableRelease(JsonElement r)
    {
        if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return false;
        if (r.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return false;
        var tag = r.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? "" : "";
        return tag.Length > 0 && !Regex.IsMatch(tag, @"(?i)nightly|alpha|beta|rc\.?\d|preview");
    }

    // Extrai os números da versão: "windows-v1.9.9" -> [1,9,9], "v0.7.1-beta.1" -> [0,7,1]
    public static int[] VersionParts(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return Array.Empty<int>();
        var m = Regex.Match(v, @"\d+(?:\.\d+)+|\d+");
        if (!m.Success) return Array.Empty<int>();
        return m.Value.Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
    }

    public static int CompareVersions(string? a, string? b)
    {
        var pa = VersionParts(a); var pb = VersionParts(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        // Mesmos números: versão final ganha de beta/rc/alpha com o mesmo número.
        bool preA = IsPre(a), preB = IsPre(b);
        if (preA != preB) return preA ? -1 : 1;
        if (!preA) return 0; // "v1.4.4" e "1.4.4" são a mesma versão
        // Ambos pré-release: desempata pelo sufixo (beta.2 > beta.1), sem o prefixo.
        // Sufixo pré-release comparado por número (beta.10 > beta.2).
        static int[] SuffixNums(string? v) =>
            Regex.Matches(v ?? "", @"\d+").Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToArray();
        var sa = SuffixNums(a); var sb = SuffixNums(b);
        for (int i = 0; i < Math.Max(sa.Length, sb.Length); i++)
        {
            int x = i < sa.Length ? sa[i] : 0, y = i < sb.Length ? sb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }
    static bool IsPre(string? v) => v != null && Regex.IsMatch(v, @"(?i)alpha|beta|rc\.?\d|preview|nightly");
    public static bool IsNewer(string? latest, string? installed) => CompareVersions(latest, installed) > 0;

    // Escolhe o asset do Windows: prefere .zip/.exe com windows/win/x64,
    // descarta linux/macos/AppImage/.sig/fonte. Empate no topo -> null (abrir a página).
    // Download direto continua só o zip (HasDownloadAsset); exe solto
    // escolhido aqui só serve de referência, baixar é na página.
    public static (string Name, string Url, long Size, string Digest)? PickAsset(
        List<(string Name, string Url, long Size, string Digest)> assets)
    {
        var scored = assets
            .Select(a => (a.Name, a.Url, a.Size, a.Digest, Score: ScoreAsset(a.Name)))
            .Where(a => a.Score > 0)
            .OrderByDescending(a => a.Score).ToList();
        if (scored.Count == 0) return null;
        if (scored.Count > 1 && scored[0].Score == scored[1].Score) return null;
        return (scored[0].Name, scored[0].Url, scored[0].Size, scored[0].Digest);
    }
    public static int ScoreAsset(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.EndsWith(".sig") || n.EndsWith(".sha256") || n.EndsWith(".txt") ||
            n.Contains("linux") || n.Contains("macos") || n.Contains("darwin") ||
            n.Contains("appimage") || n.EndsWith(".dmg") || n.EndsWith(".tar.gz") ||
            n.Contains("-src") || n.Contains("source") || n.Contains("aarch64") || n.Contains("arm64"))
            return 0;
        int score = 0;
        if (n.EndsWith(".zip")) score += 40;
        else if (n.EndsWith(".exe")) score += 35;
        else return 0;
        if (n.Contains("windows") || n.Contains("-win") || n.Contains("win64")) score += 30;
        if (n.Contains("x64") || n.Contains("x86_64")) score += 10;
        if (n.Contains("noavx2")) score -= 5; // variante de compatibilidade, só se não houver a normal
        return score;
    }

    public enum CheckResult { Ok, NoRepo, NotFound, RateLimited, Error }

    // ---- Fila de consultas à API (GitHub/Forgejo) ----
    // Sem login o GitHub permite 60 consultas/hora por IP e ainda
    // aplica limite secundário pra rajada. Antes eram 2 em paralelo
    // sem intervalo, ETag só em memória e qualquer 403 virava
    // "limite". Agora: fila serial (1 por vez), intervalo mínimo
    // entre consultas, ETag e pausa guardados em Dados/ (sobrevivem
    // a fechar/abrir), 403 comum separado de limite de verdade e
    // pausa até o horário que o servidor mandar (Retry-After ou
    // X-RateLimit-Reset) — em pausa, nem tenta consultar.
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);
    static readonly SemaphoreSlim _queue = new(1, 1);
    static readonly Dictionary<string, string> _etags = new();
    static readonly Dictionary<string, DateTimeOffset> _cooldowns = new();
    static DateTimeOffset _lastStart = DateTimeOffset.MinValue;
    static bool _stateLoaded;
    static string StatePath => Path.Combine(Store.Root, "github-fila.json");
    public sealed class RateLimitException(DateTimeOffset until)
        : Exception("limite de consultas atingido") { public DateTimeOffset Until { get; } = until; }
    public static DateTimeOffset? RateLimitedUntil =>
        _cooldowns.TryGetValue("api.github.com", out var u) && u > DateTimeOffset.Now ? u : null;
    public static string RateLimitMessage() => RateLimitedUntil is { } u
        ? $"Limite de consultas do GitHub atingido. Volta às {u.LocalDateTime:HH:mm} — tento de novo depois disso."
        : "Limite de consultas atingido por agora. Tente de novo mais tarde.";

    // Limite de verdade: 429 sempre; 403 só com remaining=0,
    // Retry-After ou mensagem de rate limit (403 comum é outra
    // coisa — proibido de verdade — e não vira pausa).
    public static bool IsRateLimitResponse(int status, string? remaining, string? retryAfter, string? body) =>
        status == 429 || (status == 403 &&
            (remaining?.Trim() == "0" || !string.IsNullOrWhiteSpace(retryAfter) ||
             (body ?? "").Contains("rate limit", StringComparison.OrdinalIgnoreCase)));
    // Até quando pausar: Retry-After (segundos ou data) manda;
    // senão X-RateLimit-Reset (epoch); sem nada, 5 min. Teto 2h.
    public static DateTimeOffset RetryUntil(DateTimeOffset now, string? retryAfter, string? resetEpoch)
    {
        DateTimeOffset until;
        if (long.TryParse(retryAfter?.Trim(), out var secs) && secs > 0) until = now.AddSeconds(secs);
        else if (DateTimeOffset.TryParse(retryAfter, CultureInfo.InvariantCulture,
                     DateTimeStyles.AssumeUniversal, out var when)) until = when;
        else if (long.TryParse(resetEpoch?.Trim(), out var epoch) && epoch > 0)
            until = DateTimeOffset.FromUnixTimeSeconds(epoch);
        else until = now.AddMinutes(5);
        if (until <= now) until = now.AddMinutes(1);
        return until > now.AddHours(2) ? now.AddHours(2) : until;
    }
    public static TimeSpan QueueDelay(DateTimeOffset lastStart, DateTimeOffset now) =>
        lastStart == DateTimeOffset.MinValue || now - lastStart >= MinInterval
            ? TimeSpan.Zero : MinInterval - (now - lastStart);

    static void LoadState()
    {
        if (_stateLoaded) return;
        _stateLoaded = true;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
            var r = doc.RootElement;
            if (r.TryGetProperty("etags", out var et) && et.ValueKind == JsonValueKind.Object)
                foreach (var kv in et.EnumerateObject())
                    if (kv.Value.ValueKind == JsonValueKind.String) _etags[kv.Name] = kv.Value.GetString() ?? "";
            if (r.TryGetProperty("pausas", out var pa) && pa.ValueKind == JsonValueKind.Object)
                foreach (var kv in pa.EnumerateObject())
                    if (kv.Value.TryGetInt64(out var epoch))
                    {
                        var u = DateTimeOffset.FromUnixTimeSeconds(epoch);
                        if (u > DateTimeOffset.Now) _cooldowns[kv.Name] = u;
                    }
        }
        catch { /* sem estado salvo: começa do zero */ }
    }
    static void SaveState()
    {
        try
        {
            while (_etags.Count > 64) _etags.Remove(_etags.Keys.First());
            var json = JsonSerializer.Serialize(new
            {
                etags = _etags,
                pausas = _cooldowns.Where(kv => kv.Value > DateTimeOffset.Now)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.ToUnixTimeSeconds()),
            });
            Store.WriteAtomic(StatePath, json);
        }
        catch { /* guardar ETag/pausa nunca derruba a consulta */ }
    }
    static string? Header(HttpResponseMessage resp, string name) =>
        resp.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    // GET pela fila, condicional (ETag): null = 304, nada mudou.
    // Limite de verdade lança RateLimitException (com o horário de
    // volta) em vez de devolver resposta — quem chama para a leva
    // inteira em vez de gastar consulta em cada jogo.
    public static async Task<HttpResponseMessage?> SendQueuedAsync(
        string url, HttpClient client, Action<HttpRequestMessage>? configure = null, bool useEtag = true)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "";
        await _queue.WaitAsync();
        try
        {
            LoadState();
            if (_cooldowns.TryGetValue(host, out var until) && until > DateTimeOffset.Now)
                throw new RateLimitException(until);
            var delay = QueueDelay(_lastStart, DateTimeOffset.Now);
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (useEtag && _etags.TryGetValue(url, out var etag))
                req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            configure?.Invoke(req);
            _lastStart = DateTimeOffset.Now;
            var resp = await client.SendAsync(req);
            bool dirty = false;
            if (resp.Headers.ETag?.Tag is { } tag && _etags.GetValueOrDefault(url) != tag)
            { _etags[url] = tag; dirty = true; }
            if (resp.StatusCode == HttpStatusCode.NotModified)
            { resp.Dispose(); if (dirty) SaveState(); return null; }
            if ((int)resp.StatusCode is 403 or 429)
            {
                var body = await resp.Content.ReadAsStringAsync();
                var retryAfter = Header(resp, "Retry-After");
                if (IsRateLimitResponse((int)resp.StatusCode,
                        Header(resp, "X-RateLimit-Remaining"), retryAfter, body))
                {
                    var back = RetryUntil(DateTimeOffset.Now, retryAfter,
                        Header(resp, "X-RateLimit-Reset"));
                    _cooldowns[host] = back;
                    SaveState();
                    resp.Dispose();
                    throw new RateLimitException(back);
                }
                // 403 comum: devolve com o corpo recolocado pra leitura.
                var media = resp.Content.Headers.ContentType?.MediaType;
                resp.Content = new StringContent(body, Encoding.UTF8, media ?? "application/json");
                if (dirty) SaveState();
                return resp;
            }
            // Cota zerou numa resposta boa: já pausa até resetar,
            // em vez de descobrir batendo no limite na próxima.
            if (Header(resp, "X-RateLimit-Remaining")?.Trim() == "0" &&
                long.TryParse(Header(resp, "X-RateLimit-Reset")?.Trim(), out var reset))
            {
                var back = DateTimeOffset.FromUnixTimeSeconds(reset);
                if (back > DateTimeOffset.Now) { _cooldowns[host] = back; dirty = true; }
            }
            if (dirty) SaveState();
            return resp;
        }
        finally { _queue.Release(); }
    }
    static Task<HttpResponseMessage?> GetConditionalAsync(string url, bool useEtag = true) => SendQueuedAsync(url, Http, null, useEtag);

    // Azahar (emulador 3DS embutido): release oficial do GitHub.
    // O asset certo é o zip portátil MSVC — fora installer, MXE,
    // libretro e outras plataformas.
    public const string AzaharRepo = "azahar-emu/azahar";
    public const string AzaharBundledVersion = "2127.1.1"; // o que vem no instalador
    public record AzaharRelease(string Tag, string Name, string Url, long Size, string Digest, string PageUrl);
    public static (string Name, string Url, long Size, string Digest)? PickAzaharAsset(
        List<(string Name, string Url, long Size, string Digest)> assets)
    {
        foreach (var a in assets)
        {
            var n = a.Name.ToLowerInvariant();
            if (n.StartsWith("azahar-windows-msvc-") && n.EndsWith(".zip") &&
                !n.Contains("installer") && !n.Contains("libretro"))
                return a;
        }
        return null;
    }
    static AzaharRelease? _azaharCached;
    public static async Task<AzaharRelease?> CheckAzaharAsync()
    {
        var url = $"https://api.github.com/repos/{AzaharRepo}/releases/latest";
        using var resp = await GetConditionalAsync(url) ?? await GetConditionalAsync(url, useEtag: _azaharCached != null);
        if (resp == null) return _azaharCached; // 304: nada mudou
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("GitHub não respondeu (" + (int)resp.StatusCode + ")");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var r = doc.RootElement;
        var assets = new List<(string, string, long, string)>();
        if (r.TryGetProperty("assets", out var arr))
            foreach (var a in arr.EnumerateArray())
                assets.Add((a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "",
                            a.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "",
                            a.TryGetProperty("size", out var az) && az.TryGetInt64(out var sz) ? sz : 0,
                            a.TryGetProperty("digest", out var ad) ? ad.GetString() ?? "" : ""));
        var pick = PickAzaharAsset(assets)
            ?? throw new InvalidOperationException("a release do Azahar não tem o zip do Windows");
        return _azaharCached = new AzaharRelease(
            r.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? "" : "",
            pick.Name, pick.Url, pick.Size, pick.Digest,
            r.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? "" : "");
    }

    // Consulta releases/latest; se o projeto só publica pré-release (404),
    // usa a lista de releases pulando rascunho e nightly.
    public static async Task<CheckResult> CheckAsync(Game g)
    {
        var forgejo = ParseForgejoRepo(g.GithubRepo);
        if (forgejo != null) return await CheckForgejoAsync(g, forgejo);
        var repo = ParseRepo(g.GithubRepo);
        if (repo == null) return CheckResult.NoRepo;
        try
        {
            var latestUrl = $"https://api.github.com/repos/{repo}/releases/latest";
            using var resp = await GetConditionalAsync(latestUrl)
                ?? (string.IsNullOrWhiteSpace(g.LatestTag) ? await GetConditionalAsync(latestUrl, useEtag: false) : null);
            if (resp == null) { g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm"); return CheckResult.Ok; }
            JsonElement release;
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                using var list = await GetConditionalAsync($"https://api.github.com/repos/{repo}/releases?per_page=10");
                if (list == null) { g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm"); return CheckResult.Ok; }
                if (!list.IsSuccessStatusCode) return CheckResult.NotFound;
                using var doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                var found = doc.RootElement.EnumerateArray().FirstOrDefault(r =>
                    !(r.TryGetProperty("draft", out var d) && d.GetBoolean()) &&
                    !(r.GetProperty("tag_name").GetString() ?? "").Contains("nightly", StringComparison.OrdinalIgnoreCase));
                if (found.ValueKind == JsonValueKind.Undefined) return CheckResult.NotFound;
                release = found.Clone();
            }
            else
            {
                if (!resp.IsSuccessStatusCode) return CheckResult.Error;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                release = doc.RootElement.Clone();
            }
            ApplyRelease(g, release);
            return CheckResult.Ok;
        }
        catch (RateLimitException) { return CheckResult.RateLimited; }
        catch { return CheckResult.Error; }
    }

    // Última estável de verdade: maior versão estável (não a primeira
    // da lista — patch antigo publicado depois não vence), desempate
    // pela data de publicação.
    public static JsonElement PickLatestStable(JsonElement releases)
    {
        JsonElement best = default;
        foreach (var r in releases.EnumerateArray())
        {
            if (!IsStableRelease(r)) continue;
            if (best.ValueKind == JsonValueKind.Undefined) { best = r.Clone(); continue; }
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() : "";
            var bestTag = best.TryGetProperty("tag_name", out var bt) ? bt.GetString() : "";
            int cmp = CompareVersions(tag, bestTag);
            if (cmp > 0) { best = r.Clone(); continue; }
            if (cmp == 0)
            {
                var when = ParsePublishedAt(r.TryGetProperty("published_at", out var pa) ? pa.GetString() : "");
                var bestWhen = ParsePublishedAt(best.TryGetProperty("published_at", out var pb) ? pb.GetString() : "");
                if (when > bestWhen) best = r.Clone();
            }
        }
        return best;
    }
    // Link direto da release estável no Forgejo, mesmo se a API não
    // mandar html_url.
    // Data ISO da API sempre invariante (cultura pt-BR não pode
    // quebrar parse de release).
    public static DateTime? ParsePublishedAt(string? v) =>
        DateTime.TryParse(v, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var d) ? d : null;
    public static string ForgejoReleaseUrl(string repo, string tag) =>
        $"https://git.magicbean.dev/{repo}/releases/tag/{Uri.EscapeDataString(tag)}";

    // Forgejo (Longshot): lista releases e fica só com a estável mais
    // recente — nightly/rc/beta nunca viram aviso de atualização.
    // Link direto pra página dessa release estável (download manual).
    static async Task<CheckResult> CheckForgejoAsync(Game g, string repo)
    {
        try
        {
            // Paginação: o Longshot publica nightly toda hora e a
            // estável fica atrás de dezenas delas (v4.1.0 estava na
            // página 2) — limit=50 sozinho nunca alcançava a estável.
            JsonElement stable = default;
            bool anyPage = false;
            for (int page = 1; page <= 10 && stable.ValueKind == JsonValueKind.Undefined; page++)
            {
                var pageUrl = $"https://git.magicbean.dev/api/v1/repos/{repo}/releases?limit=50&page={page}";
                using var resp = await GetConditionalAsync(pageUrl)
                    ?? (string.IsNullOrWhiteSpace(g.LatestTag) ? await GetConditionalAsync(pageUrl, useEtag: false) : null);
                if (resp == null)
                {
                    // 304 com estável já conhecida: parar aqui — descer
                    // páginas acharia estável mais antiga e rebaixaria.
                    g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
                    return CheckResult.Ok;
                }
                if (!resp.IsSuccessStatusCode) return CheckResult.NotFound;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return CheckResult.Error;
                if (doc.RootElement.GetArrayLength() == 0) break;
                anyPage = true;
                var found = PickLatestStable(doc.RootElement);
                if (found.ValueKind != JsonValueKind.Undefined) stable = found.Clone();
            }
            if (stable.ValueKind == JsonValueKind.Undefined)
            {
                // Nada mudou (304 em tudo) e já tinha estável: ok.
                if (!anyPage && !string.IsNullOrWhiteSpace(g.LatestTag))
                { g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm"); return CheckResult.Ok; }
                return CheckResult.NotFound;
            }
            ApplyRelease(g, stable); // zip da estável também alimenta a aba Download
            if (string.IsNullOrWhiteSpace(g.LatestPageUrl) && !string.IsNullOrWhiteSpace(g.LatestTag))
                g.LatestPageUrl = ForgejoReleaseUrl(repo, g.LatestTag);
            return CheckResult.Ok;
        }
        catch (RateLimitException) { return CheckResult.RateLimited; }
        catch { return CheckResult.Error; }
    }

    public static void ApplyRelease(Game g, JsonElement r, bool pickAsset = true)
    {
        g.LatestTag = r.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? "" : "";
        g.LatestName = r.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
        var body = r.TryGetProperty("body", out var bd) ? bd.GetString() ?? "" : "";
        g.LatestNotes = CleanNotes(body);
        g.LatestDate = r.TryGetProperty("published_at", out var pa) &&
            ParsePublishedAt(pa.GetString()) is { } pub ? pub.ToString("dd/MM/yyyy") : "";
        g.LatestPageUrl = r.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? "" : "";
        var assets = new List<(string, string, long, string)>();
        if (r.TryGetProperty("assets", out var arr))
            foreach (var a in arr.EnumerateArray())
                assets.Add((a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "",
                            a.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "",
                            a.TryGetProperty("size", out var az) && az.TryGetInt64(out var sz) ? sz : 0,
                            a.TryGetProperty("digest", out var ad) ? ad.GetString() ?? "" : ""));
        var pick = pickAsset ? PickAsset(assets) : null;
        g.LatestAssetName = pick?.Name ?? "";
        g.LatestAssetUrl = pick?.Url ?? "";
        g.LatestAssetSize = pick?.Size ?? 0;
        g.LatestAssetDigest = pick?.Digest ?? "";
        g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
    }

    // Novidades: só os destaques da release, traduzidos pra pt-BR e
    // curtos (máx. 2 linhas). Sem markdown, links, download/checksum
    // nem texto longo em inglês na ficha.
    public static string CleanNotes(string body)
    {
        var candidates = new List<(int Score, int Order, string Text)>();
        int order = 0;
        foreach (var raw in (body ?? "").Replace("\r", "").Split('\n'))
        {
            order++;
            var line = raw.Trim();
            bool bullet = Regex.IsMatch(line, @"^[-*+]\s+");
            bool heading = line.StartsWith("#");
            line = Regex.Replace(line, @"!\[[^\]]*\]\([^)]*\)", "");
            line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]*\)", "$1");
            line = Regex.Replace(line, @"https?://\S+", "");
            line = Regex.Replace(line, @"^#{1,6}\s*", "");
            line = Regex.Replace(line, @"^[-*+]\s+", "");
            line = line.Replace("**", "").Replace("`", "").Trim(' ', '-', '•');
            if (line.Length < 12 || heading) continue;
            var low = line.ToLowerInvariant();
            if (Regex.IsMatch(low, @"download|install|checksum|sha-?256|full changelog|what'?s changed|contributors|thanks to|assets?\b|source code"))
                continue;
            int score = bullet ? 3 : 0;
            if (Regex.IsMatch(low, @"\b(fix|fixed|fixes|add|added|new|improv|support|performance|stability|compatib|crash|optim|feature)")) score += 2;
            if (line.Length is >= 20 and <= 150) score += 1;
            if (candidates.Any(c => string.Equals(c.Text, line, StringComparison.OrdinalIgnoreCase))) continue;
            candidates.Add((score, order, line));
        }
        var picked = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Order)
            .Take(2).OrderBy(c => c.Order).Select(c => TranslateNote(c.Text));
        return string.Join("\n", picked.Select(t => "• " + t));
    }

    // Notas já salvas em inglês (ou meio traduzidas) são retraduzidas
    // ao exibir: atualizar o DockHub já mostra pt-BR, sem esperar a
    // próxima conferência de release. Linha já em pt-BR fica intacta.
    public static string RetranslateNotes(string notes)
    {
        var lines = (notes ?? "").Replace("\r", "").Split('\n')
            .Select(l => l.Trim().TrimStart('•', '-', ' ').Trim())
            .Where(l => l.Length > 0)
            .Take(2)
            .Select(l => LooksEnglish(l) ? TranslateNote(l) : l);
        return string.Join("\n", lines.Select(t => "• " + t));
    }

    static bool LooksEnglish(string line) =>
        Regex.IsMatch(line, @"\b(the|and|with|without|when|while|from|reported|included|everything|seamless|fixed|fixes|added|improved|support|crash|crashes|loading|update|release|engine|issues|bugs|now|new|for|is|are|was|were|has|have|this|that)\b",
            RegexOptions.IgnoreCase);

    static string TranslateNote(string line)
    {
        // Tradução local (sem rede) em camadas: primeiro frases inteiras
        // de release, depois expressões, depois palavras. O destaque
        // fica em pt-BR curto, nomes próprios/versões intactos.
        (string Pattern, string Pt)[] patterns =
        {
            (@"\bfixes? for (?:issues|bugs|problems) reported (?:on|in|at)\b", "correções de erros relatados em"),
            (@"\bcorrige para erros reported (?:on|in|at)\b", "correções de erros relatados em"),
            (@"\bseamless co-?op engine is one from\b", "motor de cooperativo contínuo da versão"),
            (@"\bseamless co-?op\b", "cooperativo contínuo"),
            (@"\bco-?op\b", "cooperativo"),
            (@"\bhas been fixed\b", "foi corrigido"), (@"\bhave been fixed\b", "foram corrigidos"),
            (@"\bhas been added\b", "foi adicionado"), (@"\bhave been added\b", "foram adicionados"),
            (@"\bhas been improved\b", "foi melhorado"), (@"\bhas been removed\b", "foi removido"),
            (@"\bhas been updated\b", "foi atualizado"), (@"\bhas been changed\b", "foi alterado"),
            (@"\bshould now\b", "agora deve"), (@"\bwill now\b", "agora vai"),
            (@"\bcan now\b", "agora pode"), (@"\bnow supports\b", "agora suporta"),
            (@"\bnow works\b", "agora funciona"), (@"\bis now\b", "agora é"),
            (@"\bare now\b", "agora são"), (@"\bworks (?:correctly|properly)\b", "funciona corretamente"),
            (@"\badded support for\b", "adicionado suporte para"), (@"\bsupport for\b", "suporte para"),
            (@"\breported (?:on|in|at)\b", "relatados em"),
            (@"\bthanks to\b", "por causa de"), (@"\bdue to\b", "devido a"),
            (@"\bin order to\b", "para"), (@"\bas well as\b", "e também"),
            (@"\ba lot of\b", "muitas"), (@"\blots of\b", "muitas"),
            (@"\bout of the box\b", "de fábrica"), (@"\bunder the hood\b", "internamente"),
        };
        foreach (var (pattern, pt) in patterns)
            line = Regex.Replace(line, pattern, pt, RegexOptions.IgnoreCase);
        // "Everything from 1.9.8.9 is included" -> "Inclui tudo da versão 1.9.8.9"
        line = Regex.Replace(line, @"\beverything from\s+(\S+?)\s+is included\b",
            m => Regex.IsMatch(m.Groups[1].Value, @"\d")
                ? $"inclui tudo da versão {m.Groups[1].Value}"
                : $"inclui tudo de {m.Groups[1].Value}",
            RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"\bis included\b", "está incluído", RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"\bare included\b", "estão incluídos", RegexOptions.IgnoreCase);
        (string En, string Pt)[] phrases =
        {
            ("bug fixes", "correções de erros"), ("bug fix", "correção de erro"),
            ("frame rate cap", "limite de taxa de quadros"), ("fps cap", "limite de FPS"),
            ("frame pacing", "ritmo de quadros"), ("frame rate", "taxa de quadros"),
            ("full screen", "tela cheia"), ("fullscreen", "tela cheia"),
            ("borderless window", "janela sem bordas"), ("windowed mode", "modo janela"),
            ("aspect ratio", "proporção de tela"), ("field of view", "campo de visão"),
            ("draw distance", "distância de desenho"), ("save states", "estados de save"),
            ("save state", "estado de save"), ("save file", "arquivo de save"),
            ("save data", "dados de save"), ("memory leak", "vazamento de memória"),
            ("black screen", "tela preta"), ("white screen", "tela branca"),
            ("input lag", "atraso de entrada"), ("dead zone", "zona morta"),
            ("shader compilation", "compilação de shaders"), ("shader cache", "cache de shaders"),
            ("texture filtering", "filtragem de texturas"), ("ray tracing", "traçado de raios"),
            ("new game plus", "Novo Jogo+"), ("quality of life", "qualidade de vida"),
            ("known issues", "problemas conhecidos"), ("no longer", "não mais"),
            ("soft lock", "travamento de progresso"), ("hard lock", "travamento total"),
            ("face buttons", "botões frontais"), ("shoulder buttons", "botões de ombro"),
            ("analog sticks", "analógicos"), ("analog stick", "analógico"),
            ("control scheme", "esquema de controle"), ("button mapping", "mapeamento de botões"),
            ("new profile", "novo perfil"), ("profile", "perfil"), ("profiles", "perfis"),
        };
        foreach (var (en, pt) in phrases)
            line = Regex.Replace(line, $@"\b{Regex.Escape(en)}\b", pt, RegexOptions.IgnoreCase);
        (string En, string Pt)[] words =
        {
            ("fixed", "corrigido"), ("fixes", "corrige"), ("fixing", "corrigindo"), ("fix", "correção"),
            ("added", "adicionado"), ("adds", "adiciona"), ("adding", "adicionando"), ("add", "adicionar"),
            ("improved", "melhorado"), ("improves", "melhora"), ("improving", "melhorando"),
            ("improvement", "melhoria"), ("improvements", "melhorias"),
            ("new", "novo"), ("support", "suporte"), ("supported", "suportado"), ("supports", "suporta"),
            ("performance", "desempenho"), ("stability", "estabilidade"), ("stable", "estável"),
            ("compatibility", "compatibilidade"), ("compatible", "compatível"),
            ("crashes", "travamentos"), ("crashing", "travando"), ("crash", "travamento"),
            ("bugs", "erros"), ("bug", "erro"), ("issues", "problemas"), ("issue", "problema"),
            ("reported", "relatados"), ("everything", "tudo"), ("included", "incluído"), ("includes", "inclui"),
            ("engine", "motor"), ("seamless", "contínuo"), ("multiplayer", "multijogador"),
            ("online", "online"), ("server", "servidor"), ("servers", "servidores"),
            ("connection", "conexão"), ("disconnect", "desconexão"), ("desync", "dessincronia"),
            ("loading", "carregamento"), ("loads", "carrega"), ("load", "carregar"),
            ("faster", "mais rápido"), ("fast", "rápido"), ("slower", "mais lento"), ("slow", "lento"),
            ("stuttering", "engasgos"), ("stutter", "engasgos"), ("hitching", "travadinhas"),
            ("freeze", "congelamento"), ("freezes", "congela"), ("hang", "travamento"),
            ("graphics", "gráficos"), ("rendering", "renderização"), ("renderer", "renderizador"),
            ("textures", "texturas"), ("texture", "textura"), ("resolution", "resolução"),
            ("shadows", "sombras"), ("shadow", "sombra"), ("lighting", "iluminação"),
            ("reflections", "reflexos"), ("reflection", "reflexo"), ("flickering", "piscando"),
            ("flicker", "piscada"), ("glitch", "falha visual"), ("artifacts", "artefatos"),
            ("audio", "áudio"), ("sound", "som"), ("music", "música"), ("volume", "volume"),
            ("crackling", "chiado"), ("mute", "mudo"), ("muted", "silenciado"),
            ("controller", "controle"), ("controllers", "controles"), ("input", "entrada"),
            ("keyboard", "teclado"), ("mouse", "mouse"), ("cursor", "cursor"),
            ("gyro", "giroscópio"), ("rumble", "vibração"), ("vibration", "vibração"),
            ("remapping", "remapeamento"), ("sensitivity", "sensibilidade"),
            ("window", "janela"), ("monitors", "monitores"), ("monitor", "monitor"), ("settings", "configurações"), ("options", "opções"), ("option", "opção"),
            ("config", "configuração"), ("menu", "menu"), ("screen", "tela"), ("display", "tela"),
            ("memory", "memória"), ("shader", "shader"), ("shaders", "shaders"), ("cache", "cache"),
            ("update", "atualização"), ("updated", "atualizado"), ("updates", "atualizações"),
            ("removed", "removido"), ("removes", "remove"), ("changed", "alterado"), ("changes", "mudanças"),
            ("optimized", "otimizado"), ("optimizations", "otimizações"), ("optimization", "otimização"),
            ("reduced", "reduzido"), ("reduces", "reduz"), ("increased", "aumentado"), ("increases", "aumenta"),
            ("better", "melhor"), ("minor", "pequenas"), ("major", "grande"),
            ("general", "geral"), ("various", "várias"), ("several", "várias"), ("multiple", "várias"),
            ("gameplay", "jogabilidade"), ("camera", "câmera"), ("animations", "animações"), ("animation", "animação"),
            ("saving", "salvamento"), ("saves", "saves"), ("save", "save"),
            ("mods", "mods"), ("mod", "mod"), ("launcher", "launcher"), ("updater", "atualizador"),
            ("language", "idioma"), ("languages", "idiomas"), ("translation", "tradução"),
            ("subtitles", "legendas"), ("cutscenes", "cenas"), ("cutscene", "cena"),
            ("skip", "pular"), ("unlock", "desbloquear"), ("unlocked", "desbloqueado"),
            ("cap", "limite"), ("capped", "limitado"), ("uncapped", "sem limite"), ("limit", "limite"),
            ("toggle", "alternar"), ("enabled", "ativado"), ("enable", "ativar"),
            ("disabled", "desativado"), ("disable", "desativar"), ("default", "padrão"),
            ("regression", "regressão"), ("reverted", "revertido"), ("restore", "restaurar"), ("restored", "restaurado"),
            ("prevent", "evitar"), ("prevents", "evita"), ("avoid", "evitar"),
            ("missing", "faltando"), ("incorrect", "incorreto"), ("wrong", "errado"), ("broken", "quebrado"),
            ("collision", "colisão"), ("physics", "física"), ("enemy", "inimigo"), ("enemies", "inimigos"),
            ("boss", "chefe"), ("quest", "missão"), ("item", "item"), ("items", "itens"),
            ("weapon", "arma"), ("weapons", "armas"), ("character", "personagem"), ("player", "jogador"),
            ("players", "jogadores"), ("host", "anfitrião"), ("join", "entrar"), ("lobby", "sala"),
            ("startup", "inicialização"), ("boot", "inicialização"), ("launch", "iniciar"),
            ("exit", "sair"), ("close", "fechar"), ("restart", "reiniciar"), ("focus", "foco"),
            ("scaling", "escala"), ("quality", "qualidade"), ("preset", "predefinição"), ("presets", "predefinições"),
            ("distance", "distância"), ("density", "densidade"), ("detail", "detalhe"), ("details", "detalhes"),
            ("high", "alto"), ("medium", "médio"), ("low", "baixo"), ("ultra", "ultra"),
            ("when", "quando"), ("while", "enquanto"), ("now", "agora"), ("with", "com"),
            ("without", "sem"), ("for", "para"), ("and", "e"), ("the", ""),
            ("in", "em"), ("on", "em"), ("at", "em"), ("to", "para"), ("from", "de"),
            ("by", "por"), ("of", "de"), ("into", "em"), ("over", "sobre"), ("under", "sob"),
            ("after", "após"), ("before", "antes de"), ("during", "durante"), ("between", "entre"),
            ("through", "através de"), ("about", "sobre"), ("per", "por"), ("via", "via"),
            ("than", "que"), ("then", "então"), ("so", "então"), ("as", "como"), ("if", "se"),
            ("but", "mas"), ("or", "ou"), ("not", "não"), ("no", "sem"), ("all", "todos"),
            ("any", "qualquer"), ("some", "alguns"), ("more", "mais"), ("most", "maioria"),
            ("other", "outro"), ("another", "outro"), ("same", "mesmo"), ("only", "só"),
            ("also", "também"), ("just", "só"), ("even", "até"), ("still", "ainda"),
            ("already", "já"), ("again", "de novo"), ("once", "uma vez"), ("first", "primeiro"),
            ("this", "este"), ("that", "que"), ("these", "estes"), ("those", "aqueles"),
            ("it", "isso"), ("its", "seu"), ("is", "é"), ("are", "são"), ("was", "era"),
            ("were", "eram"), ("been", "sido"), ("has", "tem"), ("have", "têm"), ("had", "tinha"),
            ("can", "pode"), ("could", "podia"), ("should", "deve"), ("would", "iria"),
            ("will", "vai"), ("may", "pode"), ("must", "deve"), ("does", "faz"), ("did", "fez"),
            ("done", "feito"), ("one", "um"), ("two", "dois"), ("off", "desligado"), ("back", "de volta"),
            ("a", "um"), ("an", "um"),
        };
        foreach (var (en, pt) in words)
            line = Regex.Replace(line, $@"\b{en}\b", pt, RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"\b(de|em|para|com|o|a|um|uma)(\s+\1\b)+", "$1", RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"\s+([.,;:])", "$1");
        line = Regex.Replace(line, @"\s{2,}", " ").Trim(' ', '.', ';');
        line = Regex.Replace(line, @"(?<=\.\s)([a-zà-ÿ])", m => m.Value.ToUpperInvariant());
        // Nunca frase híbrida: se sobrou inglês de verdade (palavra
        // fora do dicionário), troca por resumo limpo em pt-BR pelo
        // tema, em vez de misturar os dois idiomas na ficha.
        var residual = Regex.Matches(line,
            @"\b(profile|profiles|face|buttons|button|settings|options|support|fixed|added|improved|crash|loading|update|release|engine|issues|bugs|new|now|with|without|when|while|from|the|and|for|this|that|reported|included|everything|seamless)\b",
            RegexOptions.IgnoreCase).Count;
        if (residual >= 2 || line.Contains("'s "))
        {
            var low2 = line.ToLowerInvariant();
            line = Regex.IsMatch(low2, "botões|controle|perfil|analóg") ? "Melhorias de controle e botões"
                : Regex.IsMatch(low2, "desempenho|quadros|engasgo") ? "Melhorias de desempenho"
                : Regex.IsMatch(low2, "travamento|erro|correç") ? "Correções de erros"
                : Regex.IsMatch(low2, "suporte|compatib") ? "Suporte e compatibilidade melhorados"
                : "Melhorias e correções nesta versão";
        }
        if (line.Length > 100)
        {
            int cut = line.LastIndexOf(' ', 100);
            line = line[..(cut > 60 ? cut : 100)].TrimEnd() + "…";
        }
        return line.Length == 0 ? line : char.ToUpperInvariant(line[0]) + line[1..];
    }

    public static int SelfTest()
    {
        int fails = 0;
        void Check(bool ok, string name) { Console.WriteLine((ok ? "ok   " : "FALHA") + " " + name); if (!ok) fails++; }
        Check(ParseRepo("Lucas-blip-png/dkb-pc-recomp") == "Lucas-blip-png/dkb-pc-recomp", "parse owner/repo");
        Check(ParseRepo("https://github.com/Revivedx/SavageWindRecomp/releases") == "Revivedx/SavageWindRecomp", "parse URL releases");
        Check(ParseRepo("https://git.magicbean.dev/MagicBeanDev/Longshot") == null && ParseForgejoRepo("https://git.magicbean.dev/MagicBeanDev/Longshot") == "MagicBeanDev/Longshot", "parse Longshot no Forgejo");
        Check(ParseRepo("") == null && ParseRepo("só-um-nome") == null, "parse inválido = null");
        Check(IsNewer("v0.7.0", "0.5.7"), "0.7.0 > 0.5.7");
        Check(!IsNewer("v1.4.4", "1.4.4"), "igual não é novo");
        Check(IsNewer("windows-v1.9.9", "windows-v1.9.8.6"), "windows-v1.9.9 > 1.9.8.6");
        Check(IsNewer("v0.7.1", "v0.7.1-beta.1"), "final > beta mesmo número");
        Check(IsNewer("v0.1.25", "0.1.12"), "0.1.25 > 0.1.12");
        var mkw = PickAsset(new() {
            ("mkw-recomp-0.1.25-aarch64.AppImage","u1",0,""), ("mkw-recomp-0.1.25-windows-x64-noavx2.zip","u2",0,""),
            ("mkw-recomp-0.1.25-windows-x64.zip","u3",0,""), ("mkw-recomp-0.1.25-x86_64.AppImage","u4",0,"") });
        Check(mkw?.Name == "mkw-recomp-0.1.25-windows-x64.zip", "asset MKW = windows-x64 normal");
        var dkb = PickAsset(new() {
            ("DKB-Launcher.exe","u1",0,""), ("dkb-release.txt","u2",0,""),
            ("DKB-Setup-0.7.0-linux-x86_64.tar.gz","u3",0,""), ("DKB-Setup-0.7.0-windows.zip","u4",0,"") });
        Check(dkb?.Name == "DKB-Setup-0.7.0-windows.zip", "asset DKB = windows.zip");
        var bb = PickAsset(new() { ("Bloodborne-Windows.zip","u1",0,""), ("fsr4vk-v0.4.3-amdfix-src.zip","u2",0,"") });
        Check(bb?.Name == "Bloodborne-Windows.zip", "asset Bloodborne ignora -src");
        var tie = PickAsset(new() { ("a-windows.zip","u1",0,""), ("b-windows.zip","u2",0,"") });
        Check(tie == null, "empate de asset = abrir página");
        // Download direto é só o zip: exe solto não baixa pelo
        // DockHub, abre a página do projeto.
        Check(!RecompInstaller.HasDownloadAsset(new Game { LatestAssetName = "jogo.exe",
              LatestAssetUrl = "https://github.com/a/b/releases/download/v1/jogo.exe" }) &&
              RecompInstaller.HasDownloadAsset(new Game { LatestAssetName = "jogo-windows.zip",
              LatestAssetUrl = "https://github.com/a/b/releases/download/v1/jogo-windows.zip" }),
              "download direto só zip; exe solto abre a página");
        var seed = Store.KnownRepos;
        Check(seed.Count == 7 && seed["Longshot"].Contains("git.magicbean.dev/MagicBeanDev/Longshot"), "7 repos ligados, Longshot no Forgejo");
        // Parse de release no formato real da API (Savage Wind, só pré-release)
        var json = """{"tag_name":"v0.7.1-beta.1","name":"Savage Wind Beta 1","body":"Notas da versão","html_url":"https://github.com/Revivedx/SavageWindRecomp/releases/tag/v0.7.1-beta.1","assets":[{"name":"SavageWind-0.7.1-beta.1-windows.zip","browser_download_url":"https://example.invalid/win.zip"},{"name":"SavageWind-0.7.1-beta.1-windows.zip.sig","browser_download_url":"https://example.invalid/win.zip.sig"},{"name":"Savage_Wind-0.7.1-beta.1-x86_64.AppImage","browser_download_url":"https://example.invalid/app"}]}""";
        using var doc = JsonDocument.Parse(json);
        var g = new Game { Name = "Savage Wind Recomp", InstalledVersion = "0.6.0" };
        ApplyRelease(g, doc.RootElement.Clone());
        Check(CleanNotes("## What's changed\n- Fixed crash when loading save file\n- Improved performance and stability\n- Added fullscreen support\n- Download the installer below") == "• Corrigido travamento quando carregamento arquivo de save\n• Melhorado desempenho e estabilidade", "novidades só destaque traduzido pt-BR curto");
        Check(CleanNotes("- Fixes for issues reported on forum.bbport.de. Everything from 1.9.8.9 is included\n- Seamless co-op engine is one from 1.9.8.6") == "• Correções de erros relatados em forum.bbport.de. Inclui tudo da versão 1.9.8.9\n• Motor de cooperativo contínuo da versão 1.9.8.6", "novidades Bloodborne traduzidas pt-BR (frases inteiras)");
        Check(RetranslateNotes("• Corrige para erros reported on forum.bbport.de. Everything from 1.9.8.9 is included\n• Seamless co-op engine is one from 1.9.8.6") == "• Correções de erros relatados em forum.bbport.de. Inclui tudo da versão 1.9.8.9\n• Motor de cooperativo contínuo da versão 1.9.8.6", "nota salva em inglês retraduzida ao exibir");
        Check(RetranslateNotes("• Correções de erros e melhorias de desempenho") == "• Correções de erros e melhorias de desempenho", "nota já em pt-BR intacta");
        Check(!LooksEnglish(CleanNotes("- Added support for ultrawide monitors and fixed stuttering when loading textures")), "novidade sem inglês vazando");
        Check(g.LatestTag == "v0.7.1-beta.1" && g.LatestAssetName.EndsWith("windows.zip") && g.HasUpdate, "parse release real + selo");
        g.InstalledVersion = "v0.7.1-beta.1";
        Check(!g.HasUpdate, "na mesma versão sem selo");
        // Longshot só estável: nightly/rc/pré-release fora, v4.1.0 entra.
        using var folDoc = JsonDocument.Parse("[{\"tag_name\":\"nightly-1520-5b98365e\",\"draft\":false,\"prerelease\":true},{\"tag_name\":\"v4.2.0-rc.1\",\"draft\":false,\"prerelease\":false},{\"tag_name\":\"v4.1.0\",\"name\":\"Longshot v4.1.0\",\"body\":\"- Fixed crash\",\"html_url\":\"https://git.magicbean.dev/MagicBeanDev/Longshot/releases/tag/v4.1.0\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"longshot-builder-windows.zip\",\"browser_download_url\":\"https://example.invalid/b.zip\"}]}]");
        var stable = PickLatestStable(folDoc.RootElement);
        var longshot = new Game { Name = "Longshot", InstalledVersion = "v4.0.0" };
        ApplyRelease(longshot, stable.Clone(), pickAsset: false);
        Check(longshot.LatestTag == "v4.1.0" && longshot.HasUpdate && longshot.LatestAssetName == "" &&
              longshot.LatestPageUrl == "https://git.magicbean.dev/MagicBeanDev/Longshot/releases/tag/v4.1.0",
              "Longshot só estável, link direto da última release estável");
        Check(ForgejoReleaseUrl("MagicBeanDev/Longshot", "v4.1.0") ==
              "https://git.magicbean.dev/MagicBeanDev/Longshot/releases/tag/v4.1.0",
              "Longshot link direto montado sem html_url");
        // Favoritos/ordenação/tempo/ignorar/fixar/zip (melhorias estilo launcher)
        var a = new Game{Name="B",PlaySeconds=3600,LastPlayed="01/12/2026 10:00"};
        var b = new Game{Name="A",PlaySeconds=60,LastPlayed="12/12/2026 10:00",Favorite=true};
        Check(Store.SortGames(new[]{a,b},"nome")[0].Name=="A", "config antiga nome cai pra último jogado");
        Check(Store.SortGames(new[]{a,b},"recente")[0].Name=="A", "ordenar por último jogado");
        Check(Store.SortGames(new[]{a,b},"tempo")[0].Name=="B", "ordenar por tempo jogado");
        Check(Store.FormatPlayTime(3661)=="1h 01min" && Store.FormatPlayTime(0)=="nunca", "formatar tempo jogado");
        var u = new Game{InstalledVersion="1.0",LatestTag="v2.0"};
        Check(u.HasUpdate, "update sinalizado");
        u.IgnoredVersion="v2.0"; Check(!u.HasUpdate, "versão ignorada não sinaliza");
        u.IgnoredVersion=""; u.PinnedVersion="1.0"; Check(!u.HasUpdate, "versão fixada não sinaliza acima");
        u.PinnedVersion="2.0"; Check(u.HasUpdate, "fixada na última ainda sinaliza p/ atualizar");
        Check(!new Game{LatestTag="v2.0"}.HasUpdate, "sem jogo instalado sem selo de atualização");
        Check(new Game{ExePath="jogo.exe",LatestTag="v2.0"}.HasUpdate, "instalado sem versão detectada ainda sinaliza");
        var tmp = Path.Combine(Path.GetTempPath(), "launcher-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp); File.WriteAllText(Path.Combine(tmp,"save.dat"),"abc");
        var zip = tmp+".zip"; Store.ExportBackupZip(tmp, zip);
        using (var z = ZipFile.OpenRead(zip)) Check(z.Entries.Any(e=>e.Name=="save.dat"), "exportar backup .zip");
        Directory.Delete(tmp,true); File.Delete(zip);
        var cfg = JsonSerializer.Serialize(new Store.Settings{Search="zelda",Sort="tempo"});
        var cfg2 = JsonSerializer.Deserialize<Store.Settings>(cfg)!;
        Check(cfg2.Search=="zelda" && cfg2.Sort=="tempo", "config busca/ordenação persiste");
        var cfg3 = JsonSerializer.Deserialize<Store.Settings>(JsonSerializer.Serialize(new Store.Settings{GridSize=240,ReducedMotion=true}))!;
        Check(cfg3.GridSize==240 && cfg3.ReducedMotion, "config tamanho da grade e movimento persiste");
        Check(new Store.Settings().CloseToTray
              && JsonSerializer.Deserialize<Store.Settings>("{}")!.CloseToTray
              && !JsonSerializer.Deserialize<Store.Settings>("{\"CloseToTray\":false}")!.CloseToTray,
              "fechar pra bandeja ligado por padrão (config antiga também) e persiste desligado");
        // Estrutura de pastas do instalado/portátil
        var home = Path.Combine(Path.GetTempPath(), "launcher-home-"+Guid.NewGuid().ToString("N"));
        Store.EnsureStructure(home);
        Check(Directory.Exists(Path.Combine(home,"Jogos")) && Directory.Exists(Path.Combine(home,"Recomp")) && Directory.Exists(Path.Combine(home,"Backups")) && Directory.Exists(Path.Combine(home,"Dados")), "estrutura Jogos/Recomp/Backups/Dados criada");
        Check(Store.SanitizeFolder("Zelda: TotK/Recomp")=="Zelda- TotK-Recomp", "nome de pasta sanitizado");
        Check(Store.OriginalNames.Count==7, "7 nomes originais dos cards");
        Check(Store.OriginalNames.All(kv => Store.EditName(new Game{Name=kv.Key}) == kv.Value),
              "editar mostra nome oficial de todos os 7, nunca o recomp");
        var editTotk = new Game{Name="TotK Recomp",OriginalName=""};
        Store.ApplyEditedName(editTotk, Store.EditName(editTotk));
        Check(editTotk.Name=="TotK Recomp" && editTotk.OriginalName=="The Legend of Zelda: Tears of the Kingdom" &&
              Store.DisplayTitle(editTotk)==editTotk.OriginalName && Store.RecompLabel(editTotk)=="TotK Recomp",
              "salvar editar grava oficial e preserva recomp na descrição");
        var covGame = new Game{Name="Savage Wind Recomp",OriginalName="The Legend of Zelda: Breath of the Wild",CoverPath=@"C:\Jogos\qualquer.jpg"};
        Check(Store.EffectiveCover(covGame)=="asset:savage-wind.jpg" && Store.RestoreOfficialCover(covGame) && covGame.CoverPath=="asset:savage-wind.jpg", "capa oficial prevalece sobre imagem da pasta");
        covGame.CoverPath=""; Check(Store.RestoreOfficialCover(covGame) && covGame.CoverPath=="asset:savage-wind.jpg", "capa oficial volta se sumir");
        Check(Store.OfficialCoverFor("The Legend of Zelda Breath of the Wild")=="asset:savage-wind.jpg", "capa oficial pelo nome da pasta");
        Check(Store.OfficialCoverFor("Jogo Novo") == null, "jogo desconhecido sem capa oficial");
        var rec = new Game{Name="The Legend of Zelda Breath of the Wild",ExePath=@"C:\Jogos\Breath of the Wild\SavageWind-v1.9.0.exe",CoverPath=@"C:\x.jpg"};
        Store.RecognizeKnown(rec);
        Check(rec.Name=="Savage Wind Recomp" && rec.CoverPath=="asset:savage-wind.jpg" && rec.GithubRepo.Contains("SavageWind"), "auto-reconhece após selecionar exe, capa oficial intacta");
        // Dedupe: Super Odyssey duplicado funde mantendo o com tempo jogado.
        var dupA = new Game{Name="Super Odyssey PC",OriginalName="Super Mario Odyssey",PlaySeconds=0,ExePath=@"C:\Jogos\Super Mario Odyssey\odyssey.exe",InstalledVersion="1.4.4"};
        var dupB = new Game{Name="Super Mario Odyssey",PlaySeconds=480,LastPlayed="13/12/2026 16:00",SavePath=@"C:\Jogos\Super Mario Odyssey\saves"};
        var dupC = new Game{Name="Bloodborne PC",OriginalName="Bloodborne"};
        var dupD = new Game{Name="Bloodborne",GithubRepo="Supermedo/bloodborne_pc",PlaySeconds=60};
        var dupList = new List<Game>{dupA,dupB,dupC,dupD,new Game{Name="Jogo Novo"}};
        int dupRemoved = Store.DedupeGames(dupList);
        var ody = dupList.FirstOrDefault(x=>x.Name=="Super Odyssey PC");
        Check(dupRemoved==2 && dupList.Count==3 && ody!=null && ReferenceEquals(ody,dupB) && ody.PlaySeconds==480 &&
              ody.ExePath==dupA.ExePath && ody.SavePath==dupB.SavePath && ody.InstalledVersion=="1.4.4" &&
              ody.CoverPath=="asset:super-odyssey.jpg" && dupList.Count(x=>x.Name.StartsWith("Bloodborne"))==1,
              "dedupe funde duplicados mantendo o com tempo jogado, sem perder exe/save");
        Check(Store.DedupeGames(dupList)==0 && dupList.Count==3, "dedupe idempotente, sem duplicado não mexe");
        Directory.Delete(home,true);
        var man = LauncherUpdate.Parse("{\"versao\":\"9.9.9\",\"data\":\"2026-12-20\",\"novidades\":\"teste\",\"link\":\"https://example.invalid/x.exe\"}");
        Check(man != null && LauncherUpdate.IsAvailable(man) && man.Link.EndsWith("x.exe"), "manifesto de atualização do launcher");
        Check(!LauncherUpdate.IsAvailable(LauncherUpdate.Parse("{\"versao\":\"0.0.1\"}")), "versão antiga do launcher não sinaliza");
        Check(!LauncherUpdate.IsAvailable(LauncherUpdate.Parse("{\"versao\":\"" + LauncherUpdate.Version + "\"}")), "mesma versão do launcher não sinaliza");
        Check(!LauncherUpdate.IsAvailable(LauncherUpdate.Parse("{\"versao\":\"v" + LauncherUpdate.Version + "\"}")), "mesma versão com v não sinaliza");
        Check(LauncherUpdate.CacheBustedUrl("https://x/atualizacao.json", 123) == "https://x/atualizacao.json?v=123" &&
              LauncherUpdate.CacheBustedUrl("https://x/a.json?b=1", 123) == "https://x/a.json?b=1&v=123", "manifesto conferido sem cache velho");
        Check(LauncherUpdate.Parse("não é json") == null, "manifesto inválido = null");
        Check(LauncherUpdate.ManifestApiUrl.Contains("api.github.com/repos/Kawanwn/DockHub/contents/atualizacao.json"),
              "manifesto confirmado pela API se o raw vier velho");
        Check(LauncherUpdate.NewerManifest(
                  LauncherUpdate.Parse("{\"versao\":\"1.7.1\"}"),
                  LauncherUpdate.Parse("{\"versao\":\"1.7.2\"}"))?.Versao == "1.7.2" &&
              LauncherUpdate.NewerManifest(
                  LauncherUpdate.Parse("{\"versao\":\"1.7.2\"}"),
                  LauncherUpdate.Parse("{\"versao\":\"1.7.1\"}"))?.Versao == "1.7.2" &&
              LauncherUpdate.NewerManifest(null, null) == null,
              "entre raw e API fica o manifesto mais novo");
        Check(Regex.IsMatch(LauncherUpdate.Version, @"^\d+\.\d+\.\d+$") && LauncherUpdate.Version != "0.0.0", "versão lida da build (fonte única Directory.Build.props)");
        Check(!MainWindow.ShowFocusVisual(NavigationMethod.Pointer, true) && !MainWindow.ShowFocusVisual(NavigationMethod.Unspecified, true) && MainWindow.ShowFocusVisual(NavigationMethod.Unspecified, false) && MainWindow.ShowFocusVisual(NavigationMethod.Directional, true) && MainWindow.ShowFocusVisual(NavigationMethod.Tab, true), "clique e volta do navegador não prendem foco visual; teclado/controle mostram foco");
        Check(!Store.IsSafeSavePath(Store.Home) && !Store.IsSafeSavePath(Store.BackupRoot) &&
              !Store.IsSafeSavePath(Store.GamesRoot) && !Store.IsSafeSavePath(Store.RecompRoot) && !Store.IsSafeSavePath(Store.Root) &&
              Store.IsSafeSavePath(Path.Combine(Store.GamesRoot, "Bloodborne", "saves")) &&
              Store.IsSafeSavePath(Path.Combine(Store.RecompRoot, "Bloodborne", "saves")),
              "pasta de save segura: DockHub/Jogos/Recomp/Backups/Dados fora, save do jogo dentro");
        Check(GitHub.IsNewer("v0.7.1-beta.10", "v0.7.1-beta.2"), "beta.10 > beta.2");
        {
            Directory.CreateDirectory(home);
            var hg = new Game { Name = "Teste", SavePath = home };
            var fake = new List<string> { Path.Combine(home, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_manual"),
                                          Path.Combine(home, DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd_HH-mm-ss") + "_manual") };
            Check(Store.BackupHealth(hg, fake).Level == 2, "saúde backup protegido");
            Check(Store.BackupHealth(hg, fake.Take(1).ToList()).Level == 1, "saúde backup atenção 1 cópia");
            Check(Store.BackupHealth(hg, new List<string>()).Level == 0, "saúde backup exposto sem cópia");
            var semSave = new Game { Name = "Bloodborne", SavePath = Path.Combine(home, "nao-existe") };
            Check(Store.BackupHealth(semSave, fake).Label == "Sem save atual" &&
                  Store.BackupHealth(semSave, fake).Detail.Contains("2 cópias guardadas"),
                  "sem save atual separado das cópias existentes");
            Check(!GitHub.CleanNotes("- Added a new profile's face buttons layout for controllers").Contains("profile"),
                  "novidade sem tradução misturada");
        }
        Check(typeof(Store).GetMethod("CleanDados") != null, "limpeza segura da pasta Dados");
        // Auto-atualização: download/sha256/tamanho do manifesto
        var shaAbc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"; // SHA-256 de "abc"
        var manAuto = LauncherUpdate.Parse("{\"versao\":\"9.9.9\",\"link\":\"https://github.com/Kawanwn/DockHub/releases\",\"download\":\"https://github.com/Kawanwn/DockHub/releases/download/v9.9.9/Instalar-DockHub.exe\",\"sha256\":\"" + shaAbc.ToUpperInvariant() + "\",\"tamanho\":3}");
        Check(manAuto != null && LauncherUpdate.CanAutoUpdate(manAuto) && manAuto.Tamanho == 3 && manAuto.Sha256 == shaAbc, "manifesto com download/sha256/tamanho");
        Check(!LauncherUpdate.CanAutoUpdate(man), "sem download = fallback manual");
        Check(!LauncherUpdate.CanAutoUpdate(LauncherUpdate.Parse("{\"versao\":\"9.9.9\",\"download\":\"http://example.invalid/x.exe\"}")), "download http não auto-atualiza");
        Check(!LauncherUpdate.CanAutoUpdate(LauncherUpdate.Parse("{\"versao\":\"9.9.9\",\"download\":\"file:///C:/x.exe\"}")), "download file não auto-atualiza");
        var instTmp = Path.Combine(Path.GetTempPath(), "dockhub-inst-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(instTmp, "abc");
        Check(LauncherUpdate.VerifyFile(instTmp, manAuto!), "integridade tamanho+sha256 confere");
        Check(!LauncherUpdate.VerifyFile(instTmp, manAuto! with { Tamanho = 4 }), "tamanho errado reprova");
        Check(!LauncherUpdate.VerifyFile(instTmp, manAuto! with { Sha256 = new string('0', 64) }), "sha256 errado reprova");
        Check(!LauncherUpdate.VerifyFile(instTmp, manAuto! with { Sha256 = "xyz" }), "sha256 malformado reprova");
        Check(!LauncherUpdate.CanAutoUpdate(manAuto! with { Sha256 = "", Tamanho = 0 }), "sem sha/tamanho NÃO auto-atualiza");
        File.Delete(instTmp);
        var args = LauncherUpdate.BuildInstallerArgs(@"C:\Users\Kawan\Documents\DockHub", 4242);
        Check(args.Contains("/S") && args.Contains("/reabrir") && args.Contains("/esperar-pid=4242") && args.Contains("/D="), "argumentos do instalador silencioso+reabrir");
        Check(LauncherUpdate.InstallerFileName("1.6.4") == "Instalar-DockHub-1.6.4.exe", "nome do instalador baixado");
        Check(LauncherUpdate.FormatMb(10485760) == "10,0 MB" && LauncherUpdate.FormatSpeed(12 * 1048576) == "12,0 MB/s", "card de download com MB e velocidade em pt-BR");
        Check(LauncherUpdate.ManifestUrl == "https://raw.githubusercontent.com/Kawanwn/DockHub/main/atualizacao.json", "manifesto hospedado Kawanwn/DockHub embutido");
        Check(DockHubChangelog.Entries.Length >= 5
            && DockHubChangelog.Entries[0].Versao == LauncherUpdate.Version
            && DockHubChangelog.Entries.Select(e => e.Versao).Distinct().Count() == DockHubChangelog.Entries.Length
            && DockHubChangelog.Entries.All(e => e.Itens.Length > 0 && e.Itens.All(i => i.Trim().Length > 0)),
            "log de novidades: versão atual no topo, sem duplicar");
        Check(Program.ReadErrorLogTail(10).Length <= 60, "log de erro copiável só com a cauda");
        Check(ParsePublishedAt("2026-12-14T10:00:00Z") != null && ParsePublishedAt("lixo") == null,
              "published_at parse invariante");
        Check(PcCatalog.Parts.Length == 11 && PcCatalog.Parts.Count(x => x.Group == "nucleo") == 6 && PcCatalog.Parts.Count(x => x.Group == "armazenamento") == 2 && PcCatalog.Parts.Count(x => x.Group == "perifericos") == 3, "Meu PC com 11 peças 6/2/3");
        Check(AppsCatalog.Apps.Length == 7 && AppsCatalog.Apps.All(a => a.Url.StartsWith("https://")), "7 apps oficiais sem domínio no card");
        Check(Store.LegacyHomes.Length == 5 && Store.LegacyHomes.Take(3).All(h => h.EndsWith("LauncherRecomps")), "migração cobre pastas antigas");
        Check(Store.Normalize("Zelda: Lágrimas") == "zelda: lagrimas", "busca sem acento");
        Check(Store.FormatSize(1536) == "1,5 KB" && Store.FormatSize(5) == "5 B", "tamanho de backup legível");
        var detDir = Path.Combine(Path.GetTempPath(), "dockhub-detect-" + Guid.NewGuid().ToString("N"), "Meu Recomp PC");
        Directory.CreateDirectory(detDir);
        File.WriteAllBytes(Path.Combine(detDir, "unins000.exe"), new byte[100]);
        File.WriteAllBytes(Path.Combine(detDir, "MeuRecomp.exe"), new byte[6_000_000]);
        File.WriteAllBytes(Path.Combine(detDir, "cover.jpg"), new byte[10]);
        Directory.CreateDirectory(Path.Combine(detDir, "saves"));
        Check(Store.FindExe(detDir)?.EndsWith("MeuRecomp.exe") == true, "detectar exe ignora desinstalador");
        Check(Store.FindCover(detDir)?.EndsWith("cover.jpg") == true, "capa automática na pasta");
        Check(Store.FindSaveDir(detDir)?.EndsWith("saves") == true, "pasta de save automática");
        File.WriteAllText(Path.Combine(detDir, "version.txt"), "9.8.7");
        var rescanGame = new Game { Name = "Meu Recomp PC", ExePath = Path.Combine(detDir, "velho.exe"), InstalledVersion = "0.0.1" };
        var rescan = Store.RescanFolder(rescanGame, detDir);
        Check(rescan.Ok && rescan.Version == "9.8.7" && rescanGame.ExePath.EndsWith("MeuRecomp.exe") && rescanGame.SavePath.EndsWith("saves"), "reescanear pasta atualiza exe, save e versão");
        Check(rescanGame.FolderSizeBytes > 0 && rescanGame.RecompFolderPath == detDir, "reescanear mede o tamanho da pasta do jogo (faixa da ficha)");
        // Longshot: exe em subpasta, ROM/assets na pasta-mãe selecionada.
        // O tamanho é o da pasta do recomp inteira, não o da subpasta do exe.
        var lsRoot = Path.Combine(Path.GetTempPath(), "dockhub-longshot-" + Guid.NewGuid().ToString("N"), "The Legend of Zelda Ocarina of Time");
        var lsExeDir = Path.Combine(lsRoot, "Longshot");
        Directory.CreateDirectory(lsExeDir);
        File.WriteAllBytes(Path.Combine(lsExeDir, "Longshot.exe"), new byte[2_800_000]);
        File.WriteAllBytes(Path.Combine(lsRoot, "rom.z64"), new byte[32_000_000]);
        Directory.CreateDirectory(Path.Combine(lsRoot, "assets"));
        File.WriteAllBytes(Path.Combine(lsRoot, "assets", "dados.bin"), new byte[5_000_000]);
        var lsOld = new Game { Name = "Longshot", OriginalName = "The Legend of Zelda: Ocarina of Time",
            ExePath = Path.Combine(lsExeDir, "Longshot.exe"), FolderSizeBytes = 2_800_000 };
        Check(Store.RecompFolder(lsOld) == lsRoot, "Longshot antigo: pasta do recomp é a mãe, não a subpasta do exe");
        var lsRescan = Store.RescanFolder(lsOld, lsRoot);
        Check(lsRescan.Ok && lsOld.RecompFolderPath == lsRoot && lsOld.FolderSizeBytes == 39_800_000,
            "Longshot: tamanho soma exe + ROM + assets da pasta selecionada");
        File.WriteAllBytes(Path.Combine(lsRoot, "assets", "extra.bin"), new byte[1_000_000]);
        Check(Store.DirSize(lsRoot, fresh: true) == 40_800_000, "tamanho fresco pega arquivo novo em subpasta (sem cache velho)");
        // Peso real igual ao Explorer: oculto/sistema também entra
        // (a enumeração padrão do .NET pulava e faltava peso).
        var hiddenFile = Path.Combine(lsRoot, "assets", ".oculto.bin");
        File.WriteAllBytes(hiddenFile, new byte[500_000]);
        try { File.SetAttributes(hiddenFile, FileAttributes.Hidden | FileAttributes.System); } catch { }
        Check(Store.DirSize(lsRoot, fresh: true) == 41_300_000, "tamanho conta arquivo oculto/de sistema igual ao Explorer");
        // Pasta com nome curto do Zelda também é a raiz do recomp.
        var lsShort = Path.Combine(Path.GetTempPath(), "dockhub-zelda-" + Guid.NewGuid().ToString("N"), "Zelda Ocarina");
        var lsShortExe = Path.Combine(lsShort, "Longshot");
        Directory.CreateDirectory(lsShortExe);
        File.WriteAllBytes(Path.Combine(lsShortExe, "Longshot.exe"), new byte[10]);
        var lsShortGame = new Game { Name = "Longshot", OriginalName = "The Legend of Zelda: Ocarina of Time",
            ExePath = Path.Combine(lsShortExe, "Longshot.exe") };
        Check(Store.RecompFolder(lsShortGame) == lsShort, "Zelda Ocarina: pasta curta é a raiz, não a subpasta do exe");
        Directory.Delete(Path.GetDirectoryName(lsShort)!, true);
        Directory.Delete(Path.GetDirectoryName(lsRoot)!, true);
        Directory.Delete(Path.GetDirectoryName(detDir)!, true);
        var rel = Store.ToRelative(Path.Combine(Store.Home, "Jogos", "X", "x.exe"));
        Check(!Path.IsPathRooted(rel) && Store.ToAbsolute(rel) == Path.Combine(Store.Home, "Jogos", "X", "x.exe"), "caminho relativo no JSON volta absoluto");
        Check(Store.ScoreExe(@"C:\Jogos\setup.exe", "Jogo") < 0, "exe de setup fora da detecção");
        Check(Store.FolderName(new Game{Name="Savage Wind Recomp",OriginalName="The Legend of Zelda: Breath of the Wild"}) == "The Legend of Zelda Breath of the Wild", "pasta com nome original do jogo");
        Check(Store.FolderName(new Game{Name="Meu Jogo"}) == "Meu Jogo", "sem nome original usa o nome do jogo");
        var verDir = Path.Combine(Path.GetTempPath(), "dockhub-ver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(verDir);
        var verExe = Path.Combine(verDir, "MeuRecomp-v2.3.4.exe"); File.WriteAllBytes(verExe, new byte[10]);
        var verGame = new Game{Name="Meu",ExePath=verExe,LatestTag="v2.3.4"};
        Check(Store.ApplyDetectedVersion(verGame, force:true) && verGame.InstalledVersion == "2.3.4" && !verGame.HasUpdate, "versão detectada no exe some com aviso");
        File.WriteAllText(Path.Combine(verDir, "version.txt"), "versão 3.0.1");
        var plainExe = Path.Combine(verDir, "plain.exe"); File.WriteAllBytes(plainExe, new byte[10]);
        Check(Store.DetectInstalledVersion(new Game{ExePath=plainExe}) == "3.0.1", "versão detectada no version.txt");
        Directory.Delete(verDir, true);
        // Versão pela pasta: nome ancorado, version.json, exe em
        // subpasta com version.txt na pai, changelog versionado —
        // e readme genérico nunca vira versão.
        var folBase = Path.Combine(Path.GetTempPath(), "dockhub-fol-" + Guid.NewGuid().ToString("N"));
        var folNamed = Path.Combine(folBase, "TotK Recomp v0.5.2");
        Directory.CreateDirectory(folNamed);
        Check(Store.DetectVersionInFolder(folNamed) == "0.5.2", "versão pelo nome da pasta");
        var folJson = Path.Combine(folBase, "JogoJson"); Directory.CreateDirectory(folJson);
        File.WriteAllText(Path.Combine(folJson, "version.json"), "{\"name\":\"x\",\"version\":\"1.4.4\"}");
        Check(Store.DetectVersionInFolder(folJson) == "1.4.4", "versão pelo version.json da pasta");
        var folBin = Path.Combine(folBase, "JogoBin", "bin"); Directory.CreateDirectory(folBin);
        File.WriteAllText(Path.Combine(folBase, "JogoBin", "version.txt"), "0.1.25");
        var folExe = Path.Combine(folBin, "jogo.exe"); File.WriteAllBytes(folExe, new byte[10]);
        Check(Store.DetectInstalledVersion(new Game{ExePath=folExe}) == "0.1.25", "versão da pasta pai com exe em subpasta");
        var folLog = Path.Combine(folBase, "JogoLog"); Directory.CreateDirectory(folLog);
        File.WriteAllText(Path.Combine(folLog, "changelog-2.0.1.txt"), "mudanças");
        File.WriteAllText(Path.Combine(folLog, "readme.txt"), "requer Windows 11.0 e driver 555.55");
        Check(Store.DetectVersionInFolder(folLog) == "2.0.1", "versão pelo changelog, readme ignorado");
        var folNone = Path.Combine(folBase, "Jogo 2"); Directory.CreateDirectory(folNone);
        File.WriteAllText(Path.Combine(folNone, "readme.txt"), "versão do Windows 11.0");
        Check(Store.DetectVersionInFolder(folNone) == null, "sem falso-positivo de readme/nome solto");
        // Mario Kart World: pasta/zip "mkw-recomp-0.1.25-windows-x64"
        // (sufixos em cadeia), subpasta extraída, CHANGELOG.md e log.
        var mkwNamed = Path.Combine(folBase, "mkw-recomp-0.1.25-windows-x64");
        Directory.CreateDirectory(mkwNamed);
        Check(Store.DetectVersionInFolder(mkwNamed) == "0.1.25", "MKW: versão pela pasta mkw-recomp-0.1.25-windows-x64");
        var mkwParent = Path.Combine(folBase, "Mario Kart World");
        Directory.CreateDirectory(Path.Combine(mkwParent, "mkw-recomp-0.1.24-windows-x64-noavx2"));
        Check(Store.DetectVersionInFolder(mkwParent) == "0.1.24", "MKW: versão pela subpasta extraída do zip");
        var mkwZip = Path.Combine(folBase, "MkwZip"); Directory.CreateDirectory(mkwZip);
        File.WriteAllBytes(Path.Combine(mkwZip, "mkw-recomp-0.1.23-windows-x64.zip"), new byte[10]);
        Check(Store.DetectVersionInFolder(mkwZip) == "0.1.23", "MKW: versão pelo zip da release na pasta");
        var mkwChange = Path.Combine(folBase, "MkwChange"); Directory.CreateDirectory(mkwChange);
        File.WriteAllText(Path.Combine(mkwChange, "CHANGELOG.md"), "# Changelog\n\n## 0.1.22\n\n- mudanças\n\n## 0.1.21\n");
        Check(Store.DetectVersionInFolder(mkwChange) == "0.1.22", "MKW: versão pelo CHANGELOG.md da pasta");
        var mkwLog = Path.Combine(folBase, "MkwLog"); Directory.CreateDirectory(Path.Combine(mkwLog, "logs"));
        File.WriteAllText(Path.Combine(mkwLog, "logs", "mkw.log"), "mkw-recomp v0.1.21 (windows)\ndump do jogo 1.8.0\n");
        Check(Store.DetectVersionInFolder(mkwLog) == "0.1.21", "MKW: versão pelo banner do logs/mkw.log, dump ignorado");
        // Bloodborne: zip/exe/pasta sem versão no nome; tag
        // windows-vX.Y.Z no README/user e nas strings do exe.
        var bbDir = Path.Combine(folBase, "Bloodborne"); Directory.CreateDirectory(Path.Combine(bbDir, "user"));
        File.WriteAllText(Path.Combine(bbDir, "README.txt"), "Bloodborne for Windows\nversão do jogo: 1.09\nbuild windows-v1.9.9\n");
        Check(Store.DetectVersionInFolder(bbDir) == "1.9.9", "Bloodborne: versão windows-v1.9.9 pelo README, dump 1.09 ignorado");
        var bbExe = Path.Combine(folBase, "Bloodborne.exe");
        File.WriteAllBytes(bbExe, Encoding.Latin1.GetBytes("MZ....update check: windows-v1.9.8...."));
        Check(Store.DetectInstalledVersion(new Game{ExePath=bbExe}) == "1.9.8", "Bloodborne: versão pelas strings do exe");
        // Bloodborne real: bbport-files.json ao lado do exe manda,
        // vencendo README/log velhos; subpasta bbport-windows também.
        var bbReal = Path.Combine(folBase, "BloodborneReal");
        Directory.CreateDirectory(Path.Combine(bbReal, "bbport-windows", "user"));
        File.WriteAllText(Path.Combine(bbReal, "bbport-windows", "bbport-files.json"),
            "{\"version\": \"1.9.8.6\", \"files\": {\"run.py\": \"abc\"}}");
        File.WriteAllText(Path.Combine(bbReal, "bbport-windows", "README-Windows.txt"),
            "Bloodborne for Windows\nbuild windows-v1.9.3\njogo 1.09\n");
        File.WriteAllText(Path.Combine(bbReal, "bbport-windows", "user", "last_run.log"),
            "bloodborne windows-v1.9.4\n");
        File.WriteAllBytes(Path.Combine(bbReal, "bbport-windows", "Bloodborne.exe"),
            Encoding.Latin1.GetBytes("MZ PyInstaller sem tag em claro"));
        Check(Store.DetectVersionInFolder(bbReal) == "1.9.8.6",
              "Bloodborne: bbport-files.json em subpasta vence README/log velhos (4 partes)");
        Check(Store.DetectInstalledVersion(new Game{ExePath=Path.Combine(bbReal, "bbport-windows", "Bloodborne.exe")}) == "1.9.8.6",
              "Bloodborne: versão pelo manifesto ao lado do exe");
        Check(GitHub.PickAzaharAsset(new List<(string,string,long,string)>{
              ("azahar-windows-msvc-2127.1.1-installer.exe","u",1,""),
              ("azahar-windows-mxe-2127.1.1.zip","u",1,""),
              ("azahar-libretro-windows-x86_64-2127.1.1.zip","u",1,""),
              ("azahar-windows-msvc-2127.1.1.zip","u",1,"")})?.Name == "azahar-windows-msvc-2127.1.1.zip",
              "Azahar no Download pega só o zip portátil MSVC oficial");
        Check(LauncherUpdate.IsAllowedDownloadUrl("https://github.com/Kawanwn/DockHub/releases/download/v1.8.0/Instalar-DockHub.exe") &&
              !LauncherUpdate.IsAllowedDownloadUrl("https://muse.ai/files/x/Instalar-DockHub.exe") &&
              !LauncherUpdate.IsAllowedDownloadUrl("https://example.com/Instalar-DockHub.exe") &&
              !LauncherUpdate.IsAllowedDownloadUrl("http://github.com/x.exe"),
              "auto-update só hosts oficiais https");
        Check(!LauncherUpdate.CanAutoUpdate(new LauncherUpdate.Manifest("9.9.9", "", "", "",
                  "https://github.com/x.exe", new string('a', 64), LauncherUpdate.MaxInstallerBytes + 1)),
              "auto-update recusa instalador acima do teto");
        Check(Store.BackupLabel(Path.Combine("x", "2026-12-13_20-15-00-123_antes-de-jogar")).Reason == "Antes de jogar",
              "backup com motivo legível");
        Check(Store.SeedId("Bloodborne PC") == "dockhub-bloodborne-pc", "seed com ID fixo");
        Check(!Store.IsSafeSavePath(Path.GetDirectoryName(Store.Home) ?? Store.Home) &&
              !Store.IsSafeSavePath(Path.Combine(Store.BackupRoot, "x", "saves")) &&
              Store.IsSafeSavePath(Path.Combine(Store.GamesRoot, "Bloodborne", "saves")),
              "save seguro: ancestral do DockHub e dentro de Backups fora");
        Directory.Delete(folBase, true);
        // Garantia de atualização: arquivo em pasta de jogo nunca some.
        var prot = Path.Combine(Path.GetTempPath(), "dockhub-prot-" + Guid.NewGuid().ToString("N"));
        var protOld = Path.Combine(prot, "Savage Wind Recomp"); var protNew = Path.Combine(prot, "The Legend of Zelda Breath of the Wild");
        Directory.CreateDirectory(Path.Combine(protOld, "saves")); Directory.CreateDirectory(protNew);
        File.WriteAllText(Path.Combine(protOld, "saves", "save.dat"), "abc");
        File.WriteAllText(Path.Combine(protNew, "save.dat"), "abc"); // duplicado igual: mesmo assim fica
        Store.RemoveMigratedFolder(protOld, protNew);
        Check(File.Exists(Path.Combine(protOld, "saves", "save.dat")), "atualização nunca apaga arquivo em Jogos/");
        var protEmpty = Path.Combine(prot, "Vazia"); Directory.CreateDirectory(Path.Combine(protEmpty, "sub"));
        Store.RemoveMigratedFolder(protEmpty, protNew);
        Check(!Directory.Exists(protEmpty), "pasta antiga só sai se 100% vazia");
        Directory.Delete(prot, true);
        // 1.9.0: backup só mudou, fixar, save=pasta do jogo, saúde, args
        Check(MainWindow.SplitArgs("--foo \"a b\" --bar").Count == 3, "LaunchArgs respeita aspas");
        var bkBase = Path.Combine(Path.GetTempPath(), "dockhub-bk-" + Guid.NewGuid().ToString("N")[..8]);
        var bkSave = Path.Combine(bkBase, "jogo", "saves"); Directory.CreateDirectory(bkSave);
        File.WriteAllText(Path.Combine(bkSave, "save.dat"), "abc");
        var bkGame = new Game { Id = "selftest-bk", Name = "Selftest PC", OriginalName = "Selftest",
            ExePath = Path.Combine(bkBase, "jogo", "jogo.exe"), RecompFolderPath = Path.Combine(bkBase, "jogo"), SavePath = bkSave };
        Check(!Store.IsSafeSavePathForGame(bkGame, Path.Combine(bkBase, "jogo")), "save = pasta do jogo recusado");
        Check(Store.IsSafeSavePathForGame(bkGame, bkSave), "save em subpasta do jogo aceito");
        var bk1 = Store.MakeBackup(bkGame, "antes-de-jogar");
        var bk2 = Store.MakeBackup(bkGame, "ao-fechar");
        Check(bk1 != null && bk2 != null && bk2 != bk1 && Store.ListBackups(bkGame).Count == 1 && File.Exists(Path.Combine(bk2!, "save.dat")), "backup substitui o mesmo sem empilhar");
        File.WriteAllText(Path.Combine(bkSave, "save.dat"), "abcd-mudou");
        var bk3 = Store.MakeBackup(bkGame, "ao-fechar");
        Check(bk3 != null && Store.ListBackups(bkGame).Count == 2, "backup novo quando save mudou");
        Store.SetPinnedBackup(bk2!, true);
        Check(Store.IsPinnedBackup(bk2!), "fixar backup");
        {
            // Teto segurando: 8 não fixadas + 1 fixada, teto 5.
            var oldMax = Store.MaxBackups; Store.MaxBackups = 5;
            for (int i = 0; i < 8; i++)
            {
                var d = Path.Combine(Store.BackupRoot, bkGame.Id,
                    DateTime.Now.AddDays(-30 + i).ToString("yyyy-MM-dd_HH-mm-ss") + "_manual");
                Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "save.dat"), "x" + i);
            }
            Store.PruneBackups(bkGame);
            var left = Store.ListBackups(bkGame);
            Check(left.Count(x => !Store.IsPinnedBackup(x)) == 5 && left.Any(x => Store.IsPinnedBackup(x)),
                  "teto de backups segura (fixada fora da conta)");
            Store.MaxBackups = oldMax;
        }
        Check(Store.GameHealth(bkGame).Count == 6, "saúde do jogo checklist");
        foreach (var d in Store.ListBackups(bkGame)) Directory.Delete(d, true);
        try { Directory.Delete(Path.Combine(Store.BackupRoot, bkGame.Id), true); } catch { }
        try { Directory.Delete(bkBase, true); } catch { }
        // Downloads: zip extrai em Recomp\<jogo> na raiz do DockHub,
        // zip apaga, save/config da instalação antiga em
        // Jogos\<jogo>\recomp preservados, ROM intacta, zip-slip fora.
        // Estudo 14/12: checksum fail-closed, escrita atômica,
        // retenção configurável e regressão pós-update.
        {
            var csFile = Path.Combine(Path.GetTempPath(), "dockhub-cs-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(csFile, "abc");
            var csHash = LauncherUpdate.ComputeSha256(csFile);
            Check(RecompInstaller.VerifySha256DigestAsync(csFile, "sha256:" + csHash).GetAwaiter().GetResult(),
                  "checksum do recomp confere");
            Check(RecompInstaller.VerifySha256DigestAsync(csFile, "").GetAwaiter().GetResult(),
                  "sem digest na API aceita (só tamanho/host)");
            Check(!RecompInstaller.VerifySha256DigestAsync(csFile, "sha256:" + new string('0', 64)).GetAwaiter().GetResult(),
                  "checksum errado reprova");
            Check(!RecompInstaller.VerifySha256DigestAsync(csFile, "sha256:xyz").GetAwaiter().GetResult() &&
                  !RecompInstaller.VerifySha256DigestAsync(csFile, "md5:abc").GetAwaiter().GetResult(),
                  "digest malformado reprova (fail-closed)");
            File.Delete(csFile);
            var atFile = Path.Combine(Path.GetTempPath(), "dockhub-at-" + Guid.NewGuid().ToString("N")[..8] + ".json");
            Store.WriteAtomic(atFile, "{\"v\":1}");
            Store.WriteAtomic(atFile, "{\"v\":2}");
            Check(File.ReadAllText(atFile).Contains("\"v\":2") &&
                  File.ReadAllText(atFile + ".bak").Contains("\"v\":1") &&
                  !Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(atFile) + ".*.tmp").Any(),
                  "escrita atômica: novo vale, .bak guarda anterior, sem .tmp sobrando");
            File.Delete(atFile); File.Delete(atFile + ".bak");
            Check(Store.NormalizeMaxBackups(0) == 2 && Store.NormalizeMaxBackups(2) == 2 &&
                  Store.NormalizeMaxBackups(7) == 10 && Store.NormalizeMaxBackups(25) == 30 &&
                  JsonSerializer.Deserialize<Store.Settings>("{}")!.MaxBackupsPerGame == 2 &&
                  JsonSerializer.Deserialize<Store.Settings>("{\"MaxBackupsPerGame\":20}")!.MaxBackupsPerGame == 20,
                  "retenção de backups regra única 2/5/10/20/30 (padrão só 2, fixados fora)");
            var filaNow = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            Check(IsRateLimitResponse(429, null, null, "") &&
                  IsRateLimitResponse(403, "0", null, "") &&
                  IsRateLimitResponse(403, "12", "60", "") &&
                  IsRateLimitResponse(403, "12", null, "API rate limit exceeded") &&
                  !IsRateLimitResponse(403, "12", null, "Forbidden") &&
                  !IsRateLimitResponse(404, "0", null, "rate limit"),
                  "fila GitHub: 429/limite de verdade separado de 403 comum e 404");
            Check(RetryUntil(filaNow, "120", null) == filaNow.AddMinutes(2) &&
                  RetryUntil(filaNow, null, "1800003600") == filaNow.AddHours(1) &&
                  RetryUntil(filaNow, null, null) == filaNow.AddMinutes(5) &&
                  RetryUntil(filaNow, "999999", null) == filaNow.AddHours(2),
                  "fila GitHub: pausa pelo Retry-After/reset, padrão 5 min, teto 2h");
            Check(QueueDelay(DateTimeOffset.MinValue, filaNow) == TimeSpan.Zero &&
                  QueueDelay(filaNow, filaNow.AddMilliseconds(250)) == TimeSpan.FromMilliseconds(750) &&
                  QueueDelay(filaNow, filaNow.AddSeconds(2)) == TimeSpan.Zero,
                  "fila GitHub: intervalo mínimo de 1s entre consultas");
            Check(Store.CoverBucketWidth(160, 1) == 384 &&
                  Store.CoverBucketWidth(200, 1) == 384 &&
                  Store.CoverBucketWidth(240, 1) == 512 &&
                  Store.CoverBucketWidth(240, 1.5) == 768 &&
                  Store.CoverBucketWidth(26, 1) == 256 &&
                  Store.CoverBucketWidth(240, 1) > 240 * 1.02 &&
                  Store.HeroBucketWidth(1600, 1) == 1920 &&
                  Store.HeroBucketWidth(2560, 1) == 2560,
                  "cache de imagem: faixa pelo tamanho do card × escala × hover, com folga");
            Check(Store.FriendlyError(new UnauthorizedAccessException("Access to the path is denied."))
                      .Contains("negou o acesso") &&
                  Store.FriendlyError(new Exception("pasta de save insegura — confira em Editar"))
                      .Contains("pasta de save insegura") &&
                  !Store.FriendlyError(new Exception("Something unexpected happened"))
                      .Contains("Something"),
                  "erro do sistema explicado em português, sem inglês na tela");
            // Regressão pós-update: config antiga sem campos novos
            // carrega, biblioteca antiga desserializa com exe/save e
            // o caminho de jogar continua resolvível.
            var oldCfg = JsonSerializer.Deserialize<Store.Settings>("{\"Sort\":\"tempo\",\"GridSize\":240}")!;
            Check(oldCfg.Sort == "tempo" && oldCfg.GridSize == 240 && oldCfg.CloseToTray,
                  "regressão: config de versão antiga carrega intacta");
            var oldLib = JsonSerializer.Deserialize<List<Game>>(
                "[{\"Name\":\"Bloodborne PC\",\"ExePath\":\"C:\\\\Jogos\\\\Bloodborne\\\\Bloodborne.exe\",\"SavePath\":\"C:\\\\Jogos\\\\Bloodborne\\\\saves\",\"InstalledVersion\":\"windows-v1.9.9\"}]")!;
            Check(oldLib.Count == 1 && oldLib[0].ExePath.EndsWith("Bloodborne.exe") &&
                  oldLib[0].SavePath.EndsWith("saves") && oldLib[0].InstalledVersion == "windows-v1.9.9",
                  "regressão: biblioteca antiga mantém exe/save/versão (Play/settings/save)");
        }
        Check(RecompInstaller.IsAllowedAssetUrl("https://github.com/a/b/releases/download/v1/x-windows.zip") &&
              RecompInstaller.IsAllowedAssetUrl("https://git.magicbean.dev/a/b/releases/download/v1/x.zip") &&
              !RecompInstaller.IsAllowedAssetUrl("https://example.com/x.zip") &&
              !RecompInstaller.IsAllowedAssetUrl("http://github.com/x.zip"),
              "downloads só hosts oficiais https");
        Check(RecompInstaller.Destination(new Game { Name = "Teste Recomp", OriginalName = "Jogo Teste" }) ==
              Path.Combine(Store.RecompRoot, "Jogo Teste") &&
              Store.RecompRoot == Path.Combine(Store.Home, "Recomp"),
              "downloads destino é recomp na raiz do DockHub");
        var dlBase = Path.Combine(Path.GetTempPath(), "dockhub-dl-" + Guid.NewGuid().ToString("N")[..8]);
        var dlRoot = Path.Combine(dlBase, "recomp");
        var dlParent = Path.Combine(dlBase, "Jogos", "Jogo Teste");
        Directory.CreateDirectory(Path.Combine(dlParent, "recomp", "saves"));
        File.WriteAllText(Path.Combine(dlParent, "rom.bin"), "rom-original");
        File.WriteAllText(Path.Combine(dlParent, "recomp", "velho.exe"), "MZ velho");
        File.WriteAllText(Path.Combine(dlParent, "recomp", "saves", "save.dat"), "save-do-kawan");
        File.WriteAllText(Path.Combine(dlParent, "recomp", "config.ini"), "config-do-kawan");
        var dlGame = new Game { Id = "selftest-dl", Name = "Teste Recomp", OriginalName = "Jogo Teste",
            ExePath = Path.Combine(dlParent, "recomp", "velho.exe"),
            RecompFolderPath = dlParent,
            SavePath = Path.Combine(dlParent, "recomp", "saves"),
            LatestTag = "v2.0.0", LatestAssetName = "teste-windows-x64.zip",
            LatestAssetUrl = "https://github.com/a/b/releases/download/v2/teste-windows-x64.zip" };
        Directory.CreateDirectory(dlRoot);
        var dlZip = Path.Combine(dlRoot, ".dockhub-download-teste.zip");
        using (var z = ZipFile.Open(dlZip, ZipArchiveMode.Create))
        {
            void Entry(string name, string content)
            {
                var e = z.CreateEntry(name);
                using var w = new StreamWriter(e.Open()); w.Write(content);
            }
            Entry("teste-2.0.0-windows-x64/teste.exe", "MZ novo");
            Entry("teste-2.0.0-windows-x64/saves/save.dat", "save-padrao-do-zip");
            Entry("teste-2.0.0-windows-x64/config.ini", "config-padrao-do-zip");
            Entry("teste-2.0.0-windows-x64/dados.bin", "dados");
        }
        var dlDest = RecompInstaller.InstallFromZipAsync(dlGame, dlZip, dlRoot, installedTag: "v2.0.0")
            .GetAwaiter().GetResult();
        Check(dlDest == Path.Combine(dlRoot, "Jogo Teste") &&
              File.ReadAllText(Path.Combine(dlDest, "teste.exe")) == "MZ novo" &&
              !File.Exists(Path.Combine(dlDest, "velho.exe")),
              "downloads extrai achatado em Recomp\\<jogo> na raiz");
        Check(!File.Exists(dlZip), "zip se apaga depois de extrair");
        Check(File.ReadAllText(Path.Combine(dlDest, "saves", "save.dat")) == "save-do-kawan" &&
              File.ReadAllText(Path.Combine(dlDest, "config.ini")) == "config-do-kawan" &&
              File.ReadAllText(Path.Combine(dlParent, "rom.bin")) == "rom-original" &&
              File.Exists(Path.Combine(dlParent, "recomp", "velho.exe")),
              "save/config migrados da pasta antiga e Jogos intacta");
        Check(dlGame.ExePath == Path.Combine(dlDest, "teste.exe") &&
              dlGame.RecompFolderPath == dlDest &&
              dlGame.InstalledVersion == "v2.0.0" && !dlGame.HasUpdate &&
              dlGame.SavePath == Path.Combine(dlDest, "saves"),
              "registro aponta pra recomp nova na última versão");
        var evilZip = Path.Combine(dlRoot, "evil.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("../evil.txt");
            using (var w = new StreamWriter(e.Open())) w.Write("evil");
            var e2 = z.CreateEntry("teste.exe");
            using (var w2 = new StreamWriter(e2.Open())) w2.Write("MZ evil");
        }
        bool evilRejected = false;
        try { RecompInstaller.InstallFromZipAsync(dlGame, evilZip, dlRoot).GetAwaiter().GetResult(); }
        catch { evilRejected = true; }
        Check(evilRejected && !File.Exists(Path.Combine(dlRoot, "evil.txt")) &&
              File.ReadAllText(Path.Combine(dlDest, "teste.exe")) == "MZ novo" && File.Exists(evilZip),
              "zip-slip recusado, instalação anterior intacta e zip mantido pra tentar de novo");
        // Update por zip de novo: save/config e arquivos/pastas que
        // só existem na instalação anterior atravessam (mods,
        // recompdata, capturas, perfis, arquivo solto); nenhuma
        // anterior fica guardada.
        Directory.CreateDirectory(Path.Combine(dlDest, "mods", "meu-mod"));
        File.WriteAllText(Path.Combine(dlDest, "mods", "meu-mod", "mod.txt"), "mod-do-kawan");
        Directory.CreateDirectory(Path.Combine(dlDest, "recompdata"));
        File.WriteAllText(Path.Combine(dlDest, "recompdata", "settings.txt"), "cfg");
        Directory.CreateDirectory(Path.Combine(dlDest, "screenshots"));
        File.WriteAllText(Path.Combine(dlDest, "screenshots", "foto.png"), "png");
        Directory.CreateDirectory(Path.Combine(dlDest, "profiles"));
        File.WriteAllText(Path.Combine(dlDest, "profiles", "perfil.txt"), "perfil");
        File.WriteAllText(Path.Combine(dlDest, "meu-arquivo.txt"), "solto");
        var dlZip2 = Path.Combine(dlRoot, ".dockhub-download-teste2.zip");
        using (var z = ZipFile.Open(dlZip2, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("teste.exe");
            using var w = new StreamWriter(e.Open()); w.Write("MZ v3");
        }
        dlGame.LatestTag = "v3.0.0"; dlGame.LatestAssetName = "teste-windows-x64.zip";
        dlGame.LatestAssetUrl = "https://github.com/a/b/releases/download/v3/teste-windows-x64.zip";
        var dest3 = RecompInstaller.InstallFromZipAsync(dlGame, dlZip2, dlRoot).GetAwaiter().GetResult();
        Check(File.ReadAllText(Path.Combine(dest3, "teste.exe")) == "MZ v3" &&
              File.ReadAllText(Path.Combine(dest3, "saves", "save.dat")) == "save-do-kawan" &&
              File.ReadAllText(Path.Combine(dest3, "config.ini")) == "config-do-kawan" &&
              File.ReadAllText(Path.Combine(dest3, "mods", "meu-mod", "mod.txt")) == "mod-do-kawan" &&
              Directory.Exists(Path.Combine(dest3, "recompdata")) &&
              Directory.Exists(Path.Combine(dest3, "screenshots")) &&
              Directory.Exists(Path.Combine(dest3, "profiles")) &&
              File.ReadAllText(Path.Combine(dest3, "meu-arquivo.txt")) == "solto" &&
              !File.Exists(Path.Combine(dest3, ".dockhub-pacote.txt")),
              "update por zip preserva save/config e arquivos só da instalação anterior");
        Check(!Directory.GetDirectories(dlRoot)
                  .Any(d => Path.GetFileName(d).StartsWith(".dockhub-anterior-", StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileName(d).StartsWith(".dockhub-recomp-anterior-", StringComparison.OrdinalIgnoreCase)),
              "nenhuma instalação anterior guardada depois do update");
        try { Directory.Delete(dlBase, true); } catch { }
        // ---- Auditoria 1.9.22 ----
        Check(new Store.Settings().MaxBackupsPerGame == 2 && Store.NormalizeMaxBackups(2) == 2 &&
              Store.NormalizeMaxBackups(1) == 2 && Store.NormalizeMaxBackups(30) == 30,
              "backup padrão nasce em 2 cópias por jogo");
        Check(Store.InactivityMessage(60).Contains("travado") && Store.DownloadInactivitySeconds == 60,
              "download travado tem timeout de inatividade com aviso");
        {
            // Impressão por conteúdo: mesmo tamanho+data, conteúdo
            // diferente = impressão diferente; só data nova = igual.
            var fpDir = Path.Combine(Path.GetTempPath(), "dockhub-fp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fpDir);
            var fpFile = Path.Combine(fpDir, "save.dat");
            File.WriteAllText(fpFile, "aaaa");
            var fp1 = Store.SaveFingerprint(fpDir);
            File.SetLastWriteTimeUtc(fpFile, DateTime.UtcNow.AddDays(1));
            Check(Store.SaveFingerprint(fpDir) == fp1, "impressão ignora só a data do save");
            var stamp = File.GetLastWriteTimeUtc(fpFile);
            File.WriteAllText(fpFile, "aaab");
            File.SetLastWriteTimeUtc(fpFile, stamp);
            Check(Store.SaveFingerprint(fpDir) != fp1, "impressão pega conteúdo mudado com mesmo tamanho e data");
            Directory.Delete(fpDir, true);
        }
        {
            bool BadName(string n)
            { try { RecompInstaller.ValidateZipEntryName(n); return false; } catch { return true; } }
            Check(BadName("save.dat:stream") && BadName("CON.txt") && BadName("pasta/AUX") &&
                  BadName("arquivo.") && BadName("arquivo ") && BadName("../fora.txt") &&
                  BadName("a//b.txt") && BadName("COM1/save.dat") && BadName("lpt9.txt") &&
                  !BadName("saves/save.dat") && !BadName("pasta/") && !BadName("config.ini"),
                  "zip: ADS/reservado/ponto-espaço no fim barrados, nome normal passa");
            var dupDir = Path.Combine(Path.GetTempPath(), "dockhub-dup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dupDir);
            var dupZip = Path.Combine(dupDir, "dup.zip");
            using (var z = ZipFile.Open(dupZip, ZipArchiveMode.Create))
            {
                foreach (var n in new[] { "a.txt", "A.TXT" })
                { var e = z.CreateEntry(n); using var w = new StreamWriter(e.Open()); w.Write("x"); }
            }
            bool dupRejected = false;
            try { RecompInstaller.ExtractZipSafely(dupZip, Path.Combine(dupDir, "out")); }
            catch { dupRejected = true; }
            Check(dupRejected, "zip com arquivo duplicado (caixa diferente) recusado");
            Directory.Delete(dupDir, true);
        }
        {
            bool spaceThrew = false;
            try { Store.EnsureFreeSpace(Path.GetTempPath(), long.MaxValue / 4, "teste"); }
            catch (InvalidOperationException ex) { spaceThrew = ex.Message.Contains("sem espaço livre"); }
            bool smallOk = true;
            try { Store.EnsureFreeSpace(Path.GetTempPath(), 1024, "teste"); } catch { smallOk = false; }
            Check(spaceThrew && smallOk && Store.FreeBytesFor(Path.GetTempPath()) > 0,
                  "espaço livre conferido antes de baixar/extrair");
        }
        {
            var games7 = new[]
            {
                new Game { Name = "Bloodborne PC", OriginalName = "Bloodborne" },
                new Game { Name = "MKW Recomp", OriginalName = "Mario Kart World" },
            };
            Check(RecompInstaller.MatchGameForZipName("bloodborne-windows.zip", games7)?.Name == "Bloodborne PC" &&
                  RecompInstaller.MatchGameForZipName("mkw-recomp-0.1.25-windows-x64.zip", games7)?.Name == "MKW Recomp" &&
                  RecompInstaller.MatchGameForZipName("desconhecido.zip", games7) == null,
                  "zip arrastado reconhecido pelo nome, desconhecido não instala no chute");
        }
        {
            // Importar exportação: cópia nova entra, existente fica,
            // save atual intocado, biblioteca funde sem sobrescrever.
            var impHome = Path.Combine(Path.GetTempPath(), "dockhub-imp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(impHome, "Dados"));
            Directory.CreateDirectory(Path.Combine(impHome, "Backups", "jogo1", "2026-01-01_10-00-00_manual"));
            File.WriteAllText(Path.Combine(impHome, "Backups", "jogo1", "2026-01-01_10-00-00_manual", "save.dat"), "atual");
            File.WriteAllText(Path.Combine(impHome, "Dados", "biblioteca.json"),
                JsonSerializer.Serialize(new List<Game> { new() { Id = "jogo1", Name = "Jogo", SavePath = "C:\\save-atual", PlaySeconds = 99 } }));
            File.WriteAllText(Path.Combine(impHome, "Dados", "config.json"), "{\"MaxBackupsPerGame\":2}");
            var impZip = impHome + ".zip";
            using (var z = ZipFile.Open(impZip, ZipArchiveMode.Create))
            {
                void Add(string entry, string text)
                { var e = z.CreateEntry(entry); using var w = new StreamWriter(e.Open()); w.Write(text); }
                Add("Dados/biblioteca.json", JsonSerializer.Serialize(new List<Game>
                {
                    new() { Id = "jogo1", Name = "Jogo", SavePath = "C:\\save-velho", PlaySeconds = 1 },
                    new() { Id = "jogo2", Name = "Outro" },
                }));
                Add("Dados/config.json", "{\"MaxBackupsPerGame\":30}");
                Add("Backups/jogo1/2026-01-01_10-00-00_manual/save.dat", "velho");
                Add("Backups/jogo1/2026-01-02_10-00-00_manual/save.dat", "novo");
            }
            var preview = Store.InspectImportZip(impZip, impHome);
            var applied = Store.ApplyImportZip(impZip, impHome);
            var libAfter = JsonSerializer.Deserialize<List<Game>>(
                File.ReadAllText(Path.Combine(impHome, "Dados", "biblioteca.json")))!;
            Check(preview.BackupCopies == 2 && preview.CopiesAdded == 1 && preview.CopiesSkipped == 1 &&
                  applied.CopiesAdded == 1 && applied.CopiesSkipped == 1 && applied.GamesAdded == 1 &&
                  File.ReadAllText(Path.Combine(impHome, "Backups", "jogo1", "2026-01-01_10-00-00_manual", "save.dat")) == "atual" &&
                  File.ReadAllText(Path.Combine(impHome, "Backups", "jogo1", "2026-01-02_10-00-00_manual", "save.dat")) == "novo" &&
                  libAfter.Count == 2 && libAfter[0].SavePath == "C:\\save-atual" && libAfter[0].PlaySeconds == 99 &&
                  File.ReadAllText(Path.Combine(impHome, "Dados", "config.json")).Contains("\"MaxBackupsPerGame\":2"),
                  "importar exportação: soma o novo, nunca sobrescreve save/cópia/config atuais");
            bool foreignRejected = false;
            var foreignZip = impHome + "-foreign.zip";
            using (var z = ZipFile.Open(foreignZip, ZipArchiveMode.Create))
            { var e = z.CreateEntry("qualquer.txt"); using var w = new StreamWriter(e.Open()); w.Write("x"); }
            try { Store.InspectImportZip(foreignZip, impHome); } catch { foreignRejected = true; }
            Check(foreignRejected, "zip que não é exportação do DockHub recusado na importação");
            Directory.Delete(impHome, true); File.Delete(impZip); File.Delete(foreignZip);
        }
        {
            var diagZip = Path.Combine(Path.GetTempPath(), "dockhub-diag-" + Guid.NewGuid().ToString("N") + ".zip");
            Store.ExportDiagnosticZip(diagZip,
                new[] { new Game { Name = "Bloodborne PC", OriginalName = "Bloodborne", InstalledVersion = "1.9.9" } },
                new Store.Settings());
            using var z = ZipFile.OpenRead(diagZip);
            var names = z.Entries.Select(e => e.FullName).ToList();
            string diagText;
            using (var r = new StreamReader(z.Entries.First(e => e.FullName == "diagnostico.txt").Open()))
                diagText = r.ReadToEnd();
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check(names.Contains("diagnostico.txt") && names.Contains("erro.log") && names.Contains("config.json") &&
                  diagText.Contains(LauncherUpdate.Version) && diagText.Contains("Bloodborne") &&
                  (string.IsNullOrWhiteSpace(profile) || !diagText.Contains(profile)),
                  "pacote de diagnóstico com log/config/versões e sem caminho pessoal");
            File.Delete(diagZip);
        }
        Check(Store.AllGamesHealth(new[] { new Game { Name = "X" } }).Count == 1,
              "saúde geral reusa GameHealth por jogo");
        Console.WriteLine(fails == 0 ? "SELFTEST OK" : $"SELFTEST {fails} FALHAS");
        return fails == 0 ? 0 : 1;
    }
}

// Aba Download: baixa o zip do recomp da release, extrai na pasta
// "recomp" da raiz do DockHub (Recomp\<jogo>, uma subpasta por jogo
// pra não misturar os recomps) e apaga o zip assim que a extração
// termina. A troca é em etapas (staging ao lado + rollback): se algo
// falhar, a instalação anterior continua intacta; save/config da
// instalação anterior (inclusive a antiga em Jogos\<jogo>\recomp)
// são preservados e Jogos\ (ROM/assets) nunca é tocado.
public static class RecompInstaller
{
    public const long MaxZipBytes = 8L << 30;          // teto do zip baixado
    public const long MaxExtractedBytes = 32L << 30;   // teto do conteúdo extraído
    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan }; // inatividade de 60s manda
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub/" + LauncherUpdate.Version);
        return c;
    }
    public static bool IsZipAsset(Game g) =>
        g.LatestAssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
        IsAllowedAssetUrl(g.LatestAssetUrl);
    // Download direto é só o zip autocontido da release. Nome de
    // arquivo sempre simples (sem caminho).
    public static bool IsSafeAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name &&
        !name.Contains("..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    public static bool HasDownloadAsset(Game g) =>
        IsZipAsset(g) && IsSafeAssetName(g.LatestAssetName);
    // Só os hosts de onde as releases dos recomps realmente vêm.
    public static bool IsAllowedAssetUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        var h = u.Host.ToLowerInvariant();
        return h is "github.com" or "objects.githubusercontent.com" or
               "release-assets.githubusercontent.com" or "git.magicbean.dev";
    }
    public static string Destination(Game g) => Path.Combine(Store.RecompRoot, Store.FolderName(g));

    public static async Task DownloadZipAsync(Game g, string destZip,
        Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        if (!IsZipAsset(g)) throw new InvalidOperationException("a release não tem zip do Windows pra baixar direto");
        await DownloadOneAsync(g.LatestAssetName, g.LatestAssetUrl, g.LatestAssetSize,
            g.LatestAssetDigest, destZip, progress, ct);
    }

    // Download de asset oficial solto (Azahar): mesmo caminho seguro
    // dos recomps (host oficial, tamanho e SHA-256 conferidos).
    public static Task DownloadAssetAsync(string name, string url, long expectedSize, string digest,
        string destPath, Action<long, long?>? progress = null, CancellationToken ct = default)
    {
        if (!IsSafeAssetName(name) || !IsAllowedAssetUrl(url))
            throw new InvalidOperationException("asset fora do caminho oficial — download cancelado");
        return DownloadOneAsync(name, url, expectedSize, digest, destPath, progress, ct);
    }

    static async Task DownloadOneAsync(string name, string url, long expectedSize, string digest,
        string destPath, Action<long, long?>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPath))!);
        if (expectedSize > 0) Store.EnsureFreeSpace(destPath, expectedSize, "baixar o recomp");
        var part = destPath + ".part";
        try
        {
            using var resp = await Store.GetWithInactivityAsync(Http, url, ct);
            resp.EnsureSuccessStatusCode();
            var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            if (!IsAllowedAssetUrl(finalUrl))
                throw new InvalidOperationException("o download redirecionou pra um host não oficial — cancelado");
            long? total = resp.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : null);
            if (total > MaxZipBytes) throw new InvalidOperationException("arquivo maior que o teto de segurança — download cancelado");
            if (expectedSize > 0 && resp.Content.Headers.ContentLength is { } cl && cl != expectedSize)
                throw new InvalidOperationException($"download de {name} com tamanho divergente da release — cancelado");
            if (total is > 0) Store.EnsureFreeSpace(destPath, total.Value, "baixar o recomp");
            long done = 0;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                var buf = new byte[1 << 20];
                int read;
                while ((read = await Store.ReadWithInactivityAsync(src, buf, ct)) > 0)
                {
                    done += read;
                    if (done > MaxZipBytes || (expectedSize > 0 && done > expectedSize))
                        throw new InvalidOperationException("arquivo maior que o tamanho da release — download cancelado");
                    await dst.WriteAsync(buf.AsMemory(0, read), ct);
                    progress?.Invoke(done, total);
                }
                await dst.FlushAsync(ct);
            }
            if (expectedSize > 0 && done != expectedSize)
                throw new InvalidOperationException($"download incompleto de {name} ({Store.FormatSize(done)} de {Store.FormatSize(expectedSize)}) — tente de novo");
            // Checksum: digest presente mas malformado ou diferente
            // cancela (fail-closed); sem digest na API, segue só com
            // tamanho/host oficial, como antes.
            if (!await VerifySha256DigestAsync(part, digest, ct))
                throw new InvalidOperationException($"o arquivo {name} não confere com o SHA-256 da release — cancelado");
            File.Move(part, destPath, true);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    // Confere o SHA-256 do arquivo contra o digest da release
    // ("sha256:<hex>"). Vazio = API não mandou, aceita; presente e
    // malformado/diferente = reprova.
    public static async Task<bool> VerifySha256DigestAsync(string path, string? digest, CancellationToken ct = default)
    {
        var d = (digest ?? "").Trim();
        if (d.Length == 0) return true;
        if (!d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return false;
        var expected = d[7..].Trim().ToLowerInvariant();
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit)) return false;
        await using var fs = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
        return hash == expected;
    }

    // Nome de entrada do zip válido no Windows: barra ADS (dois-pontos
    // em qualquer segmento), nome reservado (CON/AUX/NUL/PRN/COM1-9/
    // LPT1-9, com ou sem extensão), segmento terminando em ponto ou
    // espaço (o Windows corta e dois arquivos viram um), caractere
    // proibido/controle, "." e ".." e segmento vazio no meio.
    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL",
          "COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
          "LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };
    public static void ValidateZipEntryName(string name)
    {
        void Bad() => throw new InvalidOperationException(
            $"o zip contém nome de arquivo problemático pro Windows ({name}) — extração cancelada por segurança");
        if (string.IsNullOrWhiteSpace(name)) Bad();
        var segments = name.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0)
            { if (i == segments.Length - 1 && segments.Length > 1) continue; Bad(); }
            if (seg is "." or "..") Bad();
            if (seg.EndsWith('.') || seg.EndsWith(' ')) Bad();
            if (seg.Any(c => c < 32 || "<>:\"\\|?*".Contains(c))) Bad();
            var baseName = seg.Split('.')[0];
            if (ReservedNames.Contains(baseName)) Bad();
        }
    }
    // Qual jogo um .zip arrastado é? Casa o nome do arquivo com
    // recomp/original/pasta dos jogos conhecidos. Ambíguo ou nenhum
    // = null (aí avisa, não instala no chute).
    public static Game? MatchGameForZipName(string fileName, IEnumerable<Game> games)
    {
        string Squash(string? v) => string.Join("", Store.Normalize(v).Where(char.IsLetterOrDigit));
        var zip = Squash(Path.GetFileNameWithoutExtension(fileName));
        if (zip.Length < 4) return null;
        var hits = new List<Game>();
        foreach (var g in games)
        {
            var keys = new[] { g.Name, g.OriginalName, Store.FolderName(g) }
                .Select(Squash).Where(k => k.Length >= 4).Distinct();
            if (keys.Any(k => zip.Contains(k) || k.Contains(zip))) hits.Add(g);
        }
        return hits.Count == 1 ? hits[0] : null;
    }

    // Extração segura: nada sai da pasta destino (zip-slip), sem
    // caminho absoluto/drive, sem link simbólico, sem nome
    // problemático/duplicado pro Windows, com teto de tamanho e
    // espaço livre conferido antes de gravar o primeiro arquivo.
    public static void ExtractZipSafely(string zipPath, string destDir,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destDir);
        var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        long total = zip.Entries.Sum(e => e.Length);
        if (total > MaxExtractedBytes)
            throw new InvalidOperationException("o conteúdo do zip passa do teto de segurança — extração cancelada");
        if (zip.Entries.Count > 200_000)
            throw new InvalidOperationException("zip com arquivos demais — extração cancelada");
        Store.EnsureFreeSpace(destDir, total, "extrair o zip");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long done = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0) continue;
            ValidateZipEntryName(name);
            if (!seen.Add(name.TrimEnd('/')))
                throw new InvalidOperationException(
                    $"o zip contém arquivo duplicado ({name}) — extração cancelada por segurança");
            // Link simbólico (tipo unix 0xA000 nos atributos externos).
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidOperationException("o zip contém link simbólico — extração cancelada por segurança");
            var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("o zip tenta gravar fora da pasta Recomp — extração cancelada");
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var src = entry.Open();
            using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            var buf = new byte[1 << 20]; int read;
            while ((read = src.Read(buf, 0, buf.Length)) > 0)
            { ct.ThrowIfCancellationRequested(); dst.Write(buf, 0, read); }
            done += entry.Length;
            progress?.Invoke(done, total);
        }
    }

    // Zip costuma vir com uma pasta-mãe (ex.: mkw-recomp-0.1.25-windows-x64\).
    // O conteúdo dela é o recomp: achata pra cair direto em Recomp\.
    public static string FlattenSingleWrapper(string extracted)
    {
        try
        {
            var dirs = Directory.GetDirectories(extracted);
            var files = Directory.GetFiles(extracted);
            if (dirs.Length == 1 && files.Length == 0) return dirs[0];
        }
        catch { }
        return extracted;
    }

    static void CopyPreserved(string fromDir, string toDir, bool preserveUnknown = false)
    {
        // Save e config da instalação anterior vencem os padrões do zip.
        foreach (var name in new[] { "save", "saves", "savedata", "save-data", "user", "config" })
        {
            var src = Path.Combine(fromDir, name);
            if (!Directory.Exists(src)) continue;
            CopyTree(src, Path.Combine(toDir, name));
        }
        foreach (var f in Directory.GetFiles(fromDir))
        {
            var name = Path.GetFileName(f);
            var low = name.ToLowerInvariant();
            bool config = low.EndsWith(".ini") || low.EndsWith(".cfg") || low.EndsWith(".toml") ||
                          ((low.Contains("config") || low.Contains("settings")) &&
                           (low.EndsWith(".json") || low.EndsWith(".xml")));
            // Manifesto de versão do pacote novo nunca é sobrescrito.
            if (config && low is not ("bbport-files.json" or "version.json"))
            { File.Copy(f, Path.Combine(toDir, name), true); continue; }
            // Arquivo que só existe na instalação anterior e não é
            // binário do pacote (ROM, asset, options.json…): atravessa
            // em vez de sumir na troca.
            if (preserveUnknown && !File.Exists(Path.Combine(toDir, name)) &&
                !low.EndsWith(".exe") && !low.EndsWith(".dll") && !low.EndsWith(".pdb"))
                File.Copy(f, Path.Combine(toDir, name));
        }
        if (preserveUnknown)
            foreach (var d in Directory.GetDirectories(fromDir))
            {
                var target = Path.Combine(toDir, Path.GetFileName(d));
                if (!Directory.Exists(target)) CopyTree(d, target);
            }
    }
    static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
        {
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("pasta contém link/junction (" + Path.GetFileName(d) + ") — cópia cancelada pra não nascer incompleta");
            CopyTree(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }

    // Atualiza o Azahar embutido (Emuladores\Azahar) a partir do zip
    // oficial: extrai em staging, confere o azahar.exe, preserva a
    // pasta user\ inteira (saves/configs) e troca com rollback.
    public static async Task InstallAzaharAsync(string zipPath, string emuDir,
        Action<string, double?>? stage = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(emuDir);
        var dest = Path.Combine(emuDir, "Azahar");
        var guid = Guid.NewGuid().ToString("N")[..8];
        var extractDir = Path.Combine(emuDir, ".dockhub-azahar-extraindo-" + guid);
        var old = Path.Combine(emuDir, ".dockhub-azahar-anterior-" + guid);
        try
        {
            stage?.Invoke("Extraindo o Azahar…", null);
            await Task.Run(() => ExtractZipSafely(zipPath, extractDir,
                (done, total) => stage?.Invoke("Extraindo o Azahar…", total > 0 ? (double)done / total : null), ct), ct);
            var staged = FlattenSingleWrapper(extractDir);
            if (!File.Exists(Path.Combine(staged, "azahar.exe")))
                throw new InvalidOperationException("o zip não tem o azahar.exe — nada foi trocado");
            // Saves/configs atuais vencem qualquer padrão do zip.
            var oldUser = Path.Combine(dest, "user");
            if (Directory.Exists(oldUser))
            {
                stage?.Invoke("Preservando saves e configurações…", null);
                await Task.Run(() => CopyTree(oldUser, Path.Combine(staged, "user")), ct);
            }
            stage?.Invoke("Trocando o Azahar…", null);
            bool hadOld = Directory.Exists(dest);
            if (hadOld) Directory.Move(dest, old);
            try { Directory.Move(staged, dest); }
            catch
            {
                if (hadOld && !Directory.Exists(dest)) Directory.Move(old, dest);
                throw;
            }
            if (hadOld) { try { Directory.Delete(old, true); } catch { } }
        }
        finally
        {
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
        }
    }

    // Extrai o zip, apaga o zip logo depois de extrair e instala em
    // Recomp\<jogo> na raiz do DockHub, com troca em etapas e rollback.
    // parentFolder é a raiz "Recomp" (Store.RecompRoot no app; pasta
    // temporária no selftest).
    public static async Task<string> InstallFromZipAsync(Game g, string zipPath, string parentFolder,
        Action<string, double?>? stage = null, CancellationToken ct = default, string? installedTag = null)
    {
        var parent = Path.GetFullPath(parentFolder);
        Directory.CreateDirectory(parent);
        var dest = Path.Combine(parent, Store.FolderName(g));
        var guid = Guid.NewGuid().ToString("N")[..8];
        var extractDir = Path.Combine(parent, ".dockhub-extraindo-" + guid);
        var staged = Path.Combine(parent, ".dockhub-recomp-novo-" + guid);
        var old = Path.Combine(parent, ".dockhub-recomp-anterior-" + guid);
        // De onde preservar save/config, do mais antigo pro mais novo
        // (o último vence): pasta do jogo em Jogos\, pasta selecionada
        // no Editar, pasta do exe atual (instalação antiga em
        // Jogos\<jogo>\recomp ou solta) e a instalação anterior já
        // em Recomp\<jogo>.
        var preserveFrom = new List<string>();
        void AddSource(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir.Trim()).TrimEnd(Path.DirectorySeparatorChar);
                if (!Directory.Exists(full)) return;
                if (string.Equals(full, Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return;
                if (!preserveFrom.Contains(full, StringComparer.OrdinalIgnoreCase)) preserveFrom.Add(full);
            }
            catch { }
        }
        AddSource(Store.GameFolder(g));
        AddSource(g.RecompFolderPath);
        AddSource(string.IsNullOrWhiteSpace(g.ExePath) ? null : Path.GetDirectoryName(g.ExePath));
        AddSource(dest);
        var oldSave = g.SavePath;
        string? newSave = null;
        bool installed = false;
        try
        {
            stage?.Invoke("Extraindo o zip…", 0);
            await Task.Run(() => ExtractZipSafely(zipPath, extractDir,
                (done, total) => stage?.Invoke("Extraindo o zip…", total > 0 ? (double)done / total : null), ct), ct);
            var source = FlattenSingleWrapper(extractDir);
            var exe = Store.FindExe(source);
            if (exe == null)
                throw new InvalidOperationException("o zip não trouxe executável do recomp — nada foi trocado");
            var exeRel = Path.GetRelativePath(source, exe);
            stage?.Invoke($"Instalando em Recomp\\{Store.FolderName(g)}…", null);
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(extractDir), StringComparison.OrdinalIgnoreCase))
                    Directory.Move(extractDir, staged);
                else
                {
                    Directory.Move(source, staged);
                    try { Directory.Delete(extractDir, true); } catch { }
                }
                // Preserva save/config das instalações anteriores.
                foreach (var from in preserveFrom)
                    CopyPreserved(from, staged, preserveUnknown:
                        string.Equals(from, Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
                // Save apontado pra dentro de uma instalação anterior
                // volta igual, no mesmo lugar relativo da nova — vale
                // também nome de pasta de save fora do padrão. A fonte
                // mais longa que contém o save manda (Jogos\<jogo>\
                // Recomp\saves vira Recomp\<jogo>\saves, sem aninhar).
                if (!string.IsNullOrWhiteSpace(oldSave) && Directory.Exists(oldSave))
                {
                    var saveFull = Path.GetFullPath(oldSave).TrimEnd(Path.DirectorySeparatorChar);
                    var holder = preserveFrom
                        .Where(d => saveFull.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(d => d.Length).FirstOrDefault();
                    if (holder != null)
                    {
                        var rel = Path.GetRelativePath(holder, saveFull);
                        CopyTree(saveFull, Path.Combine(staged, rel));
                        newSave = Path.Combine(dest, rel);
                    }
                }
                // Troca em etapas: anterior só sai depois que a nova entrou.
                bool movedOld = false;
                try
                {
                    if (Directory.Exists(dest)) { Directory.Move(dest, old); movedOld = true; }
                    Directory.Move(staged, dest);
                }
                catch
                {
                    if (movedOld && !Directory.Exists(dest) && Directory.Exists(old))
                        Directory.Move(old, dest);
                    throw;
                }
                // Nova entrou: a anterior sai (save/config já atravessaram).
                try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch { }
            }, ct);
            // Registro aponta pra instalação nova; capa/banner fixos intactos.
            g.ExePath = Path.Combine(dest, exeRel);
            g.RecompFolderPath = dest;
            // Versão instalada é a do zip que entrou (capturada no
            // clique) ou a detectada na pasta — nunca a LatestTag
            // atual, que pode ter mudado durante o download ou ser
            // de um zip arrastado antigo.
            if (!string.IsNullOrWhiteSpace(installedTag)) g.InstalledVersion = installedTag;
            else if (Store.DetectVersionInFolder(dest) is { } v) g.InstalledVersion = v;
            // Save migrado aponta pra cópia nova; save fora das
            // instalações anteriores continua onde estava.
            g.SavePath = newSave != null && Directory.Exists(newSave) ? newSave
                : !string.IsNullOrWhiteSpace(oldSave) && Directory.Exists(oldSave) ? oldSave
                : Store.FindSaveDir(dest) ?? oldSave;
            g.FolderSizeBytes = Store.DirSize(dest, fresh: true);
            Store.RestoreOfficialCover(g);
            installed = true;
            return dest;
        }
        finally
        {
            // Zip apaga só com a instalação concluída; em falha ele
            // fica pra tentar de novo sem baixar tudo outra vez.
            if (installed) try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            try { if (File.Exists(zipPath + ".part")) File.Delete(zipPath + ".part"); } catch { }
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
            try { if (Directory.Exists(staged)) Directory.Delete(staged, true); } catch { }
        }
    }
}

public class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        // Acento do Fluent (foco, seleção, popup) no azul do
        // Windows 11: claro sobre o preto, profundo no preenchido.
        Resources["SystemAccentColor"] = Color.Parse("#4cc2ff");
        Resources["SystemAccentColorLight1"] = Color.Parse("#6ccbff");
        Resources["SystemAccentColorLight2"] = Color.Parse("#99ebff");
        Resources["SystemAccentColorLight3"] = Color.Parse("#bfe9ff");
        Resources["SystemAccentColorDark1"] = Color.Parse("#0091f8");
        Resources["SystemAccentColorDark2"] = Color.Parse("#0078d4");
        Resources["SystemAccentColorDark3"] = Color.Parse("#0067c0");
        // Botões consistentes em todo o app: hover/pressed/foco/disabled
        // sem o Fluent apagar a cor de fundo (botão "bugado" no hover).
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>())
        {
            Setters =
            {
                new Setter(Button.CornerRadiusProperty, new CornerRadius(999)),
                new Setter(Button.BorderThicknessProperty, new Thickness(1)),
                new Setter(Button.CursorProperty, new Cursor(StandardCursorType.Hand)),
            }
        });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>().Class(":pointerover"))
        { Setters = { new Setter(Button.OpacityProperty, .88) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>().Class(":pressed"))
        { Setters = { new Setter(Button.OpacityProperty, .72) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>().Class(":disabled"))
        { Setters = { new Setter(Button.OpacityProperty, .45) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TextBox.CornerRadiusProperty, new CornerRadius(999)),
                new Setter(TextBox.BackgroundProperty, new SolidColorBrush(Color.Parse("#191c20"))),
                new Setter(TextBox.BorderBrushProperty, new SolidColorBrush(Color.Parse("#262a31"))),
                new Setter(TextBox.ForegroundProperty, new SolidColorBrush(Color.Parse("#f3f6fa"))),
                new Setter(TextBox.PaddingProperty, new Thickness(16, 10)),
            }
        });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ContextMenu>())
        {
            Setters =
            {
                new Setter(ContextMenu.BackgroundProperty, new SolidColorBrush(Color.Parse("#1a1d22"))),
                new Setter(ContextMenu.BorderBrushProperty, new SolidColorBrush(Color.Parse("#262a31"))),
                new Setter(ContextMenu.BorderThicknessProperty, new Thickness(1)),
                new Setter(ContextMenu.CornerRadiusProperty, new CornerRadius(20)),
                new Setter(ContextMenu.PaddingProperty, new Thickness(8)),
            }
        });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>())
        {
            Setters =
            {
                new Setter(MenuItem.ForegroundProperty, new SolidColorBrush(Color.Parse("#f3f6fa"))),
                new Setter(MenuItem.CornerRadiusProperty, new CornerRadius(12)),
                new Setter(MenuItem.PaddingProperty, new Thickness(14, 9)),
                new Setter(MenuItem.FontSizeProperty, 13.5),
            }
        });
        // Item de menu/lista sob o mouse ou selecionado: pílula
        // escura tingida do azul Windows 11, texto claro por cima.
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>().Class(":pointerover"))
        { Setters = { new Setter(MenuItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#1e2c3a"))) } });
        // Foco de teclado/controle no menu: mesma pílula azul do hover
        // (sem isto o item focado pelo DualSense ficava invisível).
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>().Class(":focus"))
        { Setters = { new Setter(MenuItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#1e2c3a"))) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>().Class(":focus"))
        { Setters = { new Setter(ListBoxItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#1e2c3a"))),
                      new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(12)) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>().Class(":pointerover"))
        { Setters = { new Setter(ListBoxItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#1e2c3a"))),
                      new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(12)) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>().Class(":selected"))
        { Setters = { new Setter(ListBoxItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#1e2c3a"))),
                      new Setter(ListBoxItem.ForegroundProperty, new SolidColorBrush(Color.Parse("#4cc2ff"))),
                      new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(12)) } });
        // Submenu/menu: foco e pressionado na mesma pílula tingida,
        // desativado apagado sem sumir, separador hairline discreto.
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>().Class(":pressed"))
        { Setters = { new Setter(MenuItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#24384c"))) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>().Class(":disabled"))
        { Setters = { new Setter(MenuItem.OpacityProperty, .45) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Separator>())
        { Setters = { new Setter(Separator.BackgroundProperty, new SolidColorBrush(Color.Parse("#262a31"))),
                      new Setter(Separator.MarginProperty, new Thickness(10, 6)) } });
        // Foco de teclado visível em botão/campo sem depender do
        // tema: borda azul Windows só quando o foco é de verdade.
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>().Class(":focus"))
        { Setters = { new Setter(Button.BorderBrushProperty, new SolidColorBrush(Color.Parse("#4cc2ff"))) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<TextBox>().Class(":focus"))
        { Setters = { new Setter(TextBox.BorderBrushProperty, new SolidColorBrush(Color.Parse("#4cc2ff"))) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(ComboBox.CornerRadiusProperty, new CornerRadius(999)),
                new Setter(ComboBox.BackgroundProperty, new SolidColorBrush(Color.Parse("#191c20"))),
                new Setter(ComboBox.BorderBrushProperty, new SolidColorBrush(Color.Parse("#262a31"))),
                new Setter(ComboBox.ForegroundProperty, new SolidColorBrush(Color.Parse("#f3f6fa"))),
            }
        });
    }
    public override void OnFrameworkInitializationCompleted()
    {
        MainWindow? window = null;
        var seen = new Dictionary<string, int>();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Program.LogError(e.Exception); e.Handled = true;
            // Mesmo erro repetido: estado pode estar inválido. Na 3ª,
            // oferece reiniciar em vez de engolir em silêncio pra sempre.
            var key = e.Exception.GetType().FullName + "|" + e.Exception.Message;
            seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 1;
            if (seen[key] == 3) window?.OfferRestartAfterRepeatedError();
        };
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
        {
            window = new MainWindow();
            d.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    // Log de erro: qualquer falha de inicialização vai para Dados\erro.log
    // (ao lado do .exe; se não der, %LocalAppData%\DockHub\Dados\erro.log)
    // e aparece numa caixa de mensagem — nunca mais fechar em silêncio.
    public static string[] ErrorLogPaths() => new[]
    {
        Path.Combine(AppContext.BaseDirectory, "Dados", "erro.log"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub", "Dados", "erro.log"),
        Path.Combine(Path.GetTempPath(), "erro.log"),
    };
    // Cauda do log pra copiar e mandar pra análise: só o fim
    // (erro recente), com teto — log inteiro não vai pra área de
    // transferência. Sem log = vazio.
    public static string ReadErrorLogTail(int maxChars = 24000)
    {
        foreach (var path in ErrorLogPaths())
        {
            try
            {
                if (!File.Exists(path)) continue;
                var text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) continue;
                return text.Length <= maxChars ? text.Trim()
                    : "…(log cortado, só o fim)\r\n" + text[^maxChars..].Trim();
            }
            catch { }
        }
        return "";
    }
    public static string LogError(Exception ex)
    {
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] DockHub {LauncherUpdate.Version}\r\n{ex}\r\n\r\n";
        foreach (var dir in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Dados"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub", "Dados"),
            Path.GetTempPath(),
        })
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "erro.log");
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                        File.Move(path, path + ".1", true); // rotativo: 1 antigo só
                }
                catch { }
                File.AppendAllText(path, text);
                return path;
            }
            catch { }
        }
        return "(não foi possível gravar o log)";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static void ShowError(Exception ex, string logPath)
    {
        var msg = $"O DockHub encontrou um erro e não conseguiu abrir.\n\n{ex.GetType().Name}: {ex.Message}\n\nDetalhes gravados em:\n{logPath}";
        try
        {
            if (OperatingSystem.IsWindows()) { MessageBoxW(IntPtr.Zero, msg, "DockHub — erro", 0x10); return; }
        }
        catch { }
        Console.Error.WriteLine(msg);
    }

    public static EventWaitHandle? OpenEvent;
    public static EventWaitHandle? OpenAckEvent;
    // Instalador manual pede saída de verdade por este evento (nunca
    // mata o processo): com jogo aberto, o DockHub só sai depois que
    // o jogo fecha e o backup ao fechar termina.
    public static EventWaitHandle? ExitEvent;
    public const string ExitEventName = "DockHub-Kawan-Sair";
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);
    [STAThread]
    public static int Main(string[] args)
    {
        // Identidade fixa na barra de tarefas/bandeja (agrupa certo e
        // o Windows não mistura com outro app de mesmo exe).
        try { if (OperatingSystem.IsWindows()) SetCurrentProcessExplicitAppUserModelID("Kawan.DockHub"); } catch { }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) ShowError(ex, LogError(ex));
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogError(e.Exception); e.SetObserved();
        };
        // Instância única: dois DockHub escrevendo na mesma biblioteca
        // disputavam JSON/tmp. A segunda abertura acorda a primeira
        // (traz da bandeja pra frente) e sai — clicar no atalho com o
        // DockHub na bandeja não pode "não acontecer nada".
        bool first;
        Mutex mutex;
        try { mutex = new Mutex(true, "DockHub-Kawan-InstanciaUnica", out first); }
        catch (AbandonedMutexException) { mutex = new Mutex(true, "DockHub-Kawan-InstanciaUnica", out first); first = true; }
        using var _mutexGuard = mutex;
        EventWaitHandle? openEvent = null;
        EventWaitHandle? openAckEvent = null;
        try { if (OperatingSystem.IsWindows()) openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "DockHub-Kawan-Abrir"); } catch { }
        try { if (OperatingSystem.IsWindows()) openAckEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "DockHub-Kawan-Abrir-Ack"); } catch { }
        try { if (OperatingSystem.IsWindows()) ExitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName); } catch { }
        if (!first && args.Contains("--reiniciar"))
        {
            // Reinício: espera a instância antiga soltar o mutex.
            try { first = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { first = true; }
            catch { }
        }
        if (!first && !args.Contains("--selftest"))
        {
            // Acorda a instância viva e espera confirmação. Sem ack em
            // 2s = instância presa/zumbi na bandeja segurando o mutex:
            // esta abertura assume e mostra a janela (não abrir era o bug).
            bool acked = false;
            try { openAckEvent?.Reset(); openEvent?.Set(); acked = openAckEvent?.WaitOne(2000) ?? false; } catch { }
            if (acked) return 0;
            try { LogError(new InvalidOperationException("instância anterior não confirmou abertura; assumindo nova janela")); } catch { }
        }
        OpenEvent = openEvent;
        OpenAckEvent = openAckEvent;
        try
        {
            if (args.Contains("--selftest")) return GitHub.SelfTest();
            var builder = AppBuilder.Configure<App>().UsePlatformDetect();
#if DEBUG
            builder.LogToTrace(); // release sem log de trace do Avalonia
#endif
            builder.StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            ShowError(ex, LogError(ex));
            return 1;
        }
    }
}

public class MainWindow : Window
{
    // Estilo Claude: fundo preto limpo e chapado, painéis em carvão
    // azulado, texto claro e azul Windows 11 só no detalhe (logo,
    // indicador ativo, foco, eyebrow). Pílulas escuras, ícones de
    // traço discreto, nada de cor forte. Translúcido só continua na
    // faixa sobre o banner da ficha e no fundo ambiente do hover,
    // que ficam sobre a arte do jogo.
    static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#000000"));
    static readonly IBrush Panel = new SolidColorBrush(Color.Parse("#141619")); // superfície da folha, escuro neutro-azulado
    static readonly IBrush Panel2 = new SolidColorBrush(Color.Parse("#1c1f24"));
    static readonly IBrush Glass = new SolidColorBrush(Color.Parse("#cc141619")); // vidro sobre a arte da ficha
    static Control Backdrop() => new Border { Background = Bg, IsHitTestVisible = false };
    static readonly IBrush Hairline = new SolidColorBrush(Color.Parse("#262a31")); // contorno neutro-azulado
    static readonly IBrush Text = new SolidColorBrush(Color.Parse("#f3f6fa")); // texto claro
    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#a7b0ba"));
    static readonly IBrush SideMuted = new SolidColorBrush(Color.Parse("#c9d4e0")); // sidebar: inativo legível, ativo é branco
    static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#4cc2ff"));
    static readonly IBrush Green = new SolidColorBrush(Color.Parse("#8fa998")); // sálvia calmo: sucesso/jogando
    static readonly IBrush PillDark = new SolidColorBrush(Color.Parse("#21262e")); // pílula escura (ação principal)
    static readonly IBrush AccentSoft = new SolidColorBrush(Color.Parse("#994cc2ff")); // azul contido p/ borda ativa
    static readonly IBrush AccentFill = new SolidColorBrush(Color.Parse("#0078d4")); // azul Windows 11 de preenchimento (ação principal)
    static readonly IBrush AccentTint = new SolidColorBrush(Color.Parse("#1e2c3a")); // pílula tingida de azul, igual à dos menus
    static readonly IBrush Yellow = new SolidColorBrush(Color.Parse("#ffc83d")); // âmbar Windows 11: atualização/aviso
    // Serifada calma dos títulos de página (a saudação serifada
    // do Claude), só com fontes que já vêm no Windows.
    static readonly FontFamily Serif = new("Georgia, Cambria, 'Times New Roman', serif");
    static TextBlock PageTitle(string text) => new() { Text = text, FontFamily = Serif,
        FontSize = 34, FontWeight = FontWeight.Medium, Foreground = Text,
        VerticalAlignment = VerticalAlignment.Center };
    // Escala única de espaçamento (4/8/12/16/24/32): toda tela usa
    // os mesmos respiros — página 24, seção 24, card 16, item 12,
    // ícone→texto 8. Raios: controle 8, card 12, banner/painel 16.
    const double EspPagina = 24, EspSecao = 24, EspCard = 16, EspItem = 12, EspIcone = 8;
    // Linha elegante de divisão: fio fino em degradê que nasce e
    // morre transparente nas pontas — separa sem pesar (identidade
    // dos relatórios). Usada só nas divisões principais.
    static Border ElegantLine(string a = "#4cc2ff", string b = "#46556a", string c = "#2b313a",
        double opacity = .5, Thickness? margin = null) => new()
    {
        Height = 1, Opacity = opacity, Margin = margin ?? new Thickness(0),
        IsHitTestVisible = false,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Colors.Transparent, 0),
                new GradientStop(Color.Parse(a), .22),
                new GradientStop(Color.Parse(b), .55),
                new GradientStop(Color.Parse(c), .82),
                new GradientStop(Colors.Transparent, 1),
            }
        }
    };

    List<Game> _games = Store.Load();
    Store.Settings _cfg = Store.LoadSettings();
    Game? _sel;
    string _lastFocusedGameId = ""; // foco com memória: card volta ao fechar ficha/reconstruir grade
    bool _lastInputPointer = true; // clique não vira foco visual preso; teclado/controle sim
    // Unspecified é o método da restauração de foco ao voltar pra
    // janela (ex.: clicou no Brave, o navegador abriu, voltou pro
    // DockHub): ele NÃO é teclado. Só acende se a última entrada
    // foi teclado/controle; clique mantém apagado.
    public static bool ShowFocusVisual(NavigationMethod method, bool lastInputPointer) =>
        method is NavigationMethod.Directional or NavigationMethod.Tab
        || (method == NavigationMethod.Unspecified && !lastInputPointer);
    // Limpeza de hover/foco dos cards: PointerExited pode não
    // chegar quando o clique abre o navegador e a janela perde a
    // ativação com o mouse em cima do card. Mover o mouse em
    // qualquer lugar da janela, trocar de aba ou a janela
    // desativar apaga destaque de card que não está sob o mouse
    // (nem focado por teclado/controle) — nunca fica preso.
    readonly List<Action<bool>> _clearCardHover = new();
    void RegisterCardHover(Control card, Action<bool> clear)
    {
        _clearCardHover.Add(clear);
        card.DetachedFromVisualTree += (_, _) => _clearCardHover.Remove(clear);
    }
    void ClearCardHover(bool force)
    {
        foreach (var clear in _clearCardHover.ToArray()) clear(force);
    }
    readonly Dictionary<string, (Process Proc, DateTime Start)> _running = new();
    readonly HashSet<string> _starting = new();
    readonly HashSet<string> _busyGames = new(); // backup/restaurar/apagar em andamento
    // Parede de pôsteres sem caixa (estudo visual + cards do Software):
    // capa 2:3 é o card, gap 24 entre capas (14 ficava colado),
    // respiro no topo pro dock não colar; margem 12 + margem do
    // card 12 = capa alinhada com o título (24).
    WrapPanel _grid = new() { Margin = new Thickness(12, 20, 12, 20), ItemWidth = 224, ItemHeight = 324, HorizontalAlignment = HorizontalAlignment.Left }; // grade alinhada à esquerda, sem centralizar
    Button _navLib = null!, _nav3ds = null!, _navApps = null!, _navDownloads = null!, _navPc = null!, _navBackups = null!;
    ScrollViewer _libView = null!, _dsView = null!, _appsView = null!, _downloadsView = null!, _pcView = null!, _backupsView = null!;
    bool _showApps; string _view = "lib";
    StackPanel _toasts = new() { Spacing = 8, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    Action? _toastAction; // ação do aviso atual: R3 do controle aciona, D-pad não entra no toast
    ComboBox _sort = new() { MinHeight = 40, Width = 190, VerticalContentAlignment = VerticalAlignment.Center };
    Border _detail = new() { Background = Bg, IsVisible = false }; // ficha página inteira estilo Steam
    string _detailTab = "arquivos"; string _detailTabGame = ""; // aba aberta da ficha
    TextBox _search = new() { PlaceholderText = "Buscar jogo…", Width = 220, MinHeight = 32, Padding = new Thickness(14, 4), VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(16), Background = Panel, BorderBrush = Hairline, FontSize = 12.5 };
    TextBlock _status = new() { Foreground = Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    Border _statusPill = null!;
    DispatcherTimer? _statusTimer;
    // Atualização do DockHub mora nas Opções (linha única, moderna e
    // minimalista): estes campos guardam o estado e a linha espelha.
    TextBlock _updateTitle = new() { Text = "Atualizando", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Text };
    TextBlock _updateSub = new() { FontSize = 11, Foreground = Muted };
    TextBlock _updatePct = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center };
    TextBlock _updateMeta = new() { FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 15, VerticalAlignment = VerticalAlignment.Center };
    bool _updateCanCancel; // ✕ da linha nas Opções (some ao conferir/instalar)
    ProgressBar _updateProgress = new() { Minimum = 0, Maximum = 100, Height = 4, MinHeight = 4,
        Foreground = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#0078d4"), 0), new GradientStop(Color.Parse("#4cc2ff"), 1) } },
        Background = new SolidColorBrush(Color.Parse("#21262e")), CornerRadius = new CornerRadius(2) };
    CancellationTokenSource? _updateCts;
    DispatcherTimer? _updateAnim;
    double _updateTargetPct, _updateShownPct;
    LauncherUpdate.Manifest? _launcherManifest;
    bool _selfUpdating;
    bool _checkingLauncher;
    bool _launcherCheckFailed; // última verificação não respondeu (≠ atualizado)
    string _launcherUpdateError = ""; // aviso mostrado dentro das Opções
    DateTime _lastLauncherCheck = DateTime.MinValue;
    bool _optionsOpen;
    Action? _optionsUpdateRefresh; // redesenha a linha de atualização nas Opções
    void NotifyOptionsUpdate() { try { _optionsUpdateRefresh?.Invoke(); } catch { } }
    TrayIcon? _tray;
    NativeMenu? _trayMenu;
    bool _exitWhenGameCloses; // instalador pediu saída com jogo aberto
    bool _hiddenToTray;
    bool _exitRequested; // Sair da bandeja / auto-atualização: fechar de verdade, sem voltar pra bandeja
    DispatcherTimer? _padTimer;
    // Diálogos modais abertos (pilha): o controle navega o diálogo do
    // topo, não a janela atrás dele. Sem isto o DualSense morria em
    // toda confirmação/Opções (a janela principal perde o IsActive).
    readonly List<Window> _padDialogs = new();
    ContextMenu? _openCardMenu; Control? _openCardMenuOwner;
    Func<bool>? _closeSecondaryPanel; // Esc/O fecha o painel de filtros
    readonly List<Func<bool>> _closeDiscreetPanels = new(); // idem painéis ⋯
    int _padId = -1; uint _padButtons; int _padDir; DateTime _padDirSince = DateTime.MinValue, _padDirLast = DateTime.MinValue;
    string _padName = "Controle";
    readonly HashSet<string> _versionAsked = new();
    readonly HashSet<string> _folderSizeInFlight = new(); // remedida do tamanho em andamento (não duplica)
    readonly Dictionary<string, DateTime> _folderSizeMeasuredAt = new(); // última remedida por jogo+pasta (validade curta, não a sessão inteira)
    string _notifiedUpdateVersion = "";
    readonly Dictionary<string, Bitmap> _coverCache = new();
    readonly Dictionary<string, Bitmap> _heroCache = new();
    readonly Dictionary<string, Lazy<Bitmap?>> _coverLoading = new();
    readonly Dictionary<string, Lazy<Bitmap?>> _heroLoading = new();
    readonly Dictionary<string, Bitmap> _ambientCache = new();
    readonly Dictionary<string, Bitmap> _assetCache = new(); // ícones/fotos fixas: decode 1x por sessão
    readonly Dictionary<string, Lazy<Bitmap?>> _ambientLoading = new();
    bool _appsBuilt, _pcBuilt, _backupsBuilt, _dsBuilt;
    Action<string>? _showView; // navegação pra ficha poder ir pra aba Download
    CancellationTokenSource? _recompDownloadCts; string _downloadingGameId = "";
    GitHub.AzaharRelease? _azaharLatest; bool _azaharCheckFailed; bool _azaharChecking;
    int _backupsToken;
    bool _wasMaximized;
    DateTime _lastSaveWarn = DateTime.MinValue;
    readonly object _cacheLock = new();
    StackPanel _sideInfo = new() { Margin = new Thickness(12, 18, 12, 12), Spacing = 12 };
    readonly Dictionary<string, Button> _filterBtns = new();
    // Menu discreto da Biblioteca (filtros/busca/ordenar/tamanho):
    // escondido por padrão, Ctrl+F revela, filtro ativo acende o botão.
    Action? _showSecondary;
    Action? _paintSecondary;
    Action? _expandMais;
    DispatcherTimer? _searchDebounce;
    // Fundo ambiente da biblioteca: arte do jogo sob o mouse em crossfade.
    readonly Grid _ambient = new() { IsHitTestVisible = false, IsVisible = false }; // capa ambiente só no hover
    readonly FocalImage[] _ambientLayers = { new() { Opacity = 0 }, new() { Opacity = 0 } };
    int _ambientToken;
    string _ambientGame = "";
    FocalImage? _ambientTop;

    // Transições nativas do Avalonia (compostas, sem timer por card):
    // leve e fluida, sem agarrar. Movimento reduzido desliga tudo.
    public static bool ReducedMotion;
    static Avalonia.Animation.Transitions Trans(int ms = 150) => ReducedMotion
        ? new Avalonia.Animation.Transitions()
        : new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
            new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
        };
    static void FadeIn(Control c, int ms = 180) => AnimateIn(c, 0, 0, ms);
    // Entrada suave: fade + deslize curto com ease-out, sem agarrar.
    static void AnimateIn(Control c, double dx, double dy, int ms = 200)
    {
        if (ReducedMotion) { c.Opacity = 1; c.RenderTransform = null; return; }
        c.Transitions = Trans(ms);
        c.Opacity = 0;
        c.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(
            $"translate({dx.ToString(System.Globalization.CultureInfo.InvariantCulture)}px,{dy.ToString(System.Globalization.CultureInfo.InvariantCulture)}px)");
        Dispatcher.UIThread.Post(() => { c.Opacity = 1; c.RenderTransform = null; }, DispatcherPriority.Render);
    }

    // Janela/diálogo nunca nascem maiores que a área útil do monitor
    // (1366x768 ou 1080p a 150% cortavam rodapé/botões). Em tela
    // grande nada muda: o tamanho pedido/lembrado é respeitado.
    void FitWindow(Window w, double desiredW, double desiredH, double minW, double minH)
    {
        double areaW = 3840, areaH = 2160;
        try
        {
            var screen = Screens.Primary;
            if (screen != null)
            {
                double scaling = screen.Scaling <= 0 ? 1 : screen.Scaling;
                areaW = screen.WorkingArea.Width / scaling;
                areaH = screen.WorkingArea.Height / scaling;
            }
        }
        catch { }
        w.MinWidth = Math.Min(minW, Math.Max(320, areaW - 16));
        w.MinHeight = Math.Min(minH, Math.Max(300, areaH - 16));
        w.Width = Math.Clamp(desiredW, w.MinWidth, Math.Max(w.MinWidth, areaW - 16));
        w.Height = Math.Clamp(desiredH, w.MinHeight, Math.Max(w.MinHeight, areaH - 16));
    }

    public MainWindow()
    {
        ReducedMotion = _cfg.ReducedMotion; // antes de qualquer transição/splash
        if (!_cfg.BackupCap2Migrated)
        {
            _cfg.MaxBackupsPerGame = 2; _cfg.BackupCap2Migrated = true;
            Store.SaveSettings(_cfg);
        }
        // Teto de backups vale na abertura também (excesso antigo sai).
        var pruneSnapshot = _games.ToList();
        _ = Task.Run(() => { foreach (var gg in pruneSnapshot) Store.PruneBackups(gg); });
        // Segunda abertura (atalho) acorda esta janela, mesmo na bandeja.
        if (Program.OpenEvent is { } openEvent)
            _ = Task.Run(() =>
            {
                while (true)
                {
                    try { openEvent.WaitOne(); } catch { return; }
                    Dispatcher.UIThread.Post(() =>
                    {
                        RestoreFromTray();
                        try { Program.OpenAckEvent?.Set(); } catch { }
                    });
                }
            });
        Title = $"DockHub · {LauncherUpdate.Version}";
        // Ícone da janela/barra: icone.ico multitamanhos (16-256);
        // nos tamanhos pequenos vai só o símbolo de 4 tiles, sem o
        // squircle, pra ler bem a 32px. Fallback pro png se o ico
        // não decodificar. (Bandeja: icone-bandeja.png reforçado.)
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://DockHub/Assets/icone.ico"))); }
        catch
        {
            try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://DockHub/Assets/icone.png"))); }
            catch { }
        }
        bool startTray = Environment.GetCommandLineArgs().Contains("--bandeja");
        if (startTray) { Opacity = 0; ShowInTaskbar = false; WindowState = WindowState.Minimized; }
        Opened += (_, _) =>
        {
            if (!startTray) WindowState = WindowState.Maximized; // sempre no tamanho da tela (print 1440p)
            if (startTray)
            {
                HideToTray();
                Opacity = 1; ShowInTaskbar = true; // próxima abertura normal
            }
            else
            {
                // Abertura normal nunca nasce invisível/minimizada.
                Opacity = 1; ShowInTaskbar = true;
                WindowState = WindowState.Maximized;
                Activate();
            }
        };
        FitWindow(this, Math.Clamp(_cfg.WindowWidth, 900, 3840), Math.Clamp(_cfg.WindowHeight, 560, 2160), 900, 560);
        if (_cfg.WindowX >= 0 && _cfg.WindowY >= 0)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            // Posição lembrada pode cair fora da tela ao trocar
            // monitor/resolução/escala: prende na área visível.
            var area = Screens.Primary?.WorkingArea;
            int px = (int)_cfg.WindowX, py = (int)_cfg.WindowY;
            if (area is { } wa)
            {
                px = Math.Clamp(px, wa.X, Math.Max(wa.X, wa.X + wa.Width - 200));
                py = Math.Clamp(py, wa.Y, Math.Max(wa.Y, wa.Y + wa.Height - 120));
            }
            Position = new PixelPoint(px, py);
        }
        Background = Bg;

        // Sidebar moderna: logo em tile de vidro com brilho contido,
        // navegação em pílula e utilitários no rodapé.
        var logoImg = new Image { Width = 38, Height = 38, Source = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri("avares://DockHub/Assets/icone.png")), 152) };
        // Logo sem caixa/brilho: só o ícone Vidro, menu mínimo.
        var logoTile = new Border { Width = 46, Height = 46,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Child = logoImg, VerticalAlignment = VerticalAlignment.Center };
        logoImg.HorizontalAlignment = HorizontalAlignment.Center; logoImg.VerticalAlignment = VerticalAlignment.Center;
        var logoText = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = {
            new StackPanel { Orientation = Orientation.Horizontal, Children = {
                new TextBlock { Text = "Dock", FontFamily = Serif, FontSize = 23, FontWeight = FontWeight.Medium, Foreground = Text },
                new TextBlock { Text = "Hub", FontFamily = Serif, FontSize = 23, FontWeight = FontWeight.Medium, Foreground = Accent } } },
            } };
        var logo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(18, 20, 18, 18), Children = { logoTile, logoText } };

        // Ícone vetorial moderno da sidebar: traço vivo sobre quadradinho
        // tingido da própria cor (nada de emoji apagado).
        Button Nav(string text, string icon, string colorHex)
        {
            var color = Color.Parse(colorHex);
            var glyph = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color),
                StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                Width = 24, Height = 24, IsHitTestVisible = false,
            };
            // Ícone de traço puro, sem caixinha: menu mínimo igual
            // ao Claude. O glifo fica guardado no Tag pra acender
            // azul Windows 11 só no item ativo (PaintNav).
            var tile = new Border
            {
                Width = 30, Height = 30, Background = Brushes.Transparent,
                Child = new Viewbox { Width = 20, Height = 20, Child = glyph },
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock { Text = text, Foreground = SideMuted, FontWeight = FontWeight.SemiBold,
                FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var b = new Button { MinHeight = 42, CornerRadius = new CornerRadius(999),
                Background = Brushes.Transparent, Foreground = SideMuted,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 7), Margin = new Thickness(12, 2), Tag = glyph,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                    VerticalAlignment = VerticalAlignment.Center, Children = { tile, label } } };
            Avalonia.Automation.AutomationProperties.SetName(b, text);
            // Hover moderno contido: só acende quem não está ativo.
            b.PointerEntered += (_, _) => { if (b.Background == Brushes.Transparent) b.Background = new SolidColorBrush(Color.Parse("#16191d")); };
            b.PointerExited += (_, _) => { if (b.Background is SolidColorBrush hb && hb.Color == Color.Parse("#16191d")) b.Background = Brushes.Transparent; };
            WireFocusRing(b); // foco de teclado/controle visível na lateral
            return b;
        }
        void PaintNav()
        {
            foreach (var (b, active) in new[] { (_navLib, _view == "lib"), (_nav3ds, _view == "3ds"), (_navApps, _view == "apps"), (_navDownloads, _view == "downloads"), (_navPc, _view == "pc"), (_navBackups, _view == "backups") })
            {
                // Ativo em pílula tingida de azul, igual ao item
                // selecionado dos menus (#1e2c3a).
                b.Background = active ? AccentTint : Brushes.Transparent;
                b.Foreground = active ? Text : SideMuted;
                if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock lb)
                    lb.Foreground = active ? Text : SideMuted;
                // Ativo: pílula tingida + fio azul contido e
                // ícone azul (detalhe, não bloco de cor).
                b.BorderBrush = active ? AccentSoft : Brushes.Transparent;
                b.BorderThickness = new Thickness(1);
                if (b.Tag is Avalonia.Controls.Shapes.Path glyph)
                    glyph.Stroke = active ? Accent : SideMuted;
            }
        }
        _nav3ds = Nav("Emuladores", "M3 5h18v7H3z M7 16h10v4H7z M6 8.5h.01 M18 8.5h.01", "#c9d4e0");
        _navLib = Nav("Biblioteca", "M4 4h7v7H4z M13 4h7v7h-7z M4 13h7v7H4z M13 13h7v7h-7z", "#4cc2ff");
        _navApps = Nav("Apps", "M5 5h.01 M12 5h.01 M19 5h.01 M5 12h.01 M12 12h.01 M19 12h.01 M5 19h.01 M12 19h.01 M19 19h.01", "#c9d4e0");
        _navDownloads = Nav("Download", "M12 3v11 M6.5 9.5 12 15l5.5-5.5 M4 16v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3", "#c9d4e0");
        _navPc = Nav("Meu PC", "M3 5h18v11H3z M9 20h6 M12 16v4", "#c9d4e0");
        int viewAnimToken = 0; // alternar abas rápido não deixa aba fantasma
        void ShowView(string view)
        {
            var prevView = _view;
            _view = view; _showApps = view != "lib"; AmbientOff();
            // Menu navega direto: ficha aberta fecha na hora, qualquer destino.
            _sel = null;
            _detail.IsVisible = false;
            _detail.Opacity = 1; _detail.RenderTransform = null;
            // Páginas escondidas nascem só na primeira abertura:
            // startup não decodifica Apps/Meu PC nem mede backups.
            if (view == "apps" && !_appsBuilt) { _appsBuilt = true; _appsView.Content = AppsPage(); }
            if (view == "3ds" && !_dsBuilt) { _dsBuilt = true; _dsView.Content = Emu3dsPage(); }
            if (view == "downloads")
            {
                ReplacePreservingScroll(_downloadsView, DownloadsPage);
                // Sem zip conhecido ainda: confere as releases e remonta.
                if (_downloadingGameId == "" && _games.Any(g => GitHub.HasRepo(g) && string.IsNullOrWhiteSpace(g.LatestAssetUrl)))
                    _ = CheckUpdates(force: true).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
                    { if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage); }));
            }
            if (view == "pc" && !_pcBuilt) { _pcBuilt = true; _pcView.Content = MeuPcPage(); }
            if (view == "backups") { _expandMais?.Invoke(); _backupsBuilt = true; ReplacePreservingScroll(_backupsView, () => BackupsPage()); }
            ScrollViewer? ViewOf(string v) => v switch
            {
                "apps" => _appsView, "3ds" => _dsView, "downloads" => _downloadsView,
                "pc" => _pcView,
                "backups" => _backupsView, _ => _libView,
            };
            var target = ViewOf(view);
            var prev = prevView != view ? ViewOf(prevView) : null;
            // Animação leve e suave ao alternar abas: crossfade curto —
            // a que sai desvanece, a que entra sobe 8px desvanecendo.
            // Sem corte seco, sem salto; movimento reduzido = direto.
            bool animate = !ReducedMotion && prev != null && target != null && prev.IsVisible;
            int token = ++viewAnimToken;
            foreach (var v in new[] { _libView, _dsView, _appsView, _downloadsView, _pcView, _backupsView })
            {
                if (v == null) continue;
                bool keep = v == target || (animate && v == prev);
                v.IsVisible = keep;
                if (v != prev) { v.Opacity = 1; v.IsHitTestVisible = true; }
            }
            SetCoveredViewsEnabled(true);
            PaintNav();
            if (target != null && animate)
            {
                prev!.IsHitTestVisible = false;
                prev.Transitions = Trans(160);
                prev.Opacity = 0;
                AnimateIn(target, 0, 8, 240);
                DispatcherTimer.RunOnce(() =>
                {
                    if (token != viewAnimToken) return; // outra aba já entrou
                    prev.IsVisible = false;
                    prev.Opacity = 1;
                    prev.IsHitTestVisible = true;
                    prev.RenderTransform = null;
                }, TimeSpan.FromMilliseconds(170));
            }
            else if (target != null) { target.Opacity = 1; target.RenderTransform = null; }
        }
        _navLib.Click += (_, _) => { ShowView("lib"); SaveCfg(); PaintNav(); Refresh(animate: true); };
        _nav3ds.Click += (_, _) => ShowView("3ds");
        _navApps.Click += (_, _) => ShowView("apps");
        _navDownloads.Click += (_, _) => ShowView("downloads");
        _showView = ShowView;
        _navPc.Click += (_, _) => ShowView("pc");

        var gamesBtn = Nav("Jogos", "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z", "#c9d4e0");
        gamesBtn.Click += (_, _) => OpenFolder(Store.GamesRoot, "Pasta Jogos não encontrada.");
        _navBackups = Nav("Backups", "M12 3l7 2.6V12c0 4.4-3 7.3-7 9-4-1.7-7-4.6-7-9V5.6z M9 11.8l2.1 2.1L15.4 9.6", "#c9d4e0");
        var backupsBtn = _navBackups;
        backupsBtn.Click += (_, _) => ShowView("backups");
        // Atualização do DockHub fora da sidebar: mora nas Opções.
        // Na sidebar ficam só as Atualizações dos recomps, sozinhas
        // acima do SISTEMA, com a mini capa de cada um.
        var optionsBtn = Nav("Opções", "M4 7h9 M17 7h3 M4 12h3 M11 12h9 M4 17h11 M19 17h1 M15 4.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z M9 9.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z M17 14.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z", "#c9d4e0");
        ToolTip.SetTip(optionsBtn, "Preferências e atualização do DockHub");
        optionsBtn.Click += async (_, _) => await OptionsDialog();
        _search.Text = _cfg.Search;
        _search.TextChanged += (_, _) =>
        {
            _searchDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _searchDebounce.Stop();
            _searchDebounce.Tick -= SearchTick; _searchDebounce.Tick += SearchTick;
            _searchDebounce.Start();
        };
        void SearchTick(object? _, EventArgs __) { _searchDebounce!.Stop(); _cfg.Search = _search.Text ?? ""; SaveCfg(); Refresh(animate: true, preserveScroll: false); }
        if (_cfg.Sort is not ("recente" or "tempo")) _cfg.Sort = "recente";
        _sort.ItemsSource = new[] { "Último jogado", "Tempo jogado" };
        _sort.SelectedIndex = _cfg.Sort == "tempo" ? 1 : 0;
        _sort.SelectionChanged += (_, _) =>
        {
            _cfg.Sort = _sort.SelectedIndex == 1 ? "tempo" : "recente";
            SaveCfg(); Refresh();
        };
        if (_cfg.Filter is not ("todos" or "instalados" or "atualizacao")) _cfg.Filter = "todos";
        if (_cfg.GridSize is not (160 or 200 or 240)) _cfg.GridSize = 200;
        PaintNav();

        var sidebar = new DockPanel { Width = 216, Background = new SolidColorBrush(Color.Parse("#05070a")) };
        var sideTop = new StackPanel { Children = { logo, _navLib, _nav3ds, _navApps, _navDownloads, _navPc } };
        // Atualizações acima do SISTEMA, sozinhas no rodapé da sidebar:
        // lista dos recomps com capa, depois SISTEMA (Jogos/Backups/
        // Opções). Lista com teto e rolagem própria pra nunca
        // empurrar o SISTEMA/versão pra fora da tela.
        _sideInfo.Margin = new Thickness(12, 4, 12, 2);
        _sideInfo.Spacing = 8;
        var updatesScroll = new ScrollViewer { Content = _sideInfo, MaxHeight = 248,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        // Sem "Mais": Jogos/Backups/Opções direto visíveis no
        // rodapé da sidebar (pedido dele pelo print), com a
        // versão calma embaixo. Atualizações seguem acima.
        var maisPanel = new StackPanel { Children = { gamesBtn, backupsBtn, optionsBtn,
            new TextBlock { Text = $"●  DockHub · {LauncherUpdate.Version}", Foreground = Muted, FontSize = 11, Margin = new Thickness(20, 10, 0, 0) } } };
        _expandMais = () => { }; // nada escondido pra expandir
        var sideBottom = new StackPanel { Margin = new Thickness(0, 0, 0, 14), Children = { updatesScroll,
            maisPanel } };
        DockPanel.SetDock(sideTop, Dock.Top); sidebar.Children.Add(sideTop);
        DockPanel.SetDock(sideBottom, Dock.Bottom); sidebar.Children.Add(sideBottom);
        sidebar.Children.Add(new Border()); // respiro entre MENU e SISTEMA
        // Janela baixa: a lista de atualizações encolhe/rola antes de
        // empurrar Jogos/Backups/Opções pra fora da tela.
        void FitSidebar() => updatesScroll.MaxHeight = Math.Clamp(Height - 770, 0, 248);
        SizeChanged += (_, _) => FitSidebar(); FitSidebar();

        // Conteúdo: título extrabold, busca largura total, painel de filtros
        // único com hairlines, linha em degradê (nossa identidade).
        var head = new DockPanel { Margin = new Thickness(24, 28, 24, 0) };
        var checkRecomps = Btn("", Panel2, Text);
        checkRecomps.Content = new Viewbox { Width = 17, Height = 17, Child = new Avalonia.Controls.Shapes.Path {
            Data = Geometry.Parse("M20 12a8 8 0 1 1-2.4-5.7 M20 3.4V8h-4.6"), Stroke = SideMuted,
            StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false } };
        checkRecomps.Width = 38; checkRecomps.MinHeight = 38;
        checkRecomps.Padding = new Thickness(0); checkRecomps.CornerRadius = new CornerRadius(19);
        checkRecomps.FontSize = 16;
        ToolTip.SetTip(checkRecomps, "Conferir atualização dos recomps");
        Avalonia.Automation.AutomationProperties.SetName(checkRecomps, "Conferir atualização dos recomps");
        checkRecomps.Click += async (_, _) => await CheckUpdates(force: true);
        // Tela principal limpa: só título e grade. Filtros, busca,
        // ordenar e tamanho moram atrás deste botão; recarregar fica
        // sempre visível ao lado dele. Filtro/busca
        // ativos já nascem revelados e acendem a borda azul —
        // nunca esconder por que um jogo sumiu da grade.
        var secondaryBtn = Btn("", Panel2, Muted);
        var secondaryGlyph = new Avalonia.Controls.Shapes.Path {
            Data = Geometry.Parse("M4 7h9 M17 7h3 M4 12h3 M11 12h9 M4 17h11 M19 17h1 M15 4.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z M9 9.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z M17 14.8a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4z"),
            Stroke = Muted, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false };
        secondaryBtn.Content = new Viewbox { Width = 17, Height = 17, Child = secondaryGlyph };
        secondaryBtn.Width = 38; secondaryBtn.MinHeight = 38;
        secondaryBtn.Padding = new Thickness(0); secondaryBtn.CornerRadius = new CornerRadius(19);
        secondaryBtn.FontSize = 15;
        ToolTip.SetTip(secondaryBtn, "Filtros, busca, ordenação e tamanho (Ctrl+F busca)");
        Avalonia.Automation.AutomationProperties.SetName(secondaryBtn, "Filtros, busca, ordenação e tamanho");
        // Recarregar junto do ocultar, sempre visíveis lado a lado
        // numa cápsula segmentada discreta (pedido dele).
        var headActions = new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(23), Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { checkRecomps, secondaryBtn } } };
        DockPanel.SetDock(headActions, Dock.Right); head.Children.Add(headActions);
        head.Children.Add(PageTitle("Biblioteca"));

        // Barra de filtros moderna e minimalista: pílulas separadas,
        // sem painel/caixa em volta e sem rótulos — cada pílula se
        // explica sozinha (grupo vira só dica ao passar o mouse).
        Button Pill(string text)
        {
            var b = Btn(text, Panel, Muted);
            b.MinHeight = 32; b.Padding = new Thickness(14, 5);
            b.CornerRadius = new CornerRadius(16); b.FontSize = 12.5;
            b.BorderBrush = Hairline; b.BorderThickness = new Thickness(1);
            return b;
        }
        Control Group(string label, Control row)
        {
            ToolTip.SetTip(row, label);
            return new Border { VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 18, 3), Child = row };
        }
        // Pílulas no tamanho natural (fatia igual cortava
        // "Atualização" em janela de 1280) e busca flexível
        // ocupando o resto da largura toda.
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (key, label) in new[] { ("todos", "Todos"), ("instalados", "Instalados"), ("atualizacao", "Atualização") })
        {
            var b = Pill(label);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            var k = key;
            b.Click += (_, _) => { _cfg.Filter = k; SaveCfg(); PaintNav(); Refresh(animate: true, preserveScroll: false); };
            _filterBtns[key] = b;
            filterRow.Children.Add(b);
        }
        // P/M/G numa pílula única segmentada, moderna e minimalista:
        // uma cápsula só com os três tamanhos dentro, ativo em pílula escura
        // igual ao filtro ativo — sem três botões soltos.
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var sizeBtns = new List<(int Size, Button Btn)>();
        void PaintSizes()
        {
            foreach (var (sz, b) in sizeBtns)
            {
                bool active = _cfg.GridSize == sz;
                b.Background = active ? PillDark : Brushes.Transparent;
                b.Foreground = active ? Text : Muted;
                b.FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold;
            }
        }
        foreach (var (size, label, tip) in new[] { (160, "P", "Capas pequenas"), (200, "M", "Capas médias"), (240, "G", "Capas grandes") })
        {
            var b = Pill(label);
            b.MinWidth = 32; b.MinHeight = 24; b.Padding = new Thickness(0);
            b.FontSize = 11.5; b.CornerRadius = new CornerRadius(12);
            b.BorderThickness = new Thickness(0); b.Background = Brushes.Transparent;
            ToolTip.SetTip(b, tip);
            var sz = size;
            b.Click += (_, _) => { _cfg.GridSize = sz; SaveCfg(); PaintSizes(); Refresh(); };
            sizeBtns.Add((sz, b)); sizeRow.Children.Add(b);
        }
        PaintSizes();
        var sizePill = new Border
        {
            Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center, Child = sizeRow
        };
        _sort.Width = 176; _sort.MinHeight = 32; _sort.CornerRadius = new CornerRadius(16);
        _sort.FontSize = 12.5; _sort.Padding = new Thickness(12, 4);
        var filterBar = new Grid { VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto") };
        var filterGroup = Group("Mostrar", filterRow);
        filterBar.Children.Add(filterGroup);
        ToolTip.SetTip(_sort, "Ordenar");
        var sortWrap = new Border { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 18, 3), Child = _sort };
        Grid.SetColumn(sortWrap, 1); filterBar.Children.Add(sortWrap);
        // Busca só dentro da Biblioteca, na barra de filtros: cresce
        // com a janela (sem teto apertado) pra barra encher a largura.
        _search.Width = double.NaN; _search.MinWidth = 180;
        _search.HorizontalAlignment = HorizontalAlignment.Stretch;
        var clearSearch = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 28,
            Padding = new Thickness(0), CornerRadius = new CornerRadius(14),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Muted, FontSize = 11, IsVisible = !string.IsNullOrEmpty(_search.Text),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(clearSearch, "Limpar busca");
        Avalonia.Automation.AutomationProperties.SetName(clearSearch, "Limpar busca");
        clearSearch.Click += (_, _) => { _search.Text = ""; _search.Focus(); };
        _search.TextChanged += (_, _) => clearSearch.IsVisible = !string.IsNullOrEmpty(_search.Text);
        _search.Padding = new Thickness(14, 4, 38, 4);
        var searchWrap = new Border { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 18, 3),
            Child = new Grid { Children = { _search, clearSearch } } };
        Grid.SetColumn(searchWrap, 2); filterBar.Children.Add(searchWrap);
        var filterPanel = new Border { Margin = new Thickness(24, 14, 24, 0), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Child = new DockPanel { Children = { } } };
        var filterDock = (DockPanel)filterPanel.Child;
        // P/M/G discreto no canto direito da barra, sem indicador
        // de contagem ao lado.
        ToolTip.SetTip(sizePill, "Tamanho da grade");
        var corner = new Border { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 3), Child = sizePill };
        DockPanel.SetDock(corner, Dock.Right); filterDock.Children.Add(corner);
        filterDock.Children.Add(filterBar);
        // Janela estreita: busca desce pra segunda linha inteira em
        // vez de espremer filtros/ordenar até truncar.
        void FitFilterBar()
        {
            bool narrowBar = filterPanel.Bounds.Width > 0 && filterPanel.Bounds.Width < 980;
            filterBar.ColumnDefinitions = new ColumnDefinitions(narrowBar ? "*,Auto" : "Auto,Auto,*");
            Grid.SetRow(searchWrap, narrowBar ? 1 : 0);
            Grid.SetColumn(searchWrap, narrowBar ? 0 : 2);
            Grid.SetColumnSpan(searchWrap, narrowBar ? 2 : 1);
            searchWrap.Margin = narrowBar ? new Thickness(0, 6, 0, 3) : new Thickness(0, 3, 18, 3);
        }
        filterPanel.SizeChanged += (_, _) => FitFilterBar();


        bool secondaryOpen = _cfg.Filter != "todos" || !string.IsNullOrWhiteSpace(_cfg.Search);
        void PaintSecondary()
        {
            filterPanel.IsVisible = secondaryOpen;
            bool active = _cfg.Filter != "todos" || !string.IsNullOrWhiteSpace(_search.Text);
            secondaryBtn.BorderBrush = secondaryOpen || active ? AccentSoft : Hairline;
            secondaryBtn.Foreground = secondaryOpen || active ? Text : Muted;
            secondaryGlyph.Stroke = secondaryOpen || active ? Accent : Muted;
        }
        _paintSecondary = PaintSecondary;
        _showSecondary = () => { secondaryOpen = true; PaintSecondary(); };
        _closeSecondaryPanel = () =>
        {
            if (!secondaryOpen || _view != "lib") return false;
            secondaryOpen = false; PaintSecondary();
            secondaryBtn.Focus(NavigationMethod.Directional);
            return true;
        };
        secondaryBtn.Click += (_, _) => { secondaryOpen = !secondaryOpen; PaintSecondary(); };
        PaintSecondary();
        // Sem fio divisório: título, respiro e grade — só o essencial.
        var mainStack = new StackPanel { Children = { head,
            filterPanel, _grid } };
        _libView = new ScrollViewer { Content = mainStack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _appsView = new ScrollViewer { IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _downloadsView = new ScrollViewer { IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _pcView = new ScrollViewer { IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _backupsView = new ScrollViewer { IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _dsView = new ScrollViewer { IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var views = new Grid { Children = { _libView, _dsView, _appsView, _downloadsView, _pcView, _backupsView } };
        // Folha arredondada igual ao NDS/3DS: o conteúdo mora
        // nela, a sidebar fica no preto limpo. Quase opaca pra arte
        // ambiente do hover continuar respirando atrás, sem virar
        // poluição. A ficha do jogo fica fora da folha, tela cheia.
        var sheet = new Border { Background = new SolidColorBrush(Color.Parse("#f2141619")),
            BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(28, 0, 0, 28), ClipToBounds = true,
            Margin = new Thickness(0, 12, 0, 12), Child = views };
        var body = new Grid { Children = { sheet, _detail } };

        var sideEdge = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false,
            Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Color.Parse("#3d4652"), .18), new GradientStop(Color.Parse("#252b33"), .82), new GradientStop(Colors.Transparent, 1) } } };
        var sidebarWrap = new Grid { Children = { Backdrop(), sidebar, sideEdge } }; // backdrop atrás: por cima apagava as fontes
        var root = new DockPanel();
        DockPanel.SetDock(sidebarWrap, Dock.Left); root.Children.Add(sidebarWrap);
        root.Children.Add(body);
        foreach (var layer in _ambientLayers)
        {
            layer.Effect = new Avalonia.Media.BlurEffect { Radius = 30 }; layer.IsVisible = false;
            RenderOptions.SetBitmapInterpolationMode(layer, BitmapInterpolationMode.MediumQuality);
            // Fundo ambiente: crossfade longo e macio (ease-in-out),
            // sem o arranque seco do ease-out curto dos cards.
            layer.Transitions = ReducedMotion ? new Avalonia.Animation.Transitions()
                : new Avalonia.Animation.Transitions { new Avalonia.Animation.DoubleTransition
                    { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(650),
                      Easing = new Avalonia.Animation.Easings.CubicEaseInOut() } };
            _ambient.Children.Add(layer);
        }
        _ambient.Children.Add(new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0,0,RelativeUnit.Relative), EndPoint = new RelativePoint(0,1,RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#8c000000"),0), new GradientStop(Color.Parse("#a6000000"),.5), new GradientStop(Color.Parse("#d9000000"),1) } } });
        _statusPill = new Border { Background = Panel2, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 9),
            Margin = new Thickness(232, 16, 16, 16), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false, Opacity = 0,
            IsHitTestVisible = false, Child = _status,
            BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#66000000"), Blur = 18 }) };
        var overlay = new Grid { Children = { Backdrop(), _ambient, root, _statusPill, _toasts } };
        Content = overlay;
        // Splash de abertura: logo circular entrando com escala/fade e
        // nome subindo, depois some sozinho. Não bloqueia clique nem
        // atrasa a abertura (hit test desligado, ~900ms no total).
        if (!ReducedMotion)
        {
            var splashLogo = new Image { Width = 104, Height = 104, HorizontalAlignment = HorizontalAlignment.Center,
                Source = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri("avares://DockHub/Assets/icone.png")), 256) };
            var splashName = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = {
                new TextBlock { Text = "Dock", FontFamily = Serif, FontSize = 36, FontWeight = FontWeight.Medium, Foreground = Text },
                new TextBlock { Text = "Hub", FontFamily = Serif, FontSize = 36, FontWeight = FontWeight.Medium, Foreground = Accent } } };
            var splashBar = new Border { Width = 150, Height = 3, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new LinearGradientBrush { StartPoint = new RelativePoint(0,0,RelativeUnit.Relative), EndPoint = new RelativePoint(1,0,RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#0078d4"),0), new GradientStop(Color.Parse("#4cc2ff"),1) } } };
            var splashInner = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Children = { splashLogo, splashName, splashBar } };
            var splash = new Border { Background = Bg, IsHitTestVisible = false, Child = new Grid { Children = { Backdrop(), splashInner } } };
            overlay.Children.Add(splash);
            splashInner.Transitions = Trans(520);
            splashInner.Opacity = 0;
            splashInner.RenderTransformOrigin = new RelativePoint(.5,.5,RelativeUnit.Relative);
            splashInner.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(0.92) translateY(14px)");
            splash.Transitions = Trans(380);
            Dispatcher.UIThread.Post(() =>
            {
                splashInner.Opacity = 1;
                splashInner.RenderTransform = null;
            }, DispatcherPriority.Render);
            DispatcherTimer.RunOnce(() =>
            {
                splash.Opacity = 0;
                DispatcherTimer.RunOnce(() => overlay.Children.Remove(splash), TimeSpan.FromMilliseconds(400));
            }, TimeSpan.FromMilliseconds(620));
        }
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(PointerPressedEvent, (_, _) => _lastInputPointer = true,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Mouse mexeu: card sem mouse em cima perde o destaque,
        // mesmo se o PointerExited dele se perdeu no clique que
        // abriu o navegador. Coalescido por frame: PointerMoved
        // dispara dezenas de vezes por segundo e varrer todos os
        // cards a cada um era trabalho repetido — a limpeza roda no
        // máximo 1x por frame, com a mesma regra de foco/hover.
        bool hoverClearQueued = false;
        AddHandler(PointerMovedEvent, (_, _) =>
        {
            if (hoverClearQueued) return;
            hoverClearQueued = true;
            RequestAnimationFrame(_ => { hoverClearQueued = false; ClearCardHover(false); });
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) => ClearCardHover(true);
        _sort.BorderBrush = Hairline;
        WireFocusRing(_search); WireFocusRing(_sort);
        KeyDown += OnWindowKeyDown;
        Closing += (_, e) =>
        {
            // Fechar no X vai direto pra bandeja (opção ligada): a
            // janela some e o DockHub continua no relógio — inclusive
            // com jogo aberto, que ao fechar traz a janela de volta.
            // Sair de vez só pelo menu da bandeja ou na
            // auto-atualização, que marcam _exitRequested. Sem bandeja
            // disponível, o X fecha normal (nunca prende o usuário).
            if (!_exitRequested && _cfg.CloseToTray)
            {
                SetupTray(); // garante ícone registrado antes de esconder
                if (_tray == null) { /* sem bandeja: fecha normal abaixo */ }
                else
                {
                e.Cancel = true;
                SaveWindowState(); SaveCfg();
                Status("DockHub na bandeja. Clique no ícone do relógio pra voltar; botão direito → Sair pra fechar de vez.");
                HideToTray();
                return;
                }
            }
            if (_running.Count > 0)
            {
                e.Cancel = true;
                Toast("Feche o jogo aberto antes de fechar o DockHub (tempo e backup ao fechar ficam certos).");
                return;
            }
            SaveWindowState(); SaveCfg();
            // Tempo da sessão não se perde se fechar o DockHub com jogo aberto.
            foreach (var (id, run) in _running)
            {
                var g = _games.FirstOrDefault(x => x.Id == id);
                if (g != null) g.PlaySeconds += Math.Max(0, (long)(DateTime.Now - run.Start).TotalSeconds);
            }
            if (_running.Count > 0) Persist();
        };
        Refresh();
        FadeIn(overlay, 260);
        SetupTray();
        if (Program.ExitEvent != null)
            ThreadPool.RegisterWaitForSingleObject(Program.ExitEvent,
                (_, _) => Dispatcher.UIThread.Post(OnInstallerExitRequest),
                null, Timeout.Infinite, executeOnlyOnce: false);
        SetupGamepad(); // DualSense/controle navega o DockHub
        RemoveAutostart(); // 1.9.40: sem iniciar com o Windows — limpa entrada antiga, se houver
        // Janela primeiro, rede depois: ao abrir confere DockHub +
        // recomps sempre (sem trava de 6h), sem travar a abertura.
        Dispatcher.UIThread.Post(CheckAllUpdatesOnOpen, DispatcherPriority.Background);
        // Pré-carrega a arte ambiente em segundo plano: hover sem piscada.
        DispatcherTimer.RunOnce(() => _ = Task.Run(() =>
        {
            foreach (var g in _games) { try { AmbientBitmap(g); } catch { } }
        }), TimeSpan.FromMilliseconds(900));
    }

    DateTime _lastOpenCheck = DateTime.MinValue;
    // Abertura (e volta da bandeja depois de um tempo): confere a
    // atualização do DockHub E a dos recomps, forçando os recomps —
    // antes a trava de 6h fazia abrir sem aparecer versão nova.
    void CheckAllUpdatesOnOpen()
    {
        _lastOpenCheck = DateTime.Now;
        _ = CheckUpdates(force: true);
        _ = CheckLauncherUpdate();
    }
    async Task CheckLauncherUpdate(bool manual = false)
    {
        if (_checkingLauncher || _selfUpdating) return;
        _checkingLauncher = true;
        NotifyOptionsUpdate();
        if (manual) Status("Buscando atualização do DockHub…");
        try { await CheckLauncherUpdateInner(manual); }
        finally { _checkingLauncher = false; _lastLauncherCheck = DateTime.Now; NotifyOptionsUpdate(); RebuildTrayMenu(); }
    }
    async Task CheckLauncherUpdateInner(bool manual = false)
    {
        var m = await LauncherUpdate.CheckAsync();
        if (!LauncherUpdate.IsAvailable(m))
        {
            // Igual/menor/sem manifesto: aviso some (inclusive após atualizar).
            _launcherManifest = null;
            _notifiedUpdateVersion = "";
            _launcherCheckFailed = m == null;
            if (m != null) _launcherUpdateError = "";
            if (manual)
            {
                Status(m == null
                    ? "Não deu pra buscar atualização do DockHub agora (sem internet?)."
                    : $"DockHub atualizado · versão {LauncherUpdate.Version}.");
                if (m != null) Toast($"DockHub atualizado · versão {LauncherUpdate.Version}.");
            }
            return;
        }
        _launcherManifest = m;
        _launcherCheckFailed = false;
        bool auto = LauncherUpdate.CanAutoUpdate(m);
        if (_notifiedUpdateVersion != m!.Versao)
        {
            _notifiedUpdateVersion = m.Versao;
            Toast($"Atualização do DockHub disponível: {m.Versao}" +
                  (string.IsNullOrWhiteSpace(m.Novidades) ? "" : $" — {m.Novidades}"),
                  auto ? "Atualizar agora" : string.IsNullOrWhiteSpace(m.Link) ? null : "Baixar",
                  () => { _ = StartSelfUpdate(); });
        }
        Status(auto
            ? $"Atualização do DockHub disponível: {m.Versao} (você está na {LauncherUpdate.Version}). Em Opções → Atualizar ele baixa, instala e reabre sozinho."
            : $"Atualização do DockHub disponível: {m.Versao} (você está na {LauncherUpdate.Version}). Em Opções → Atualizar ele abre a página pra baixar.");
    }

    // Auto-atualização de verdade: baixa o instalador da URL "download" do
    // manifesto (com progresso e conferência de tamanho/SHA-256), roda
    // Instalar-DockHub.exe /S esperando este processo fechar, e o instalador
    // reabre o DockHub já atualizado. Sem "download" ou se algo falhar,
    // abre o link manual.
    async Task StartSelfUpdate()
    {
        var m = _launcherManifest;
        if (m == null || _selfUpdating) return;
        if (!LauncherUpdate.IsAvailable(m)) { _launcherManifest = null; NotifyOptionsUpdate(); return; }
        if (!LauncherUpdate.CanAutoUpdate(m))
        {
            if (!string.IsNullOrWhiteSpace(m.Link) && LauncherUpdate.IsAllowedDownloadUrl(m.Link)) OpenUrl(m.Link);
            _launcherUpdateError = "Sem download direto nesta versão — abri a página pra baixar manualmente.";
            NotifyOptionsUpdate();
            Status("Essa atualização não traz download direto — abri a página pra baixar manualmente.");
            return;
        }
        if (_busyGames.Count > 0)
        {
            _launcherUpdateError = "Tem backup/restauração em andamento — espere terminar antes de atualizar.";
            NotifyOptionsUpdate();
            Toast("Tem backup/restauração em andamento — espere terminar antes de atualizar.");
            return;
        }
        if (_running.Count > 0)
        {
            _launcherUpdateError = "Feche o jogo aberto antes de atualizar o DockHub.";
            NotifyOptionsUpdate();
            Toast("Feche o jogo aberto antes de atualizar o DockHub.");
            Status("Atualização esperando: feche o jogo aberto e clique em Atualizar de novo.");
            return;
        }
        _selfUpdating = true;
        _launcherUpdateError = "";
        _updateCts = new CancellationTokenSource();
        // O progresso mora na linha das Opções: se o clique veio do
        // aviso (toast), as Opções abrem já mostrando o download.
        if (!_optionsOpen && IsVisible) _ = OptionsDialog();
        _updateTitle.Text = "Atualizando";
        _updateSub.Text = $"{LauncherUpdate.Version} → {m.Versao}";
        _updatePct.Text = "…";
        _updatePct.IsVisible = true;
        _updateMeta.Text = "Conectando…";
        _updateCanCancel = true;
        _updateTargetPct = 0; _updateShownPct = 0;
        _updateProgress.Value = 0;
        _updateProgress.IsIndeterminate = true;
        NotifyOptionsUpdate();
        // Barra desliza suave até o alvo (sem saltos a cada bloco baixado).
        _updateAnim?.Stop();
        _updateAnim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _updateAnim.Tick += (_, _) =>
        {
            _updateShownPct = ReducedMotion ? _updateTargetPct
                : _updateShownPct + (_updateTargetPct - _updateShownPct) * .16;
            if (Math.Abs(_updateTargetPct - _updateShownPct) < .05) _updateShownPct = _updateTargetPct;
            _updateProgress.Value = _updateShownPct;
            if (!_updateProgress.IsIndeterminate) _updatePct.Text = $"{_updateShownPct:0}%";
            if (_updateShownPct >= 100) _updateAnim?.Stop();
        };
        _updateAnim.Start();
        Status($"Baixando a atualização do DockHub {m.Versao}…");
        var samples = new Queue<(DateTime At, long Done)>();
        var lastUi = DateTime.MinValue;
        try
        {
            var dest = Path.Combine(Path.GetTempPath(),
                "DockHub-update-" + Guid.NewGuid().ToString("N"),
                LauncherUpdate.InstallerFileName(m.Versao));
            await LauncherUpdate.DownloadAsync(m, dest, (done, total) =>
                Dispatcher.UIThread.Post(() =>
                {
                    var now = DateTime.UtcNow;
                    samples.Enqueue((now, done));
                    while (samples.Count > 2 && (now - samples.Peek().At).TotalSeconds > 2.5) samples.Dequeue();
                    if (total is > 0)
                    {
                        _updateProgress.IsIndeterminate = false;
                        _updateTargetPct = Math.Min(100, done * 100.0 / total.Value);
                    }
                    // Meta só ~8x/s: texto estável, sem tremedeira.
                    if ((now - lastUi).TotalMilliseconds < 120 && done < (total ?? long.MaxValue)) return;
                    lastUi = now;
                    double speed = 0;
                    if (samples.Count > 1)
                    {
                        var (t0, d0) = samples.Peek();
                        var secs = (now - t0).TotalSeconds;
                        if (secs > .3) speed = (done - d0) / secs;
                    }
                    if (total is > 0 && done >= total.Value)
                    {
                        _updateTitle.Text = "Conferindo";
                        _updateMeta.Text = "Conferindo o arquivo";
                        _updateCanCancel = false;
                    }
                    else
                    {
                        _updateTitle.Text = "Baixando";
                        _updateMeta.Text = total is > 0
                            ? $"{LauncherUpdate.FormatMb(done)} de {LauncherUpdate.FormatMb(total.Value)}" +
                              (speed > 0 ? $" · {LauncherUpdate.FormatSpeed(speed)}" : "")
                            : LauncherUpdate.FormatMb(done) + " baixados";
                    }
                    NotifyOptionsUpdate();
                }), _updateCts.Token);
            if (_running.Count > 0) throw new InvalidOperationException("um jogo abriu durante o download — feche e atualize de novo");
            _updateAnim?.Stop();
            _updateTargetPct = 100; _updateShownPct = 100;
            _updateProgress.IsIndeterminate = true;
            _updateTitle.Text = "Instalando";
            _updatePct.IsVisible = false;
            _updateCanCancel = false;
            _updateMeta.Text = "Fecha e reabre já atualizado";
            NotifyOptionsUpdate();
            Status("Download conferido. Instalando — o DockHub vai fechar e reabrir atualizado.");
            var psi = new ProcessStartInfo(dest)
            {
                Arguments = LauncherUpdate.BuildInstallerArgs(Store.Home, Environment.ProcessId),
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(dest)!,
            };
            Process.Start(psi);
            _exitRequested = true; // fechar de verdade, sem ir pra bandeja
            // Fecha pra liberar o DockHub.exe; o instalador espera este PID,
            // instala em silêncio e reabre o DockHub novo (/reabrir).
            if (Application.Current?.ApplicationLifetime is
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else Close();
        }
        catch (OperationCanceledException)
        {
            _selfUpdating = false;
            _updateAnim?.Stop();
            _updateCanCancel = false;
            _launcherUpdateError = "Atualização cancelada — nada foi instalado.";
            NotifyOptionsUpdate();
            Toast("Atualização cancelada.");
            Status($"Atualização {m.Versao} cancelada — nada foi instalado.");
        }
        catch (Exception ex)
        {
            _selfUpdating = false;
            _updateAnim?.Stop();
            _updateCanCancel = false;
            _launcherUpdateError = ex is LauncherUpdate.IntegrityException
                ? $"Atualização barrada por segurança: {Store.FriendlyError(ex)}"
                : $"Não deu pra atualizar sozinho ({Store.FriendlyError(ex)}). Abri a página pra baixar manualmente.";
            NotifyOptionsUpdate();
            if (ex is LauncherUpdate.IntegrityException)
            {
                // Integridade reprovou: NÃO abre link do manifesto.
                Toast($"Atualização barrada por segurança: {Store.FriendlyError(ex)}");
                Status("Auto-atualização barrada na conferência de segurança — nada foi instalado.");
            }
            else
            {
                Toast($"Não deu pra atualizar sozinho ({Store.FriendlyError(ex)}). Abri a página pra baixar manualmente.");
                Status("Auto-atualização falhou — abri a página da atualização pra baixar manualmente.");
                if (!string.IsNullOrWhiteSpace(m.Link) && LauncherUpdate.IsAllowedDownloadUrl(m.Link)) OpenUrl(m.Link);
            }
        }
        finally { _updateCts?.Dispose(); _updateCts = null; }
    }

    bool _checking; bool _checkPending; bool _checkPendingForce; bool _checkPendingWasAll; Game? _checkPendingOnly;
    async Task CheckUpdates(bool force = false, Game? only = null)
    {
        if (_checking)
        {
            _checkPending = true; _checkPendingForce |= force;
            // Pendência "todos" não pode virar "só um" por chamada depois.
            if (_checkPendingOnly != null || !_checkPendingWasAll) _checkPendingOnly = only;
            if (only == null) { _checkPendingOnly = null; _checkPendingWasAll = true; }
            return;
        }
        _checking = true;
        try
        {
            // Sem reconhecimento automático: versão só é detectada quando
            // o Kawan seleciona exe/pasta (Editar/Adicionar/arrastar).
            var linked = _games.Where(g => (only == null || g == only) && GitHub.HasRepo(g) &&
                (force || Store.ParsePlayed(g.LastChecked) < DateTime.Now.AddHours(-6))).ToList();
            if (linked.Count == 0) { if (force) Status("Nenhum jogo ligado a um repositório (ou tudo conferido há pouco)."); return; }
            Status("Verificando atualizações dos recomps…");
            int errors = 0; bool rateLimited = false;
            // Fila serial do GitHub manda no ritmo; aqui é um por vez
            // e, se limitar, para a leva inteira (o resto nem consulta).
            foreach (var g in linked)
            {
                var r = await GitHub.CheckAsync(g);
                // Tentativa registrada mesmo falhando: a aba Download
                // mostra erro + tentar de novo em vez de "conferindo"
                // pra sempre. Conferência automática espera 6h; o
                // botão de tentar de novo força na hora.
                if (r != GitHub.CheckResult.Ok)
                    g.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
                if (r == GitHub.CheckResult.RateLimited)
                {
                    rateLimited = true;
                    foreach (var rest in linked)
                        if (string.IsNullOrWhiteSpace(rest.LatestTag))
                            rest.LastChecked = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
                    break;
                }
                if (r != GitHub.CheckResult.Ok) errors++;
            }
            if (rateLimited)
            { Status(GitHub.RateLimitMessage()); Persist(); Refresh(); if (_sel != null) Select(_sel); return; }
            Persist(); Refresh();
            if (_sel != null) Select(_sel);
            var ups = _games.Count(g => g.HasUpdate);
            if (ups > 0)
            {
                var first = _games.First(g => g.HasUpdate);
                Toast($"{ups} atualização(ões) disponível(is).", "Ver", () => Select(first));
            }
            Status(ups > 0
                ? $"{ups} atualização(ões) disponível(is) — veja o selo nos cards."
                : errors > 0 ? "Tudo atualizado no que deu pra conferir (alguns projetos não responderam)."
                             : "Tudo atualizado. Nenhuma versão nova nos projetos ligados.");
        }
        catch { Status("Não deu pra verificar atualizações agora (sem internet?)."); }
        finally
        {
            _checking = false;
            if (_checkPending)
            {
                var f = _checkPendingForce; var o = _checkPendingOnly;
                _checkPending = false; _checkPendingForce = false; _checkPendingOnly = null; _checkPendingWasAll = false;
                _ = CheckUpdates(f, o);
            }
        }
    }

    void OpenFolder(string path, string error)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) { Toast(error); Status(error); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Toast("Erro ao abrir pasta: " + Store.FriendlyError(ex)); }
    }

    void OpenUrl(string url)
    {
        if (!LauncherUpdate.IsHttpsUrl(url)) { Toast("Link inválido — não abri."); return; }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Toast("Não deu pra abrir o link: " + Store.FriendlyError(ex)); Status("Não deu pra abrir o link."); }
    }

    // Copiar caminho (ideia do Matrix): exe/save/backup pra área de
    // transferência, pra colar onde precisar sem caçar no Explorer.
    async void CopyPath(string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(path)) { Toast($"{what} não configurado ainda."); return; }
        try
        {
            var clip = Clipboard;
            if (clip == null) { Toast("Área de transferência indisponível."); return; }
            await clip.SetTextAsync(path);
            Toast($"{what} copiado.");
            Status($"{what} copiado: {path}");
        }
        catch (Exception ex) { Toast("Não deu pra copiar: " + Store.FriendlyError(ex)); }
    }

    // DualSense (e controle genérico) pelo winmm: o Windows expõe o
    // DualSense como joystick HID — D-pad/analógico esquerdo move o
    // foco, X confirma/abre, □ joga no card, O volta, △ menu do card,
    // Options abre as Opções, Create foca a busca, analógico direito
    // rola a tela, L2/R2 rolam a página, L1/R1 troca aba.
    // Só com a janela ativa e sem jogo aberto (controle é do jogo).
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct JoyInfoEx
    {
        public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov;
        public uint Reserved1, Reserved2;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct JoyCaps
    {
        public ushort Mid, Pid;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        public uint XMin, XMax, YMin, YMax, ZMin, ZMax, NumButtons, PeriodMin, PeriodMax;
        public uint RMin, RMax, UMin, UMax, VMin, VMax, Caps, MaxAxes, NumAxes, MaxButtons;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string RegKey;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string OemVxD;
    }
    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    static extern uint joyGetPosEx(uint id, ref JoyInfoEx info);
    [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint joyGetDevCaps(uint id, ref JoyCaps caps, uint size);

    void SetupGamepad()
    {
        if (!OperatingSystem.IsWindows()) return;
        _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _padTimer.Tick += (_, _) => PollGamepad();
        _padTimer.Start();
    }
    void PollGamepad()
    {
        if (_hiddenToTray) return; // na bandeja o controle é do jogo
        try
        {
            JoyInfoEx info = default;
            int found = -1;
            // Controle conhecido: sonda só ele. Sem controle, varre os
            // IDs devagar (intervalo adaptativo abaixo) — CPU ~0 ocioso.
            IEnumerable<uint> ids = _padId >= 0
                ? new[] { (uint)_padId }
                : Enumerable.Range(0, 16).Select(i => (uint)i);
            foreach (var id in ids)
            {
                var probe = new JoyInfoEx { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<JoyInfoEx>(), Flags = 0xFF };
                if (joyGetPosEx(id, ref probe) != 0) continue;
                found = (int)id; info = probe;
                break;
            }
            if (found < 0 && _padId >= 0)
            {
                // Desconectou: volta a varrer na próxima sondagem lenta.
                _padId = -1; _padButtons = 0; _padDir = 0;
                if (_padTimer != null) _padTimer.Interval = TimeSpan.FromMilliseconds(1000);
                return;
            }
            if (found != _padId)
            {
                _padId = found; _padButtons = 0; _padDir = 0;
                if (found >= 0)
                {
                    try
                    {
                        var caps = new JoyCaps();
                        if (joyGetDevCaps((uint)found, ref caps, (uint)System.Runtime.InteropServices.Marshal.SizeOf<JoyCaps>()) == 0 &&
                            !string.IsNullOrWhiteSpace(caps.Name)) _padName = caps.Name.Trim();
                    }
                    catch { }
                    var label = _padName.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
                                _padName.Contains("DualSense", StringComparison.OrdinalIgnoreCase) ||
                                _padName.Contains("Sony", StringComparison.OrdinalIgnoreCase) ? "DualSense" : _padName;
                    Toast($"{label} conectado — D-pad navega, X abre, □ joga, △ menu, Options opções.");
                    Status($"{label} conectado. D-pad/analógico navega, X confirma, □ joga, O volta, △ menu do card, Options abre as Opções, analógico direito rola.");
                }
            }
            // Diálogo modal aberto: quem está ativa é a janela dele, não
            // a principal — o controle navega o diálogo (antes morria).
            var topDlg = TopPadDialog();
            bool navigating = found >= 0 && IsVisible && !_hiddenToTray && _running.Count == 0
                && (IsActive || (topDlg?.IsActive ?? false) || (_openCardMenu?.IsOpen ?? false));
            if (_padTimer != null)
                _padTimer.Interval = TimeSpan.FromMilliseconds(navigating ? 50 : found >= 0 ? 500 : 1000);
            if (!navigating) { _padButtons = info.Buttons; return; }

            // Direção: D-pad (POV) ou analógico esquerdo, com repetição.
            int dir = 0;
            if (info.Pov != 0xFFFF)
            {
                double a = info.Pov / 100.0;
                dir = a is >= 315 or < 45 ? 1 : a < 135 ? 2 : a < 225 ? 3 : 4; // cima direita baixo esquerda
            }
            else
            {
                double dx = info.X / 65535.0 - .5, dy = info.Y / 65535.0 - .5;
                if (Math.Abs(dx) > .42 || Math.Abs(dy) > .42)
                    dir = Math.Abs(dx) > Math.Abs(dy) ? (dx > 0 ? 2 : 4) : (dy > 0 ? 3 : 1);
            }
            var now = DateTime.Now;
            if (dir != _padDir) { _padDir = dir; _padDirSince = now; _padDirLast = DateTime.MinValue; }
            if (dir != 0 && (now - _padDirLast).TotalMilliseconds >= (_padDirLast == DateTime.MinValue ? 0 : (now - _padDirSince).TotalMilliseconds < 380 ? 10000 : 150))
            { _padDirLast = now; MovePadFocus(dir); }

            uint pressed = info.Buttons & ~_padButtons;
            _padButtons = info.Buttons;
            if (pressed != 0) _lastInputPointer = false;
            bool Btn(int i) => (pressed & (1u << i)) != 0;
            bool inDialog = topDlg != null;
            if (Btn(1)) PadActivate(play: false);       // X / Cross: abre/confirma
            else if (Btn(0)) PadActivate(play: true);   // □ / Square: joga no card
            else if (Btn(2)) PadBack();                 // O / Circle: volta/cancela
            else if (Btn(3)) { if (!inDialog) PadMenu(); } // △: menu do card
            else if (Btn(4)) { if (!inDialog) PadSwitchView(-1); } // L1
            else if (Btn(5)) { if (!inDialog) PadSwitchView(1); }  // R1
            else if (Btn(6)) PadScrollPage(-1);          // L2: rola página pra cima
            else if (Btn(7)) PadScrollPage(1);           // R2: rola página pra baixo
            else if (Btn(8)) { if (!inDialog) FocusSearch(); } // Create: busca
            else if (Btn(11)) { if (!inDialog) _toastAction?.Invoke(); } // R3: ação do aviso (toast fora do D-pad)
            else if (Btn(9)) // Options: abre as Opções; de novo, fecha
            {
                if (_openCardMenu?.IsOpen == true) { }
                else if (!inDialog && !_optionsOpen) _ = OptionsDialog();
                else if (topDlg is { Title: "Opções" }) topDlg.Close();
            }
            // Analógico direito rola a tela atual (eixo R do winmm).
            double ry = info.R / 65535.0 - .5;
            if (Math.Abs(ry) > .28) PadScroll(ry * 36);
        }
        catch { /* sem controle/winmm: segue normal */ }
    }
    Window? TopPadDialog() => _padDialogs.Count > 0 ? _padDialogs[^1] : null;
    // Registra um diálogo modal na pilha do controle e foca o alvo
    // inicial quando a entrada foi teclado/controle (mouse não ganha
    // anel de foco preso). Destrutivo passa alwaysFocusInitial com o
    // Cancelar: nasce no Cancelar sempre, igual ao teclado.
    void TrackDialog(Window dlg, Control? initialFocus = null, bool alwaysFocusInitial = false)
    {
        if (!_padDialogs.Contains(dlg)) _padDialogs.Add(dlg);
        dlg.Closed += (_, _) => _padDialogs.Remove(dlg);
        dlg.KeyDown += (_, e) =>
        {
            _lastInputPointer = false;
            if (e.Source is TextBox or ComboBox) return;
            if (e.Key is Key.Up or Key.Right or Key.Down or Key.Left)
            {
                MovePadFocus(e.Key switch { Key.Up => 1, Key.Right => 2, Key.Down => 3, _ => 4 });
                e.Handled = true;
            }
        };
        dlg.Opened += (_, _) =>
        {
            if (!alwaysFocusInitial && _lastInputPointer) return;
            var target = initialFocus ?? PadTargets(dlg, ignoreOpacity: true).FirstOrDefault();
            target?.Focus(NavigationMethod.Directional);
        };
    }
    List<Control> FocusablesIn(Control root, bool ignoreOpacity = false, bool requireBounds = true)
    {
        bool VisibleChain(Control c)
        {
            // A raiz não entra: ela pode estar no crossfade (opacidade
            // baixa) e mesmo assim o foco precisa voltar pra dentro dela.
            for (Visual? v = c; v != null && v != root; v = v.GetVisualParent())
                if (v is Control cc && (!cc.IsVisible || (!ignoreOpacity && cc.Opacity < .1))) return false;
            return true;
        }
        return root.GetVisualDescendants().OfType<Control>()
            .Where(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible
                        && (!requireBounds || (c.Bounds.Width > 4 && c.Bounds.Height > 4))
                        && VisibleChain(c))
            .ToList();
    }
    List<Control> PadTargets(Control? root = null, bool ignoreOpacity = false) =>
        FocusablesIn(root ?? (Control?)TopPadDialog() ?? this, ignoreOpacity);
    // Foco com memória ao remontar tela: guarda identidade+posição do
    // focado (só teclado/controle; clique não prende foco) e devolve
    // pro equivalente na tela nova — remontar não joga o foco fora.
    static string FocusKey(Control c) =>
        Avalonia.Automation.AutomationProperties.GetName(c) is { Length: > 0 } n ? "n:" + n
        : c is Button { Content: string t } ? "b:" + t
        : c is Border { Tag: string tag } ? "t:" + tag
        : c.GetType().Name;
    (string Key, int Index)? CaptureFocus(Control root)
    {
        if (_lastInputPointer) return null;
        var focused = FocusManager?.GetFocusedElement() as Control;
        if (focused == null) return null;
        var list = FocusablesIn(root);
        int i = list.IndexOf(focused);
        return i < 0 ? null : (FocusKey(focused), i);
    }
    void RestoreFocus(Control root, (string Key, int Index)? capture)
    {
        if (capture is not { } cap) return;
        var list = FocusablesIn(root, requireBounds: false);
        if (list.Count == 0) return;
        var target = cap.Index < list.Count && FocusKey(list[cap.Index]) == cap.Key
            ? list[cap.Index]
            : list.FirstOrDefault(c => FocusKey(c) == cap.Key)
              ?? list[Math.Clamp(cap.Index, 0, list.Count - 1)];
        target.Focus(NavigationMethod.Directional);
        target.BringIntoView();
    }
    List<(MenuItem Item, MenuItem? Parent)> MenuItemsFlat(ContextMenu menu)
    {
        var list = new List<(MenuItem, MenuItem?)>();
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!item.IsEnabled || !item.IsVisible) continue;
            list.Add((item, null));
            if (item.IsSubMenuOpen)
                foreach (var sub in item.Items.OfType<MenuItem>())
                    if (sub.IsEnabled && sub.IsVisible) list.Add((sub, item));
        }
        return list;
    }
    void MoveMenuFocus(ContextMenu menu, int dir)
    {
        var items = MenuItemsFlat(menu);
        if (items.Count == 0) return;
        int idx = items.FindIndex(x => x.Item.IsFocused);
        if (idx < 0) { items[0].Item.Focus(NavigationMethod.Directional); return; }
        var (item, parent) = items[idx];
        if (dir == 2 && item.HasSubMenu && !item.IsSubMenuOpen)
        {
            item.IsSubMenuOpen = true;
            Dispatcher.UIThread.Post(() =>
            {
                var sub = MenuItemsFlat(menu).FirstOrDefault(x => x.Parent == item).Item;
                sub?.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Background);
            return;
        }
        if (dir == 4 && parent != null)
        {
            parent.IsSubMenuOpen = false;
            parent.Focus(NavigationMethod.Directional);
            return;
        }
        if (dir is not (1 or 3)) return;
        int next = Math.Clamp(idx + (dir == 3 ? 1 : -1), 0, items.Count - 1);
        items[next].Item.Focus(NavigationMethod.Directional);
    }
    void MovePadFocus(int dir)
    {
        _lastInputPointer = false;
        if (_openCardMenu is { IsOpen: true } menu) { MoveMenuFocus(menu, dir); return; }
        if (_sort.IsDropDownOpen)
        {
            // Lista aberta: cima/baixo escolhe, sem fugir pro card atrás.
            if (dir is 1 or 3 && _sort.ItemCount > 0)
                _sort.SelectedIndex = Math.Clamp(_sort.SelectedIndex + (dir == 3 ? 1 : -1),
                    0, _sort.ItemCount - 1);
            return;
        }
        var root = (Control?)TopPadDialog() ?? this;
        var targets = PadTargets(root);
        if (targets.Count == 0) return;
        var focused = ((Window)root).FocusManager?.GetFocusedElement() as Control;
        if (focused == null || !targets.Contains(focused))
        {
            // Sem foco válido: nasce no conteúdo da tela atual (card da
            // grade/ficha primeiro), nunca na lateral atrás dela.
            Control? first = null;
            if (root == this)
            {
                var scope = _detail.IsVisible ? (Control)_detail : CurrentScroll();
                if (scope != null)
                    first = targets.FirstOrDefault(c => c is Border
                                && c.GetVisualAncestors().Contains(scope))
                            ?? targets.FirstOrDefault(c => c.GetVisualAncestors().Contains(scope));
                first ??= _view switch
                {
                    "3ds" => _nav3ds, "apps" => _navApps, "downloads" => _navDownloads,
                    "pc" => _navPc, "backups" => _navBackups, _ => _navLib,
                };
            }
            first ??= targets[0];
            first.Focus(NavigationMethod.Directional); first.BringIntoView(); return;
        }
        Point Center(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), root) ?? new Point();
        var from = Center(focused);
        Control? best = null; double bestScore = double.MaxValue;
        foreach (var c in targets)
        {
            if (c == focused) continue;
            var to = Center(c); double dx = to.X - from.X, dy = to.Y - from.Y;
            double primary = dir switch { 1 => -dy, 2 => dx, 3 => dy, _ => -dx };
            double side = dir is 1 or 3 ? Math.Abs(dx) : Math.Abs(dy);
            if (primary < 8) continue;
            double score = primary + side * 2.5;
            if (score < bestScore) { bestScore = score; best = c; }
        }
        if (best != null) { best.Focus(NavigationMethod.Directional); best.BringIntoView(); }
    }
    void PadActivate(bool play)
    {
        _lastInputPointer = false;
        if (_openCardMenu is { IsOpen: true } menu)
        {
            var items = MenuItemsFlat(menu);
            var item = items.FirstOrDefault(x => x.Item.IsFocused).Item
                       ?? items.FirstOrDefault().Item;
            if (item == null) return;
            if (item.HasSubMenu && !item.IsSubMenuOpen) { MoveMenuFocus(menu, 2); return; }
            var owner = _openCardMenuOwner;
            menu.Close();
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            owner?.Focus(NavigationMethod.Directional);
            return;
        }
        if (_sort.IsDropDownOpen) { _sort.IsDropDownOpen = false; return; }
        var root = (Control?)TopPadDialog() ?? this;
        var focused = ((Window)root).FocusManager?.GetFocusedElement() as Control;
        if (focused == null || !PadTargets(root).Contains(focused)) { MovePadFocus(3); return; }
        if (focused is Button b) { b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); return; }
        if (focused is ComboBox combo) { combo.IsDropDownOpen = !combo.IsDropDownOpen; return; }
        if (focused is Border)
            focused.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = play ? Key.Enter : Key.Space });
    }
    void PadMenu()
    {
        if (_openCardMenu?.IsOpen == true) return;
        // △ abre o menu do card focado (mesmo do botão direito) já com
        // o primeiro item focado; sem menu no foco, abre as Opções.
        if (FocusManager?.GetFocusedElement() is Control c && c.ContextMenu != null)
        {
            c.ContextMenu.Open(c);
            Dispatcher.UIThread.Post(() =>
            {
                if (c.ContextMenu is { IsOpen: true } m)
                    MenuItemsFlat(m).FirstOrDefault().Item?.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Background);
            return;
        }
        if (!_optionsOpen) _ = OptionsDialog();
    }
    ScrollViewer? CurrentScroll() => TopPadDialog() is { } dlg
        ? dlg.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
        : _detail.IsVisible
        ? _detail.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
        : _view switch { "3ds" => _dsView, "apps" => _appsView, "downloads" => _downloadsView,
                         "pc" => _pcView, "backups" => _backupsView, _ => _libView };
    void PadScroll(double dy)
    {
        if (_openCardMenu?.IsOpen == true) return;
        var sv = CurrentScroll(); if (sv == null) return;
        sv.Offset = new Vector(sv.Offset.X, Math.Max(0, sv.Offset.Y + dy));
    }
    void PadScrollPage(int dir)
    {
        var sv = CurrentScroll(); if (sv == null) return;
        PadScroll(dir * Math.Max(240, sv.Bounds.Height * .8));
    }
    void PadBack()
    {
        if (_openCardMenu is { IsOpen: true } menu)
        {
            menu.Close();
            _openCardMenuOwner?.Focus(NavigationMethod.Directional);
            return;
        }
        if (_sort.IsDropDownOpen) { _sort.IsDropDownOpen = false; return; }
        // O num diálogo = Esc: fecha sem confirmar (destrutivo não dispara).
        if (TopPadDialog() is { } dlg) { dlg.Close(); return; }
        if (_detail.IsVisible) CloseDetail();
        else if (_closeSecondaryPanel?.Invoke() == true) { }
        else if (_closeDiscreetPanels.Any(close => close())) { }
        else if (!string.IsNullOrEmpty(_search.Text)) _search.Text = "";
    }
    void PadSwitchView(int step)
    {
        if (_openCardMenu?.IsOpen == true) return;
        var views = new[] { "lib", "3ds", "apps", "downloads", "pc", "backups" };
        int i = Math.Max(0, Array.IndexOf(views, _view));
        var next = views[(i + step + views.Length) % views.Length];
        (next switch { "3ds" => _nav3ds, "apps" => _navApps, "downloads" => _navDownloads, "pc" => _navPc, "backups" => _navBackups, _ => _navLib })
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        DispatcherTimer.RunOnce(() => MovePadFocus(3), TimeSpan.FromMilliseconds(80));
    }

    // Foco com memória: volta pro card do jogo (ou primeiro da grade).
    void RestoreGridFocus(string gameId = "")
    {
        if (_view != "lib" || _detail.IsVisible) return;
        var id = string.IsNullOrEmpty(gameId) ? _lastFocusedGameId : gameId;
        var card = _grid.Children.OfType<Border>().FirstOrDefault(c => (c.Tag as string) == id)
                   ?? _grid.Children.OfType<Border>().FirstOrDefault();
        if (card == null) return;
        card.Focus(_lastInputPointer ? NavigationMethod.Pointer : NavigationMethod.Directional); card.BringIntoView();
    }
    void FocusSearch()
    {
        if (_openCardMenu?.IsOpen == true) return;
        if (_view != "lib" || _detail.IsVisible)
            _navLib.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        _showSecondary?.Invoke(); // busca mora no menu discreto: revela
        _search.Focus(); _search.SelectAll();
    }
    void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        _lastInputPointer = false;
        // Menu do card aberto manda no teclado (setas/Enter/Esc nativos);
        // atalho global não dispara atrás do menu.
        if (_openCardMenu?.IsOpen == true) return;
        bool inText = e.Source is TextBox;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        // Ctrl+F busca de qualquer lugar; Ctrl+1..6 troca de aba
        // na mesma ordem da lateral.
        if (ctrl && e.Key == Key.F) { FocusSearch(); e.Handled = true; return; }
        if (ctrl && e.Key is >= Key.D1 and <= Key.D6 or >= Key.NumPad1 and <= Key.NumPad6)
        {
            int i = e.Key is >= Key.D1 and <= Key.D6 ? e.Key - Key.D1 : e.Key - Key.NumPad1;
            var nav = new[] { _navLib, _nav3ds, _navApps, _navDownloads, _navPc, _navBackups }[i];
            nav.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            nav.Focus(NavigationMethod.Directional); // foco não fica na tela escondida
            e.Handled = true; return;
        }
        if (e.Key == Key.Escape)
        {
            // Esc fecha na ordem: ficha, painel de filtros, painel ⋯,
            // e só então limpa a busca.
            if (_detail.IsVisible) { CloseDetail(); e.Handled = true; }
            else if (_closeSecondaryPanel?.Invoke() == true) e.Handled = true;
            else if (_closeDiscreetPanels.Any(close => close())) e.Handled = true;
            else if (!string.IsNullOrEmpty(_search.Text)) { _search.Text = ""; e.Handled = true; }
        }
        // F5 respeita campo de texto: digitando, não confere atualização.
        else if (e.Key == Key.F5 && !inText) { _ = CheckUpdates(force: true); _ = CheckLauncherUpdate(); e.Handled = true; }
        // Setas navegam igual ao D-pad (fora de campo de texto/lista).
        else if (!inText && e.Source is not ComboBox && e.Key is Key.Up or Key.Right or Key.Down or Key.Left)
        {
            MovePadFocus(e.Key switch { Key.Up => 1, Key.Right => 2, Key.Down => 3, _ => 4 });
            e.Handled = true;
        }
        // "/" no ABNT2 é a tecla ?/ (AbntC1); com Shift vira "?".
        else if (e.Key == Key.F1 || (!inText && e.Key is Key.OemQuestion or Key.AbntC1 && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        { Toast("Atalhos: setas navegam · Enter joga · Espaço abre a ficha · Ctrl+F ou / busca · Ctrl+1..6 abas · Esc fecha/limpa · F5 confere atualizações · F1 ou ? mostra os atalhos."); e.Handled = true; }
        else if (!inText && e.Key is Key.OemQuestion or Key.AbntC1)
        { FocusSearch(); e.Handled = true; }
    }
    void CloseDetail()
    {
        var backId = _sel?.Id ?? _lastFocusedGameId;
        if (!string.IsNullOrEmpty(backId)) _lastFocusedGameId = backId;
        _sel = null;
        SetCoveredViewsEnabled(true);
        if (!_detail.IsVisible) { RestoreGridFocus(backId); return; }
        if (ReducedMotion) { _detail.IsVisible = false; _detail.Opacity = 1; _detail.RenderTransform = null; RestoreGridFocus(backId); return; }
        _detail.Transitions = Trans(160);
        _detail.Opacity = 0;
        _detail.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translate(12px,0px)");
        var d = _detail;
        DispatcherTimer.RunOnce(() => { if (_sel == null) { d.IsVisible = false; d.Opacity = 1; d.RenderTransform = null; RestoreGridFocus(backId); } }, TimeSpan.FromMilliseconds(170));
    }

    // Arrastar .exe/pasta pra janela: adiciona/configura sozinho.
    // Arrastar .zip de recomp reconhecido: oferece instalar pelo
    // MESMO fluxo seguro do Download (extração validada, save/config
    // preservados, troca em etapas) — numa cópia, o zip original do
    // usuário nunca é apagado. Zip não reconhecido/ambíguo ou arquivo
    // qualquer: aviso claro, nada acontece em silêncio.
    void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.Select(f => f.Path.LocalPath).Where(f => !string.IsNullOrEmpty(f)).ToList();
        if (files == null || files.Count == 0) return;
        int added = 0, configured = 0;
        foreach (var f in files)
        {
            if (Directory.Exists(f))
            {
                var exe = Store.FindExe(f);
                if (exe == null) { Toast($"Pasta sem executável de recomp: {Path.GetFileName(f.TrimEnd(Path.DirectorySeparatorChar))} — nada foi adicionado."); continue; }
                if (AddOrConfigure(Path.GetFileName(f.TrimEnd(Path.DirectorySeparatorChar)), exe, f)) added++; else configured++;
            }
            else if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.GetDirectoryName(f) ?? "";
                var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(f);
                if (AddOrConfigure(name, f, dir)) added++; else configured++;
            }
            else if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var game = RecompInstaller.MatchGameForZipName(Path.GetFileName(f), _games);
                if (game == null)
                    Toast($"Zip não reconhecido ({Path.GetFileName(f)}): não deu pra saber de qual jogo é — nada foi instalado. Baixe pela aba Download ou arraste a pasta/.exe do recomp.");
                else if (_running.ContainsKey(game.Id) || _busyGames.Contains(game.Id) || _selfUpdating)
                    Toast($"{Store.DisplayTitle(game)} está aberto ou ocupado — feche o jogo e arraste o zip de novo.");
                else
                    Toast($"Zip de {Store.DisplayTitle(game)} reconhecido. Instalar em Recomp\\{Store.FolderName(game)} (save e config preservados, seu zip fica intacto)?",
                        "Instalar", () => _ = InstallDroppedZip(game, f));
            }
            else
                Toast($"Arquivo não reconhecido ({Path.GetFileName(f)}): arraste a pasta, o .exe ou o .zip do recomp.");
        }
        if (added + configured > 0)
        {
            Persist(); Refresh(); _ = CheckUpdates(force: true);
            Toast(added > 0 ? $"{added} jogo(s) adicionado(s) pelo arrastar-e-soltar." : "Jogo configurado pelo arrastar-e-soltar.");
            Status("Arraste conferido: biblioteca atualizada.");
        }
    }
    async Task InstallDroppedZip(Game game, string zipPath)
    {
        if (!TryBeginGameOp(game, "instalar o zip")) return;
        string? copy = null;
        try
        {
            Status($"Instalando {Store.DisplayTitle(game)} do zip arrastado…");
            Directory.CreateDirectory(Store.RecompRoot);
            Store.EnsureFreeSpace(Store.RecompRoot, new FileInfo(zipPath).Length * 2, "instalar o zip");
            copy = Path.Combine(Store.RecompRoot, ".dockhub-arrastado-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
            await Task.Run(() => File.Copy(zipPath, copy));
            // InstallFromZipAsync apaga o zip que recebe: recebe a cópia.
            await RecompInstaller.InstallFromZipAsync(game, copy, Store.RecompRoot,
                (stage, _) => Dispatcher.UIThread.Post(() => Status(stage)));
            Persist(); Refresh(); Select(game);
            Toast($"{Store.DisplayTitle(game)} instalado do zip em Recomp\\{Store.FolderName(game)}. Seu zip original ficou intacto.");
            Status($"{Store.DisplayTitle(game)} instalado pelo arrastar-e-soltar.");
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            Toast("Não deu pra instalar o zip: " + Store.FriendlyError(ex));
            Status("Instalação do zip cancelada — instalação anterior intacta.");
        }
        finally
        {
            if (copy != null) try { if (File.Exists(copy)) File.Delete(copy); } catch { }
            EndGameOp(game);
        }
    }
    // true = jogo novo; false = já existia e foi configurado
    bool AddOrConfigure(string name, string exe, string dir)
    {
        var existing = _games.FirstOrDefault(g =>
            string.Equals(g.ExePath, exe, StringComparison.OrdinalIgnoreCase) ||
            Store.Normalize(g.Name) == Store.Normalize(name) ||
            Store.Normalize(g.OriginalName) == Store.Normalize(name) ||
            Store.Normalize(Store.FolderName(g)) == Store.Normalize(name));
        if (existing != null)
        {
            existing.RecompFolderPath = dir;
            if (!File.Exists(existing.ExePath)) existing.ExePath = exe;
            if (string.IsNullOrWhiteSpace(existing.SavePath)) existing.SavePath = Store.FindSaveDir(dir) ?? "";
            // Capa oficial embutida prevalece: pasta do jogo nunca troca.
            if (!Store.RestoreOfficialCover(existing) && string.IsNullOrWhiteSpace(existing.CoverPath))
                existing.CoverPath = Store.FindCover(dir) ?? "";
            Store.RecognizeKnown(existing);
            return false;
        }
        var g = new Game { Name = name, ExePath = exe, RecompFolderPath = dir, SavePath = Store.FindSaveDir(dir) ?? "",
            CoverPath = Store.OfficialCoverFor(name) ?? Store.FindCover(dir) ?? "" };
        Store.RecognizeKnown(g);
        _games.Add(g);
        return true;
    }
    bool Persist()
    {
        // Nenhum caminho (adicionar, arrastar, editar, reconhecer) grava
        // duplicado: funde antes de salvar, mantendo o com tempo jogado.
        if (Store.DedupeGames(_games) > 0 && _sel != null && !_games.Contains(_sel))
            _sel = _games.FirstOrDefault(g => Store.Normalize(g.Name) == Store.Normalize(_sel.Name));
        try { Store.Save(_games); return true; }
        catch (Exception ex)
        {
            Program.LogError(ex);
            WarnSaveFailed("a biblioteca");
            return false;
        }
    }
    bool SaveCfg()
    {
        if (Store.SaveSettings(_cfg)) return true;
        WarnSaveFailed("as configurações");
        return false;
    }
    void WarnSaveFailed(string what)
    {
        // Falha ao gravar nunca finge que salvou (aviso no máximo 1x/min).
        if (DateTime.Now - _lastSaveWarn < TimeSpan.FromMinutes(1)) return;
        _lastSaveWarn = DateTime.Now;
        Toast($"Não deu pra gravar {what} — confira o espaço/permissão da pasta Dados.");
        Status($"Erro ao gravar {what}. Detalhes em Dados\\erro.log.");
    }
    void SaveWindowState()
    {
        _cfg.WindowMaximized = true; // sempre abre maximizado, mesmo se desmaximizar na sessão
        if (WindowState == WindowState.Normal)
        {
            _cfg.WindowWidth = Width; _cfg.WindowHeight = Height;
            _cfg.WindowX = Position.X; _cfg.WindowY = Position.Y;
        }
    }
    // Trava única por jogo: backup/restaurar/apagar/exportar/reescanear
    // nunca rodam em paralelo no mesmo save, nem com jogo aberto ou
    // auto-atualização em andamento. Marcar antes da confirmação.
    bool TryBeginGameOp(Game g, string action)
    {
        if (_selfUpdating) { Toast("Atualização do DockHub em andamento — espere ele reabrir."); return false; }
        if (_running.ContainsKey(g.Id) || _starting.Contains(g.Id))
        { Toast($"{Store.DisplayTitle(g)} está aberto — feche o jogo antes de {action}."); return false; }
        if (!_busyGames.Add(g.Id))
        { Toast($"Já tem uma operação em andamento em {Store.DisplayTitle(g)}."); return false; }
        return true;
    }
    void EndGameOp(Game g) => _busyGames.Remove(g.Id);
    // Foco/controle não alcança o que está atrás da ficha.
    void SetCoveredViewsEnabled(bool enabled)
    {
        foreach (var v in new Control?[] { _libView, _dsView, _appsView, _downloadsView, _pcView, _backupsView })
            if (v != null) v.IsEnabled = enabled;
    }
    void Status(string s)
    {
        // Pílula discreta no canto inferior esquerdo: o estado
        // aparece, atualiza no lugar (progresso não empilha) e some
        // sozinho. Antes o texto ia pra um controle fora da tela.
        if (_statusPill == null) { _status.Text = s; return; }
        _status.Text = s;
        _statusPill.IsVisible = true;
        _statusPill.Transitions = Trans(180);
        Dispatcher.UIThread.Post(() => _statusPill.Opacity = 1, DispatcherPriority.Render);
        _statusTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _statusTimer.Stop();
        _statusTimer.Tick -= StatusTick; _statusTimer.Tick += StatusTick;
        _statusTimer.Start();
        void StatusTick(object? _, EventArgs __)
        {
            _statusTimer!.Stop();
            _statusPill.Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            { if (_statusPill.Opacity == 0) _statusPill.IsVisible = false; },
                TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 190));
        }
    }
    // Remontar página (Download/Backups) sem jogar a rolagem pro topo
    // nem perder o foco de teclado/controle: os dois voltam pra tela
    // nova depois do layout (Loaded, com a extensão já medida).
    void ReplacePreservingScroll(ScrollViewer view, Func<Control> build)
    {
        var offset = view.Offset;
        var focus = CaptureFocus(view);
        view.Content = build();
        Dispatcher.UIThread.Post(() =>
        {
            view.Offset = offset;
            RestoreFocus(view, focus);
        }, DispatcherPriority.Loaded);
    }

    void Toast(string msg, string? actionLabel = null, Action? action = null)
    {
        // Mesmo aviso repetido não empilha: o que já está na tela
        // continua valendo (ex.: conferir atualização várias vezes).
        if (_toasts.Children.OfType<Border>().Any(b => b.Tag as string == msg)) return;
        var row = new DockPanel();
        Button? actionBtn = null;
        if (actionLabel != null && action != null)
        {
            var b = Btn(actionLabel, Accent, Brushes.Black); b.MinHeight = 34;
            b.Focusable = false; // toast fora da navegação do D-pad/Tab: ação é pelo R3 ou mouse
            DockPanel.SetDock(b, Dock.Right); b.Margin = new Thickness(12, 0, 0, 0); row.Children.Add(b);
            actionBtn = b;
        }
        row.Children.Add(new TextBlock { Text = msg, Foreground = Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380 });
        var box = new Border
        {
            Background = Panel2, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 11),
            BorderBrush = Hairline, BorderThickness = new Thickness(1), Child = row, Tag = msg,
            BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#66000000"), Blur = 18 })
        };
        var close = new Button { Content = "✕", Width = 32, Height = 32, Background = Brushes.Transparent,
            Foreground = Muted, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1.5), Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand) };
        close.Focusable = false; // idem: fechar aviso é mouse ou ele some sozinho
        ToolTip.SetTip(close, "Fechar aviso");
        Avalonia.Automation.AutomationProperties.SetName(close, "Fechar aviso");
        DockPanel.SetDock(close, Dock.Right); close.Margin = new Thickness(8, 0, 0, 0); row.Children.Add(close);
        while (_toasts.Children.Count >= 4) _toasts.Children.RemoveAt(0);
        _toasts.Children.Add(box);
        // Entra leve da direita desvanecendo; sai do mesmo jeito
        // (nunca some de corte seco). Hover pausa a contagem.
        AnimateIn(box, 16, 0, 220);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        bool dismissed = false;
        Action? mine = null;
        if (action != null) { mine = () => { Dismiss(); action(); }; _toastAction = mine; }
        void Dismiss()
        {
            if (dismissed) return; dismissed = true; timer.Stop();
            if (mine != null && ReferenceEquals(_toastAction, mine)) _toastAction = null;
            if (ReducedMotion) { _toasts.Children.Remove(box); return; }
            box.Transitions = Trans(180);
            box.Opacity = 0;
            box.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translate(16px,0px)");
            DispatcherTimer.RunOnce(() => _toasts.Children.Remove(box), TimeSpan.FromMilliseconds(190));
        }
        close.Click += (_, _) => Dismiss();
        if (actionBtn != null && action != null)
            actionBtn.Click += (_, _) => { Dismiss(); action(); };
        timer.Tick += (_, _) => Dismiss();
        box.PointerEntered += (_, _) => timer.Stop();
        box.PointerExited += (_, _) => { if (!dismissed) { timer.Interval = TimeSpan.FromSeconds(3); timer.Start(); } };
        timer.Start();
    }

    // Botão único do app: pílula escura, borda hairline, altura e
    // padding iguais. Ação principal (Accent/Green) NÃO preenche de
    // cor: fundo escuro, texto claro e a cor só na borda — azul
    // é detalhe, não bloco.
    Button Btn(string text, IBrush bg, IBrush fg)
    {
        var b = new Button
        {
            Content = text,
            Background = ReferenceEquals(bg, Accent) || ReferenceEquals(bg, Green) ? PillDark : bg,
            Foreground = ReferenceEquals(bg, Accent) || ReferenceEquals(bg, Green) ? Text : fg,
            MinHeight = 40,
            Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(999),
            BorderBrush = ReferenceEquals(bg, Panel2) || ReferenceEquals(bg, Panel) ? Hairline
                : ReferenceEquals(bg, Accent) ? AccentSoft : bg,
            BorderThickness = new Thickness(1),
            FontWeight = FontWeight.SemiBold, FontSize = 13.5,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        WireFocusRing(b);
        return b;
    }

    // Anel de foco azul Windows 11 só pra teclado/controle: a borda
    // local de cada botão vencia o estilo :focus e o foco ficava
    // invisível. Clique de mouse não acende (nem fica preso); ao
    // sair, a borda de estado volta como estava.
    void WireFocusRing(Avalonia.Controls.Primitives.TemplatedControl c)
    {
        IBrush? prevBrush = null; Thickness prevThickness = default; bool ringOn = false;
        void Apply()
        {
            if (ringOn && ReferenceEquals(c.BorderBrush, Accent)) return;
            prevBrush = c.BorderBrush; prevThickness = c.BorderThickness;
            c.BorderBrush = Accent;
            if (c.BorderThickness.Left == 0 && c.BorderThickness.Top == 0
                && c.BorderThickness.Right == 0 && c.BorderThickness.Bottom == 0)
                c.BorderThickness = new Thickness(1.5);
            ringOn = true;
        }
        c.GotFocus += (_, e) =>
        { if (ShowFocusVisual(e.NavigationMethod, _lastInputPointer)) Apply(); };
        c.LostFocus += (_, _) =>
        {
            if (ringOn && ReferenceEquals(c.BorderBrush, Accent))
            { c.BorderBrush = prevBrush; c.BorderThickness = prevThickness; }
            ringOn = false;
        };
        // Ativar repinta o estado (aba/filtro/lateral) por cima do
        // anel: reaplica se o foco de teclado/controle continua aqui.
        if (c is Button b) b.Click += (_, _) => Dispatcher.UIThread.Post(() =>
        { if (b.IsFocused && !_lastInputPointer) Apply(); }, DispatcherPriority.Background);
    }

    // Botão discreto ⋯: esconde controles secundários (pastas,
    // conferir, exportar) fora da tela limpa; clique revela/esconde.
    // O alvo nasce escondido — só o essencial fica na tela.
    Button DiscreetToggle(Control target, string tip)
    {
        target.IsVisible = false;
        var b = Btn("", Panel2, Muted);
        var dots = new Avalonia.Controls.Shapes.Path {
            Data = Geometry.Parse("M5 12h.01 M12 12h.01 M19 12h.01"), Stroke = Muted,
            StrokeThickness = 3.2, StrokeLineCap = PenLineCap.Round,
            Width = 24, Height = 24, IsHitTestVisible = false };
        b.Content = new Viewbox { Width = 18, Height = 18, Child = dots };
        b.Width = 38; b.MinHeight = 38; b.Padding = new Thickness(0);
        b.CornerRadius = new CornerRadius(19);
        b.VerticalAlignment = VerticalAlignment.Top;
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        void SetOpen(bool open)
        {
            target.IsVisible = open;
            b.Foreground = open ? Text : Muted;
            dots.Stroke = open ? Accent : Muted;
            b.BorderBrush = open ? AccentSoft : Hairline;
        }
        b.Click += (_, _) => SetOpen(!target.IsVisible);
        Func<bool> closer = () =>
        {
            if (!target.IsVisible || !b.IsEffectivelyVisible) return false;
            SetOpen(false);
            b.Focus(NavigationMethod.Directional);
            return true;
        };
        _closeDiscreetPanels.Add(closer);
        b.DetachedFromVisualTree += (_, _) => _closeDiscreetPanels.Remove(closer);
        return b;
    }

    // Voltar (ficha do jogo e Meu PC): só seta, sem texto. Círculo de
    // vidro escuro com anel em degradê na cor de destaque, chevron fino
    // centrado no olho, sombra suave; no hover/foco o círculo preenche
    // com a cor, a seta vira escura e desliza 2px pra esquerda.
    Button BackButton(IBrush accentBrush)
    {
        var accent = (accentBrush as SolidColorBrush)?.Color ?? Color.Parse("#4cc2ff");
        var glass = new SolidColorBrush(Color.Parse("#66000000"));
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 27.5 13.5 L 17.5 24 L 27.5 34.5"),
            Stroke = new SolidColorBrush(accent), StrokeThickness = 3.6,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 48, Height = 48, IsHitTestVisible = false,
            Transitions = Trans(160),
        };
        var b = new Button
        {
            Content = chevron, Width = 48, Height = 48, CornerRadius = new CornerRadius(24),
            Background = glass, Padding = new Thickness(0),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(230, accent.R, accent.G, accent.B), 0),
                    new GradientStop(Color.FromArgb(90, accent.R, accent.G, accent.B), .55),
                    new GradientStop(Color.FromArgb(200, 255, 255, 255), 1),
                }
            },
            BorderThickness = new Thickness(1.4),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Effect = new Avalonia.Media.DropShadowEffect { Color = Color.Parse("#73000000"), BlurRadius = 14, OffsetY = 4 },
            Transitions = Trans(160),
        };
        Avalonia.Automation.AutomationProperties.SetName(b, "Voltar");
        ToolTip.SetTip(b, "Voltar");
        void Paint(bool on)
        {
            b.Background = on ? new SolidColorBrush(accent) : glass;
            chevron.Stroke = on ? new SolidColorBrush(Color.Parse("#191c20")) : new SolidColorBrush(accent);
            chevron.RenderTransform = ReducedMotion || !on ? null
                : Avalonia.Media.Transformation.TransformOperations.Parse("translateX(-2px)");
            b.RenderTransform = ReducedMotion || !on ? null
                : Avalonia.Media.Transformation.TransformOperations.Parse("scale(1.06)");
        }
        b.PointerEntered += (_, _) => Paint(true);
        b.PointerExited += (_, _) => { if (!b.IsFocused || _lastInputPointer) Paint(false); };
        b.GotFocus += (_, e) => Paint(ShowFocusVisual(e.NavigationMethod, _lastInputPointer) || b.IsPointerOver);
        b.LostFocus += (_, _) => Paint(false);
        return b;
    }

    static string CacheKey(Game g)
    {
        var cover = Store.EffectiveCover(g);
        if (cover.StartsWith("asset:")) return cover;
        try { var fi = new FileInfo(cover); return $"{cover}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"; }
        catch { return cover; }
    }
    // Capa decodificada no tamanho do card (faixa por largura ×
    // escala × hover, ver Store.CoverBucketWidth), cache LRU com
    // teto e decodificação deduplicada. Faixa maior já em cache
    // serve pra card menor sem decodificar outra vez; animação do
    // hover continua a mesma (scale 1,02), só a imagem tem folga
    // pra não borrar ao crescer.
    Bitmap? TryCachedCover(string baseKey, int bucket)
    {
        lock (_cacheLock)
        {
            string? bestKey = null; int bestBucket = int.MaxValue;
            foreach (var kv in _coverCache)
            {
                var sep = kv.Key.LastIndexOf('|');
                if (sep < 0 || kv.Key[..sep] != baseKey) continue;
                if (int.TryParse(kv.Key[(sep + 1)..], out var b) && b >= bucket && b < bestBucket)
                { bestKey = kv.Key; bestBucket = b; }
            }
            if (bestKey == null) return null;
            var bmp = _coverCache[bestKey];
            _coverCache.Remove(bestKey); _coverCache[bestKey] = bmp; // LRU
            return bmp;
        }
    }
    Bitmap? Cover(Game g, double dipWidth = 240)
    {
        var baseKey = CacheKey(g);
        int bucket = Store.CoverBucketWidth(dipWidth, RenderScaling);
        if (TryCachedCover(baseKey, bucket) is { } cached) return cached;
        var key = baseKey + "|" + bucket;
        Lazy<Bitmap?> lazy;
        lock (_cacheLock)
        {
            if (!_coverLoading.TryGetValue(key, out lazy!))
            {
                lazy = new Lazy<Bitmap?>(() => DecodeCover(g, key, bucket));
                _coverLoading[key] = lazy;
            }
        }
        var bmp = lazy.Value; // decodificações iguais compartilham uma só
        lock (_cacheLock) _coverLoading.Remove(key);
        return bmp;
    }
    Bitmap? DecodeCover(Game g, string key, int bucket)
    {
        try
        {
            Bitmap? bmp = null;
            var cover = Store.EffectiveCover(g);
            if (cover.StartsWith("asset:"))
                bmp = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri($"avares://DockHub/Assets/{cover[6..]}")), bucket);
            else if (File.Exists(cover))
            {
                using var fs = File.OpenRead(cover);
                bmp = Bitmap.DecodeToWidth(fs, bucket);
            }
            if (bmp == null && Store.OfficialCoverFor(g.Name, g.OriginalName) is { } official && official != cover)
                bmp = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri($"avares://DockHub/Assets/{official[6..]}")), bucket);
            if (bmp != null) lock (_cacheLock)
            {
                _coverCache[key] = bmp;
                while (_coverCache.Count > 32) _coverCache.Remove(_coverCache.Keys.First());
            }
            return bmp;
        }
        catch { return null; }
    }
    // Sem capa: placeholder bonito com iniciais, nunca retângulo vazio.
    // Dimensões da capa pelo formato escolhido, sempre sem deformar
    // (Stretch.Uniform sobre fundo degradê tingido do jogo).
    (int W,int H) CoverSize()
    {
        int cw = Math.Clamp(_cfg.GridSize, 140, 280);
        return (cw, cw * 3 / 2); // pôster 2:3 fixo
    }
    static IBrush GameGradient(Game g)
    {
        int h = 0; foreach (var c in g.Name) h = h * 31 + c;
        var hues = new[]{("#141a21","#0d1117"),("#12181f","#10151c"),("#151c26","#0e141c"),("#11161d","#0c1016"),("#16202b","#0f161f")};
        var (a,b) = hues[((h % hues.Length) + hues.Length) % hues.Length];
        return new LinearGradientBrush { StartPoint=new RelativePoint(0,0,RelativeUnit.Relative), EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
            GradientStops={ new GradientStop(Color.Parse(a),0), new GradientStop(Color.Parse(b),1) } };
    }

    // Imagem com ponto focal: preenche o espaço sem deformar e corta
    // em volta do personagem/título, não no meio cego da capa.
    // Era isso que cortava a cabeça do Link no banner largo (só as
    // pernas apareciam) e desalinhava capa paisagem/quadrada.
    sealed class FocalImage : Control
    {
        public Bitmap? Source;
        public double FocalX = .5, FocalY = .38;
        public FocalImage() { IsHitTestVisible = false; RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality); }
        public override void Render(DrawingContext ctx)
        {
            base.Render(ctx);
            if (Source == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            double sw = Source.PixelSize.Width, sh = Source.PixelSize.Height;
            if (sw <= 0 || sh <= 0) return;
            double destRatio = Bounds.Width / Bounds.Height, srcRatio = sw / sh;
            double cw, ch;
            if (srcRatio > destRatio) { ch = sh; cw = sh * destRatio; }
            else { cw = sw; ch = sw / destRatio; }
            double x = Math.Clamp(FocalX * sw - cw / 2, 0, Math.Max(0, sw - cw));
            double y = Math.Clamp(FocalY * sh - ch / 2, 0, Math.Max(0, sh - ch));
            ctx.DrawImage(Source, new Rect(x, y, cw, ch), new Rect(0, 0, Bounds.Width, Bounds.Height));
        }
    }

    // Feixe contido passando em volta do card: um ponto de luz
    // na cor do jogo percorre a borda arredondada com rastro curto,
    // só no card sob o mouse/foco. Sem luz atrás do mouse.
    sealed class BeamOverlay : Control
    {
        public double Phase = .12;
        public Color BeamColor = Color.Parse("#4cc2ff"); // cor do jogo do card
        public double Radius = 8;
        public BeamOverlay() { IsHitTestVisible = false; IsVisible = false; }
        public override void Render(DrawingContext ctx)
        {
            base.Render(ctx);
            double w = Bounds.Width, h = Bounds.Height;
            if (w < 8 || h < 8) return;
            double r = Math.Min(Radius, Math.Min(w, h) / 2), inset = 1.1;
            // Amostra o perímetro do retângulo arredondado.
            var pts = new List<Point>();
            void Line(Point a, Point b)
            {
                double len = Math.Sqrt(Math.Pow(b.X-a.X,2)+Math.Pow(b.Y-a.Y,2));
                int n = Math.Max(1, (int)(len / 5));
                for (int i = 0; i < n; i++) pts.Add(new Point(a.X + (b.X-a.X)*i/n, a.Y + (b.Y-a.Y)*i/n));
            }
            void Arc(double cx, double cy, double a0)
            {
                int n = Math.Max(3, (int)(r / 2));
                for (int i = 0; i < n; i++)
                {
                    double a = a0 + (Math.PI/2) * i / n;
                    pts.Add(new Point(cx + r*Math.Cos(a), cy + r*Math.Sin(a)));
                }
            }
            Line(new Point(inset+r, inset), new Point(w-inset-r, inset));
            Arc(w-inset-r, inset+r, -Math.PI/2);
            Line(new Point(w-inset, inset+r), new Point(w-inset, h-inset-r));
            Arc(w-inset-r, h-inset-r, 0);
            Line(new Point(w-inset-r, h-inset), new Point(inset+r, h-inset));
            Arc(inset+r, h-inset-r, Math.PI/2);
            Line(new Point(inset, h-inset-r), new Point(inset, inset+r));
            Arc(inset+r, inset+r, Math.PI);
            // Feixe na cor do jogo: cabeça clara, rastro na cor cheia.
            var head = Color.FromRgb((byte)Math.Min(255, BeamColor.R + 90), (byte)Math.Min(255, BeamColor.G + 90), (byte)Math.Min(255, BeamColor.B + 90));
            var tail = BeamColor;
            for (int i = 0; i < pts.Count; i++)
            {
                double t = (double)i / pts.Count;
                double d = Phase - t; d -= Math.Floor(d); // distância atrás da cabeça
                if (d > .30) continue;                    // rastro curto, contido
                double a = Math.Pow(1 - d / .30, 1.6);
                var c = Color.FromArgb((byte)(235*a),
                    (byte)(head.R + (tail.R-head.R)*(d/.30)),
                    (byte)(head.G + (tail.G-head.G)*(d/.30)),
                    (byte)(head.B + (tail.B-head.B)*(d/.30)));
                var pen = new Pen(new SolidColorBrush(c), 2) { LineCap = PenLineCap.Round };
                ctx.DrawLine(pen, pts[i], pts[(i+1) % pts.Count]);
            }
        }
    }

    // Ponto focal de cada capa conhecida (personagem/título), conferido
    // capa a capa; capa do usuário usa o terço superior, onde a cabeça
    // costuma ficar.
    static (double X, double Y) Focal(Game g)
    {
        var key = (g.CoverPath + " " + g.Name).ToLowerInvariant();
        if (key.Contains("savage") || key.Contains("breath")) return (.5, .27);   // Link inteiro no topo
        if (key.Contains("totk") || key.Contains("tears")) return (.60, .24);     // Link na pedra, direita
        if (key.Contains("bloodborne")) return (.5, .52);                          // caçador + título
        if (key.Contains("donkey")) return (.5, .40);                              // rosto do DK
        if (key.Contains("longshot") || key.Contains("ocarina")) return (.5, .42); // capa remake Switch 2: logo Zelda no topo, Link criança na floresta
        if (key.Contains("mkw") || key.Contains("mario kart")) return (.5, .55);  // Mario no kart
        if (key.Contains("odyssey")) return (.55, .34);                            // Mario + Cappy
        return (.5, .36);
    }
    static FocalImage FocalImg(Game g, Bitmap bmp)
    {
        var (fx, fy) = Focal(g);
        return new FocalImage { Source = bmp, FocalX = fx, FocalY = fy };
    }

    // Hero largo HD próprio de cada jogo conhecido (1920px, arte oficial
    // de divulgação): o banner da ficha não sai mais da capa vertical
    // 600x900 esticada/cortada em 76% — corta pouco e fica nítido.
    static string? HeroAsset(Game g)
    {
        var key = (g.CoverPath + " " + g.Name + " " + g.OriginalName).ToLowerInvariant();
        if (key.Contains("donkey")) return "donkey-kong-hero.jpg";
        if (key.Contains("odyssey")) return "super-odyssey-hero.jpg";
        if (key.Contains("savage") || key.Contains("breath")) return "savage-wind-hero.jpg";
        if (key.Contains("totk") || key.Contains("tears")) return "totk-hero.jpg";
        if (key.Contains("mkw") || key.Contains("mario kart")) return "mkw-hero.jpg";
        if (key.Contains("bloodborne")) return "bloodborne-hero.jpg";
        if (key.Contains("longshot") || key.Contains("ocarina")) return "longshot-hero.jpg";
        return null;
    }
    Bitmap? Hero(Game g)
    {
        var asset = HeroAsset(g);
        if (asset == null) return Cover(g, Math.Max(240, Bounds.Width));
        int bucket = Store.HeroBucketWidth(Bounds.Width > 0 ? Bounds.Width : 1600, RenderScaling);
        var key = asset + "|" + bucket;
        Lazy<Bitmap?> lazy;
        lock (_cacheLock)
        {
            // Faixa maior em cache serve pra janela menor.
            string? bestKey = null; int bestBucket = int.MaxValue;
            foreach (var kv in _heroCache)
            {
                var sep = kv.Key.LastIndexOf('|');
                if (sep < 0 || kv.Key[..sep] != asset) continue;
                if (int.TryParse(kv.Key[(sep + 1)..], out var b) && b >= bucket && b < bestBucket)
                { bestKey = kv.Key; bestBucket = b; }
            }
            if (bestKey != null)
            {
                var cached = _heroCache[bestKey];
                _heroCache.Remove(bestKey); _heroCache[bestKey] = cached;
                return cached;
            }
            if (!_heroLoading.TryGetValue(key, out lazy!))
            {
                lazy = new Lazy<Bitmap?>(() =>
                {
                    try
                    {
                        var bmp = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri($"avares://DockHub/Assets/{asset}")), bucket);
                        lock (_cacheLock)
                        {
                            _heroCache[key] = bmp;
                            while (_heroCache.Count > 3) _heroCache.Remove(_heroCache.Keys.First());
                        }
                        return bmp;
                    }
                    catch { return Cover(g, Math.Max(240, Bounds.Width)); }
                });
                _heroLoading[key] = lazy;
            }
        }
        var result = lazy.Value;
        lock (_cacheLock) _heroLoading.Remove(key);
        return result;
    }
    // Arte do fundo ambiente: hero em 960px (desfocado, não precisa
    // de 1600), cache próprio pré-carregado — hover sem piscada.
    Bitmap? AmbientBitmap(Game g)
    {
        var asset = HeroAsset(g);
        var key = asset ?? CacheKey(g);
        Lazy<Bitmap?> lazy;
        lock (_cacheLock)
        {
            if (_ambientCache.TryGetValue(key, out var cached)) return cached;
            if (!_ambientLoading.TryGetValue(key, out lazy!))
            {
                lazy = new Lazy<Bitmap?>(() =>
                {
                    try
                    {
                        Bitmap? bmp = asset != null
                            ? Bitmap.DecodeToWidth(AssetLoader.Open(new Uri($"avares://DockHub/Assets/{asset}")), 960)
                            : Cover(g, 480);
                        if (bmp != null) lock (_cacheLock)
                        {
                            _ambientCache[key] = bmp;
                            while (_ambientCache.Count > 8) _ambientCache.Remove(_ambientCache.Keys.First());
                        }
                        return bmp;
                    }
                    catch { return null; }
                });
                _ambientLoading[key] = lazy;
            }
        }
        var result = lazy.Value;
        lock (_cacheLock) _ambientLoading.Remove(key);
        return result;
    }
    // Ponto focal do hero largo (personagem), conferido arte a arte.
    static (double X, double Y) HeroFocal(Game g)
    {
        var key = (g.CoverPath + " " + g.Name).ToLowerInvariant();
        if (key.Contains("donkey")) return (.42, .48);
        if (key.Contains("odyssey")) return (.55, .45);
        if (key.Contains("savage") || key.Contains("breath")) return (.68, .42);
        if (key.Contains("totk") || key.Contains("tears")) return (.38, .45);
        if (key.Contains("mkw") || key.Contains("mario kart")) return (.62, .50);
        if (key.Contains("bloodborne")) return (.50, .42);
        if (key.Contains("longshot") || key.Contains("ocarina")) return (.68, .45); // Link à direita no hero remake
        return Focal(g);
    }
    static FocalImage HeroImg(Game g, Bitmap bmp)
    {
        var (fx, fy) = HeroFocal(g);
        return new FocalImage { Source = bmp, FocalX = fx, FocalY = fy };
    }
    // Eyebrow console · gênero da ficha, por jogo conhecido.
    static string Eyebrow(Game g)
    {
        var key = (g.CoverPath + " " + g.Name).ToLowerInvariant();
        if (key.Contains("donkey")) return "NINTENDO SWITCH 2 · PLATAFORMA 3D";
        if (key.Contains("odyssey")) return "NINTENDO SWITCH · PLATAFORMA 3D";
        if (key.Contains("savage") || key.Contains("breath")) return "NINTENDO SWITCH · MUNDO ABERTO";
        if (key.Contains("totk") || key.Contains("tears")) return "NINTENDO SWITCH · MUNDO ABERTO";
        if (key.Contains("mkw") || key.Contains("mario kart")) return "NINTENDO SWITCH 2 · CORRIDA";
        if (key.Contains("bloodborne")) return "PLAYSTATION 4 · AÇÃO / RPG";
        if (key.Contains("longshot") || key.Contains("ocarina")) return "NINTENDO SWITCH 2 · AVENTURA";
        return "RECOMP";
    }


    // Cor de destaque de cada jogo (seta de voltar e detalhes da ficha).
    static IBrush GameAccent(Game g)
    {
        var key = (g.CoverPath + " " + g.Name + " " + g.OriginalName).ToLowerInvariant();
        if (key.Contains("donkey")) return new SolidColorBrush(Color.Parse("#c9a86a"));
        if (key.Contains("odyssey")) return new SolidColorBrush(Color.Parse("#c97b6b"));
        if (key.Contains("savage") || key.Contains("breath")) return new SolidColorBrush(Color.Parse("#8fa998"));
        if (key.Contains("totk") || key.Contains("tears")) return new SolidColorBrush(Color.Parse("#8aa3b0"));
        if (key.Contains("mkw") || key.Contains("mario kart")) return new SolidColorBrush(Color.Parse("#c98a5e"));
        if (key.Contains("bloodborne")) return new SolidColorBrush(Color.Parse("#b05a52"));
        if (key.Contains("longshot") || key.Contains("ocarina")) return new SolidColorBrush(Color.Parse("#a9b47c"));
        return Accent;
    }

    Bitmap? AssetBitmap(string name, int width)
    {
        var key = name + "|" + width;
        lock (_cacheLock) if (_assetCache.TryGetValue(key, out var hit)) return hit;
        try
        {
            var bmp = Bitmap.DecodeToWidth(AssetLoader.Open(new Uri($"avares://DockHub/Assets/{name}")), width);
            lock (_cacheLock)
            {
                _assetCache[key] = bmp;
                while (_assetCache.Count > 24) _assetCache.Remove(_assetCache.Keys.First());
            }
            return bmp;
        }
        catch { return null; }
    }
    Control CoverControl(Game g, double w, double h)
    {
        // Só cache entra síncrono; capa nova decodifica fora da UI.
        // A largura real do card manda na faixa decodificada.
        var bmp = TryCachedCover(CacheKey(g), Store.CoverBucketWidth(w, RenderScaling));
        if (bmp != null)
        {
            var fi = FocalImg(g, bmp); fi.Width = w; fi.Height = h;
            return new Border { Width=w, Height=h, Background=GameGradient(g), Child=fi };
        }
        if (!string.IsNullOrWhiteSpace(Store.EffectiveCover(g)))
        {
            // Decodifica fora da UI: placeholder entra na hora e a capa
            // troca com fade quando ficar pronta — grade nunca trava.
            var holder = new Grid { Width = w, Height = h, Background = GameGradient(g), Children = { Placeholder(g, w, h) } };
            _ = Task.Run(() =>
            {
                var loaded = Cover(g, w);
                if (loaded != null)
                    Dispatcher.UIThread.Post(() =>
                    {
                        var img = FocalImg(g, loaded); img.Width = w; img.Height = h; img.Opacity = 0;
                        holder.Children.Add(img);
                        FadeIn(img, 200);
                    });
            });
            return holder;
        }
        return Placeholder(g, w, h);
    }
    Control Placeholder(Game g, double w, double h)
    {
        var initials = string.Join("", g.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(x => char.ToUpperInvariant(x[0])));
        return new Border
        {
            Width = w, Height = h,
            Background = GameGradient(g),
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Children = {
                new TextBlock { Text = initials, FontSize = w * .34, FontWeight = FontWeight.SemiBold, Foreground = Accent, TextAlignment = TextAlignment.Center },
                new TextBlock { Text = Store.DisplayTitle(g), FontSize = 12, Foreground = Muted, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Width = w - 20 } } }
        };
    }

    // Hover no card: fundo da biblioteca acompanha suave a arte/cor
    // do jogo sob o mouse (hero desfocado + véu navy, crossfade entre
    // duas camadas); ao sair, volta ao fundo normal. Sem travar a UI:
    // hero fora do cache decodifica em segundo plano.
    void AmbientHover(Game g)
    {
        if (_showApps || _detail.IsVisible || _ambientGame == g.Id) return;
        _ambientGame = g.Id;
        int token = ++_ambientToken;
        void Apply(Bitmap? bmp)
        {
            if (bmp == null || token != _ambientToken || _showApps || _detail.IsVisible) return;
            _ambient.IsVisible = true;
            // Crossfade sem piscada: a camada nova entra OPACA por cima
            // da antiga (que continua visível embaixo); a antiga só sai
            // depois que a nova assentou. Nada de mergulho de brilho.
            var incoming = _ambientLayers.FirstOrDefault(l => !ReferenceEquals(l, _ambientTop)) ?? _ambientLayers[0];
            var outgoing = _ambientTop;
            var (fx, fy) = HeroFocal(g);
            incoming.Source = bmp; incoming.FocalX = fx; incoming.FocalY = fy;
            incoming.IsVisible = true;
            incoming.InvalidateVisual();
            // Nova por cima da antiga, véu sempre por cima das duas.
            _ambient.Children.Remove(incoming);
            _ambient.Children.Insert(Math.Max(0, _ambient.Children.Count - 1), incoming);
            incoming.Opacity = 0;
            // Um frame parado em 0 pra transição nascer do zero —
            // postar no mesmo frame fundia os dois valores e o fundo
            // trocava seco em vez de deslizar.
            DispatcherTimer.RunOnce(() =>
            {
                if (token != _ambientToken) return;
                incoming.Opacity = 1;
                _ambientTop = incoming;
                if (outgoing != null && !ReferenceEquals(outgoing, incoming))
                    DispatcherTimer.RunOnce(() =>
                    {
                        if (ReferenceEquals(_ambientTop, outgoing)) return;
                        outgoing.Opacity = 0; outgoing.IsVisible = false; outgoing.Source = null;
                    }, TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 700));
            }, TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 32));
        }
        Bitmap? cached = null;
        lock (_cacheLock) _ambientCache.TryGetValue(HeroAsset(g) ?? CacheKey(g), out cached);
        if (cached != null) Apply(cached);
        else _ = Task.Run(() => { var l = AmbientBitmap(g); if (l != null) Dispatcher.UIThread.Post(() => Apply(l)); });
    }
    void AmbientClear(Game g)
    {
        if (_ambientGame != g.Id) return;
        _ambientGame = "";
        int token = ++_ambientToken;
        // Espera curta: passar de um card pro vizinho não pisca o fundo.
        DispatcherTimer.RunOnce(() =>
        {
            if (token != _ambientToken || _ambientGame != "") return;
            foreach (var layer in _ambientLayers) layer.Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            {
                if (_ambientGame != "") return;
                foreach (var layer in _ambientLayers) { layer.IsVisible = false; layer.Source = null; }
                _ambientTop = null;
                _ambient.IsVisible = false; // volta ao fundo padrão, sem capa
            }, TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 700));
        }, TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 160));
    }
    void AmbientOff()
    {
        _ambientGame = ""; _ambientToken++;
        foreach (var layer in _ambientLayers) { layer.Opacity = 0; layer.Source = null; layer.IsVisible = false; }
        _ambientTop = null;
        _ambient.IsVisible = false;
    }

    void Refresh(bool animate = false, bool preserveScroll = true)
    {
        // Foco com memória: se o foco estava num card, ele volta pro
        // mesmo jogo depois de reconstruir (sem roubar foco da busca).
        // Rolagem também fica onde estava (busca/filtro novos voltam
        // pro topo de propósito, via preserveScroll: false).
        var focusedBefore = FocusManager?.GetFocusedElement() as Control;
        bool focusWasInGrid = focusedBefore != null && _grid.Children.Contains(focusedBefore);
        string focusGameId = focusWasInGrid ? (focusedBefore!.Tag as string ?? _lastFocusedGameId) : "";
        var libOffset = preserveScroll && _libView != null ? _libView.Offset : default;
        _grid.Children.Clear();
        var q = Store.Normalize((_search.Text ?? "").Trim());
        bool PassFilter(Game g) => _cfg.Filter switch
        {
            "instalados" => File.Exists(g.ExePath),
            "atualizacao" => g.HasUpdate,
            _ => true,
        };
        var visible = Store.SortGames(_games.Where(g =>
            (q == "" || Store.Normalize(g.Name).Contains(q) || Store.Normalize(g.OriginalName).Contains(q)) &&
            PassFilter(g)), _cfg.Sort);
        _paintSecondary?.Invoke();
        foreach (var (key, b) in _filterBtns)
        {
            bool active = _cfg.Filter == key;
            b.Background = active ? PillDark : Panel;
            b.Foreground = active ? Text : Muted;
            b.BorderBrush = active ? AccentSoft : Hairline;
        }
        RefreshSidebar();
        var (cw, ch) = CoverSize();
        _grid.ItemWidth = cw + 24; _grid.ItemHeight = ch + 24; // gap 24, sem sobra do nome que saiu
        int cardIndex = 0;
        foreach (var g in visible)
        {
            var card = Card(g);
            if (animate && !ReducedMotion && cardIndex < 12)
            {
                var c = card; int delay = cardIndex * 24;
                c.Opacity = 0;
                DispatcherTimer.RunOnce(() => AnimateIn(c, 0, 10, 240), TimeSpan.FromMilliseconds(delay));
            }
            cardIndex++;
            _grid.Children.Add(card);
        }
        if (_grid.Children.Count == 0)
        {
            // Estado vazio centralizado e sem corte: o WrapPanel
            // prende cada item na largura da capa (ItemWidth), então
            // o bloco de 560px era cortado. Aqui a grade abre a
            // largura toda só pro vazio e o bloco centra nela.
            double avail = _libView.Bounds.Width > 80 ? _libView.Bounds.Width - 32 : 900;
            _grid.ItemWidth = avail;
            _grid.ItemHeight = double.NaN;
            var clear = Btn("Limpar filtros", Panel2, Text);
            clear.IsVisible = _games.Count > 0;
            clear.HorizontalAlignment = HorizontalAlignment.Center;
            clear.Click += (_, _) => { _search.Text = ""; _cfg.Search = ""; _cfg.Filter = "todos"; SaveCfg(); Refresh(animate: true, preserveScroll: false); };
            _grid.Children.Add(new StackPanel
            {
                Width = Math.Min(560, avail), HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 24), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = _games.Count == 0 ? "Nenhum jogo ainda — arraste a pasta, o .exe ou o .zip do recomp pra cá."
                        : _cfg.Filter == "atualizacao" ? "Nenhuma atualização disponível." : "Nenhum jogo encontrado — nada bate com a busca ou o filtro atual.",
                        FontFamily = Serif, Foreground = Muted, FontSize = 19, TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
                    clear,
                }
            });
        }
        if (_libView != null && (preserveScroll || focusWasInGrid))
            Dispatcher.UIThread.Post(() =>
            {
                if (preserveScroll) _libView.Offset = libOffset;
                if (focusWasInGrid && _grid.Children.OfType<Border>().Any())
                    RestoreGridFocus(focusGameId);
            }, DispatcherPriority.Loaded);
    }


    // Atualizações acima do SISTEMA: só aparecem quando há versão
    // nova — sem atualização o bloco inteiro some (sem cabeçalho,
    // sem "Tudo atualizado"), e a sidebar fica só MENU + SISTEMA.
    // Com atualização: capa junto, clicável pra ficha, hairline
    // discreta e cabeçalho no mesmo peso das outras seções.
    void RefreshSidebar()
    {
        _sideInfo.Children.Clear();
        var updates = _games.Where(g => g.HasUpdate).ToList();
        _sideInfo.IsVisible = updates.Count > 0;
        if (updates.Count == 0) return;
        // Cabeçalho limpo, sem númerozinho: a lista já mostra quantas são.
        _sideInfo.Children.Add(new TextBlock { Text = "ATUALIZAÇÕES", FontSize = 9.5,
            FontWeight = FontWeight.SemiBold, Foreground = Muted,
            Margin = new Thickness(8, 2, 8, 0) });
        foreach (var g in updates)
        {
            var game = g;
            var mini = new Border { Width = 26, Height = 39, CornerRadius = new CornerRadius(6),
                ClipToBounds = true, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Child = CoverControl(game, 26, 39) };
            var versionPill = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 2),
                Background = new SolidColorBrush(Color.Parse("#33ffc83d")),
                BorderBrush = new SolidColorBrush(Color.Parse("#66ffc83d")), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = $"{(string.IsNullOrWhiteSpace(game.InstalledVersion) ? "?" : game.InstalledVersion)} → {game.LatestTag}",
                    Foreground = Yellow, FontSize = 10.5, FontWeight = FontWeight.SemiBold } };
            var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 0, 0), Children = {
                new TextBlock { Text = Store.DisplayTitle(game), Foreground = Text, FontSize = 12.5,
                    FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                versionPill } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            grid.Children.Add(mini);
            Grid.SetColumn(texts, 1); grid.Children.Add(texts);
            var b = new Button
            {
                Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(9, 7),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = new Cursor(StandardCursorType.Hand), Content = grid,
                Transitions = Trans(140),
            };
            ToolTip.SetTip(b, "Abrir a ficha pra baixar a atualização");
            Avalonia.Automation.AutomationProperties.SetName(b,
                $"{Store.DisplayTitle(game)}: atualização {game.LatestTag} disponível. Abrir ficha.");
            b.PointerEntered += (_, _) => { b.BorderBrush = Yellow; b.Background = Panel2; };
            b.PointerExited += (_, _) => { b.BorderBrush = Hairline; b.Background = Panel; };
            WireFocusRing(b);
            b.Click += (_, _) => Select(game);
            _sideInfo.Children.Add(b);
        }
    }

    // Card da Biblioteca: capa 2:3 e SÓ o nome do jogo abaixo dela
    // (pedido do Kawan — sem recomp/status embaixo; tempo/versão ficam
    // no hover da capa e atualização/jogando no selo sobre a capa).
    // Dock ancorado na base, feixe na cor do jogo, irmãos parados.
    Control Card(Game g)
    {
        var (cw, ch) = CoverSize();
        bool installed = File.Exists(g.ExePath);
        var img = CoverControl(g, cw, ch);
        var coverGrid = new Grid { Width = cw, Height = ch, Background = Panel, Children = { img } };
        // Selo pílula sobre a capa só pra jogando/atualização.
        Border Pill(string text, IBrush bg, IBrush fg) => new()
        {
            Background = bg, CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3),
            Margin = new Thickness(7), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = cw - 58,
            Child = new TextBlock { Text = text, Foreground = fg, FontSize = 10.5, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        // Badges consistentes: mesma pílula/altura/posição em todo card.
        if (_running.ContainsKey(g.Id))
            coverGrid.Children.Add(Pill("● Jogando agora", Glass, Green));
        else if (g.HasUpdate)
            coverGrid.Children.Add(Pill($"⬆ Atualização · {g.LatestTag}", Glass, Yellow));
        // Hover: prévia com tempo/versão e Jogar, sem abrir a ficha.
        var hoverPlay = Btn(installed ? "▶ Jogar" : "⚙ Configurar", Green, Brushes.Black);
        hoverPlay.MinHeight = 34; hoverPlay.Padding = new Thickness(12, 5); hoverPlay.FontSize = 12.5;
        hoverPlay.Focusable = false; // invisível não entra no Tab/controle
        hoverPlay.Click += (_, e) => { e.Handled = true; if (installed) Play(g); else Select(g); };
        var hover = new Border
        {
            Background = new LinearGradientBrush { StartPoint=new RelativePoint(0,0,RelativeUnit.Relative), EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
                GradientStops={ new GradientStop(Colors.Transparent,0), new GradientStop(Color.Parse("#d9000000"),1) } },
            Padding = new Thickness(10, 26, 10, 10), Opacity = 0, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Spacing = 6, Children = {
                // Nome do jogo no hover/foco, acima do tempo/versão:
                // capa pura não diz o nome sem abrir a ficha.
                new TextBlock { Text = Store.DisplayTitle(g),
                    Foreground = Text, FontSize = 13.5, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"{Store.FormatPlayTime(g.PlaySeconds)} jogado" +
                    (string.IsNullOrWhiteSpace(g.InstalledVersion) ? "" : $" · v{g.InstalledVersion}") +
                    (g.HasUpdate ? $" → {g.LatestTag}" : ""),
                    Foreground = Text, FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                hoverPlay } }
        };
        hover.Transitions = Trans(150);
        coverGrid.Children.Add(hover);
        var beam = new BeamOverlay { Width = cw, Height = ch, BeamColor = ((SolidColorBrush)GameAccent(g)).Color };
        coverGrid.Children.Add(beam);
        DispatcherTimer? beamTimer = null;
        void BeamOn(bool on)
        {
            beam.IsVisible = on;
            if (on && !ReducedMotion)
            {
                beamTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                beamTimer.Tick -= BeamTick; beamTimer.Tick += BeamTick;
                beamTimer.Start();
            }
            else beamTimer?.Stop();
            if (on) beam.InvalidateVisual();
        }
        void BeamTick(object? _, EventArgs __)
        {
            beam.Phase = (beam.Phase + .011) % 1; // volta completa ~3s a 30fps
            beam.InvalidateVisual();
        }
        var cover = new Border
        {
            Width = cw, Height = ch, CornerRadius = new CornerRadius(8), ClipToBounds = true,
            BorderBrush = Hairline, BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#66000000"), Blur = 18, OffsetY = 8 }),
            Child = coverGrid
        };
        // Grade só de capa pura, sem nome embaixo (nome segue no
        // hover/ficha e no nome acessível do card).
        var stack = new StackPanel { Width = cw, Children = { cover } };
        var card = new Border
        {
            Tag = g.Id,
            Child = stack, Margin = new Thickness(12), Width = cw, Focusable = true,
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
            RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative)
        };
        card.Transitions = Trans(180);
        void Dock(bool on, IBrush border, double scale)
        {
            BeamOn(on);
            cover.BorderBrush = border;
            cover.BorderThickness = new Thickness(on ? 1.5 : 1);
            card.RenderTransform = ReducedMotion || !on
                ? null
                : Avalonia.Media.Transformation.TransformOperations.Parse($"scale({scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}) translateY(-3px)");
        }
        Avalonia.Automation.AutomationProperties.SetName(card,
            $"{Store.DisplayTitle(g)}, {Store.RecompLabel(g)}" +
            (_running.ContainsKey(g.Id) ? ", jogando agora" : g.HasUpdate ? $", atualização {g.LatestTag} disponível" : installed ? ", pronto pra jogar" : ", configurar executável") +
            ". Enter joga, Espaço abre a ficha.");
        card.DetachedFromVisualTree += (_, _) => BeamOn(false);
        bool focusVisual = false; // só teclado/controle; clique não prende
        void ClearHover(bool force)
        {
            if (!force && (card.IsPointerOver || (card.IsFocused && !_lastInputPointer))) return;
            focusVisual = false; Dock(false, Hairline, 1);
            hover.Opacity = 0; hover.IsHitTestVisible = false; hoverPlay.Focusable = false;
        }
        RegisterCardHover(card, ClearHover);
        card.PointerEntered += (_, _) => { Dock(true, GameAccent(g), 1.02); hover.Opacity = 1; hover.IsHitTestVisible = true; hoverPlay.Focusable = false; };
        card.PointerExited += (_, _) => ClearHover(false);
        card.GotFocus += (_, e) => { _lastFocusedGameId = g.Id; focusVisual = ShowFocusVisual(e.NavigationMethod, _lastInputPointer); if (focusVisual || card.IsPointerOver) { Dock(true, GameAccent(g), 1.02); hover.Opacity = 1; hover.IsHitTestVisible = true; hoverPlay.Focusable = false; } else ClearHover(true); };
        card.LostFocus += (_, _) => { focusVisual = false; if (card.IsPointerOver && IsActive) Dock(true, GameAccent(g), 1.02); else ClearHover(true); };
        card.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Select(g); Play(g); e.Handled = true; }
            else if (e.Key == Key.Space) { Select(g); e.Handled = true; }
        };
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            // Jogar do hover é botão próprio: o clique nele não borbulha
            // pro card (antes abria a ficha antes de jogar).
            if (e.Source is Visual v && (ReferenceEquals(v, hoverPlay)
                || v.GetVisualAncestors().Contains(hoverPlay))) return;
            focusVisual = false; _lastInputPointer = true;
            if (!ReducedMotion)
                card.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(0.99) translateY(-1px)");
            Select(g);
            if (e.ClickCount == 2) Play(g);
        };
        card.PointerReleased += (_, _) => Dock(card.IsPointerOver, GameAccent(g), 1.02);
        // Menu do jogo agrupado igual às fotos: jogar/ficha, pastas
        // e backup, copiar caminho em submenu, atualização e editar.
        var menu = new ContextMenu();
        MenuItem Item(string text, Action act) { var i = new MenuItem { Header = text }; i.Click += (_, _) => act(); return i; }
        menu.Items.Add(Item("Jogar", () => Play(g)));
        menu.Items.Add(Item("Abrir ficha", () => Select(g)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Abrir pasta do jogo", () => OpenFolder(Store.RecompFolder(g), "Pasta do jogo não encontrada.")));
        if (!string.IsNullOrWhiteSpace(g.SavePath))
            menu.Items.Add(Item("Abrir pasta de save", () => OpenFolder(g.SavePath, "Pasta de save não encontrada.")));
        menu.Items.Add(Item("Fazer backup agora", async () =>
        {
            if (!TryBeginGameOp(g, "fazer backup")) return;
            try
            {
                var b = await Task.Run(() => Store.MakeBackup(g, "manual"));
                Toast(b != null ? $"Backup de {Store.DisplayTitle(g)} criado." : "Pasta de save não configurada ou não encontrada.");
            }
            catch (Exception ex) { Toast("Erro no backup: " + Store.FriendlyError(ex)); }
            finally { EndGameOp(g); }
        }));
        var copyMenu = new MenuItem { Header = "Copiar caminho" };
        if (!string.IsNullOrWhiteSpace(g.ExePath)) copyMenu.Items.Add(Item("Do executável", () => CopyPath(g.ExePath, "Caminho do executável")));
        if (!string.IsNullOrWhiteSpace(g.SavePath)) copyMenu.Items.Add(Item("Do save", () => CopyPath(g.SavePath, "Caminho do save")));
        if (copyMenu.Items.Count > 0) menu.Items.Add(copyMenu);
        menu.Items.Add(new Separator());
        if (g.HasUpdate) menu.Items.Add(Item($"Ver atualização {g.LatestTag}…", () => Select(g)));
        menu.Items.Add(Item("Editar…", async () => { var ed = await EditDialog(g); if (ed != null) { Persist(); Refresh(); Select(g); _ = CheckUpdates(force: true, only: g); } }));
        // Controle/teclado sabem que o menu está aberto (navegam os
        // itens, O/Esc fecha e o foco volta pro card).
        menu.Opened += (_, _) => { _openCardMenu = menu; _openCardMenuOwner = card; };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openCardMenu, menu))
            { _openCardMenu = null; _openCardMenuOwner = null; }
        };
        card.ContextMenu = menu;
        return card;
    }


    // Aba Backups (inspirada na foto): neste PC, pasta de backup,
    // lista de jogos com nº de cópias e tamanho de cada um.
    Control BackupsPage(Dictionary<string, long>? sizes = null)
    {
        // KPIs + saúde por jogo (ideias do Matrix): de relance, quem
        // está protegido, quem está exposto e quanto ocupa no total.
        // Tamanhos medem em segundo plano: abrir a aba nunca trava.
        var data = _games.OrderBy(g => Store.DisplayTitle(g)).Select(g =>
        {
            var list = Store.ListBackups(g);
            return (Game: g, List: list, Size: sizes?.GetValueOrDefault(g.Id) ?? -1L,
                    Health: Store.BackupHealth(g, list));
        }).ToList();
        if (sizes == null)
        {
            int token = ++_backupsToken;
            var snapshot = data.Select(d => (d.Game.Id, d.List)).ToList();
            _ = Task.Run(() =>
            {
                var computed = snapshot.ToDictionary(x => x.Id, x => x.List.Sum(d => Store.DirSize(d)));
                Dispatcher.UIThread.Post(() =>
                {
                    if (token == _backupsToken && _view == "backups" && _backupsView != null)
                        ReplacePreservingScroll(_backupsView, () => BackupsPage(computed));
                });
            });
        }
        long total = data.Sum(d => Math.Max(0, d.Size));
        int copies = data.Sum(d => d.List.Count);
        int protectedCount = data.Count(d => d.Health.Level == 2);
        var latestAll = data.Where(d => d.List.Count > 0)
            .Select(d => Store.BackupDate(d.List[0])).Where(d => d != null).Max();
        string latestTxt = latestAll == null ? "nenhuma ainda"
            : latestAll.Value.Date == DateTime.Today ? $"hoje às {latestAll.Value:HH:mm}"
            : latestAll.Value.Date == DateTime.Today.AddDays(-1) ? $"ontem às {latestAll.Value:HH:mm}"
            : latestAll.Value.ToString("dd/MM/yyyy HH:mm");

        // Resumo numa linha só, sem 4 cards de número ocupando a tela.
        var summary = new TextBlock
        {
            Text = $"{protectedCount}/{data.Count} protegidos · {copies} {(copies == 1 ? "cópia" : "cópias")} · " +
                   $"{(sizes == null ? "calculando tamanho…" : Store.FormatSize(total))} · última cópia: {latestTxt}",
            Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 2, 0, 12),
        };
        var rows = new StackPanel { Spacing = 12 };
        foreach (var (g, list, size, health) in data)
        {
            var latest = list.Count > 0 ? $"{Store.BackupLabel(list[0]).When} · {Store.BackupLabel(list[0]).Reason}" : "nenhuma cópia ainda";
            var open = Btn("Abrir pasta", Panel2, Text);
            var gameDir = Path.Combine(Store.BackupRoot, g.Id);
            open.Click += (_, _) => { try { Directory.CreateDirectory(gameDir); } catch { } OpenFolder(gameDir, "Pasta de backup não encontrada."); };
            var now = Btn("Backup agora", Panel2, Text); // discreto: ação principal da tela é só Exportar tudo
            now.IsEnabled = !string.IsNullOrWhiteSpace(g.SavePath) && Directory.Exists(g.SavePath);
            ToolTip.SetTip(now, now.IsEnabled ? "Fazer backup do save agora"
                : string.IsNullOrWhiteSpace(g.SavePath) ? "Sem pasta de save configurada — confira em Editar"
                : "Ainda sem save atual (jogo não jogado ainda) — nada pra copiar agora");
            now.Click += async (_, _) =>
            {
                if (!TryBeginGameOp(g, "fazer backup")) return;
                now.IsEnabled = false;
                try
                {
                    var b = await Task.Run(() => Store.MakeBackup(g, "manual"));
                    Toast(b != null ? $"Backup de {Store.DisplayTitle(g)} criado." : "Pasta de save não configurada ou não encontrada.");
                }
                catch (Exception ex) { Toast("Erro no backup: " + Store.FriendlyError(ex)); }
                finally { EndGameOp(g); }
                if (_backupsBuilt && _backupsView != null) ReplacePreservingScroll(_backupsView, () => BackupsPage());
            };
            var healthColor = health.Level switch { 2 => Green, 1 => Yellow, _ => new SolidColorBrush(Color.Parse("#e08a80")) };
            var badge = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 3),
                Background = Panel2, BorderBrush = healthColor, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = health.Label, Foreground = healthColor, FontSize = 11.5, FontWeight = FontWeight.Bold } };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = {
                new TextBlock { Text = Store.DisplayTitle(g), Foreground = Text, FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                badge } };
            var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = {
                titleRow,
                // Sem repetidos: o selo já diz a saúde e o detalhe
                // dela repetia cópias/última que vêm logo depois.
                new TextBlock { Text = $"{list.Count} {(list.Count == 1 ? "cópia" : "cópias")} · {(size < 0 ? "calculando…" : Store.FormatSize(size))} · última: {latest}", Foreground = Muted, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis } } };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center, Children = { now, open } };
            // Mini capa do jogo antes do backup (pôster 2:3, cantos
            // arredondados, mesma capa fixa da Biblioteca).
            var mini = new Border { Width = 44, Height = 66, CornerRadius = new CornerRadius(9),
                ClipToBounds = true, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Child = CoverControl(g, 44, 66) };
            texts.Margin = new Thickness(EspItem, 0, EspItem, 0);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(mini);
            Grid.SetColumn(texts, 1); grid.Children.Add(texts);
            Grid.SetColumn(actions, 2); grid.Children.Add(actions);
            var rowBk = new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(EspCard, EspItem), Child = grid };
            // Contexto sem poluir: caminho só ao passar o mouse.
            ToolTip.SetTip(rowBk, string.IsNullOrWhiteSpace(g.SavePath)
                ? $"Backups em {gameDir} · save não configurado"
                : $"Save em {g.SavePath}\nBackups em {gameDir}");
            rows.Children.Add(rowBk);
        }
        var openRoot = Btn("Abrir pasta Backups", Panel2, Text);
        openRoot.Click += (_, _) => OpenFolder(Store.BackupRoot, "Pasta Backups não encontrada.");
        var exportAll = Btn("Exportar tudo (.zip)", Accent, Brushes.Black);
        exportAll.Click += async (_, _) =>
        {
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Exportar o DockHub inteiro (biblioteca, config e backups)",
                    SuggestedFileName = $"DockHub-export-{DateTime.Now:yyyy-MM-dd}.zip",
                    FileTypeChoices = new[] { new FilePickerFileType("Arquivo .zip") { Patterns = new[] { "*.zip" } } }
                });
                if (file == null) return;
                await Task.Run(() => Store.ExportAllZip(file.Path.LocalPath));
                Toast("DockHub exportado: biblioteca, configurações e backups num zip só.");
            }
            catch (Exception ex) { Toast("Erro ao exportar: " + Store.FriendlyError(ex)); }
        };
        // Título e ações na mesma linha (igual Download), linha em
        // degradê logo abaixo, KPIs e lista na sequência.
        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headGrid.Children.Add(PageTitle("Backups"));
        var headBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
            Children = { openRoot, exportAll } };
        var headRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { headBtns, DiscreetToggle(headBtns, "Abrir pasta e exportar") } };
        Grid.SetColumn(headRight, 1); headGrid.Children.Add(headRight);
        // Sem teto de largura: título/ações/KPIs/lista ocupam a
        // largura toda, sem vazio concentrado dos lados em 1440p.
        return new StackPanel { Margin = new Thickness(EspPagina, 28, EspPagina, EspPagina), Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch, Children = {
            headGrid,
            ElegantLine(opacity: .45, margin: new Thickness(0, 6, 0, 10)),
            summary, rows } };
    }

    // Aba Meu PC: cards completos na grade, sem outra tela ao clicar —
    // azul Windows 11 só no detalhe, foto inteira sem corte no palco branco.
    Control MeuPcPage()
    {
        // Só exposição das peças: título + grade, sem barra de
        // contagens, sem filtros, sem busca.
        var accentPc = Accent; // azul Windows 11, só detalhe
        var panelPc = new SolidColorBrush(Color.Parse("#191c20"));
        var mutedPc = new SolidColorBrush(Color.Parse("#a7b0ba"));
        IBrush GradPc() => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#4cc2ff"), 0), new GradientStop(Color.Parse("#46556a"), .52), new GradientStop(Color.Parse("#2b313a"), 1) }
        };
        var grid = new WrapPanel { Margin = new Thickness(24, 18, 24, 16), ItemWidth = 372, ItemHeight = 404, HorizontalAlignment = HorizontalAlignment.Left };
        Control PcCard(PcCatalog.Part p)
        {
            var bmp = AssetBitmap(p.Img, Store.CoverBucketWidth(420, RenderScaling));
            var stageGrid = new Grid();
            stageGrid.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(18) });
            if (p.Badge != "")
                stageGrid.Children.Add(new Border
                {
                    Background = PillDark, CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 4),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(12),
                    Child = new TextBlock { Text = p.Badge.ToUpperInvariant(), Foreground = Text, FontSize = 10.5, FontWeight = FontWeight.Bold }
                });
            stageGrid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = GradPc(), Opacity = .55 });
            var stage = new Border { Height = 264, Background = Brushes.White, Child = stageGrid, ClipToBounds = true };
            // Card completo, sem outra tela: só exposição da peça.
            var meta = new StackPanel
            {
                Margin = new Thickness(18, 16, 18, 14), Spacing = 3,
                Children =
                {
                    new TextBlock { Text = p.Cat.ToUpperInvariant(), Foreground = accentPc, FontSize = 11, FontWeight = FontWeight.Bold },
                    new TextBlock { Text = p.Name, Foreground = Text, FontSize = 21, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MinHeight = 50 },
                    new TextBlock { Text = p.Desc, Foreground = mutedPc, FontSize = 14.5, TextWrapping = TextWrapping.Wrap },
                }
            };
            var card = new Border
            {
                Width = 356, Height = 388, Margin = new Thickness(8), CornerRadius = new CornerRadius(22),
                Background = panelPc, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Child = new StackPanel { Children = { stage, meta } },
                Transitions = Trans(160),
                RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative),
            };
            Avalonia.Automation.AutomationProperties.SetName(card, $"{p.Name} — {p.Desc}");
            void Dock(bool on)
            {
                card.BorderBrush = on ? AccentSoft : Hairline;
                card.RenderTransform = ReducedMotion || !on ? null
                    : Avalonia.Media.Transformation.TransformOperations.Parse("scale(1.02) translateY(-3px)");
            }
            RegisterCardHover(card, force => { if (force || !card.IsPointerOver) Dock(false); });
            card.PointerEntered += (_, _) => Dock(true);
            card.PointerExited += (_, _) => Dock(false);
            return card;
        }
        foreach (var part in PcCatalog.Parts) grid.Children.Add(PcCard(part));
        var title = new StackPanel { Orientation = Orientation.Horizontal, Children = {
            new TextBlock { Text = "Meu ", FontFamily = Serif, FontSize = 34, FontWeight = FontWeight.Medium, Foreground = Text },
            new TextBlock { Text = "PC", FontFamily = Serif, FontSize = 34, FontWeight = FontWeight.Medium, Foreground = accentPc } } };
        var head = new StackPanel { Margin = new Thickness(24, 28, 24, 0), HorizontalAlignment = HorizontalAlignment.Left, Children = { title } };
        void FitPcGrid()
        {
            double avail = grid.Bounds.Width;
            if (avail < 380) return;
            int cols = Math.Max(1, (int)(avail / 372));
            grid.ItemWidth = avail / cols;
            foreach (var child in grid.Children)
                if (child is Border card) card.Width = grid.ItemWidth - 16;
        }
        grid.SizeChanged += (_, _) => FitPcGrid();
        return new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { head, grid } };
    }


    // Azahar na aba Download: confere a última release oficial no
    // GitHub e atualiza o emulador embutido (Emuladores\Azahar)
    // quando precisar, preservando saves/configs (user\).

    // Pasta ROMs dentro de Emuladores, subpasta por console.
    static string RomsDir => Path.Combine(EmuDir, "ROMs");
    static string EnsureRomsFolders()
    {
        foreach (var c in new[] { "NDS", "3DS", "Switch", "GBA", "PSP", "PS2", "N64" })
            try { Directory.CreateDirectory(Path.Combine(RomsDir, c)); } catch { }
        // Jogos de 3DS da pasta antiga Jogos migram pra ROMs\3DS.
        try
        {
            var old = Path.Combine(EmuDir, "Jogos");
            if (Directory.Exists(old))
                foreach (var f in Directory.GetFiles(old))
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext is not (".cci" or ".3ds" or ".cia")) continue;
                    var dst = Path.Combine(RomsDir, "3DS", Path.GetFileName(f));
                    if (!File.Exists(dst)) File.Move(f, dst);
                }
        }
        catch { }
        return RomsDir;
    }
    static string AzaharVersionFile => Path.Combine(EmuDir, "azahar-versao.txt");
    static string AzaharInstalledVersion()
    {
        try
        {
            var v = File.ReadAllText(AzaharVersionFile).Trim();
            if (v.Length > 0) return v;
        }
        catch { }
        return AzaharExe() != null ? GitHub.AzaharBundledVersion : "";
    }
    async Task CheckAzahar()
    {
        if (_azaharChecking) return;
        _azaharChecking = true;
        try
        {
            var rel = await GitHub.CheckAzaharAsync();
            if (rel != null) _azaharLatest = rel;
            _azaharCheckFailed = false;
        }
        catch { _azaharCheckFailed = true; }
        finally { _azaharChecking = false; }
    }
    Control AzaharDownloadRow()
    {
        if (_azaharLatest == null && !_azaharChecking && !_azaharCheckFailed)
            _ = CheckAzahar().ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            { if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage); }));
        var installed = AzaharInstalledVersion();
        var latest = _azaharLatest;
        bool hasUpdate = latest != null && installed.Length > 0 && GitHub.IsNewer(latest.Tag, installed);
        var status = new TextBlock { Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            Text = _azaharCheckFailed ? "Não deu pra conferir a última versão (GitHub não respondeu ou limitou)."
                : latest == null ? "Conferindo a última versão…"
                : hasUpdate ? $"Nova versão {latest.Tag} · {Store.FormatSize(latest.Size)}"
                : installed.Length > 0 ? "Em dia — atualiza aqui quando sair versão nova."
                : Store.FormatSize(latest.Size) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5, MinHeight = 5, IsVisible = false,
            Foreground = Accent, Background = new SolidColorBrush(Color.Parse("#21262e")), CornerRadius = new CornerRadius(3) };
        var action = Btn(hasUpdate ? $"Atualizar {latest!.Tag}" : installed.Length > 0 ? "Baixar de novo" : "Baixar",
            hasUpdate || installed.Length == 0 ? Accent : Panel2, Text);
        action.IsVisible = latest != null;
        if (latest != null) ToolTip.SetTip(action, latest.Name);
        var cancel = Btn("Cancelar", Panel2, Text);
        cancel.IsVisible = false;
        cancel.Click += (_, _) => _recompDownloadCts?.Cancel();
        var retry = Btn("Tentar de novo", Panel2, Text);
        retry.IsVisible = _azaharCheckFailed;
        retry.Click += async (_, _) =>
        {
            retry.IsEnabled = false; _azaharCheckFailed = false;
            status.Text = "Conferindo a última versão…";
            await CheckAzahar();
            if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage);
        };
        action.Click += async (_, _) =>
        {
            if (latest == null) return;
            if (_downloadingGameId != "") { Toast("Já tem um download em andamento — espere ou cancele."); return; }
            if (_runningAzahar is { HasExited: false })
            { Toast("Fecha o Azahar antes de atualizar."); Status("Azahar aberto — fecha ele pra atualizar."); return; }
            _downloadingGameId = "azahar";
            _recompDownloadCts = new CancellationTokenSource();
            var ct = _recompDownloadCts.Token;
            action.IsEnabled = false;
            cancel.IsVisible = true; bar.IsVisible = true; bar.Value = 0;
            var zipPath = Path.Combine(EmuDir, ".dockhub-azahar-download-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
            var sw = Stopwatch.StartNew();
            try
            {
                Directory.CreateDirectory(EmuDir);
                status.Text = "Baixando o Azahar…";
                await RecompInstaller.DownloadAssetAsync(latest.Name, latest.Url, latest.Size, latest.Digest,
                    zipPath, (done, total) => Dispatcher.UIThread.Post(() =>
                    {
                        if (total > 0) bar.Value = Math.Clamp(done * 100.0 / total.Value, 0, 100);
                        var speed = sw.Elapsed.TotalSeconds > 0.5 ? done / sw.Elapsed.TotalSeconds : 0;
                        status.Text = $"Baixando o Azahar… {Store.FormatSize(done)}{(total > 0 ? " de " + Store.FormatSize(total.Value) : "")}" +
                                      (speed > 0 ? $" · {Store.FormatSize((long)speed)}/s" : "");
                    }), ct);
                await RecompInstaller.InstallAzaharAsync(zipPath, EmuDir,
                    (text, pct) => Dispatcher.UIThread.Post(() =>
                    {
                        status.Text = text;
                        if (pct != null) bar.Value = Math.Clamp(pct.Value * 100, 0, 100);
                    }), ct);
                try { File.WriteAllText(AzaharVersionFile, latest.Tag); } catch { }
                _dsBuilt = false; // versão nova aparece ao voltar pros Emuladores
                bar.Value = 100;
                status.Text = $"✓ Azahar {latest.Tag} instalado — saves e configurações preservados.";
                Toast($"Azahar {latest.Tag} instalado dentro do DockHub.");
                Status($"Azahar {latest.Tag} em Emuladores\\Azahar.");
            }
            catch (OperationCanceledException)
            {
                status.Text = "Download cancelado — o Azahar atual ficou como estava.";
                Toast("Download cancelado.");
            }
            catch (Exception ex)
            {
                status.Text = "Erro: " + Store.FriendlyError(ex);
                Toast("Erro no download do Azahar: " + Store.FriendlyError(ex));
                Status("Erro no download do Azahar: " + Store.FriendlyError(ex));
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (File.Exists(zipPath + ".part")) File.Delete(zipPath + ".part"); } catch { }
                _recompDownloadCts?.Dispose(); _recompDownloadCts = null;
                _downloadingGameId = "";
                cancel.IsVisible = false; action.IsEnabled = true;
                if (_view == "downloads" && _downloadsView != null)
                    DispatcherTimer.RunOnce(() =>
                    { if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage); },
                        TimeSpan.FromSeconds(2));
            }
        };
        var badgeText = hasUpdate ? $"⬆ {latest!.Tag}"
            : installed.Length > 0 ? $"✓ {installed}"
            : latest != null ? "não instalado"
            : _azaharCheckFailed ? "sem resposta" : "conferindo…";
        var badgeColor = hasUpdate || installed.Length == 0 ? Yellow : Green;
        var badge = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 3),
            Background = Panel2, BorderBrush = badgeColor, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badgeText, Foreground = badgeColor, FontSize = 11.5, FontWeight = FontWeight.Bold } };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = {
            new TextBlock { Text = "Azahar (emulador 3DS)", Foreground = Text, FontSize = 15,
                FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, badge } };
        var texts = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(EspItem, 0, EspItem, 0), Children = { titleRow, status, bar } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, Children = { action, cancel, retry } };
        var bmp = AssetBitmap("app-azahar.png", Store.CoverBucketWidth(96, RenderScaling));
        var mini = new Border { Width = 44, Height = 66, CornerRadius = new CornerRadius(9),
            ClipToBounds = true, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            Background = Panel2, VerticalAlignment = VerticalAlignment.Center,
            Child = new Image { Width = 40, Height = 40, Stretch = Stretch.Uniform, Source = bmp,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(mini);
        Grid.SetColumn(texts, 1); grid.Children.Add(texts);
        Grid.SetColumn(actions, 2); grid.Children.Add(actions);
        return new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(EspCard, EspItem), Child = grid };
    }

    // Aba Download: só os zips dos recomps. Clicou, baixa, extrai
    // na pasta "Recomp" da raiz do DockHub (Recomp\<jogo>) e o zip
    // se apaga assim que extrai. Save/config ficam.
    Control DownloadsPage()
    {
        var rows = new StackPanel { Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };
        rows.Children.Add(AzaharDownloadRow());
        foreach (var g in _games.OrderBy(g => Store.DisplayTitle(g)))
        {
            var game = g;
            bool zip = RecompInstaller.HasDownloadAsset(game);
            bool installed = File.Exists(game.ExePath);
            // Sem nome de arquivo na linha: só tamanho discreto quando
            // há o que baixar; o resto aparece durante o download.
            var status = new TextBlock { Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                Text = !GitHub.HasRepo(game) ? "Sem repositório ligado — edite o jogo pra ligar."
                    : string.IsNullOrWhiteSpace(game.LatestTag) ? "Conferindo a última release…"
                    : zip ? (game.LatestAssetSize > 0 ? Store.FormatSize(game.LatestAssetSize) : "")
                    : "Sem zip do Windows pra baixar direto — baixar na página do projeto." };
            status.IsVisible = status.Text != "";
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5, MinHeight = 5, IsVisible = false,
                Foreground = Accent, Background = new SolidColorBrush(Color.Parse("#21262e")), CornerRadius = new CornerRadius(3) };
            var action = Btn(game.HasUpdate ? $"Atualizar {game.LatestTag}"
                : installed ? "Baixar de novo" : "Baixar",
                game.HasUpdate || !installed ? Accent : Panel2, Text);
            action.IsVisible = zip;
            var cancel = Btn("Cancelar", Panel2, Text);
            cancel.IsVisible = false;
            // Acesso direto à pasta extraída (Recomp\<jogo>), ao lado do
            // botão de baixar: aparece quando a pasta já existe e surge
            // na hora que o download termina de extrair.
            var extracted = RecompInstaller.Destination(game);
            var openExtracted = Btn("Abrir pasta", Panel2, Text);
            ToolTip.SetTip(openExtracted, $"Abrir Recomp\\{Store.FolderName(game)}");
            openExtracted.IsVisible = Directory.Exists(extracted);
            openExtracted.Click += (_, _) =>
                OpenFolder(extracted, "Pasta extraída não encontrada — baixe o recomp primeiro.");
            if (!string.IsNullOrWhiteSpace(game.LatestAssetName))
            {
                ToolTip.SetTip(action, game.LatestAssetName);
                ToolTip.SetTip(status, game.LatestAssetName);
            }
            // Sem release conhecida depois de conferir = falha/limite,
            // não "conferindo" pra sempre: erro com tentar de novo.
            bool checkFailed = GitHub.HasRepo(game) && string.IsNullOrWhiteSpace(game.LatestTag)
                && !string.IsNullOrWhiteSpace(game.LastChecked);
            var retry = Btn("Tentar de novo", Panel2, Text);
            retry.IsVisible = checkFailed;
            retry.Click += async (_, _) =>
            {
                retry.IsEnabled = false; status.IsVisible = true; status.Text = "Conferindo a última release…";
                await CheckUpdates(force: true, only: game);
                if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage);
            };
            if (checkFailed)
            {
                status.IsVisible = true;
                status.Text = "Não deu pra conferir a última release (GitHub não respondeu ou limitou).";
            }
            var page = Btn("Abrir release", Panel2, Text);
            page.IsVisible = !zip && !string.IsNullOrWhiteSpace(game.LatestPageUrl);
            page.Click += (_, _) => OpenUrl(game.LatestPageUrl);
            cancel.Click += (_, _) => _recompDownloadCts?.Cancel();
            action.Click += async (_, _) =>
            {
                if (_downloadingGameId != "") { Toast("Já tem um download em andamento — espere ou cancele."); return; }
                if (!TryBeginGameOp(game, "baixar e instalar")) return;
                _downloadingGameId = game.Id;
                _recompDownloadCts = new CancellationTokenSource();
                var ct = _recompDownloadCts.Token;
                action.IsEnabled = false; openExtracted.IsEnabled = false;
                cancel.IsVisible = true; bar.IsVisible = true; bar.Value = 0;
                var parent = Store.RecompRoot;
                var zipPath = Path.Combine(parent, ".dockhub-download-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
                var sw = Stopwatch.StartNew();
                try
                {
                    // Save protegido antes de trocar a instalação.
                    if (!string.IsNullOrWhiteSpace(game.SavePath) && Directory.Exists(game.SavePath))
                    {
                        status.IsVisible = true; status.Text = "Protegendo o save antes de instalar…";
                        await Task.Run(() => Store.MakeBackup(game, "antes-de-atualizar"), ct);
                    }
                    status.IsVisible = true; status.Text = "Baixando…";
                    await RecompInstaller.DownloadZipAsync(game, zipPath, (done, total) =>
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (total > 0) bar.Value = Math.Clamp(done * 100.0 / total.Value, 0, 100);
                            var speed = sw.Elapsed.TotalSeconds > 0.5 ? done / sw.Elapsed.TotalSeconds : 0;
                            status.Text = $"Baixando… {Store.FormatSize(done)}{(total > 0 ? " de " + Store.FormatSize(total.Value) : "")}" +
                                          (speed > 0 ? $" · {Store.FormatSize((long)speed)}/s" : "");
                        }), ct);
                    var dest = await RecompInstaller.InstallFromZipAsync(game, zipPath, parent,
                        (text, pct) => Dispatcher.UIThread.Post(() =>
                        {
                            status.Text = text;
                            if (pct != null) bar.Value = Math.Clamp(pct.Value * 100, 0, 100);
                        }), ct);
                    Persist(); Refresh();
                    openExtracted.IsVisible = Directory.Exists(dest);
                    status.Text = $"✓ {game.LatestTag} instalado — download apagado.";
                    bar.Value = 100;
                    Toast($"{Store.DisplayTitle(game)} {game.LatestTag} instalado na pasta Recomp.");
                    Status($"Download concluído: {Store.DisplayTitle(game)} em {dest}.");
                }
                catch (OperationCanceledException)
                {
                    status.Text = "Download cancelado — nada foi trocado e o download foi apagado.";
                    Toast("Download cancelado.");
                }
                catch (Exception ex)
                {
                    status.Text = "Erro: " + Store.FriendlyError(ex) +
                        (string.IsNullOrWhiteSpace(game.LatestAssetName) ? "" : $" ({game.LatestAssetName})");
                    Toast("Erro no download: " + Store.FriendlyError(ex));
                    Status("Erro no download de " + Store.DisplayTitle(game) + ": " + Store.FriendlyError(ex));
                }
                finally
                {
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                    try { if (File.Exists(zipPath + ".part")) File.Delete(zipPath + ".part"); } catch { }
                    _recompDownloadCts?.Dispose(); _recompDownloadCts = null;
                    _downloadingGameId = "";
                    EndGameOp(game);
                    cancel.IsVisible = false; action.IsEnabled = true; openExtracted.IsEnabled = true;
                    if (_view == "downloads" && _downloadsView != null)
                        DispatcherTimer.RunOnce(() =>
                        { if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage); },
                            TimeSpan.FromSeconds(2));
                }
            };
            var badgeText = game.HasUpdate ? $"⬆ {game.LatestTag}"
                : !installed && !string.IsNullOrWhiteSpace(game.LatestTag) ? "não instalado"
                : !string.IsNullOrWhiteSpace(game.LatestTag) ? $"✓ {game.LatestTag}"
                : !string.IsNullOrWhiteSpace(game.LastChecked) ? "sem resposta" : "conferindo…";
            var badgeColor = game.HasUpdate || !installed ? Yellow : Green;
            var badge = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 3),
                Background = Panel2, BorderBrush = badgeColor, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = badgeText, Foreground = badgeColor, FontSize = 11.5, FontWeight = FontWeight.Bold } };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = {
                new TextBlock { Text = Store.DisplayTitle(game), Foreground = Text, FontSize = 15,
                    FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis }, badge } };
            var texts = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(EspItem, 0, EspItem, 0), Children = { titleRow } };
            // Sem linha de versão repetida: selo + botão já dizem
            // (⬆ nova / não instalado / ✓ em dia).
            texts.Children.Add(status);
            texts.Children.Add(bar);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center, Children = { openExtracted, action, cancel, retry, page } };
            var mini = new Border { Width = 44, Height = 66, CornerRadius = new CornerRadius(9),
                ClipToBounds = true, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Child = CoverControl(game, 44, 66) };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(mini);
            Grid.SetColumn(texts, 1); grid.Children.Add(texts);
            Grid.SetColumn(actions, 2); grid.Children.Add(actions);
            rows.Children.Add(new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(EspCard, EspItem), Child = grid });
        }
        var openGames = Btn("Pasta Recomp", Panel2, Text);
        openGames.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(Store.RecompRoot); } catch { }
            OpenFolder(Store.RecompRoot, "Pasta Recomp não encontrada.");
        };
        var openEmu = Btn("Pasta Emuladores", Panel2, Text);
        openEmu.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(EmuDir); } catch { }
            OpenFolder(EmuDir, "Pasta Emuladores não encontrada.");
        };
        var check = Btn("", Panel2, Text);
        check.Content = new Viewbox { Width = 17, Height = 17, Child = new Avalonia.Controls.Shapes.Path {
            Data = Geometry.Parse("M20 12a8 8 0 1 1-2.4-5.7 M20 3.4V8h-4.6"), Stroke = SideMuted,
            StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false } };
        check.Width = 38; check.MinHeight = 38; check.Padding = new Thickness(0);
        check.CornerRadius = new CornerRadius(19);
        ToolTip.SetTip(check, "Conferir atualizações");
        Avalonia.Automation.AutomationProperties.SetName(check, "Conferir atualizações");
        check.Click += async (_, _) =>
        {
            await Task.WhenAll(CheckUpdates(force: true), CheckAzahar());
            if (_view == "downloads" && _downloadingGameId == "") ReplacePreservingScroll(_downloadsView, DownloadsPage);
        };
        // Botões do topo na direita, alinhados com o título.
        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headGrid.Children.Add(PageTitle("Download"));
        var headBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 0, 0, 0),
            Children = { openEmu, openGames } };
        // Recarregar junto do ocultar, cápsula segmentada igual à
        // Biblioteca; só as pastas ficam atrás do ⋯.
        var headRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { headBtns, new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(23), Padding = new Thickness(4),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                    Children = { check, DiscreetToggle(headBtns, "Pastas") } } } } };
        Grid.SetColumn(headRight, 1); headGrid.Children.Add(headRight);
        // Sem teto de largura: título/botões/linhas na largura toda.
        return new StackPanel { Margin = new Thickness(EspPagina, 28, EspPagina, EspPagina), Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch, Children = {
            headGrid, rows } };
    }

    // Aba Apps: igual à seção "Apps para baixar" do relatório Software —
    // cards compactos, palco 96x96 com ícone oficial e dock contido.
    // Sem luz atrás do mouse aqui (pedido do Kawan).

    // Aba Emuladores: só o Azahar OFICIAL do GitHub, limpo, dentro
    // da pasta do DockHub (Emuladores\Azahar\azahar.exe), em formato
    // de ícone igual aos apps. Sem jogos na aba, sem configurações
    // na aba e sem preset forçado nosso: clicar abre o Azahar normal,
    // com as configurações nativas dele.
    static string EmuDir => Path.Combine(AppContext.BaseDirectory, "Emuladores");
    static string AzaharDir => Path.Combine(EmuDir, "Azahar");
    static string? AzaharExe()
    {
        var exe = Path.Combine(AzaharDir, "azahar.exe");
        return File.Exists(exe) ? exe : null;
    }
    Process? _runningAzahar;

    void LaunchAzahar()
    {
        if (_runningAzahar is { HasExited: true }) _runningAzahar = null;
        if (_runningAzahar is { HasExited: false })
        { Toast("Azahar já está aberto."); Status("Azahar já está aberto — abertura duplicada evitada."); return; }
        var exe = AzaharExe();
        if (exe == null)
        {
            Status("Azahar não encontrado dentro do DockHub — reinstala o DockHub pra ele vir junto.");
            Toast("Azahar não encontrado dentro do DockHub.");
            return;
        }
        try
        {
            // Abertura nativa: nenhum argumento, nenhuma config
            // gravada por nós — o Azahar abre do jeito dele.
            var psi = new ProcessStartInfo
            {
                // Abertura direta do exe (UseShellExecute=false):
                // com shell execute, mexer em Environment faz o
                // Process.Start falhar e o clique não abria nada.
                // Direto também permite limpar as variáveis do
                // DockHub single-file que podem quebrar o Qt.
                FileName = exe, UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            psi.Environment.Remove("DOTNET_BUNDLE_EXTRACT_BASE_DIR");
            psi.Environment.Remove("DOTNET_ROOT");
            var proc = Process.Start(psi) ?? throw new InvalidOperationException("o Azahar não iniciou");
            _runningAzahar = proc;
            var start = DateTime.Now;
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                var secs = Math.Max(0, (long)(DateTime.Now - start).TotalSeconds);
                if (ReferenceEquals(_runningAzahar, proc)) _runningAzahar = null;
                try { proc.Dispose(); } catch { }
                int code = -1; try { code = proc.ExitCode; } catch { }
                try { File.AppendAllText(Path.Combine(EmuDir, "azahar-launch.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} saiu em {secs}s codigo {code} exe {exe}\n"); } catch { }
                if (secs < 5 && code != 0)
                { Toast("Azahar fechou logo ao abrir (código " + code + ") — reinstala o DockHub."); Status("Azahar fechou em " + secs + "s, código " + code + ". Log em Emuladores\\azahar-launch.log."); }
                else { Toast("Azahar fechado (" + Store.FormatPlayTime(secs) + ").");
                Status("Azahar fechado. Tempo registrado: " + Store.FormatPlayTime(secs) + "."); }
            });
            Status("Abrindo o Azahar…");
            Toast("Azahar iniciado.");
            // Igual à aba Apps: DockHub fica visível; só o
            // emulador abre por cima. Nada de bandeja aqui.
        }
        catch (Exception ex) { Status("Não abriu o Azahar: " + ex.Message); Toast("Não abriu o Azahar."); }
    }

    Control Emu3dsPage()
    {
        // Grade de consoles, Azahar primeiro: card dele abre o
        // emulador direto; os outros consoles abrem a pasta de
        // ROMs deles (Emuladores\ROMs\<console>) até o emulador
        // de cada um entrar embutido. Pastas no canto superior
        // direito, igual à aba Download.
        var openEmu = Btn("Pasta Emuladores", Panel2, Text);
        openEmu.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(EmuDir); } catch { }
            OpenFolder(EmuDir, "Pasta Emuladores não encontrada.");
        };
        var openRoms = Btn("Pasta ROMs", Panel2, Text);
        openRoms.Click += (_, _) => OpenFolder(EnsureRomsFolders(), "Pasta ROMs não encontrada.");
        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(24, 28, 24, 0) };
        headGrid.Children.Add(PageTitle("Emuladores"));
        var headBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 0, 0, 0),
            Children = { openRoms, openEmu } };
        var headRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { headBtns, DiscreetToggle(headBtns, "Pasta ROMs e Pasta Emuladores") } };
        Grid.SetColumn(headRight, 1); headGrid.Children.Add(headRight);
        var wrap = new WrapPanel { Margin = new Thickness(24, 22, 24, 20),
            HorizontalAlignment = HorizontalAlignment.Left };
        // Azahar primeiro, em destaque: clicar abre o emulador.
        var version = AzaharInstalledVersion();
        wrap.Children.Add(ConsoleCard("Azahar", "Nintendo 3DS" + (version.Length > 0 ? " · " + version : ""),
            "#121a24", "#0f161f", "#4cc2ff", "app-azahar.png", () => LaunchAzahar(),
            "Azahar — clique pra abrir o emulador"));
        foreach (var (console, sub, c1, c2, accent) in new[]
        {
            ("NDS", "Nintendo DS · pasta de ROMs", "#141a21", "#0f151c", "#c9d4e0"),
            ("Switch", "Nintendo Switch · pasta de ROMs", "#1a1418", "#14161c", "#c97b6b"),
            ("GBA", "Game Boy Advance · pasta de ROMs", "#131a16", "#0f151c", "#a9b47c"),
            ("PSP", "PlayStation Portable · pasta de ROMs", "#12161d", "#10141a", "#8aa3b0"),
            ("PS2", "PlayStation 2 · pasta de ROMs", "#141824", "#10131c", "#9a93a8"),
            ("N64", "Nintendo 64 · pasta de ROMs", "#171a14", "#10151c", "#b0a86a"),
        })
        {
            var c = console;
            wrap.Children.Add(ConsoleCard(c, sub, c1, c2, accent, null,
                () => OpenFolder(Path.Combine(EnsureRomsFolders(), c), "Pasta de ROMs do " + c + " não encontrada."),
                c + " — clique pra abrir a pasta de ROMs"));
        }
        return new StackPanel { Children = { headGrid, wrap } };
    }

    // Card de console da grade de Emuladores: gradiente próprio,
    // ícone (quando tem) ou nome grande, clique/Enter executa.
    Border ConsoleCard(string name, string sub, string c1, string c2, string accent,
        string? icon, Action onOpen, string tip)
    {
        Control visual;
        if (icon != null)
        {
            var bmp = AssetBitmap(icon, Store.CoverBucketWidth(160, RenderScaling));
            visual = new Image { Width = 84, Height = 84, Stretch = Stretch.Uniform, Source = bmp,
                HorizontalAlignment = HorizontalAlignment.Center };
        }
        else
            visual = new TextBlock { Text = name, FontSize = 34, FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse(accent)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var stage = new Border { Height = 104, CornerRadius = new CornerRadius(18), ClipToBounds = true,
            Background = new SolidColorBrush(Color.Parse("#05070a")), BorderBrush = Hairline,
            BorderThickness = new Thickness(1),
            Child = new Grid { Children = { visual } } };
        var card = new Border
        {
            Width = 216, Margin = new Thickness(0, 0, 14, 14), Padding = new Thickness(16),
            CornerRadius = new CornerRadius(20), ClipToBounds = true, Focusable = true,
            BorderBrush = Hairline, BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse(c1), 0), new GradientStop(Color.Parse(c2), 1) }
            },
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel { Spacing = 10, Children = {
                stage,
                new TextBlock { Text = name, Foreground = Text, FontSize = 19,
                    FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = sub, Foreground = Muted, FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap } } }
        };
        card.Transitions = Trans(140);
        card.PointerEntered += (_, _) => card.BorderBrush =
            new SolidColorBrush(Color.Parse(accent));
        card.PointerExited += (_, _) => { if (!card.IsFocused || _lastInputPointer) card.BorderBrush = Hairline; };
        card.GotFocus += (_, e) => { if (ShowFocusVisual(e.NavigationMethod, _lastInputPointer) || card.IsPointerOver)
            card.BorderBrush = new SolidColorBrush(Color.Parse(accent)); };
        card.LostFocus += (_, _) => { if (!card.IsPointerOver) card.BorderBrush = Hairline; };
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            onOpen();
        };
        card.KeyDown += (_, e) => { if (e.Key == Key.Enter || e.Key == Key.Space) { onOpen(); e.Handled = true; } };
        ToolTip.SetTip(card, tip);
        Avalonia.Automation.AutomationProperties.SetName(card, tip);
        return card;
    }

    Control AppsPage()
    {
        var wrap = new WrapPanel { Margin = new Thickness(24, 22, 24, 20), ItemWidth = 150, ItemHeight = 164, HorizontalAlignment = HorizontalAlignment.Left }; // grade à esquerda
        foreach (var app in AppsCatalog.Apps) wrap.Children.Add(AppCard(app.Name, app.Icon, app.Url));
        var page = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top, Children = {
            new StackPanel { Margin = new Thickness(24, 28, 24, 0), HorizontalAlignment = HorizontalAlignment.Left, Children = {
                PageTitle("Aplicativos") } },
            wrap } };
        // Alinhado ao topo igual às outras telas (antes flutuava
        // no centro vertical, diferente do resto).
        var host = new Grid { Children = { page } };
        return host; // grade fixa alinhada à esquerda, sem esticar/centralizar
    }

    static bool IsAppInstalled(string name)
    {
        try
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var paths = name switch
            {
                "Brave" => new[] { Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"), Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe") },
                "WinRAR" => new[] { Path.Combine(pf, "WinRAR", "WinRAR.exe"), Path.Combine(pf86, "WinRAR", "WinRAR.exe") },
                "Steam" => new[] { Path.Combine(pf86, "Steam", "steam.exe"), Path.Combine(pf, "Steam", "steam.exe") },
                "MSI Afterburner" => new[] { Path.Combine(pf86, "MSI Afterburner", "MSIAfterburner.exe") },
                "Windhawk" => new[] { Path.Combine(pf, "Windhawk", "windhawk.exe") },
                "Revo Uninstaller" => new[] { Path.Combine(pf, "VS Revo Group", "Revo Uninstaller", "RevoUnin.exe"), Path.Combine(pf86, "VS Revo Group", "Revo Uninstaller", "RevoUnin.exe") },
                _ => Array.Empty<string>(),
            };
            return paths.Any(File.Exists);
        }
        catch { return false; }
    }
    Control AppCard(string name, string icon, string url)
    {
        var bmp = AssetBitmap(icon, Store.CoverBucketWidth(96, RenderScaling));
        var img = new Image { Width = 64, Height = 64, Stretch = Stretch.Uniform, Source = bmp,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var gloss = new Border { CornerRadius = new CornerRadius(27), IsHitTestVisible = false,
            Background = new LinearGradientBrush { StartPoint=new RelativePoint(0,0,RelativeUnit.Relative), EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
                GradientStops={ new GradientStop(Color.Parse("#38ffffff"),0), new GradientStop(Colors.Transparent,.45) } } };
        var stage = new Border
        {
            // Squircle estilo Mac: raio ~28% do palco, vidro por cima.
            Width = 96, Height = 96, CornerRadius = new CornerRadius(27), ClipToBounds = true,
            Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#66000000"), Blur = 18, OffsetY = 8 }),
            Child = new Grid { Children = { img, gloss } }, HorizontalAlignment = HorizontalAlignment.Center
        };
        var label = new TextBlock { Text = name, Foreground = Text, FontSize = 13.5, FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0), Width = 136 };
        // Só marca quem já está instalado; "baixar" em todos era repetido.
        var hint = new TextBlock { Text = IsAppInstalled(name) ? "✓ instalado" : "", MinHeight = 16,
            Foreground = Green, FontSize = 11.5, FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center, Width = 136 };
        var stack = new StackPanel { Width = 136, HorizontalAlignment = HorizontalAlignment.Center, Children = { stage, label, hint } };
        var card = new Border
        {
            Child = stack,
            Margin = new Thickness(7, 9, 7, 9), Width = 136, Focusable = true,
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
            RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative)
        };
        // Feixe lima→ciano na borda do palco no hover (identidade Software).
        IBrush Beam() => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#cfeaff"), 0), new GradientStop(Color.Parse("#4cc2ff"), 1) }
        };
        card.Transitions = Trans(140);
        void DockApp(bool on, double scale)
        {
            stage.BorderBrush = on ? Beam() : Hairline;
            stage.BorderThickness = new Thickness(on ? 1.5 : 1);
            card.RenderTransform = ReducedMotion || !on
                ? null
                : Avalonia.Media.Transformation.TransformOperations.Parse($"scale({scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}) translateY(-3px)");
        }
        Avalonia.Automation.AutomationProperties.SetName(card, $"{name}. Enter abre o site oficial de download.");
        bool focusVisual = false; // só teclado/controle; clique não prende
        void ClearHover(bool force)
        {
            if (!force && (card.IsPointerOver || (card.IsFocused && !_lastInputPointer))) return;
            focusVisual = false; DockApp(false, 1);
        }
        RegisterCardHover(card, ClearHover);
        card.PointerEntered += (_, _) => DockApp(true, 1.03);
        card.PointerExited += (_, _) => ClearHover(false);
        card.GotFocus += (_, e) => { focusVisual = ShowFocusVisual(e.NavigationMethod, _lastInputPointer); if (focusVisual || card.IsPointerOver) DockApp(true, 1.03); else ClearHover(true); };
        card.LostFocus += (_, _) => { focusVisual = false; DockApp(card.IsPointerOver && IsActive, 1.03); };
        card.PointerReleased += (_, _) => { if (!card.IsPointerOver) ClearHover(true); };
        card.KeyDown += (_, e) => { if (e.Key == Key.Enter || e.Key == Key.Space) { OpenUrl(url); e.Handled = true; } };
        card.PointerPressed += (_, e) => { if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return; focusVisual = false; _lastInputPointer = true; OpenUrl(url); Status($"Abrindo o site oficial de download do {name}…"); };
        return card;
    }

    void Select(Game g)
    {
        // Remontar a MESMA ficha (backup/editar/versão) preserva
        // rolagem e foco; abrir ficha nova nasce no topo.
        bool sameGameRebuild = _detail.IsVisible && _sel?.Id == g.Id;
        var detailOffset = sameGameRebuild
            ? _detail.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset ?? default
            : default;
        var detailFocus = sameGameRebuild ? CaptureFocus(_detail) : null;
        AmbientOff();
        SetCoveredViewsEnabled(false); // foco não alcança atrás da ficha
        _sel = g; _lastFocusedGameId = g.Id;
        bool wasHidden = !_detail.IsVisible;
        _detail.IsVisible = true;
        if (!ReducedMotion && (wasHidden || _detail.Opacity < 1))
        {
            // Continuidade card→ficha: nasce levemente menor/deslocada
            // e assenta, como se o card abrisse na tela. Reabrir no
            // meio da animação de saída também volta a 100% (nunca
            // ficha invisível).
            _detail.Transitions = Trans(260);
            if (wasHidden)
            {
                _detail.Opacity = 0;
                _detail.RenderTransformOrigin = new RelativePoint(.5, .35, RelativeUnit.Relative);
                _detail.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(0.99) translateY(10px)");
            }
            Dispatcher.UIThread.Post(() => { _detail.Opacity = 1; _detail.RenderTransform = null; }, DispatcherPriority.Render);
        }
        else { _detail.Opacity = 1; _detail.RenderTransform = null; }
        _ = CoverControl(g, 200, 300); // aquece o cache da capa pro banner
        bool running = _running.ContainsKey(g.Id);
        bool configured = File.Exists(g.ExePath);
        // Exe existe de verdade = Jogar, sempre. Sem exe = Configurar.
        var play = Btn(running ? "● Jogando agora" : !configured ? "⚙ Configurar executável" : "▶  Jogar", Accent, Brushes.Black);
        play.MinWidth = 180; play.MinHeight = 52; play.FontSize = 16; play.CornerRadius = new CornerRadius(999);
        play.FontSize = 18; play.MinHeight = 52; play.IsEnabled = !running; play.MinWidth = 220; play.CornerRadius = new CornerRadius(999); play.HorizontalAlignment = HorizontalAlignment.Left;
        // Jogar é a ação principal da ficha: preenchido no azul
        // Windows 11 (#0078d4) com texto branco, destacando do
        // resto em pílula escura. Configurar/jogando seguem calmos.
        if (configured && !running)
        {
            play.Background = AccentFill;
            play.Foreground = Brushes.White;
            play.BorderBrush = AccentFill;
        }
        play.Click += async (_, _) =>
        {
            if (!configured)
            {
                var edited = await EditDialog(g);
                if (edited != null) { Persist(); Refresh(); Select(g); _ = CheckUpdates(force: true, only: g); }
            }
            else Play(g);
        };
        var playAnyway = Btn($"⬇ Atualizar pra {g.LatestTag}", Panel2, Yellow);
        playAnyway.IsVisible = configured && g.HasUpdate && !running;
        playAnyway.Click += (_, _) => _showView?.Invoke("downloads"); // aba Download instala direto
        // Aba Arquivos compacta e moderna: pílulas curtas com ícone
        // vetorial, uma fileira só. Copiar caminho saiu da ficha
        // (continua no menu do card e na aba Backups).
        Button FileBtn(string label, string icon, string colorHex, string tip)
        {
            var glyph = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(Color.Parse(colorHex)),
                StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                Width = 24, Height = 24, IsHitTestVisible = false,
            };
            var b = Btn(label, Panel2, Text);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = {
                new Viewbox { Width = 16, Height = 16, Child = glyph, VerticalAlignment = VerticalAlignment.Center } } };
            if (label != "") content.Children.Add(new TextBlock { Text = label, FontSize = 13,
                FontWeight = FontWeight.SemiBold, Foreground = Text, VerticalAlignment = VerticalAlignment.Center });
            b.Content = content;
            b.MinHeight = 38; b.Padding = new Thickness(label == "" ? 11 : 16, 0); b.CornerRadius = new CornerRadius(19);
            b.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, tip);
            return b;
        }
        var openGameDir = FileBtn("Pasta do jogo", "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z", "#c9d4e0", "Abrir pasta do jogo");
        openGameDir.Click += (_, _) => OpenFolder(Store.RecompFolder(g), "Pasta do jogo não encontrada. Configure o executável.");
        var openSaveDir = FileBtn("Pasta de save", "M5 3h11l3 3v13a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M8 3v5h8V3 M8 21v-7h8v7", "#c9d4e0", "Abrir pasta de save");
        openSaveDir.Click += (_, _) => OpenFolder(g.SavePath, "Pasta de save não configurada ou não encontrada.");
        var backupBtn = Btn("Fazer backup do save agora", Panel2, Text);
        backupBtn.HorizontalAlignment = HorizontalAlignment.Left;
        backupBtn.Click += async (_, _) =>
        {
            if (!TryBeginGameOp(g, "fazer backup")) return;
            backupBtn.IsEnabled = false; backupBtn.Content = "Fazendo backup…";
            try
            {
                var b = await Task.Run(() => Store.MakeBackup(g, "manual"));
                Status(b != null ? $"Backup criado: {Store.BackupLabel(b).When}" : "Pasta de save não configurada ou não encontrada.");
                Toast(b != null ? $"Backup de {Store.DisplayTitle(g)} criado." : "Pasta de save não configurada ou não encontrada.");
            }
            catch (Exception ex) { Status("Erro no backup: " + Store.FriendlyError(ex)); Toast("Erro no backup: " + Store.FriendlyError(ex)); }
            finally { EndGameOp(g); }
            if (_sel == g) Select(g);
        };
        var rescan = FileBtn("Reescanear", "M20 12a8 8 0 1 1-2.4-5.7 M20 3.4V8h-4.6", "#4cc2ff", "Reescanear a pasta do recomp já selecionada: executável, save e versão");
        rescan.Click += async (_, _) =>
        {
            var dir = Store.RecompFolder(g);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            { Toast("Pasta do recomp não encontrada — configure no Editar."); return; }
            if (!TryBeginGameOp(g, "reescanear")) return;
            rescan.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => Store.RescanFolder(g, dir));
                if (result.Ok)
                {
                    Persist(); Refresh();
                    Toast(result.Version != null ? $"Pasta reescaneada — versão {result.Version}." : "Pasta reescaneada.");
                    Status(result.Version != null ? $"{Store.DisplayTitle(g)}: pasta reescaneada, versão {result.Version}." : $"{Store.DisplayTitle(g)}: pasta reescaneada.");
                }
                else Toast("Não deu pra reescanear a pasta do recomp.");
            }
            finally { EndGameOp(g); }
            if (_sel == g) Select(g);
            _ = CheckUpdates(force: true, only: g);
        };
        var edit = FileBtn("Editar", "M12 20h9 M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z", "#c9d4e0", "Editar jogo");
        edit.Click += async (_, _) =>
        {
            if (_running.ContainsKey(g.Id) || _busyGames.Contains(g.Id)) { Toast($"{Store.DisplayTitle(g)} está ocupado — espere terminar antes de editar."); return; }
            var edited = await EditDialog(g);
            if (edited != null) { Persist(); Refresh(); Select(g); _ = CheckUpdates(force: true, only: g); }
        };
        var healthBtn = FileBtn("Saúde", "M12 21s-7-4.6-9.5-9A5.5 5.5 0 0 1 12 6a5.5 5.5 0 0 1 9.5 6C19 16.4 12 21 12 21z", "#c9d4e0", "Saúde do jogo em 1 clique");
        healthBtn.Click += async (_, _) =>
        {
            var lines = Store.GameHealth(g).Select(h => (h.Ok ? "✓ " : "⚠ ") + h.Text);
            await Confirm("Saúde de " + Store.DisplayTitle(g) + ":\n\n" + string.Join("\n", lines), "Fechar", single: true);
        };
        // Remover discreto: sem caixa, texto pequeno e apagado no
        // canto direito, longe das ações principais da ficha.
        var remove = Btn("Remover da biblioteca", Brushes.Transparent, new SolidColorBrush(Color.Parse("#e08a80")));
        remove.HorizontalAlignment = HorizontalAlignment.Right;
        remove.BorderThickness = new Thickness(0);
        remove.MinHeight = 32; remove.Padding = new Thickness(10, 4);
        remove.CornerRadius = new CornerRadius(999);
        remove.FontSize = 12; remove.FontWeight = FontWeight.Normal;
        remove.Opacity = .9;
        remove.PointerEntered += (_, _) => remove.Opacity = 1;
        remove.PointerExited += (_, _) => remove.Opacity = .9;
        remove.Click += async (_, _) =>
        {
            if (_running.ContainsKey(g.Id) || _busyGames.Contains(g.Id)) { Toast($"{Store.DisplayTitle(g)} está ocupado — espere terminar antes de remover."); return; }
            if (await Confirm($"Remover {g.Name} da biblioteca? Os backups são mantidos.", "Remover", destructive: true))
            { _games.Remove(g); _sel = null; Persist(); _detail.IsVisible = false; SetCoveredViewsEnabled(true); Refresh(); Status($"{Store.DisplayTitle(g)} removido."); }
        };

        var backups = new StackPanel { Spacing = 8 };
        var list = Store.ListBackups(g);
        if (list.Count == 0)
            backups.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 10),
                Background = new SolidColorBrush(Color.Parse("#b3101318")), BorderBrush = Hairline, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = "Nenhum backup ainda — o primeiro nasce ao jogar ou em Fazer backup agora.",
                    Foreground = Muted, FontSize = 12.5 }
            });
        foreach (var b in list)
        {
            var path = b;
            var (when, reason) = Store.BackupLabel(path);
            Border SavePill(string text, IBrush fg, string bg = "#2621262e") => new()
            {
                CornerRadius = new CornerRadius(999), Padding = new Thickness(11, 4),
                Background = new SolidColorBrush(Color.Parse(bg)),
                BorderBrush = Hairline, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, Foreground = fg, FontSize = 11.5, FontWeight = FontWeight.Bold }
            };
            var sizePillText = new TextBlock { Text = "calculando…", Foreground = Muted, FontSize = 11.5, FontWeight = FontWeight.Bold };
            var sizePill = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(11, 4),
                Background = new SolidColorBrush(Color.Parse("#2621262e")), BorderBrush = Hairline,
                BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = sizePillText };
            _ = Task.Run(() =>
            {
                var size = Store.DirSize(path);
                Dispatcher.UIThread.Post(() => sizePillText.Text = Store.FormatSize(size));
            });
            Button PillBtn(string text, IBrush bg, IBrush fg)
            {
                var btn = Btn(text, bg, fg);
                btn.MinHeight = 34; btn.Padding = new Thickness(15, 4);
                btn.CornerRadius = new CornerRadius(999); btn.FontSize = 12.5;
                return btn;
            }
            var rb = PillBtn("Restaurar", Green, Brushes.Black);
            rb.Click += async (_, _) =>
            {
                if (!TryBeginGameOp(g, "restaurar")) return; // trava antes de confirmar
                try
                {
                    if (await Confirm("Restaurar este backup? O save atual é guardado antes, numa cópia de segurança.", "Restaurar"))
                    {
                        await Task.Run(() => Store.Restore(g, path));
                        Status("Save restaurado."); Toast($"Save de {Store.DisplayTitle(g)} restaurado.");
                    }
                }
                catch (Exception ex) { Status("Erro ao restaurar: " + Store.FriendlyError(ex)); Toast("Erro ao restaurar: " + Store.FriendlyError(ex)); }
                finally { EndGameOp(g); }
                if (_sel == g) Select(g);
            };
            var zb = PillBtn(".zip", Panel2, Text);
            zb.Click += async (_, _) =>
            {
                if (!TryBeginGameOp(g, "exportar backup")) return;
                try
                {
                    var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Exportar backup em .zip",
                        SuggestedFileName = $"{Store.DisplayTitle(g)} - {when.Replace(" · ", " ").Replace("/", "-").Replace(":", "h")}.zip",
                        FileTypeChoices = new[] { new FilePickerFileType("Arquivo .zip") { Patterns = new[] { "*.zip" } } }
                    });
                    if (file == null) return;
                    await Task.Run(() => Store.ExportBackupZip(path, file.Path.LocalPath));
                    Toast($"Backup de {Store.DisplayTitle(g)} exportado em .zip.");
                }
                catch (Exception ex) { Toast("Erro ao exportar: " + Store.FriendlyError(ex)); }
                finally { EndGameOp(g); }
            };
            var del = PillBtn("✕", Panel2, new SolidColorBrush(Color.Parse("#e08a80")));
            del.MinWidth = 38; del.Padding = new Thickness(0, 4);
            del.Margin = new Thickness(24, 0, 0, 0); // destrutivo afastado dos demais
            ToolTip.SetTip(del, "Apagar este backup");
            Avalonia.Automation.AutomationProperties.SetName(del, $"Apagar backup de {when}");
            del.Click += async (_, _) =>
            {
                if (!TryBeginGameOp(g, "apagar backup")) return;
                try
                {
                    if (await Confirm($"Apagar o backup de {when} ({reason})? Não dá pra desfazer.", "Apagar", destructive: true))
                    {
                        await Task.Run(() => Directory.Delete(path, true));
                        Toast("Backup apagado.");
                    }
                }
                catch (Exception ex) { Toast("Erro ao apagar: " + Store.FriendlyError(ex)); }
                finally { EndGameOp(g); }
                if (_sel == g) Select(g);
            };
            var pills = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
                SavePill(when, Text), SavePill(reason, Accent), sizePill } };
            foreach (var pill in pills.Children) pill.Margin = new Thickness(0, 0, 8, 0);
            bool pinned = Store.IsPinnedBackup(path);
            var pinBtn = PillBtn(pinned ? "Fixado" : "Fixar", pinned ? Green : Panel2, pinned ? Brushes.Black : Text);
            pinBtn.Click += (_, _) =>
            {
                try { Store.SetPinnedBackup(path, !pinned); Toast(!pinned ? "Backup fixado — fora da limpeza automática." : "Backup desafixado."); }
                catch (Exception ex) { Toast("Erro ao fixar: " + Store.FriendlyError(ex)); }
                if (_sel == g) Select(g);
            };
            var saveActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center, Children = { rb, pinBtn, zb, del } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(pills);
            Grid.SetColumn(saveActions, 1); grid.Children.Add(saveActions);
            backups.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#b3101318")),
                BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(999), Padding = new Thickness(14, 9),
                HorizontalAlignment = HorizontalAlignment.Stretch, Child = grid,
            });
        }

        var updateBox = new StackPanel { Spacing = 8 };
        if (!GitHub.HasRepo(g))
        {
            updateBox.Children.Add(new TextBlock { Text = "Sem repositório ligado. Edite o jogo para ligar um.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            // Relato claro: de qual versão pra qual, quando saiu, o que
            // muda e o caminho pra baixar na mão (só sinaliza, sem baixar).
            var from = string.IsNullOrWhiteSpace(g.InstalledVersion) ? "versão não identificada" : g.InstalledVersion;
            if (g.HasUpdate)
            {
                updateBox.Children.Add(new TextBlock
                {
                    Text = $"⬆ Atualização do recomp: {from} → {g.LatestTag}" +
                           (string.IsNullOrWhiteSpace(g.LatestDate) ? "" : $" · lançada em {g.LatestDate}"),
                    Foreground = Yellow, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(g.LatestName) && g.LatestName != g.LatestTag)
                    updateBox.Children.Add(new TextBlock { Text = g.LatestName, Foreground = Text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            }
            else if (!string.IsNullOrWhiteSpace(g.LatestTag))
                updateBox.Children.Add(new TextBlock
                {
                    Text = $"✓ Recomp na última versão ({g.LatestTag})" +
                           (string.IsNullOrWhiteSpace(g.LatestDate) ? "" : $" · lançada em {g.LatestDate}"),
                    Foreground = Green, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
                });
            // Sem pílulas nem linhas repetindo a faixa do banner:
            // manchete + novidades + ação. Só a versão do jogo entra,
            // porque ela não aparece em nenhum outro lugar da aba.
            if (!string.IsNullOrWhiteSpace(g.GameVersion))
                updateBox.Children.Add(Info("Versão do jogo", g.GameVersion));
            if (!string.IsNullOrWhiteSpace(g.LatestNotes))
            {
                updateBox.Children.Add(new TextBlock { Text = "NOVIDADES", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Muted });
                updateBox.Children.Add(new TextBlock { Text = GitHub.RetranslateNotes(g.LatestNotes), Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            }
            if (g.HasUpdate)
            {
                var row = new WrapPanel();
                bool forgejo = GitHub.ParseForgejoRepo(g.GithubRepo) != null;
                var dl = Btn(RecompInstaller.HasDownloadAsset(g) ? $"Baixar {g.LatestTag} no Download"
                    : forgejo ? $"Abrir última release estável ({g.LatestTag})" : "Abrir página da release", Green, Brushes.Black);
                dl.Click += (_, _) =>
                {
                    if (RecompInstaller.HasDownloadAsset(g)) _showView?.Invoke("downloads");
                    else OpenUrl(string.IsNullOrWhiteSpace(g.LatestAssetUrl) ? g.LatestPageUrl : g.LatestAssetUrl);
                };
                var page = Btn("Página da release", Panel2, Text);
                page.Click += (_, _) => OpenUrl(g.LatestPageUrl);
                // Ações raras discretas, sem caixa: texto pequeno apagado.
                Button Quiet(string text)
                {
                    var q = Btn(text, Brushes.Transparent, Muted);
                    q.MinHeight = 32; q.Padding = new Thickness(10, 4);
                    q.BorderThickness = new Thickness(0); q.FontSize = 12.5;
                    q.FontWeight = FontWeight.Normal; q.Opacity = .8;
                    q.PointerEntered += (_, _) => q.Opacity = 1;
                    q.PointerExited += (_, _) => q.Opacity = .8;
                    return q;
                }
                var mark = Quiet("Já atualizei");
                mark.Click += (_, _) => { g.InstalledVersion = g.LatestTag; Persist(); Refresh(); Select(g); Status($"{g.Name} marcado na versão {g.LatestTag}."); };
                var ignore = Quiet($"Ignorar {g.LatestTag}");
                ignore.Click += (_, _) => { g.IgnoredVersion = g.LatestTag; Persist(); Refresh(); Select(g); Toast($"{g.LatestTag} ignorada para {g.Name}."); };
                var pin = Quiet("Fixar na atual");
                pin.Click += (_, _) =>
                {
                    g.PinnedVersion = string.IsNullOrWhiteSpace(g.InstalledVersion) ? g.LatestTag : g.InstalledVersion;
                    Persist(); Refresh(); Select(g); Toast($"{g.Name} fixado em {g.PinnedVersion}.");
                };
                foreach (var b in new[] { dl, page, mark, ignore, pin }) { b.Margin = new Thickness(0, 0, 10, 10); row.Children.Add(b); }
                updateBox.Children.Add(row);
            }
            if (!string.IsNullOrWhiteSpace(g.IgnoredVersion) || !string.IsNullOrWhiteSpace(g.PinnedVersion))
            {
                updateBox.Children.Add(Info("Ignorada / fixada",
                    string.Join(" · ", new[] {
                        string.IsNullOrWhiteSpace(g.IgnoredVersion) ? "" : $"ignorando {g.IgnoredVersion}",
                        string.IsNullOrWhiteSpace(g.PinnedVersion) ? "" : $"fixado em {g.PinnedVersion}" }.Where(x => x != ""))));
                var unpin = Btn("Voltar a sinalizar", Panel2, Text);
                unpin.Click += (_, _) => { g.IgnoredVersion = ""; g.PinnedVersion = ""; Persist(); Refresh(); Select(g); };
                updateBox.Children.Add(unpin);
            }
            if (!g.HasUpdate && !string.IsNullOrWhiteSpace(g.LatestPageUrl))
            {
                var page = Btn(GitHub.ParseForgejoRepo(g.GithubRepo) != null
                    ? $"Última release estável ({g.LatestTag})" : "Página da release", Panel2, Text);
                page.Click += (_, _) => OpenUrl(g.LatestPageUrl);
                updateBox.Children.Add(page);
            }
        }

        // Ficha mesclada: print DK Bananza (hero largo, capa vertical
        // sobreposta, eyebrow console/gênero, título grande, baseado
        // em, chips, Jogar ciano à direita, voltar pílula) + Steam
        // Diablo (banner full-bleed ponta a ponta, faixa translúcida
        // de infos em 1 linha embaixo).
        // Voltar: só seta em círculo de vidro, na cor do jogo.
        var back = BackButton(GameAccent(g));
        back.Margin = new Thickness(24);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.VerticalAlignment = VerticalAlignment.Top;
        back.Click += (_, _) => CloseDetail();

        var bannerArt = new Grid();
        void AddArt(Bitmap bmp) => bannerArt.Children.Insert(0, HeroImg(g, bmp));
        Bitmap? cachedHero = null;
        lock (_cacheLock)
        {
            var heroAsset = HeroAsset(g) ?? "";
            int heroBucket = Store.HeroBucketWidth(Bounds.Width > 0 ? Bounds.Width : 1600, RenderScaling);
            foreach (var kv in _heroCache)
            {
                var sep = kv.Key.LastIndexOf('|');
                if (sep > 0 && kv.Key[..sep] == heroAsset &&
                    int.TryParse(kv.Key[(sep + 1)..], out var b) && b >= heroBucket)
                { cachedHero = kv.Value; break; }
            }
        }
        if (cachedHero != null) AddArt(cachedHero);
        else _ = Task.Run(() => { var loaded = Hero(g); if (loaded != null) Dispatcher.UIThread.Post(() => AddArt(loaded)); });
        var bannerVeil = new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#1a000000"), 0), new GradientStop(Color.Parse("#00000000"), .42), new GradientStop(Color.Parse("#d9000000"), 1) } } };
        var bannerShade = new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#99000000"), 0), new GradientStop(Color.Parse("#33000000"), .48), new GradientStop(Color.Parse("#00000000"), .78) } } };
        // Janela menor: capa/título encolhem e o Jogar sobe, sem
        // sobrepor título, capa nem faixa.
        bool narrow = Bounds.Width > 0 && Bounds.Width < 1180;
        double coverW = narrow ? 132 : 190, coverH = narrow ? 198 : 285;
        var coverOverlay = new Border
        {
            Width = coverW, Height = coverH, CornerRadius = new CornerRadius(12), ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.Parse("#66ffffff")), BorderThickness = new Thickness(1),
            Margin = new Thickness(36, 0, 0, 76),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#aa000000"), Blur = 28, OffsetY = 10 }),
            Child = CoverControl(g, coverW, coverH)
        };
        var actions = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#8c101318")), BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(EspCard, EspItem),
            Margin = new Thickness(0, 0, 36, narrow ? 150 : 76),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { play, playAnyway } }
        };
        var bannerTitle = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(narrow ? 188 : 252, 0, narrow ? 36 : 330, 82),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                new TextBlock { Text = Eyebrow(g), FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Accent },
                new TextBlock { Text = string.IsNullOrWhiteSpace(g.OriginalName) ? g.Name : g.OriginalName,
                    FontSize = narrow ? 32 : 44, FontWeight = FontWeight.SemiBold, Foreground = Text, TextWrapping = TextWrapping.Wrap },
            }
        };

        Control Pill(string label, string value, IBrush fg) => new Border
        {
            Background = new SolidColorBrush(Color.Parse("#2621262e")), BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 5), Margin = new Thickness(8, 0, 0, 0),
            Child = PillText(label, value, fg)
        };
        static TextBlock PillText(string label, string value, IBrush fg)
        {
            var t = new TextBlock { FontSize = 12.5, Foreground = Muted, Text = label + "  " };
            t.Inlines!.Add(new Avalonia.Controls.Documents.Run(value) { Foreground = fg, FontWeight = FontWeight.SemiBold });
            return t;
        }
        // Faixa translúcida no pé do banner (sobre a arte, full-bleed).
        // Infos no canto esquerdo, alinhadas com capa/título.
        var stripPills = new List<Control>
        {
            Pill("STATUS", running ? "Jogando agora" : configured ? "Instalado" : "Configurar", running || configured ? Green : Yellow),
            Pill("TEMPO JOGADO", Store.FormatPlayTime(g.PlaySeconds), Text),
            Pill("ÚLTIMA VEZ", string.IsNullOrWhiteSpace(g.LastPlayed) ? "nunca" : g.LastPlayed, Text),
            Pill("RECOMP", string.IsNullOrWhiteSpace(g.InstalledVersion) ? "—" : g.InstalledVersion, Text),
            Pill("BACKUP", Store.BackupHealth(g, list).Label,
                Store.BackupHealth(g, list).Level switch { 2 => Green, 1 => Yellow, _ => new SolidColorBrush(Color.Parse("#e08a80")) })
        };
        // Segurança da versão na mesma faixa: tem nova ou está em dia.
        if (g.HasUpdate)
            stripPills.Add(Pill("ATUALIZAÇÃO",
                $"{(string.IsNullOrWhiteSpace(g.InstalledVersion) ? "?" : g.InstalledVersion)} → {g.LatestTag}", Yellow));
        else if (!string.IsNullOrWhiteSpace(g.LatestTag))
            stripPills.Add(Pill("ATUALIZAÇÃO", "em dia", Green));
        if (!string.IsNullOrWhiteSpace(g.GameVersion))
            stripPills.Add(Pill("JOGO", g.GameVersion, Text));
        // Tamanho da pasta do RECOMP selecionada na faixa (inteira,
        // com ROM/assets das subpastas — não só a subpasta do exe).
        // Mostra o guardado e remede de verdade em segundo plano ao
        // abrir a ficha: registro antigo com tamanho da subpasta
        // (Longshot 2,8 MB) se corrige sozinho, sem travar a tela.
        if (g.FolderSizeBytes > 0)
            stripPills.Add(Pill("TAMANHO", Store.FormatSize(g.FolderSizeBytes), Text));
        // Tela larga: fatias iguais na faixa toda. Janela estreita:
        // pílulas quebram pra linha de baixo em vez de cortar texto.
        var stripGrid = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 };
        var stripWrap = new WrapPanel();
        var strip = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#59101318")), BorderBrush = new SolidColorBrush(Color.Parse("#33ffffff")), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(36, 14, 36, 14), MinHeight = 58,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = stripGrid
        };
        void FitStrip()
        {
            bool narrowStrip = strip.Bounds.Width > 0 && strip.Bounds.Width < 1150;
            Panel target = narrowStrip ? stripWrap : stripGrid;
            if (strip.Child == target && target.Children.Count == stripPills.Count) return;
            stripGrid.Children.Clear(); stripWrap.Children.Clear();
            for (int i = 0; i < stripPills.Count; i++)
            {
                stripPills[i].Margin = narrowStrip ? new Thickness(0, 0, 8, 6)
                    : new Thickness(i == 0 ? 0 : 8, 0, i == 0 ? 4 : 0, 0);
                target.Children.Add(stripPills[i]);
            }
            strip.Child = target;
        }
        strip.SizeChanged += (_, _) => FitStrip(); FitStrip();
        var recompDir = Store.RecompFolder(g);
        var sizeKey = g.Id + "|" + recompDir;
        // Remede ao abrir a ficha se o peso zerou (editar trocou a
        // pasta/exe) ou a última remedida passou de 5 min — a trava
        // antiga de 1x por sessão deixava o peso velho/zerado preso
        // depois de editar a pasta do Zelda na mesma sessão.
        bool sizeStale = g.FolderSizeBytes <= 0
            || !_folderSizeMeasuredAt.TryGetValue(sizeKey, out var measuredAt)
            || DateTime.UtcNow - measuredAt > TimeSpan.FromMinutes(5);
        if (configured && Directory.Exists(recompDir) && sizeStale
            && _folderSizeInFlight.Add(sizeKey))
        {
            _folderSizeMeasuredAt[sizeKey] = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                var size = Store.DirSize(recompDir, fresh: true);
                Dispatcher.UIThread.Post(() =>
                {
                    _folderSizeInFlight.Remove(sizeKey);
                    bool changed = size > 0 && g.FolderSizeBytes != size;
                    if (changed) { g.FolderSizeBytes = size; }
                    if (!string.Equals(g.RecompFolderPath, recompDir, StringComparison.OrdinalIgnoreCase))
                    { g.RecompFolderPath = recompDir; changed = true; }
                    if (changed)
                    {
                        Persist();
                        if (_sel == g) Select(g);
                    }
                });
            });
        }
        var banner = new Border
        {
            Height = narrow ? 460 : 560, ClipToBounds = true,
            Child = new Grid { Children = { bannerArt, bannerShade, bannerVeil, strip, coverOverlay, bannerTitle, actions, back } }
        };

        // Abas clicáveis da ficha: uma seção por vez, sem rolagem longa.
        // Jogo novo abre em Atualizações se tiver versão nova, senão
        // Arquivos; na mesma ficha a aba escolhida fica (backup/editar
        // remontam a ficha sem trocar de aba).
        if (_detailTabGame != g.Id) { _detailTabGame = g.Id; _detailTab = g.HasUpdate ? "atualizacoes" : "arquivos"; }
        Border Panel(params Control[] rows)
        {
            var stack = new StackPanel { Spacing = 8 };
            foreach (var r in rows) stack.Children.Add(r);
            return new Border
            {
                Background = Glass, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 16), Child = stack
            };
        }
        // Arquivos com contexto: pasta/executável/save/tamanho/versão
        // em linhas alinhadas, sem deixar a aba só com pílulas soltas.
        Control FileInfo(string label, string value)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), ColumnSpacing = 16 };
            row.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 12.5, FontWeight = FontWeight.Bold });
            var v = new TextBlock { Text = string.IsNullOrWhiteSpace(value) ? "não configurado — Editar" : value,
                Foreground = Text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(v, 1); row.Children.Add(v);
            return row;
        }
        var arquivosInfo = Panel(
            FileInfo("Pasta do recomp", Store.RecompFolder(g)),
            FileInfo("Executável", g.ExePath),
            FileInfo("Pasta de save", Directory.Exists(g.SavePath) ? g.SavePath
                : string.IsNullOrWhiteSpace(g.SavePath) ? "" : g.SavePath + " (ainda sem save atual)"),
            FileInfo("Tamanho da pasta", g.FolderSizeBytes > 0 ? Store.FormatSize(g.FolderSizeBytes) : "ainda não medido"),
            FileInfo("Versão do recomp", g.InstalledVersion));
        var panels = new Dictionary<string, Border>
        {
            // Arquivos: só as pílulas soltas, sem faixa extensa atrás.
            ["arquivos"] = new Border { Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Child = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch, Children = {
                    new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { edit, openGameDir, openSaveDir, rescan, healthBtn } },
                    arquivosInfo } } },
            ["atualizacoes"] = Panel(updateBox),
            ["saves"] = new Border { Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0), Child = new StackPanel { Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Stretch, Children = { backupBtn, backups } } },
        };
        var tabBtns = new Dictionary<string, Button>();
        void PaintTabs()
        {
            foreach (var (key, b) in tabBtns)
            {
                bool active = _detailTab == key;
                b.Background = active ? PillDark : Brushes.Transparent;
                b.Foreground = active ? Accent : Muted;
                b.BorderBrush = Brushes.Transparent;
                panels[key].IsVisible = active;
            }
        }
        // Abas em cápsula segmentada discreta, igual ao padrão
        // das fotos: ativo em pílula escura com texto azul.
        var tabGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), ColumnSpacing = 4 };
        var tabBar = new Border { Background = new SolidColorBrush(Color.Parse("#141619")), BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Left, Child = tabGrid };
        foreach (var (key, label) in new[] { ("arquivos", "Arquivos"),
                ("atualizacoes", g.HasUpdate ? "Atualizações  ●" : "Atualizações"), ("saves", "Saves") })
        {
            var b = Btn(label, Brushes.Transparent, Muted);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.MinHeight = 36; b.Padding = new Thickness(22, 6); b.CornerRadius = new CornerRadius(999);
            b.BorderThickness = new Thickness(0);
            b.FontSize = 14; b.BorderThickness = new Thickness(1);
            var k = key;
            b.Click += (_, _) => { _detailTab = k; PaintTabs(); AnimateIn(panels[k], 0, 8, 180); };
            Avalonia.Automation.AutomationProperties.SetName(b, "Aba " + label.Replace("  ●", ""));
            tabBtns[key] = b;
            Grid.SetColumn(b, tabGrid.Children.Count); tabGrid.Children.Add(b);
        }
        PaintTabs();
        // Conteúdo abaixo do banner: largura maior (1680) e alinhado
        // à esquerda com a capa/faixa (36px), sem o bloco estreito
        // centralizado que deixava vazio dos dois lados em 1440p.
        var inner = new StackPanel
        {
            // Sem teto de largura: abas/painéis ocupam a largura toda
            // alinhados com capa/faixa (36px), sem vazio à direita.
            Margin = new Thickness(36, 26, 36, 36), Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { tabBar, ElegantLine(opacity: .4),
                panels["arquivos"], panels["atualizacoes"], panels["saves"], remove }
        };
        var content = new StackPanel { Spacing = 0, Children = { banner, inner } };
        // Fundo igual antes: arte do jogo desfocada full-bleed atrás
        // de tudo + véu pra leitura. Sem camada opaca por cima.
        var bgHolder = new Grid { Background = Bg };
        var cached = _coverCache.TryGetValue(CacheKey(g), out var cb) ? cb : null;
        void AddBlurred(Bitmap bmp)
        {
            var fi = HeroImg(g, bmp);
            fi.Effect = new Avalonia.Media.BlurEffect { Radius = 36 };
            fi.Opacity = 0; fi.Transitions = Trans(420);
            bgHolder.Children.Insert(0, fi);
            Dispatcher.UIThread.Post(() => fi.Opacity = .55, DispatcherPriority.Render);
        }
        Bitmap? cachedHeroBg = null;
        lock (_cacheLock) _heroCache.TryGetValue(HeroAsset(g) ?? "", out cachedHeroBg);
        if (cachedHeroBg != null) AddBlurred(cachedHeroBg);
        else _ = Task.Run(() => { var loaded = Hero(g); if (loaded != null) Dispatcher.UIThread.Post(() => AddBlurred(loaded)); });
        var veil = new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#59000000"), 0), new GradientStop(Color.Parse("#b3000000"), .55), new GradientStop(Color.Parse("#e6000000"), 1) } } };
        // Fundo tingido pela arte: cor média da capa escurecida tinge o
        // véu da ficha (fallback navy se não der pra amostrar).
        void Tint(Bitmap bmp)
        {
            try
            {
                using var tiny = bmp.CreateScaledBitmap(new PixelSize(1, 1));
                var buf = new byte[4];
                var ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
                try { tiny.CopyPixels(new PixelRect(0,0,1,1), ptr, 4, 4);
                      System.Runtime.InteropServices.Marshal.Copy(ptr, buf, 0, 4); }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr); }
                var c = Color.FromArgb(255, (byte)(buf[2]*.45), (byte)(buf[1]*.45), (byte)(buf[0]*.45));
                veil.Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0,0,RelativeUnit.Relative), EndPoint = new RelativePoint(0,1,RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(0x66,c.R,c.G,c.B),0),
                                      new GradientStop(Color.FromArgb(0xd9,(byte)(c.R*.6),(byte)(c.G*.6),(byte)(c.B*.6)),.55),
                                      new GradientStop(Color.Parse("#f2000000"),1) } };
            } catch { }
        }
        if (cached != null) Tint(cached);
        else if (!string.IsNullOrWhiteSpace(Store.EffectiveCover(g)))
            _ = Task.Run(() => { var l = Cover(g, 240); if (l != null) Dispatcher.UIThread.Post(() => Tint(l)); });
        _detail.Child = new Grid { Children = { bgHolder, veil,
            new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } };
        if (sameGameRebuild)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var sv = _detail.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
                if (sv != null) sv.Offset = detailOffset;
                if (detailFocus != null) RestoreFocus(_detail, detailFocus);
                else if (!_lastInputPointer)
                    (play.IsEnabled ? play : back).Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Loaded);
        }
        else if (!_lastInputPointer)
        {
            // Teclado/controle abrindo a ficha: foco nasce no Jogar
            // (antes caía na lateral atrás da ficha). Mouse não muda.
            Dispatcher.UIThread.Post(() =>
            {
                var f = FocusManager?.GetFocusedElement() as Control;
                bool fOk = f != null && f.IsEffectivelyVisible && f.IsEffectivelyEnabled
                           && f.GetVisualAncestors().Contains(_detail);
                if (!fOk) (play.IsEnabled ? play : back).Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Loaded);
        }
    }

    static Control Info(string label, string value)
    {
        var d = new DockPanel { Margin = new Thickness(0, 7) };
        var val = new TextBlock { Text = value, Foreground = Text, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right, MaxWidth = 1150, FontWeight = FontWeight.SemiBold };
        DockPanel.SetDock(val, Dock.Right); d.Children.Add(val);
        d.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 10, Foreground = Muted,
            FontWeight = FontWeight.Bold, LetterSpacing = 1.2,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        // Divisão elegante: fio de 1px em degradê, nasce e morre
        // transparente nas pontas, sem a linha dura de ponta a ponta.
        var line = new Avalonia.Controls.Shapes.Rectangle
        {
            Height = 1, HorizontalAlignment = HorizontalAlignment.Stretch,
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#0046556a"), 0),
                    new GradientStop(Color.Parse("#5946556a"), .18),
                    new GradientStop(Color.Parse("#7346556a"), .5),
                    new GradientStop(Color.Parse("#5946556a"), .82),
                    new GradientStop(Color.Parse("#0046556a"), 1),
                }
            }
        };
        var stack = new StackPanel { Children = { d, line } };
        return stack;
    }

    public void OfferRestartAfterRepeatedError()
    {
        Toast("O mesmo erro se repetiu 3 vezes — reiniciar o DockHub limpa o estado.", "Reiniciar", () =>
        {
            if (_running.Count > 0)
            { Toast("Feche o jogo aberto antes de reiniciar (tempo e backup ao fechar ficam certos)."); return; }
            // Sair de verdade: sem marcar _exitRequested, o Closing
            // com "Fechar pra bandeja" cancelava o Shutdown e o
            // processo novo ficava esperando o mutex pra sempre —
            // o botão Reiniciar não reiniciava nada.
            _exitRequested = true;
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) throw new InvalidOperationException("caminho do DockHub não encontrado");
                Process.Start(new ProcessStartInfo(exe, "--reiniciar") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                _exitRequested = false;
                Program.LogError(ex);
                Toast("Não deu pra reiniciar: " + Store.FriendlyError(ex));
                return;
            }
            ExitForReal();
        });
    }
    // Fechar de verdade (sem bandeja): reiniciar, Sair da bandeja,
    // instalador manual e auto-atualização passam por aqui.
    void ExitForReal()
    {
        _exitRequested = true;
        try { _tray?.Dispose(); } catch { }
        if (Application.Current?.ApplicationLifetime is
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
            d.Shutdown();
        else Close();
    }
    // Instalador manual pediu pra sair: sem jogo, sai na hora; com
    // jogo, avisa e sai sozinho depois do backup ao fechar — nunca
    // é morto no meio (tempo/backup preservados).
    void OnInstallerExitRequest()
    {
        if (_running.Count > 0)
        {
            _exitWhenGameCloses = true;
            RestoreFromTray();
            Toast("Instalador aguardando: feche o jogo — o DockHub sai sozinho depois do backup ao fechar.");
            RebuildTrayMenu();
            return;
        }
        ExitForReal();
    }
    async void Play(Game g)
    {
        if (_selfUpdating) { Toast("Atualização do DockHub em andamento — espere ele reabrir pra jogar."); return; }
        if (_running.ContainsKey(g.Id) || _starting.Contains(g.Id))
        {
            Select(g);
            Toast($"{g.Name} já está aberto.", "Ver ficha", () => Select(g));
            Status($"{g.Name} já está jogando — abertura duplicada evitada.");
            return;
        }
        if (!File.Exists(g.ExePath))
        {
            Toast($"Configure o executável de {g.Name} para jogar.", "Configurar", async () =>
            {
                var edited = await EditDialog(g);
                if (edited != null) { Persist(); Refresh(); Select(g); _ = CheckUpdates(force: true, only: g); }
            });
            Status($"Configure o executável de {g.Name} em Editar.");
            return;
        }
        if (_busyGames.Contains(g.Id))
        { Toast($"Tem uma operação em andamento em {Store.DisplayTitle(g)} — espere terminar pra jogar."); return; }
        _starting.Add(g.Id);
        string? b = null;
        try { b = await Task.Run(() => Store.MakeBackup(g, "antes-de-jogar")); }
        catch (Exception ex) { Toast($"Backup antes de jogar falhou ({Store.FriendlyError(ex)}). Abrindo o jogo mesmo assim."); }
        try
        {
            var psi = new ProcessStartInfo(g.ExePath)
            {
                WorkingDirectory = Path.GetDirectoryName(g.ExePath) ?? "",
                UseShellExecute = false
            };
            foreach (var arg in SplitArgs(g.LaunchArgs)) psi.ArgumentList.Add(arg);
            var proc = Process.Start(psi) ?? throw new InvalidOperationException("o processo não iniciou");
            _starting.Remove(g.Id);
            var start = DateTime.Now;
            _running[g.Id] = (proc, start);
            // Exited assinado JÁ: se Persist/UI lançar depois, o jogo
            // não fica "aberto pra sempre" sem backup ao fechar.
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => Dispatcher.UIThread.Post(async () =>
            {
                var secs = Math.Max(0, (long)(DateTime.Now - start).TotalSeconds);
                g.PlaySeconds += secs;
                g.LastPlayed = start.ToString("dd/MM/yyyy HH:mm");
                string? after = null;
                _busyGames.Add(g.Id);
                try { after = await Task.Run(() => Store.MakeBackup(g, "ao-fechar")); } catch (Exception ex) { Toast("Backup ao fechar falhou: " + Store.FriendlyError(ex)); }
                finally { _busyGames.Remove(g.Id); }
                _running.Remove(g.Id);
                try { proc.Dispose(); } catch { }
                Persist(); Refresh(); RebuildTrayMenu();
                if (_exitWhenGameCloses && _running.Count == 0) { ExitForReal(); return; }
                if (_hiddenToTray && _running.Count == 0) RestoreFromTray(); // jogo fechou: abre direto na tela
                if (_sel == g) Select(g);
                Toast(after != null
                    ? $"{g.Name} fechado ({Store.FormatPlayTime(secs)}). Backup do save feito ao fechar."
                    : $"{g.Name} fechado ({Store.FormatPlayTime(secs)}).");
                Status($"{g.Name} fechado. Tempo registrado: {Store.FormatPlayTime(secs)}.");
            });
            if (proc.HasExited) { /* fechou instantâneo: handler cuida */ }
            g.LastPlayed = start.ToString("dd/MM/yyyy HH:mm");
            Persist(); Refresh(); Select(g); RebuildTrayMenu();
            if (_cfg.TrayOnPlay) HideToTray();
            Toast(b != null ? $"{g.Name} iniciado. Backup do save feito." : $"{g.Name} iniciado.");
            Status(b != null ? $"{g.Name} iniciado. Backup do save feito antes de jogar." : $"{g.Name} iniciado.");
        }
        catch (Exception ex) { _starting.Remove(g.Id); Toast("Erro ao iniciar: " + Store.FriendlyError(ex)); Status("Erro ao iniciar: " + Store.FriendlyError(ex)); }
    }

    // Argumentos do jogo separados respeitando aspas: --foo "a b" = 2.
    public static List<string> SplitArgs(string? args)
    {
        var list = new List<string>(); if (string.IsNullOrWhiteSpace(args)) return list;
        var cur = new StringBuilder(); bool quoted = false, any = false;
        foreach (var c in args)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any) { list.Add(cur.ToString()); cur.Clear(); any = false; } }
            else { cur.Append(c); any = true; }
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    // Bandeja do sistema: recomp abriu, DockHub sai da frente e fica
    // no relógio; clique no ícone (ou jogo fechou) traz direto pra tela.
    // Menu da bandeja RECONSTRUÍDO a cada estado novo (jogo abriu/
    // fechou, atualização apareceu, último jogo mudou) e ao abrir o
    // menu: antes "Continuar: <jogo>" era montado uma vez na criação
    // e congelava no jogo errado pra sempre. Tooltip vivo também:
    // jogando/atualização aparecem sem abrir a janela.
    void RebuildTrayMenu()
    {
        if (_tray == null || _trayMenu == null) return;
        try
        {
            var running = _games.FirstOrDefault(g => _running.ContainsKey(g.Id));
            bool update = LauncherUpdate.IsAvailable(_launcherManifest);
            _tray.ToolTipText = running != null
                ? $"DockHub — jogando {Store.DisplayTitle(running)}"
                : update ? $"DockHub — atualização {_launcherManifest!.Versao} disponível"
                : "DockHub";
            _trayMenu.Items.Clear();
            var open = new NativeMenuItem("Abrir DockHub");
            open.Click += (_, _) => RestoreFromTray();
            _trayMenu.Items.Add(open);
            if (running != null)
            {
                var playing = new NativeMenuItem($"Jogando: {Store.DisplayTitle(running)}");
                playing.Click += (_, _) => { RestoreFromTray(); Select(running); };
                _trayMenu.Items.Add(playing);
            }
            else
            {
                // Continuar sem criar Início: último jogo direto da bandeja.
                var last = _games.Where(g => File.Exists(g.ExePath))
                    .OrderByDescending(g => Store.ParsePlayed(g.LastPlayed)).FirstOrDefault();
                if (last != null && !string.IsNullOrWhiteSpace(last.LastPlayed))
                {
                    var cont = new NativeMenuItem($"Continuar: {Store.DisplayTitle(last)}");
                    cont.Click += (_, _) => { RestoreFromTray(); Play(last); };
                    _trayMenu.Items.Add(cont);
                }
            }
            if (update)
            {
                var upd = new NativeMenuItem($"Atualização {_launcherManifest!.Versao} disponível");
                upd.Click += (_, _) => { RestoreFromTray(); _ = OptionsDialog(); };
                _trayMenu.Items.Add(upd);
            }
            _trayMenu.Items.Add(new NativeMenuItemSeparator());
            var exit = new NativeMenuItem("Sair");
            exit.Click += (_, _) =>
            {
                if (_running.Count > 0) { RestoreFromTray(); Toast("Feche o jogo aberto antes de sair do DockHub."); return; }
                ExitForReal();
            };
            _trayMenu.Items.Add(exit);
        }
        catch (Exception ex) { Program.LogError(ex); }
    }
    void SetupTray()
    {
        if (_tray != null)
        {
            // Criar o TrayIcon não basta: sem registrar na coleção
            // do Application ele nunca aparece no relógio.
            if (Application.Current is { } app0 && TrayIcon.GetIcons(app0)?.Contains(_tray) != true)
                TrayIcon.SetIcons(app0, new TrayIcons { _tray });
            _tray.IsVisible = true;
            RebuildTrayMenu();
            return;
        }
        try
        {
            WindowIcon? trayIcon = Icon;
            try
            {
                // Ícone da bandeja: mesmo vidro refinado, com contraste
                // e nitidez reforçados pra ler bem em 16-24px.
                trayIcon = new WindowIcon(Bitmap.DecodeToWidth(
                    AssetLoader.Open(new Uri("avares://DockHub/Assets/icone-bandeja.png")), 64));
            }
            catch { }
            _trayMenu = new NativeMenu();
            _trayMenu.Opening += (_, _) => RebuildTrayMenu();
            _tray = new TrayIcon
            {
                Icon = trayIcon,
                ToolTipText = "DockHub",
                Menu = _trayMenu,
                IsVisible = true,
            };
            _tray.Clicked += (_, _) => RestoreFromTray();
            if (Application.Current is { } app)
                TrayIcon.SetIcons(app, new TrayIcons { _tray });
            _tray.IsVisible = true;
            RebuildTrayMenu();
        }
        catch (Exception ex) { Program.LogError(ex); _tray = null; _trayMenu = null; /* sem bandeja, segue normal */ }
    }
    void HideToTray()
    {
        SetupTray(); RebuildTrayMenu();
        if (_tray == null) { WindowState = WindowState.Minimized; return; }
        _wasMaximized = WindowState == WindowState.Maximized;
        SaveWindowState(); SaveCfg();
        _hiddenToTray = true;
        // Dormir de verdade na bandeja: nenhum timer sondando —
        // controle e animação de atualização param;
        // fundo ambiente solta na hora. Jogo fica com a GPU toda.
        _padTimer?.Stop();
        _updateAnim?.Stop();
        AmbientOff();
        Hide();
        // Na bandeja o DockHub quase não usa RAM: solta capas/heroes,
        // fundo ambiente e devolve o working set pro Windows.
        DispatcherTimer.RunOnce(TrimMemory, TimeSpan.FromMilliseconds(350));
    }
    void RestoreFromTray()
    {
        bool wasHidden = _hiddenToTray;
        _hiddenToTray = false;
        Opacity = 1; ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Maximized; // sempre no tamanho da tela
        Activate();
        Topmost = true;
        DispatcherTimer.RunOnce(() => Topmost = false, TimeSpan.FromMilliseconds(350));
        _padTimer?.Start(); // controle volta a navegar ao sair da bandeja
        Refresh(); // capas foram liberadas na bandeja: recarrega sob demanda
        // Voltou da bandeja depois de um tempo: confere atualizações de
        // novo (DockHub + recomps), sem martelar a cada clique no ícone.
        if (wasHidden && DateTime.Now - _lastOpenCheck > TimeSpan.FromMinutes(15))
            CheckAllUpdatesOnOpen();
    }
    // Ícone nativo da barra de tarefas: quadros grande/pequeno do
    // .ico embutido no próprio exe, via WM_SETICON — sem a redução
    // do Avalonia que borrava o ícone na barra.
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    IntPtr _iconBig, _iconSmall;
    void SetNativeTaskbarIcon()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            var exe = Environment.ProcessPath;
            if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(exe)) return;
            var large = new IntPtr[1]; var small = new IntPtr[1];
            if (ExtractIconExW(exe, 0, large, small, 1) == 0) return;
            const uint WM_SETICON = 0x0080;
            if (large[0] != IntPtr.Zero) { _iconBig = large[0]; SendMessageW(hwnd, WM_SETICON, (IntPtr)1 /* ICON_BIG */, _iconBig); }
            if (small[0] != IntPtr.Zero) { _iconSmall = small[0]; SendMessageW(hwnd, WM_SETICON, IntPtr.Zero /* ICON_SMALL */, _iconSmall); }
        }
        catch { /* ícone nativo é refinamento: nunca derruba a abertura */ }
    }
    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr hProcess);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
    void TrimMemory()
    {
        try
        {
            AmbientOff();
            // Só solta o cache, sem Dispose: ficha/grade escondidas ainda
            // referenciam os bitmaps e voltam da bandeja — Dispose aqui
            // deixava imagem morta na tela. O GC recolhe os sem dono.
            lock (_cacheLock) { _coverCache.Clear(); _heroCache.Clear(); _ambientCache.Clear(); }
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (OperatingSystem.IsWindows()) EmptyWorkingSet(GetCurrentProcess());
        }
        catch { /* liberar RAM nunca derruba o app */ }
    }

    // Sem iniciar com o Windows (removido na 1.9.40): limpa a
    // entrada de autostart que versões antigas possam ter criado
    // (Run + StartupApproved), pra não continuar abrindo sozinho.
    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int RegDeleteKeyValueW(IntPtr hKey, string? subKey, string valueName);
    static void RemoveAutostart()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var hkcu = new IntPtr(unchecked((int)0x80000001));
            RegDeleteKeyValueW(hkcu, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "DockHub");
            RegDeleteKeyValueW(hkcu, @"Software\Microsoft\Windows\CurrentVersion\Run", "DockHub");
        }
        catch { /* limpar autostart nunca derruba a abertura */ }
    }

    // Esc fecha diálogo sem salvar nada a mais (as opções já
    // aplicam na hora; editar só salva no botão Salvar).
    static void CloseOnEscape(Window dlg) =>
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; } };

    async System.Threading.Tasks.Task OptionsDialog()
    {
        _optionsOpen = true;
        var dlg = new Window { Title = "Opções", MaxHeight = 900, Background = Bg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true, Icon = Icon };
        FitWindow(dlg, 680, 840, 520, 460); CloseOnEscape(dlg);

        // Linha minimalista moderna com efeito contido: ícone em
        // quadradinho tingido que acende no hover, só o título
        // e interruptor que desliza na cor da própria linha.
        // Movimento reduzido desliga deslize/entrada (Trans cuida).
        Control Opt(string title, string desc, string icon, string colorHex, bool value, Action<bool> changed, bool last = false)
        {
            bool on = value;
            var color = Color.Parse(colorHex);
            var onColor = Color.Parse("#0078d4"); // ligado = azul Windows 11 (preenchimento)
            var thumb = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                Background = Text, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(3), Transitions = Trans(180),
                RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(
                    on ? "translate(24px,0px)" : "translate(0px,0px)"),
                BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#59000000"), Blur = 6, OffsetY = 1 }) };
            var track = new Border { Width = 54, Height = 30, CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(on ? onColor : Color.Parse("#2b313a")),
                BoxShadow = on
                    ? new BoxShadows(new BoxShadow { Color = Color.FromArgb(70, onColor.R, onColor.G, onColor.B), Blur = 14 })
                    : new BoxShadows(),
                Child = thumb, VerticalAlignment = VerticalAlignment.Center };
            var btn = new Button { Content = track, Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1.5),
                Padding = new Thickness(0), Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center };
            WireFocusRing(btn); // foco do controle visível em volta do interruptor
            ToolTip.SetTip(btn, title);
            void Announce() => Avalonia.Automation.AutomationProperties.SetName(btn,
                $"{title}: {(on ? "ligado" : "desligado")}");
            Announce();
            void Toggle()
            {
                on = !on;
                thumb.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(
                    on ? "translate(24px,0px)" : "translate(0px,0px)");
                track.Background = new SolidColorBrush(on ? onColor : Color.Parse("#2b313a"));
                track.BoxShadow = on
                    ? new BoxShadows(new BoxShadow { Color = Color.FromArgb(70, onColor.R, onColor.G, onColor.B), Blur = 14 })
                    : new BoxShadows();
                Announce();
                changed(on);
            }
            btn.Click += (_, _) => Toggle();
            var glyph = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color),
                StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                Width = 24, Height = 24, IsHitTestVisible = false,
            };
            var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
                Background = Panel2,
                BorderBrush = Hairline,
                BorderThickness = new Thickness(1),
                Child = new Viewbox { Width = 22, Height = 22, Child = glyph },
                VerticalAlignment = VerticalAlignment.Center };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2,
                Margin = new Thickness(EspItem, 0, 0, 0), Children = {
                new TextBlock { Text = title, Foreground = Text, FontSize = 15.5, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = desc, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16 } } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(tile);
            Grid.SetColumn(texts, 1); grid.Children.Add(texts);
            btn.Margin = new Thickness(18, 0, 0, 0);
            Grid.SetColumn(btn, 2); grid.Children.Add(btn);
            var row = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68, BorderBrush = Hairline,
                BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = grid,
                Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            // Linha inteira clicável alterna (não só o interruptor):
            // clique no próprio botão não alterna duas vezes.
            row.PointerPressed += (_, e) =>
            {
                // Botão direito/meio não alterna opção sem querer.
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                if (e.Source is Visual v && (ReferenceEquals(v, btn) || v.GetVisualAncestors().Contains(btn))) return;
                Toggle();
            };
            // Hover contido: fundo tingido da cor da linha + brilho no
            // tile. Sem crescer, sem empurrar vizinho. Foco de
            // teclado/controle no interruptor acende a linha inteira
            // igual (antes só o anel em volta do interruptor, fácil
            // de perder de vista navegando de controle).
            bool rowHover = false, rowFocus = false;
            void PaintRow()
            {
                bool lit = rowHover || rowFocus;
                row.Background = lit
                    ? new SolidColorBrush(Color.FromArgb(rowFocus ? (byte)28 : (byte)16, color.R, color.G, color.B))
                    : Brushes.Transparent;
                tile.BorderBrush = lit
                    ? new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B))
                    : Hairline;
                tile.BoxShadow = lit
                    ? new BoxShadows(new BoxShadow
                        { Color = Color.FromArgb(70, color.R, color.G, color.B), Blur = 16 })
                    : new BoxShadows();
            }
            row.PointerEntered += (_, _) => { rowHover = true; PaintRow(); };
            row.PointerExited += (_, _) => { rowHover = false; PaintRow(); };
            btn.GotFocus += (_, e) =>
            { if (ShowFocusVisual(e.NavigationMethod, _lastInputPointer)) { rowFocus = true; PaintRow(); } };
            btn.LostFocus += (_, _) => { rowFocus = false; PaintRow(); };
            return row;
        }

        var tray = Opt("Bandeja ao jogar", "Ao abrir um recomp, o DockHub sai da frente.", "M4 17h16 M6 17v-6a6 6 0 0 1 12 0v6 M12 5V3", "#c9d4e0", _cfg.TrayOnPlay, on =>
        {
            _cfg.TrayOnPlay = on; SaveCfg();
            Status(on ? "Ao abrir um recomp, o DockHub vai pra bandeja." : "Ao abrir um recomp, o DockHub fica aberto.");
        });
        var closeTray = Opt("Fechar pra bandeja", "O X esconde o DockHub; sair de vez é pelo menu da bandeja.", "M6 4l8 8M14 4l-8 8 M4 17h16 M6 21h12", "#c9d4e0", _cfg.CloseToTray, on =>
        {
            _cfg.CloseToTray = on; SaveCfg();
            Status(on ? "Fechar no X agora vai direto pra bandeja." : "Fechar no X agora sai do DockHub.");
            Toast(on ? "Fechar pra bandeja ligado." : "Fechar pra bandeja desligado.");
        });
        var motion = Opt("Movimento suave", "Animações e transições das telas.", "M4 12c3-6 5-6 8 0s5 6 8 0", "#c9d4e0", !_cfg.ReducedMotion, on =>
        {
            _cfg.ReducedMotion = !on; ReducedMotion = _cfg.ReducedMotion; SaveCfg();
            Status(_cfg.ReducedMotion ? "Movimento reduzido ligado." : "Movimento suave ligado.");
        });

        // Atualização do DockHub: uma opção só, direta, moderna e
        // minimalista — mesma linha das outras, com pílula de versão,
        // botão pílula Verificar/Atualizar e, ao baixar, barra fina
        // em degradê turquesa→menta com brilho, MB/velocidade, % e ✕.
        var updColor = Color.Parse("#ffc83d");
        var updGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M12 3v11 M6.5 9.5 12 15l5.5-5.5 M4 20h16"),
            Stroke = Yellow, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false,
        };
        var updTile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            Background = Panel2,
            BorderBrush = Hairline,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Width = 22, Height = 22, Child = updGlyph },
            VerticalAlignment = VerticalAlignment.Center };
        var updPillText = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.SemiBold,
            Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
        var updPill = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 2),
            Background = Panel2, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Child = updPillText };
        var updDesc = new TextBlock { Foreground = Muted, FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
        var updTexts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(EspItem, 0, 0, 0), Children = {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = {
                new TextBlock { Text = "Atualização do DockHub", Foreground = Text, FontSize = 15.5,
                    FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                updPill } },
            updDesc } };
        var updAction = Btn("Verificar", Panel2, Text);
        updAction.MinWidth = 118; updAction.Height = 40; updAction.CornerRadius = new CornerRadius(20);
        updAction.FontSize = 13.5; updAction.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(updAction, "Verificar atualização do DockHub");
        var updCancel = new Button { Content = "✕", Width = 36, Height = 36, MinHeight = 36,
            Padding = new Thickness(0), CornerRadius = new CornerRadius(18),
            Background = Brushes.Transparent, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            Foreground = Muted, FontSize = 12, IsVisible = false,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(updCancel, "Cancelar atualização");
        Avalonia.Automation.AutomationProperties.SetName(updCancel, "Cancelar atualização do DockHub");
        updCancel.Click += (_, _) =>
        {
            _updateCanCancel = false;
            _updateMeta.Text = "Cancelando…";
            _updateCts?.Cancel();
            NotifyOptionsUpdate();
        };
        var updButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { updCancel, updAction } };
        var updGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center };
        updGrid.Children.Add(updTile);
        Grid.SetColumn(updTexts, 1); updGrid.Children.Add(updTexts);
        Grid.SetColumn(updButtons, 2); updGrid.Children.Add(updButtons);
        // Barra do download: fina, degradê com brilho, meta + % embaixo.
        var updBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5, MinHeight = 5,
            Foreground = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#0078d4"), 0),
                                  new GradientStop(Color.Parse("#4cc2ff"), 1) } },
            Background = new SolidColorBrush(Color.Parse("#21262e")),
            CornerRadius = new CornerRadius(3) };
        var updBarWrap = new Border { CornerRadius = new CornerRadius(3), Child = updBar,
            BoxShadow = new BoxShadows(new BoxShadow
                { Color = Color.Parse("#404cc2ff"), Blur = 10 }) };
        var updMeta = new TextBlock { Foreground = Muted, FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var updPct = new TextBlock { Foreground = Accent, FontSize = 14,
            FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var updMetaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        updMetaRow.Children.Add(updMeta);
        updPct.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(updPct, 1); updMetaRow.Children.Add(updPct);
        var updProgress = new StackPanel { Spacing = 8, IsVisible = false,
            Margin = new Thickness(54, 13, 0, 1), Children = { updBarWrap, updMetaRow } };
        var updateRow = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68,
            BorderBrush = Hairline, BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { updGrid, updProgress } },
            Background = Brushes.Transparent };
        updateRow.PointerEntered += (_, _) =>
        {
            updateRow.Background = new SolidColorBrush(Color.FromArgb(16, updColor.R, updColor.G, updColor.B));
            updTile.BorderBrush = new SolidColorBrush(Color.FromArgb(170, updColor.R, updColor.G, updColor.B));
            updTile.BoxShadow = new BoxShadows(new BoxShadow
                { Color = Color.FromArgb(70, updColor.R, updColor.G, updColor.B), Blur = 16 });
        };
        updateRow.PointerExited += (_, _) =>
        {
            updateRow.Background = Brushes.Transparent;
            updTile.BorderBrush = Hairline;
            if (!_selfUpdating) updTile.BoxShadow = new BoxShadows();
        };
        bool updGrewDialog = false; // janela cresceu pra mostrar a barra
        void RefreshUpdateRow()
        {
            var m = _launcherManifest;
            bool available = LauncherUpdate.IsAvailable(m);
            // Frase curta sempre: contexto sem poluir a linha.
            updDesc.IsVisible = true;
            updDesc.Foreground = Muted;
            updCancel.IsVisible = _selfUpdating && _updateCanCancel;
            if (_selfUpdating)
            {
                updPillText.Text = $"{LauncherUpdate.Version} → {m?.Versao}";
                updPillText.Foreground = Yellow;
                updPill.BorderBrush = new SolidColorBrush(Color.Parse("#66ffc83d"));
                updDesc.Text = $"{_updateTitle.Text} a versão {m?.Versao} — baixa, confere e reabre sozinho.";
                updProgress.IsVisible = true;
                updBar.IsIndeterminate = _updateProgress.IsIndeterminate;
                updBar.Value = _updateShownPct;
                updMeta.Text = _updateMeta.Text;
                updPct.Text = _updatePct.IsVisible && !_updateProgress.IsIndeterminate
                    ? $"{_updateShownPct:0}%" : "";
                updAction.Content = _updateTitle.Text == "Instalando" ? "Instalando…"
                    : _updateProgress.IsIndeterminate ? "Baixando…" : $"{_updateShownPct:0}%";
                updAction.IsEnabled = false;
                updAction.Background = Panel2; updAction.Foreground = Accent;
                updAction.BorderBrush = Hairline;
                Avalonia.Automation.AutomationProperties.SetName(updAction,
                    $"Atualizando o DockHub: {_updateTitle.Text}, {_updateMeta.Text}");
                return;
            }
            updTile.BoxShadow = available
                ? new BoxShadows(new BoxShadow { Color = Color.Parse("#59ffc83d"), Blur = 16 })
                : new BoxShadows();
            if (_checkingLauncher)
            {
                updPillText.Text = LauncherUpdate.Version;
                updPillText.Foreground = Muted; updPill.BorderBrush = Hairline;
                updDesc.Text = "Verificando se tem versão nova…";
                updProgress.IsVisible = true;
                updBar.IsIndeterminate = true;
                updMeta.Text = "Consultando a versão mais nova";
                updPct.Text = "";
                updAction.Content = "Verificando…";
                updAction.IsEnabled = false;
                updAction.Background = Panel2; updAction.Foreground = Muted;
                updAction.BorderBrush = Hairline;
                return;
            }
            updProgress.IsVisible = false;
            updBar.IsIndeterminate = false;
            if (updGrewDialog) { if (dlg.Height > 840) dlg.Height = 840; updGrewDialog = false; }
            updAction.IsEnabled = true;
            if (available)
            {
                updPillText.Text = $"{LauncherUpdate.Version} → {m!.Versao}";
                updPillText.Foreground = Yellow;
                updPill.BorderBrush = new SolidColorBrush(Color.Parse("#66ffc83d"));
                updAction.Content = "Atualizar";
                updAction.Background = PillDark; updAction.Foreground = Text;
                updAction.BorderBrush = AccentSoft;
                Avalonia.Automation.AutomationProperties.SetName(updAction,
                    $"Atualizar o DockHub para a versão {m.Versao}");
                var nov = (m.Novidades ?? "").Trim();
                if (nov.Length > 140) nov = nov[..140].TrimEnd() + "…";
                updDesc.Text = !string.IsNullOrWhiteSpace(_launcherUpdateError)
                    ? _launcherUpdateError
                    : $"Versão {m.Versao} disponível — baixa, instala e reabre sozinho." +
                      (nov == "" ? "" : $" {nov}");
            }
            else
            {
                updPillText.Text = LauncherUpdate.Version;
                updPillText.Foreground = Muted; updPill.BorderBrush = Hairline;
                updAction.Content = "Verificar";
                updAction.Background = Panel2; updAction.Foreground = Text;
                updAction.BorderBrush = Hairline;
                Avalonia.Automation.AutomationProperties.SetName(updAction,
                    "Verificar atualização do DockHub");
                updDesc.Text = !string.IsNullOrWhiteSpace(_launcherUpdateError)
                    ? _launcherUpdateError
                    : _launcherCheckFailed
                        ? "Não deu pra verificar agora (sem internet?). Clique em Verificar pra tentar de novo."
                        : $"Você está na versão {LauncherUpdate.Version} · tudo atualizado. Baixa, instala e reabre sozinho quando tem versão nova.";
            }
            if (!string.IsNullOrWhiteSpace(_launcherUpdateError))
                updDesc.Foreground = new SolidColorBrush(Color.Parse("#e0a49b"));
        }
        _optionsUpdateRefresh = RefreshUpdateRow;
        updAction.Click += (_, _) =>
        {
            if (_selfUpdating || _checkingLauncher) return;
            if (LauncherUpdate.IsAvailable(_launcherManifest)) _ = StartSelfUpdate();
            else { _launcherUpdateError = ""; _ = CheckLauncherUpdate(); }
            RefreshUpdateRow();
        };
        // Efeito ao baixar: a barra acompanha o % suavizado e o ícone
        // pulsa de leve (movimento reduzido: sem pulso, barra direta).
        var updTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        updTimer.Tick += (_, _) =>
        {
            // Barra visível: janela cresce pra ela não ficar na rolagem.
            if (updProgress.IsVisible && !updGrewDialog && dlg.Height < 880)
            { dlg.Height = 880; updGrewDialog = true; }
            if (!_selfUpdating) return;
            updBar.Value = _updateShownPct;
            if (_updatePct.IsVisible && !_updateProgress.IsIndeterminate)
            {
                updPct.Text = $"{_updateShownPct:0}%";
                if (_updateTitle.Text != "Instalando") updAction.Content = $"{_updateShownPct:0}%";
            }
            if (!ReducedMotion)
            {
                double pulse = .55 + .45 * Math.Sin(DateTime.UtcNow.TimeOfDay.TotalMilliseconds / 320.0);
                updTile.BoxShadow = new BoxShadows(new BoxShadow
                    { Color = Color.FromArgb((byte)(110 * pulse), 0x4c, 0xc2, 0xff), Blur = 18 });
            }
        };
        dlg.Closed += (_, _) =>
        {
            updTimer.Stop();
            _optionsOpen = false;
            _optionsUpdateRefresh = null;
            if (_selfUpdating && !_exitRequested)
                Toast("Baixando a atualização em segundo plano — abra Opções pra acompanhar.");
        };
        RefreshUpdateRow();

        // Log de novidades visualizável: linha no mesmo padrão,
        // botão abre o histórico de versões embutido no app.
        var logColor = Color.Parse("#c9d4e0");
        var logGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M7 4h13 M7 9h13 M7 14h9 M3.5 4h.01 M3.5 9h.01 M3.5 14h.01 M5 19h15"),
            Stroke = new SolidColorBrush(logColor), StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false,
        };
        var logTile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            Background = Panel2,
            BorderBrush = Hairline,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Width = 22, Height = 22, Child = logGlyph },
            VerticalAlignment = VerticalAlignment.Center };
        var logTexts = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(EspItem, 0, 0, 0), Children = {
            new TextBlock { Text = "Novidades", Foreground = Text, FontSize = 15.5,
                FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "O que mudou em cada versão do DockHub.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16 } } };
        var logBtn = Btn("Ver novidades", Panel2, Text);
        logBtn.MinWidth = 118; logBtn.Height = 40; logBtn.CornerRadius = new CornerRadius(20);
        logBtn.FontSize = 13.5; logBtn.VerticalAlignment = VerticalAlignment.Center;
        logBtn.Margin = new Thickness(18, 0, 0, 0);
        Avalonia.Automation.AutomationProperties.SetName(logBtn, "Ver o log de novidades do DockHub");
        logBtn.Click += async (_, _) => await ChangelogDialog(dlg);
        var logGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center };
        logGrid.Children.Add(logTile);
        Grid.SetColumn(logTexts, 1); logGrid.Children.Add(logTexts);
        Grid.SetColumn(logBtn, 2); logGrid.Children.Add(logBtn);
        var logRow = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68,
            Child = logGrid, Background = Brushes.Transparent };
        logRow.PointerEntered += (_, _) =>
        {
            logRow.Background = new SolidColorBrush(Color.FromArgb(16, logColor.R, logColor.G, logColor.B));
            logTile.BorderBrush = new SolidColorBrush(Color.FromArgb(170, logColor.R, logColor.G, logColor.B));
            logTile.BoxShadow = new BoxShadows(new BoxShadow
                { Color = Color.FromArgb(70, logColor.R, logColor.G, logColor.B), Blur = 16 });
        };
        logRow.PointerExited += (_, _) =>
        {
            logRow.Background = Brushes.Transparent;
            logTile.BorderBrush = Hairline;
            logTile.BoxShadow = new BoxShadows();
        };


        // Retenção de backups: quantas cópias não fixadas guardar por
        // jogo (5/10/20/30, cicla no clique). Fixados nunca saem.
        var retColor = Color.Parse("#8fa998");
        var retGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M4 7h16 M6 7v13h12V7 M9 11h6"),
            Stroke = new SolidColorBrush(retColor), StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false,
        };
        var retTile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            Background = Panel2,
            BorderBrush = Hairline,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Width = 22, Height = 22, Child = retGlyph },
            VerticalAlignment = VerticalAlignment.Center };
        var retTexts = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(EspItem, 0, 0, 0), Children = {
            new TextBlock { Text = "Backups por jogo", Foreground = Text, FontSize = 15.5,
                FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Cópias guardadas por jogo; fixadas ficam fora da conta.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16 } } };
        var retBtn = Btn($"Até {_cfg.MaxBackupsPerGame}", Panel2, Text);
        retBtn.MinWidth = 118; retBtn.Height = 40; retBtn.CornerRadius = new CornerRadius(20);
        retBtn.FontSize = 13.5; retBtn.VerticalAlignment = VerticalAlignment.Center;
        retBtn.Margin = new Thickness(18, 0, 0, 0);
        Avalonia.Automation.AutomationProperties.SetName(retBtn, "Mudar quantos backups guardar por jogo");
        retBtn.Click += (_, _) =>
        {
            _cfg.MaxBackupsPerGame = _cfg.MaxBackupsPerGame switch { <= 2 => 5, <= 5 => 10, <= 10 => 20, <= 20 => 30, _ => 2 };
            SaveCfg();
            // Teto novo vale já: poda o excesso de todos os jogos.
            var gamesSnapshot = _games.ToList();
            _ = Task.Run(() => { foreach (var gg in gamesSnapshot) Store.PruneBackups(gg); });
            retBtn.Content = $"Até {_cfg.MaxBackupsPerGame}";
            Toast($"Backups por jogo: até {_cfg.MaxBackupsPerGame} cópias (fixadas fora da conta).");
        };
        var retGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center };
        retGrid.Children.Add(retTile);
        Grid.SetColumn(retTexts, 1); retGrid.Children.Add(retTexts);
        Grid.SetColumn(retBtn, 2); retGrid.Children.Add(retBtn);
        var retRow = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68,
            BorderBrush = Hairline, BorderThickness = new Thickness(0, 1, 0, 0),
            Child = retGrid, Background = Brushes.Transparent };
        retRow.PointerEntered += (_, _) =>
        {
            retRow.Background = new SolidColorBrush(Color.FromArgb(16, retColor.R, retColor.G, retColor.B));
            retTile.BorderBrush = new SolidColorBrush(Color.FromArgb(170, retColor.R, retColor.G, retColor.B));
            retTile.BoxShadow = new BoxShadows(new BoxShadow
                { Color = Color.FromArgb(70, retColor.R, retColor.G, retColor.B), Blur = 16 });
        };
        retRow.PointerExited += (_, _) =>
        {
            retRow.Background = Brushes.Transparent;
            retTile.BorderBrush = Hairline;
            retTile.BoxShadow = new BoxShadows();
        };

        // Log de erro copiável: deu problema, copia a cauda do
        // erro.log e manda pra análise — sem caçar arquivo em Dados.
        var errColor = Color.Parse("#e08a80");
        var errGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M12 4 3 20h18L12 4z M12 10v5 M12 17.5h.01"),
            Stroke = new SolidColorBrush(errColor), StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 24, Height = 24, IsHitTestVisible = false,
        };
        var errTile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            Background = Panel2,
            BorderBrush = Hairline,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Width = 22, Height = 22, Child = errGlyph },
            VerticalAlignment = VerticalAlignment.Center };
        var errTexts = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(EspItem, 0, 0, 0), Children = {
            new TextBlock { Text = "Log de erro", Foreground = Text, FontSize = 15.5,
                FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Copia o erro pra mandar quando algo der errado.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16 } } };
        var errBtn = Btn("Copiar log", Panel2, Text);
        errBtn.MinWidth = 118; errBtn.Height = 40; errBtn.CornerRadius = new CornerRadius(20);
        errBtn.FontSize = 13.5; errBtn.VerticalAlignment = VerticalAlignment.Center;
        errBtn.Margin = new Thickness(18, 0, 0, 0);
        Avalonia.Automation.AutomationProperties.SetName(errBtn, "Copiar log de erro do DockHub");
        errBtn.Click += async (_, _) =>
        {
            try
            {
                var tail = Program.ReadErrorLogTail();
                if (tail == "") { Toast("Sem log de erro — nada deu errado ainda."); return; }
                var clip = Clipboard;
                if (clip == null) { Toast("Área de transferência indisponível."); return; }
                await clip.SetTextAsync(tail);
                Toast("Log de erro copiado.");
            }
            catch (Exception ex) { Toast("Não deu pra copiar o log: " + Store.FriendlyError(ex)); }
        };
        var errGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center };
        errGrid.Children.Add(errTile);
        Grid.SetColumn(errTexts, 1); errGrid.Children.Add(errTexts);
        Grid.SetColumn(errBtn, 2); errGrid.Children.Add(errBtn);
        var errRow = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68,
            BorderBrush = Hairline, BorderThickness = new Thickness(0, 1, 0, 0),
            Child = errGrid, Background = Brushes.Transparent };
        errRow.PointerEntered += (_, _) =>
        {
            errRow.Background = new SolidColorBrush(Color.FromArgb(16, errColor.R, errColor.G, errColor.B));
            errTile.BorderBrush = new SolidColorBrush(Color.FromArgb(170, errColor.R, errColor.G, errColor.B));
            errTile.BoxShadow = new BoxShadows(new BoxShadow
                { Color = Color.FromArgb(70, errColor.R, errColor.G, errColor.B), Blur = 16 });
        };
        errRow.PointerExited += (_, _) =>
        {
            errRow.Background = Brushes.Transparent;
            errTile.BorderBrush = Hairline;
            errTile.BoxShadow = new BoxShadows();
        };

        // Linhas de ação no mesmo padrão (importar/saúde/diagnóstico):
        // linha inteira clicável dispara o botão.
        Control ActionRow(string title, string desc, string icon, string colorHex,
            string btnText, Func<Task> action)
        {
            var color = Color.Parse(colorHex);
            var glyph = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color),
                StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                Width = 24, Height = 24, IsHitTestVisible = false,
            };
            var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
                Background = Panel2,
                BorderBrush = Hairline,
                BorderThickness = new Thickness(1),
                Child = new Viewbox { Width = 22, Height = 22, Child = glyph },
                VerticalAlignment = VerticalAlignment.Center };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2,
                Margin = new Thickness(EspItem, 0, 0, 0), Children = {
                new TextBlock { Text = title, Foreground = Text, FontSize = 15.5, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = desc, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16 } } };
            var btn = Btn(btnText, Panel2, Text);
            btn.MinWidth = 118; btn.Height = 40; btn.CornerRadius = new CornerRadius(20);
            btn.FontSize = 13.5; btn.VerticalAlignment = VerticalAlignment.Center;
            btn.Margin = new Thickness(18, 0, 0, 0);
            Avalonia.Automation.AutomationProperties.SetName(btn, title);
            btn.Click += async (_, _) => await action();
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(tile);
            Grid.SetColumn(texts, 1); grid.Children.Add(texts);
            Grid.SetColumn(btn, 2); grid.Children.Add(btn);
            var row = new Border { Padding = new Thickness(EspCard, EspItem), MinHeight = 68,
                BorderBrush = Hairline, BorderThickness = new Thickness(0, 1, 0, 0),
                Child = grid, Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand) };
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                if (e.Source is Visual v && (ReferenceEquals(v, btn) || v.GetVisualAncestors().Contains(btn))) return;
                _ = action();
            };
            row.PointerEntered += (_, _) =>
            {
                row.Background = new SolidColorBrush(Color.FromArgb(16, color.R, color.G, color.B));
                tile.BorderBrush = new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B));
                tile.BoxShadow = new BoxShadows(new BoxShadow
                    { Color = Color.FromArgb(70, color.R, color.G, color.B), Blur = 16 });
            };
            row.PointerExited += (_, _) =>
            {
                row.Background = Brushes.Transparent;
                tile.BorderBrush = Hairline;
                tile.BoxShadow = new BoxShadows();
            };
            return row;
        }

        // Importar exportação guiado: escolhe o zip do "Exportar
        // tudo", mostra a prévia e só aplica com confirmação. Save
        // atual nunca é sobrescrito (ver Store.ApplyImportZip).
        async Task ImportExportFlow()
        {
            if (_running.Count > 0) { Toast("Feche o jogo aberto antes de importar."); return; }
            try
            {
                var files = await dlg.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Importar exportação do DockHub (.zip do Exportar tudo)",
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("Arquivo .zip") { Patterns = new[] { "*.zip" } } }
                });
                var file = files.FirstOrDefault();
                if (file == null) return;
                var zipPath = file.Path.LocalPath;
                var preview = await Task.Run(() => Store.InspectImportZip(zipPath));
                var confirm = new Window { Title = "Importar exportação", Background = Bg, Icon = Icon,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
                FitWindow(confirm, 520, 380, 440, 320); CloseOnEscape(confirm);
                var yes = Btn("Importar", Accent, Brushes.Black); yes.Width = 160; yes.Height = 42;
                var no = Btn("Cancelar", Panel2, Text); no.Width = 160; no.Height = 42;
                yes.Click += (_, _) => confirm.Close(true);
                no.Click += (_, _) => confirm.Close(false);
                confirm.Content = new Grid { Children = { Backdrop(), new StackPanel
                {
                    Margin = new Thickness(EspPagina), Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "Importar exportação", FontFamily = Serif, Foreground = Text,
                            FontSize = 26, FontWeight = FontWeight.Medium },
                        new TextBlock { Foreground = Muted, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19,
                            Text = $"O zip traz {preview.GamesInZip} jogos e {preview.BackupCopies} cópias de backup " +
                                   $"({preview.CopiesAdded} novas, {preview.CopiesSkipped} já existem aqui e ficam como estão).\n\n" +
                                   "Seu save atual nunca é sobrescrito, cópia existente não é trocada e sua configuração atual fica. " +
                                   "A biblioteca só soma jogo que falta e preenche campo vazio." },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
                            Children = { no, yes } },
                    }
                } } };
                TrackDialog(confirm, no);
                if (!await confirm.ShowDialog<bool>(dlg)) return;
                var result = await Task.Run(() => Store.ApplyImportZip(zipPath));
                _games = Store.Load();
                _cfg = Store.LoadSettings();
                Refresh(); RebuildTrayMenu();
                Toast($"Importação pronta: {result.CopiesAdded} cópias novas, {result.CopiesSkipped} já existiam, " +
                      $"{result.GamesAdded} jogos somados. Save atual intacto.");
                Status("Exportação importada sem sobrescrever save atual.");
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                Toast("Não deu pra importar: " + Store.FriendlyError(ex));
            }
        }
        var importRow = ActionRow("Importar exportação",
            "Volta o zip do Exportar tudo sem sobrescrever save atual nem cópia existente.",
            "M12 15V4 M6.5 9.5 12 4l5.5 5.5 M4 20h16", "#46556a", "Importar…", ImportExportFlow);

        // Saúde geral: os 7 jogos em 1 clique, reusando o GameHealth.
        async Task AllHealthFlow()
        {
            var health = await Task.Run(() => Store.AllGamesHealth(_games.ToList()));
            var win = new Window { Title = "Saúde dos jogos", MaxHeight = 900, Background = Bg, Icon = Icon,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true };
            FitWindow(win, 620, 640, 480, 420); CloseOnEscape(win);
            var list = new StackPanel { Spacing = 10 };
            foreach (var (g, ok, total, warnings) in health)
            {
                var body = new StackPanel { Spacing = 4, Children = {
                    new TextBlock { Text = $"{Store.DisplayTitle(g)}  ·  {ok}/{total}",
                        Foreground = warnings.Count == 0 ? Green : Yellow,
                        FontSize = 15, FontWeight = FontWeight.Bold } } };
                if (warnings.Count == 0)
                    body.Children.Add(new TextBlock { Text = "✓ Tudo certo", Foreground = Muted, FontSize = 12.5 });
                foreach (var w in warnings)
                    body.Children.Add(new TextBlock { Text = "⚠ " + w, Foreground = Muted,
                        FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
                list.Children.Add(new Border { Background = Panel, BorderBrush = Hairline,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(EspCard, EspItem), Child = body });
            }
            var closeH = Btn("Fechar", Accent, Brushes.Black);
            closeH.Width = 180; closeH.Height = 42;
            closeH.HorizontalAlignment = HorizontalAlignment.Center;
            closeH.Click += (_, _) => win.Close();
            var bodyAll = new DockPanel { Margin = new Thickness(EspPagina) };
            var headH = new StackPanel { Children = {
                new TextBlock { Text = "Saúde dos jogos", FontFamily = Serif, Foreground = Text, FontSize = 30, FontWeight = FontWeight.Medium, Margin = new Thickness(0, 0, 0, 12) },
                ElegantLine(opacity: .45, margin: new Thickness(0, 0, 0, 16)) } };
            DockPanel.SetDock(headH, Dock.Top); bodyAll.Children.Add(headH);
            var footH = new Grid { Margin = new Thickness(0, 18, 0, 0), Children = { closeH } };
            DockPanel.SetDock(footH, Dock.Bottom); bodyAll.Children.Add(footH);
            bodyAll.Children.Add(new ScrollViewer { Content = list,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
            win.Content = new Grid { Children = { Backdrop(), bodyAll } };
            TrackDialog(win, closeH);
            await win.ShowDialog(dlg);
        }
        var healthRow = ActionRow("Saúde dos jogos",
            "Confere os 7 jogos de uma vez: executável, versão, save e backup.",
            "M12 20s-7-4.5-9-9a5 5 0 0 1 9-3 5 5 0 0 1 9 3c-2 4.5-9 9-9 9z", "#c9d4e0",
            "Conferir", AllHealthFlow);

        // Pacote de diagnóstico: zip com log+config+versões, sem
        // segredo e sem caminho pessoal.
        async Task DiagnosticFlow()
        {
            try
            {
                var file = await dlg.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Salvar pacote de diagnóstico do DockHub",
                    SuggestedFileName = $"DockHub-diagnostico-{DateTime.Now:yyyy-MM-dd}.zip",
                    FileTypeChoices = new[] { new FilePickerFileType("Arquivo .zip") { Patterns = new[] { "*.zip" } } }
                });
                if (file == null) return;
                var games = _games.ToList(); var cfg = _cfg;
                await Task.Run(() => Store.ExportDiagnosticZip(file.Path.LocalPath, games, cfg));
                Toast("Pacote de diagnóstico salvo (log, config e versões, sem caminho pessoal).");
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                Toast("Não deu pra salvar o diagnóstico: " + Store.FriendlyError(ex));
            }
        }
        var diagRow = ActionRow("Pacote de diagnóstico",
            "Zip com log, configuração e versões pra mandar quando algo der errado.",
            "M5 4h14v16H5z M9 9h6 M9 13h6 M9 17h4", "#c9d4e0", "Salvar zip…", DiagnosticFlow);

        // Rodapé enxuto: só o Fechar, menor e centralizado.
        var close = Btn("Fechar", Accent, Brushes.Black);
        close.Width = 180; close.Height = 42; close.FontSize = 14;
        close.HorizontalAlignment = HorizontalAlignment.Center;
        close.Click += (_, _) => dlg.Close();
        Avalonia.Automation.AutomationProperties.SetName(close, "Fechar opções");

        // Painel na altura natural das 5 linhas: sem esticar até o
        // rodapé (era o vazio embaixo do "Movimento suave").
        // Agrupado por seção igual às configurações das fotos:
        // rótulo pequeno em cinza + grupo de linhas arredondado.
        Control Group(string label, params Control[] rows)
        {
            var stack = new StackPanel { Children = { new TextBlock { Text = label, Foreground = Muted,
                FontSize = 11, FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 0, 0, 8) } } };
            var inner = new StackPanel();
            foreach (var r in rows) inner.Children.Add(r);
            stack.Children.Add(new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(22), ClipToBounds = true, Child = inner });
            return stack;
        }
        var panel = new StackPanel { Spacing = 20, VerticalAlignment = VerticalAlignment.Top, Children = {
            Group("GERAL", tray, closeTray, motion),
            Group("ATUALIZAÇÃO E NOVIDADES", updateRow, logRow),
            Group("BACKUPS E DADOS", retRow, importRow, healthRow, errRow, diagRow) } };
        var body = new DockPanel { Margin = new Thickness(EspPagina, EspPagina, EspPagina, EspPagina) };
        var head = new StackPanel { Children = {
            new TextBlock { Text = "Preferências", FontFamily = Serif, Foreground = Text, FontSize = 32, FontWeight = FontWeight.Medium, Margin = new Thickness(0, 0, 0, 12) },
            ElegantLine(opacity: .45, margin: new Thickness(0, 0, 0, 16)) } };
        DockPanel.SetDock(head, Dock.Top); body.Children.Add(head);
        var foot = new Grid { Margin = new Thickness(0, 18, 0, 0), Children = { close } };
        DockPanel.SetDock(foot, Dock.Bottom); body.Children.Add(foot);
        body.Children.Add(new ScrollViewer { Content = panel,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        dlg.Content = new Grid { Children = { Backdrop(), body } };
        // Entrada moderna: cabeçalho, linhas em cascata curta e rodapé
        // (fade + sobe 8px). Movimento reduzido: tudo direto.
        if (!ReducedMotion)
            foreach (var c in new Control[] { head, tray, closeTray, motion, updateRow, logRow, retRow, errRow, importRow, healthRow, diagRow, foot })
                c.Opacity = 0; // sem piscar antes da cascata
        dlg.Opened += (_, _) =>
        {
            AnimateIn(head, 0, 10, 220);
            var rows = new Control[] { tray, closeTray, motion, updateRow, logRow, retRow, errRow, importRow, healthRow, diagRow };
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i]; int delay = 40 + i * 45;
                if (ReducedMotion) AnimateIn(row, 0, 0, 1);
                else DispatcherTimer.RunOnce(() => AnimateIn(row, 0, 8, 240),
                    TimeSpan.FromMilliseconds(delay));
            }
            AnimateIn(foot, 0, 8, 260);
            updTimer.Start();
            RefreshUpdateRow();
            // Estado fresco ao abrir (sem martelar a rede: no máximo
            // uma verificação automática a cada 5 minutos).
            if (!_selfUpdating && !_checkingLauncher &&
                DateTime.Now - _lastLauncherCheck > TimeSpan.FromMinutes(5))
                _ = CheckLauncherUpdate();
        };
        TrackDialog(dlg, tray.GetVisualDescendants().OfType<Button>().FirstOrDefault());
        await dlg.ShowDialog(this);
        updTimer.Stop();
        if (_optionsUpdateRefresh == RefreshUpdateRow)
        { _optionsUpdateRefresh = null; _optionsOpen = false; }
    }

    // Log de novidades: histórico de versões embutido, moderno e
    // minimalista. Se o manifesto trouxer versão mais nova, ela entra
    // no topo com as novidades dela, antes do histórico.
    async System.Threading.Tasks.Task ChangelogDialog(Window owner)
    {
        var dlg = new Window { Title = "Novidades do DockHub", MaxHeight = 900, Background = Bg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true, Icon = Icon };
        FitWindow(dlg, 560, 640, 440, 420); CloseOnEscape(dlg);
        var list = new StackPanel { Spacing = 12 };
        Control Card(string versao, string data, IEnumerable<string> itens, string? pill)
        {
            var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                Children = {
                    new TextBlock { Text = versao, Foreground = Text, FontSize = 17,
                        FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = data, Foreground = Muted, FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center } } };
            if (pill != null)
                headRow.Children.Add(new Border { CornerRadius = new CornerRadius(999),
                    Padding = new Thickness(8, 2), Background = Panel2,
                    BorderBrush = new SolidColorBrush(Color.Parse("#664cc2ff")),
                    BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = pill, Foreground = Accent, FontSize = 10.5,
                        FontWeight = FontWeight.SemiBold } });
            var body = new StackPanel { Spacing = 8, Children = { headRow } };
            foreach (var item in itens)
                body.Children.Add(new TextBlock { Text = "•  " + item, Foreground = Muted,
                    FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 18 });
            return new Border { Background = Panel, BorderBrush = Hairline,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
                Padding = new Thickness(EspCard, EspItem), Child = body };
        }
        var m = _launcherManifest;
        if (LauncherUpdate.IsAvailable(m) && !string.IsNullOrWhiteSpace(m!.Novidades))
            list.Children.Add(Card(m.Versao, m.Data, new[] { m.Novidades.Trim() }, "disponível"));
        foreach (var e in DockHubChangelog.Entries)
            list.Children.Add(Card(e.Versao, e.Data, e.Itens,
                e.Versao == LauncherUpdate.Version ? "atual" : null));
        var close = Btn("Fechar", Accent, Brushes.Black);
        close.Width = 180; close.Height = 42; close.FontSize = 14;
        close.HorizontalAlignment = HorizontalAlignment.Center;
        close.Click += (_, _) => dlg.Close();
        Avalonia.Automation.AutomationProperties.SetName(close, "Fechar novidades");
        var head = new StackPanel { Children = {
            new TextBlock { Text = "DOCKHUB", Foreground = Accent, FontSize = 10.5, FontWeight = FontWeight.Bold },
            new TextBlock { Text = "Novidades", FontFamily = Serif, Foreground = Text, FontSize = 32,
                FontWeight = FontWeight.Medium, Margin = new Thickness(0, 2, 0, 4) },
            new TextBlock { Text = $"Você está na versão {LauncherUpdate.Version}.",
                Foreground = Muted, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 14) },
            ElegantLine(opacity: .45, margin: new Thickness(0, 0, 0, 16)) } };
        var foot = new Grid { Margin = new Thickness(0, 18, 0, 0), Children = { close } };
        var bodyPanel = new DockPanel { Margin = new Thickness(30, 26, 30, 24) };
        DockPanel.SetDock(head, Dock.Top); bodyPanel.Children.Add(head);
        DockPanel.SetDock(foot, Dock.Bottom); bodyPanel.Children.Add(foot);
        bodyPanel.Children.Add(new ScrollViewer { Content = list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        dlg.Content = new Grid { Children = { Backdrop(), bodyPanel } };
        if (!ReducedMotion) { head.Opacity = 0; list.Opacity = 0; foot.Opacity = 0; }
        dlg.Opened += (_, _) =>
        {
            AnimateIn(head, 0, 10, 220);
            AnimateIn(list, 0, 8, 260);
            AnimateIn(foot, 0, 8, 260);
        };
        TrackDialog(dlg, close);
        await dlg.ShowDialog(owner);
    }

    async System.Threading.Tasks.Task<bool> Confirm(string msg, string confirmText = "Sim",
        bool destructive = false, bool single = false)
    {
        var dlg = new Window { Title = "Confirmar", MaxHeight = 520, Background = Bg, Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true };
        FitWindow(dlg, 440, 210, 360, 170);
        var yes = Btn(confirmText, destructive ? Panel2 : Accent,
            destructive ? new SolidColorBrush(Color.Parse("#e08a80")) : Text);
        if (destructive) yes.BorderBrush = new SolidColorBrush(Color.Parse("#66e08a80"));
        var no = Btn("Cancelar", Panel2, Text);
        no.IsVisible = !single;
        yes.Click += (_, _) => dlg.Close(true); no.Click += (_, _) => dlg.Close(false);
        // Esc cancela sempre; Enter confirma só no não-destrutivo e
        // o foco inicial fica no Cancelar quando é destrutivo.
        dlg.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { dlg.Close(false); e.Handled = true; }
            else if (e.Key == Key.Enter && !destructive) { dlg.Close(true); e.Handled = true; }
        };
        TrackDialog(dlg, destructive && !single ? no : yes, alwaysFocusInitial: true);
        dlg.Content = new Grid { Children = { Backdrop(), new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                new TextBlock{Text=msg,Foreground=Text,TextWrapping=TextWrapping.Wrap,FontSize=15},
                new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,HorizontalAlignment=HorizontalAlignment.Right,Children={no,yes}}
            }
        }, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } };
        return await dlg.ShowDialog<bool>(this);
    }

    // Editar enxuto: só o que o Kawan usa — nome oficial, pasta do
    // recomp, executável e pasta de save. Repositório, versões e
    // argumentos saíram da tela (valores guardados ficam intactos);
    // a versão instalada é verificada automaticamente ao escolher
    // a pasta/executável e ao salvar.
    async System.Threading.Tasks.Task<Game?> EditDialog(Game? existing)
    {
        var g = existing ?? new Game();
        bool isNew = existing == null;
        var dlg = new Window { Title = existing == null ? "Adicionar jogo" : "Editar jogo", MaxHeight = 980,
            Background = Bg, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true, Icon = Icon };
        FitWindow(dlg, 600, 660, 480, 460); CloseOnEscape(dlg);
        TextBox Box(string? text, string watermark)
        {
            var box = new TextBox { Text = text ?? "", PlaceholderText = watermark,
                MinHeight = 44, CornerRadius = new CornerRadius(12), Background = Panel, BorderBrush = Hairline,
                Padding = new Thickness(14, 6), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13.5 };
            WireFocusRing(box);
            return box;
        }
        var name = Box(Store.EditName(g), "Nome oficial do jogo");
        var folder = Box(Store.RecompFolder(g),
            "Pasta onde o recomp está instalado");
        var exe = Box(g.ExePath, "Executável do recomp (.exe)");
        var save = Box(g.SavePath, "Pasta de save (backup automático)");
        var detected = new TextBlock { Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
        var folderSize = new TextBlock { Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#e08a80")), TextWrapping = TextWrapping.Wrap, IsVisible = false };

        // Verificação automática com debounce e fora da UI: digitar não
        // trava sondando exe/pasta a cada tecla; resultado velho é
        // descartado pela sequência. Tamanho da pasta do recomp mede
        // em segundo plano junto.
        int verifySeq = 0;
        // Tamanho real medido da pasta apontada: ao salvar ele entra
        // no registro (antes era descartado e a faixa remedida podia
        // ficar com o peso velho ou sem peso).
        string measuredFolder = ""; long measuredSize = 0;
        DispatcherTimer? verifyTimer = null;
        void Verify()
        {
            int seq = ++verifySeq;
            verifyTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            verifyTimer.Stop();
            verifyTimer.Tick -= VerifyTick; verifyTimer.Tick += VerifyTick;
            verifyTimer.Start();
            void VerifyTick(object? _, EventArgs __)
            {
                verifyTimer!.Stop();
                var exeText = exe.Text?.Trim() ?? "";
                var folderText = folder.Text?.Trim() ?? "";
                detected.Text = "Conferindo versão…";
                folderSize.Text = string.IsNullOrWhiteSpace(folderText) ? "" : "Tamanho da pasta do recomp: calculando…";
                _ = Task.Run(() =>
                {
                    var probe = new Game { Name = g.Name, OriginalName = g.OriginalName, ExePath = exeText };
                    // Pasta apontada manda: Bloodborne em subpasta
                    // bbport-windows\ resolve pelo manifesto dela.
                    var v = Store.DetectVersionInFolder(folderText)
                            ?? Store.DetectInstalledVersion(probe);
                    long size = !string.IsNullOrWhiteSpace(folderText) && Directory.Exists(folderText)
                        ? Store.DirSize(folderText, fresh: true) : 0;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (seq != verifySeq) return;
                        measuredFolder = folderText; measuredSize = size;
                        detected.Text = string.IsNullOrWhiteSpace(exeText) && string.IsNullOrWhiteSpace(folderText)
                            ? "Escolha a pasta do recomp que eu acho o executável e confiro a versão sozinho."
                            : v != null
                                ? $"Versão detectada automaticamente: {v}. Ao salvar, confiro atualizações dela."
                                : "Não deu pra identificar a versão pelo executável nem pela pasta — o aviso de atualização continua pelo que já estava guardado.";
                        detected.Foreground = v != null ? Green : Muted;
                        folderSize.Text = size > 0
                            ? $"Tamanho da pasta do recomp: {Store.FormatSize(size)}"
                            : string.IsNullOrWhiteSpace(folderText) ? "" : "Tamanho da pasta do recomp: —";
                    });
                });
            }
        }
        exe.TextChanged += (_, _) => Verify();
        folder.TextChanged += (_, _) => Verify();
        Verify();

        DockPanel Row(TextBox box, string btnText, Func<System.Threading.Tasks.Task> pick)
        {
            var b = Btn(btnText, Panel2, Text); b.MinHeight = 44;
            b.Click += async (_, _) => await pick();
            var d = new DockPanel();
            DockPanel.SetDock(b, Dock.Right); b.Margin = new Thickness(10, 0, 0, 0); d.Children.Add(b);
            d.Children.Add(box); return d;
        }
        async System.Threading.Tasks.Task PickFolder(TextBox target, string title, Action<string>? after = null)
        {
            var f = await dlg.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            if (f.Count == 0) return;
            target.Text = f[0].Path.LocalPath;
            after?.Invoke(target.Text);
        }

        var saveBtn = Btn("Salvar", Accent, Brushes.Black);
        saveBtn.MinWidth = 120; saveBtn.MinHeight = 46;
        var cancel = Btn("Cancelar", Panel2, Text);
        cancel.MinHeight = 46;
        cancel.Click += (_, _) => dlg.Close(null);
        saveBtn.Click += (_, _) =>
        {
            string? problem =
                string.IsNullOrWhiteSpace(name.Text) ? "Dê o nome oficial ao jogo." :
                !string.IsNullOrWhiteSpace(folder.Text) && !Directory.Exists(folder.Text.Trim()) ? "A pasta do recomp apontada não existe — confira o caminho." :
                !string.IsNullOrWhiteSpace(exe.Text) && !File.Exists(exe.Text.Trim()) ? "O executável apontado não existe — confira o caminho." :
                !string.IsNullOrWhiteSpace(save.Text) && !Directory.Exists(save.Text.Trim()) ? "A pasta de save apontada não existe — confira o caminho." :
                !string.IsNullOrWhiteSpace(save.Text) && !Store.IsSafeSavePath(save.Text.Trim()) ? "Essa pasta de save não é segura pra backup (não pode ser a pasta do DockHub, Jogos, Backups ou Dados) — aponte a pasta de save do jogo." :
                null;
            if (problem != null) { error.Text = problem; error.IsVisible = true; return; }
            // Pasta escolhida sem exe: acha o executável nela na hora.
            if (string.IsNullOrWhiteSpace(exe.Text) && !string.IsNullOrWhiteSpace(folder.Text))
                exe.Text = Store.FindExe(folder.Text.Trim()) ?? "";
            if (string.IsNullOrWhiteSpace(save.Text) && !string.IsNullOrWhiteSpace(folder.Text))
                save.Text = Store.FindSaveDir(folder.Text.Trim()) ?? "";
            var oldFolder = Store.RecompFolder(g);
            var oldExeDir = Path.GetDirectoryName(g.ExePath);
            g.ExePath = exe.Text?.Trim() ?? ""; g.SavePath = save.Text?.Trim() ?? "";
            // Pasta do recomp selecionada fica guardada: tamanho,
            // reescanear e abrir pasta mandam nela (exe pode estar
            // numa subpasta, como no Longshot).
            if (!string.IsNullOrWhiteSpace(folder.Text))
                g.RecompFolderPath = Path.GetFullPath(folder.Text.Trim());
            else
            {
                // Sem pasta apontada: infere a raiz do recomp pelo exe
                // (sobe até a pasta do jogo, ex. Ocarina), sem encolher
                // pra subpasta do executável.
                g.RecompFolderPath = "";
                g.RecompFolderPath = Store.RecompFolder(g);
            }
            bool folderChanged = !string.Equals(oldFolder, g.RecompFolderPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(oldExeDir, Path.GetDirectoryName(g.ExePath), StringComparison.OrdinalIgnoreCase);
            string measuredFull = "";
            try { if (!string.IsNullOrWhiteSpace(measuredFolder)) measuredFull = Path.GetFullPath(measuredFolder.Trim()); } catch { }
            if (measuredSize > 0 && string.Equals(measuredFull, g.RecompFolderPath, StringComparison.OrdinalIgnoreCase))
                g.FolderSizeBytes = measuredSize; // peso real da pasta selecionada, medido no Editar
            else if (folderChanged)
                g.FolderSizeBytes = 0; // pasta mudou: tamanho mede de novo em segundo plano
            Store.RecognizeKnown(g); // reconhece recomp, repo, capa e versão
            // Pasta apontada manda na versão (manifesto do Bloodborne
            // em subpasta); exe é a reserva.
            if (Store.DetectVersionInFolder(folder.Text?.Trim()) is { } folderVersion)
                g.InstalledVersion = folderVersion;
            else Store.ApplyDetectedVersion(g, force: true);
            // Campo Nome é o oficial: grava nele e preserva o recomp
            // na descrição (depois do reconhecimento, pra não desfazer).
            Store.ApplyEditedName(g, name.Text, isNew);
            try { Directory.CreateDirectory(Store.GameFolder(g)); } catch { }
            Store.RestoreOfficialCover(g); // editar nunca troca capa/banner
            dlg.Close(g);
        };

        DockPanel FolderRow()
        {
            var pick = Btn("Procurar…", Panel2, Text); pick.MinHeight = 44;
            pick.Click += async (_, _) => await PickFolder(folder, "Escolher pasta do recomp", dir =>
            {
                var foundExe = Store.FindExe(dir);
                if (foundExe != null) exe.Text = foundExe;
                if (string.IsNullOrWhiteSpace(save.Text)) save.Text = Store.FindSaveDir(dir) ?? "";
                Verify();
            });
            var rescanBtn = Btn("↻ Reescanear", Panel2, Text); rescanBtn.MinHeight = 44;
            ToolTip.SetTip(rescanBtn, "Reescanear a pasta do recomp já selecionada: executável, save e versão");
            Avalonia.Automation.AutomationProperties.SetName(rescanBtn, "Reescanear pasta do recomp já selecionada");
            rescanBtn.Click += (_, _) =>
            {
                var dir = folder.Text?.Trim() ?? "";
                if (!Directory.Exists(dir))
                { error.Text = "A pasta do recomp apontada não existe — confira o caminho antes de reescanear."; error.IsVisible = true; return; }
                error.IsVisible = false;
                var probe = new Game { Name = g.Name, OriginalName = g.OriginalName,
                    ExePath = exe.Text?.Trim() ?? "", RecompFolderPath = dir, SavePath = save.Text?.Trim() ?? "",
                    InstalledVersion = g.InstalledVersion, GithubRepo = g.GithubRepo, CoverPath = g.CoverPath };
                var result = Store.RescanFolder(probe, dir, computeSize: false); // tamanho mede em segundo plano ao salvar/abrir a ficha
                if (!result.Ok)
                { error.Text = "Não deu pra reescanear essa pasta."; error.IsVisible = true; return; }
                exe.Text = probe.ExePath; save.Text = probe.SavePath;
                Verify();
                detected.Text = result.Version != null
                    ? $"Pasta reescaneada — versão detectada automaticamente: {result.Version}. Ao salvar, confiro atualizações dela."
                    : "Pasta reescaneada — executável e save conferidos, mas a versão não foi identificada.";
                detected.Foreground = result.Version != null ? Green : Muted;
            };
            var d = new DockPanel();
            DockPanel.SetDock(pick, Dock.Right); pick.Margin = new Thickness(10, 0, 0, 0); d.Children.Add(pick);
            DockPanel.SetDock(rescanBtn, Dock.Right); rescanBtn.Margin = new Thickness(10, 0, 0, 0); d.Children.Add(rescanBtn);
            d.Children.Add(folder); return d;
        }

        var info = new Border { Background = Panel, BorderBrush = Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 11),
            Child = new StackPanel { Spacing = 4, Children = { detected, folderSize } } };
        var body = new DockPanel { Margin = new Thickness(EspPagina, EspPagina, EspPagina, EspPagina) };
        var head = new StackPanel { Children = {
            new TextBlock { Text = "JOGO", Foreground = Accent, FontSize = 10.5, FontWeight = FontWeight.Bold },
            new TextBlock { Text = dlg.Title, FontFamily = Serif, Foreground = Text, FontSize = 30, FontWeight = FontWeight.Medium, Margin = new Thickness(0, 2, 0, 4) },
            new TextBlock { Text = "Nome oficial, pasta do recomp e save. O resto eu reconheço sozinho.", Foreground = Muted, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 16) } } };
        DockPanel.SetDock(head, Dock.Top); body.Children.Add(head);
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
            Children = { cancel, saveBtn } };
        DockPanel.SetDock(foot, Dock.Bottom); body.Children.Add(foot);
        body.Children.Add(new ScrollViewer { Content = new StackPanel { Spacing = 12, Children = {
            Label("Nome oficial do jogo"), name,
            Label("Pasta do recomp"), FolderRow(),
            Label("Executável"), Row(exe, "Procurar…", async () =>
            {
                var f = await dlg.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = "Escolher executável", AllowMultiple = false,
                  FileTypeFilter = new[] { new FilePickerFileType("Executável") { Patterns = new[] { "*.exe" } } } });
                if (f.Count > 0)
                {
                    exe.Text = f[0].Path.LocalPath;
                    var exeDir = Path.GetDirectoryName(exe.Text) ?? "";
                    var curFolder = folder.Text?.Trim() ?? "";
                    bool inside = curFolder.Length > 0 && Directory.Exists(curFolder) &&
                        (string.Equals(exeDir, curFolder, StringComparison.OrdinalIgnoreCase) ||
                         exeDir.StartsWith(curFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                    if (!inside)
                    {
                        // Exe em subpasta: pasta do recomp é a raiz do
                        // jogo acima dela (Zelda/Longshot), não a do exe.
                        var probe = new Game { Name = g.Name, OriginalName = g.OriginalName, ExePath = exe.Text };
                        folder.Text = Store.RecompFolder(probe);
                    }
                }
            }),
            Label("Pasta de save"), Row(save, "Procurar…", () => PickFolder(save, "Escolher pasta de save")),
            info, error } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        dlg.Content = new Grid { Children = { Backdrop(), body } };
        TrackDialog(dlg, name);
        return await dlg.ShowDialog<Game?>(this);
        static TextBlock Label(string s) => new() { Text = s, Foreground = Muted, FontWeight = FontWeight.Bold, FontSize = 12, Margin = new Thickness(2, 4, 0, 0) };
    }
}
