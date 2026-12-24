using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace Instalador;

public static class Program
{
    // Pasta própria do launcher, fácil de achar e gravável sem permissão
    // de administrador: Documentos\DockHub (não Program Files,
    // não dentro de uma pasta Games genérica).
    public static string InstallDir
    {
        get
        {
            // Documentos redirecionado/quebrado pode vir vazio: sem isso
            // o caminho virava relativo e instalava na pasta errada.
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(docs) || !Path.IsPathRooted(docs))
                docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
            return Path.Combine(docs, "DockHub");
        }
    }
    // Versão lida da própria build (csproj), nunca fixa no código:
    // fixa, ela ficou em 1.9.13 e o instalador 1.9.14/1.9.15
    // rejeitava o DockHub.exe embutido mais novo e cancelava a
    // atualização sem trocar nada ("instalo e não atualiza").
    public static readonly string Version = GetOwnVersion();
    static string GetOwnVersion()
    {
        try
        {
            var info = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var m = System.Text.RegularExpressions.Regex.Match(info ?? "", @"\d+\.\d+\.\d+");
            if (m.Success) return m.Value;
        }
        catch { }
        try
        {
            var fv = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion;
            var m = System.Text.RegularExpressions.Regex.Match(fv ?? "", @"\d+\.\d+\.\d+");
            if (m.Success) return m.Value;
        }
        catch { }
        return "0.0.0";
    }
    // Pastas em Jogos\ com o nome do jogo original, não do recomp.
    static readonly string[] GameFolders = {
        "Donkey Kong Bananza","Super Mario Odyssey","The Legend of Zelda Breath of the Wild",
        "The Legend of Zelda Ocarina of Time","Bloodborne",
        "The Legend of Zelda Tears of the Kingdom","Mario Kart World" };

    public static int Main(string[] args)
    {
        try { Console.Title = "Instalar DockHub"; } catch { /* sem console anexado não derruba a instalação */ }
        bool silent = IsSilent(args);
        // Primeira linha imediata: clicar no instalador tem que
        // mostrar janela e versão na hora, nunca sumir em silêncio.
        if (!silent) { Console.WriteLine($"Instalar DockHub {Version}"); Console.Out.Flush(); }
        bool reopen = IsReopen(args);
        int waitPid = ParseWaitPid(args);
        var customDir = args.FirstOrDefault(a => a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase))?[3..].Trim('"');
        // Um instalador por vez: auto-update + clique manual juntos
        // disputavam o .tmp, atalhos e registro.
        System.Threading.Mutex? mutex = null;
        bool mutexAcquired = false;
        try
        {
            mutexAcquired = TryAcquireInstallerMutex(out mutex);
            if (!mutexAcquired)
            {
                Console.WriteLine("Já tem um instalador do DockHub rodando — espere ele terminar.");
                if (!silent) Pause();
                return 1;
            }
            if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase))) return SelfTest();
            if (args.Any(a => a.Equals("/desinstalar", StringComparison.OrdinalIgnoreCase) || a.Equals("--desinstalar", StringComparison.OrdinalIgnoreCase))) return Uninstall(silent);
            return Install(silent, customDir, reopen, waitPid);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Erro: " + ex.Message);
            // Auto-atualização que falhou no meio: reabre o DockHub que
            // estiver na pasta (o antigo, se a troca não aconteceu).
            if (reopen)
            {
                var dir = string.IsNullOrWhiteSpace(customDir) ? InstallDir : customDir;
                try { Process.Start(new ProcessStartInfo(Path.Combine(dir, "DockHub.exe")) { UseShellExecute = true, WorkingDirectory = dir }); } catch { }
            }
            if (!silent) Pause();
            return 1;
        }
        finally
        {
            // Soltar antes de fechar o handle: sair dono do mutex o
            // deixava "abandonado" para o próximo instalador que já
            // tivesse o handle aberto (auto-update seguinte quebrava).
            if (mutexAcquired)
                try { mutex?.ReleaseMutex(); } catch { }
            mutex?.Dispose();
        }
    }

    // Aquisição sem posse inicial no construtor: com initiallyOwned o
    // AbandonedMutexException estourava fora de qualquer try quando o
    // instalador anterior morria sem soltar o mutex (auto-update não
    // instalava nem reabria o DockHub). No WaitOne, essa exceção
    // significa que a posse PASSOU para esta thread — é só seguir.
    // Retorna false apenas se outro instalador vivo está com o mutex.
    static bool TryAcquireInstallerMutex(out System.Threading.Mutex? mutex) =>
        TryAcquireInstallerMutex(@"Local\DockHub-Instalador", out mutex);

    static bool TryAcquireInstallerMutex(string name, out System.Threading.Mutex? mutex)
    {
        mutex = new System.Threading.Mutex(false, name);
        try
        {
            return mutex.WaitOne(0);
        }
        catch (System.Threading.AbandonedMutexException)
        {
            return true; // dono anterior morreu sem soltar; agora é nosso
        }
        catch
        {
            mutex.Dispose();
            mutex = null;
            throw;
        }
    }

    // GARANTIA DE ATUALIZAÇÃO: instalar/atualizar só cria as pastas se
    // não existirem e sobrescreve DockHub.exe + Desinstalar.exe (e
    // atalhos/registro). Jogos/, recomp/, Backups/ e Dados/ e tudo dentro deles
    // nunca são apagados, movidos ou sobrescritos — nem no /S da
    // auto-atualização, nem desinstalando.
    public static readonly string[] ProtectedFolders = { "Jogos", "Recomp", "Backups", "Dados", "Emuladores" };

    static int Install(bool silent, string? customDir = null, bool reopen = false, int waitPid = 0)
    {
        if (!string.IsNullOrWhiteSpace(customDir) && !IsValidInstallDir(customDir))
            throw new InvalidOperationException("pasta de destino inválida: " + customDir);
        var dir = string.IsNullOrWhiteSpace(customDir) ? InstallDir : Path.GetFullPath(customDir);
        // Auto-atualização: espera o DockHub aberto fechar antes de
        // sobrescrever o DockHub.exe (senão o arquivo fica travado).
        // Se não fechar, aborta sem tocar no exe (reabre o antigo).
        if (!WaitForProcess(waitPid))
            throw new InvalidOperationException("o DockHub aberto não fechou a tempo — atualização adiada, nada foi alterado");
        Console.WriteLine("DockHub — instalação");
        Console.WriteLine($"Pasta: {dir}");
        Console.WriteLine("Dentro dela: Jogos\\, Recomp\\ (downloads extraídos), Backups\\ (saves) e Dados\\.");
        if (!silent) { Console.WriteLine("Pressione Enter para instalar (feche a janela para cancelar)."); if (Console.ReadLine() == null) { Console.WriteLine("Cancelado."); return 0; } }

        // Anti-downgrade: instalador velho não rebaixa o DockHub novo.
        var existingExe = Path.Combine(dir, "DockHub.exe");
        if (File.Exists(existingExe))
        {
            try
            {
                var existingVersion = FileVersionInfo.GetVersionInfo(existingExe).FileVersion;
                if (CompareVersions(existingVersion, Version) > 0)
                    throw new InvalidOperationException(
                        $"já existe DockHub {existingVersion} instalado, mais novo que este instalador {Version} — nada foi alterado");
            }
            catch (InvalidOperationException) { throw; }
            catch { }
        }
        // Staging ANTES de fechar o DockHub: extrai e confere o
        // payload inteiro (tamanho, PE, bundle single-file, versão)
        // em arquivos temporários na própria pasta. Pacote quebrado
        // (ex.: ponteiro do bundle zerado, como o instalador 1.9.41)
        // ou disco cheio abortam aqui, com o DockHub/jogo ainda
        // abertos e a instalação atual intacta — nada foi trocado.
        var self = Environment.ProcessPath!;
        var uninstaller = Path.Combine(dir, "Desinstalar.exe");
        Directory.CreateDirectory(dir);
        Console.WriteLine("Preparando e conferindo o pacote…");
        string? stagedExe = null, stagedUninstaller = null;
        try
        {
            stagedExe = StageEmbeddedExe(existingExe);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                stagedUninstaller = StageSelfCopy(self, uninstaller);
        }
        catch
        {
            foreach (var staged in new[] { stagedExe, stagedUninstaller })
                try { if (staged != null && File.Exists(staged)) File.Delete(staged); } catch { }
            throw;
        }
        // DockHub aberto (inclusive na bandeja, com jogo rodando):
        // pede saída de verdade e ESPERA — nunca mata o processo.
        // Se não sair (jogo aberto por muito tempo, versão antiga na
        // bandeja), aborta ANTES de criar/migrar/trocar qualquer
        // arquivo: nada alterado, tempo e backup do jogo intactos.
        if (!CloseRunningDockHub(dir, silent))
        {
            foreach (var staged in new[] { stagedExe, stagedUninstaller })
                try { if (staged != null && File.Exists(staged)) File.Delete(staged); } catch { }
            throw new InvalidOperationException(
                "o DockHub aberto não fechou — instalação cancelada, nada foi alterado. " +
                "Feche o jogo (o backup ao fechar é feito) e/ou saia do DockHub pelo menu da bandeja (botão direito → Sair) e rode o instalador de novo");
        }

        // Troca transacional: guarda exe/desinstalador antigos e só
        // descarta depois que os novos entraram; falha restaura os
        // antigos e, em instalação nova (sem antigo), remove o que
        // já tinha entrado — nunca fica instalação pela metade.
        // Pastas/migração dentro do try pra staging não vazar se
        // algo falhar antes da troca.
        var backups = new List<(string Target, string Backup)>();
        var swapped = new List<string>();
        try
        {
            foreach (var sub in ProtectedFolders)
                Directory.CreateDirectory(Path.Combine(dir, sub));
            foreach (var g in GameFolders)
                Directory.CreateDirectory(Path.Combine(dir, "Jogos", g));
            MigrateLegacy(dir);
            foreach (var target in new[] { existingExe, uninstaller })
                if (File.Exists(target) &&
                    !string.Equals(Path.GetFullPath(self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    var bak = target + "." + Guid.NewGuid().ToString("N")[..8] + ".antigo";
                    File.Copy(target, bak);
                    backups.Add((target, bak));
                }
            MoveWithRetry(stagedExe!, existingExe);
            swapped.Add(existingExe);
            // Azahar tem staging/rollback próprios e falha dele não
            // derruba o DockHub: o pacote antigo fica íntegro e o
            // aviso diz pra fechar o Azahar e rodar de novo.
            Extract3dsEmulator(dir);
            if (stagedUninstaller != null)
            {
                MoveWithRetry(stagedUninstaller, uninstaller);
                swapped.Add(uninstaller);
            }
        }
        catch
        {
            foreach (var (target, bak) in backups)
                try { File.Copy(bak, target, true); File.Delete(bak); } catch { /* mantém .antigo */ }
            foreach (var target in swapped)
                if (!backups.Any(b => string.Equals(b.Target, target, StringComparison.OrdinalIgnoreCase)) &&
                    !string.Equals(Path.GetFullPath(self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    try { if (File.Exists(target)) File.Delete(target); } catch { }
            throw;
        }
        finally
        {
            foreach (var staged in new[] { stagedExe, stagedUninstaller })
                try { if (staged != null && File.Exists(staged)) File.Delete(staged); } catch { }
        }
        foreach (var (_, bak) in backups)
            try { if (File.Exists(bak)) File.Delete(bak); } catch { }

        bool desktopShortcut = RecreateDesktopShortcut(dir);
        var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
        Directory.CreateDirectory(startMenu);
        bool startMenuShortcut = CreateShortcut(Path.Combine(startMenu, "DockHub.lnk"), dir);
        foreach (var f in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Launcher de Recomps.lnk"),
            Path.Combine(startMenu, "Launcher de Recomps.lnk") })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        // Atalho fixado na barra de tarefas: recria se existir, pra o
        // Windows largar o ícone em cache (borrado) da versão anterior.
        try
        {
            var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "DockHub.lnk");
            if (File.Exists(pinned)) CreateShortcut(pinned, dir);
        } catch { }
        NotifyShellIconChanged(Path.Combine(dir, "DockHub.exe"));
        RegisterUninstall(dir);
        RemoveAutostart();
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\LauncherRecomps", false); } catch { }

        if (desktopShortcut && startMenuShortcut)
            Console.WriteLine("Instalado! Atalhos criados na Área de Trabalho e no Menu Iniciar.");
        else if (desktopShortcut || startMenuShortcut)
            Console.WriteLine($"Instalado! Atalho criado só na {(desktopShortcut ? "Área de Trabalho" : "Menu Iniciar")} — o outro falhou. O programa está em {Path.Combine(dir, "DockHub.exe")}.");
        else
            Console.WriteLine($"Instalado, mas não deu pra criar os atalhos. Abra direto por {Path.Combine(dir, "DockHub.exe")} (dá pra fixar na barra de tarefas).");
        Console.WriteLine($"Baixe os recomps pela aba Download (extrai em {Path.Combine(dir, "Recomp")}\\<nome do jogo>) ou aponte o executável no Editar.");
        if (!silent || reopen)
        {
            try { Process.Start(new ProcessStartInfo(Path.Combine(dir, "DockHub.exe")) { UseShellExecute = true, WorkingDirectory = dir }); } catch { }
        }
        if (!silent) Pause();
        return 0;
    }

    public static int CompareVersions(string? a, string? b)
    {
        static int[] Parts(string? v) => System.Text.RegularExpressions.Regex
            .Match(v ?? "", @"\d+(?:\.\d+)+|\d+").Value
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        var pa = Parts(a); var pb = Parts(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    static int Uninstall(bool silent)
    {
        var dir = InstallDir;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DockHub");
            if (key?.GetValue("InstallLocation") is string loc && Directory.Exists(loc)) dir = loc;
        }
        catch { }
        Console.WriteLine($"Desinstalar o DockHub de {dir}?");
        Console.WriteLine("Jogos\\, Recomp\\, Backups\\ e Dados\\ são mantidos (seus jogos e saves não são apagados).");
        if (!silent)
        {
            Console.Write("Digite S para confirmar: ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "S", StringComparison.OrdinalIgnoreCase)) return 0;
        }
        // Exe primeiro: se estiver aberto/travado, nada some (antes os
        // atalhos iam embora e o programa ficava sem atalho).
        bool exeRemoved = true;
        try { var exe = Path.Combine(dir, "DockHub.exe"); if (File.Exists(exe)) File.Delete(exe); }
        catch { exeRemoved = false; }
        if (!exeRemoved)
        {
            Console.WriteLine("O DockHub está aberto — feche o programa e desinstale de novo. Nada foi removido.");
            if (!silent) Pause();
            return 1;
        }
        var shortcutFiles = new List<string> {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "DockHub.lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "DockHub.lnk") };
        foreach (var folder in DesktopFolders())
            shortcutFiles.Add(Path.Combine(folder, "DockHub.lnk"));
        foreach (var f in shortcutFiles)
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        // Auto-exclusão do Desinstalar.exe (não dá pra apagar a si mesmo rodando).
        try
        {
            var selfPath = Path.Combine(dir, "Desinstalar.exe");
            if (File.Exists(selfPath))
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c ping -n 3 127.0.0.1 >nul & del /f /q \"{selfPath}\"")
                    { UseShellExecute = false, CreateNoWindow = true });
        } catch { }
        foreach (var f in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Launcher de Recomps.lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Launcher de Recomps.lnk") })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        try { using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true); run?.DeleteValue("DockHub", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DockHub", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\LauncherRecomps", false); } catch { }
        Console.WriteLine("Desinstalado. Suas pastas Jogos, recomp, Backups e Dados continuam em " + dir);
        if (!silent) Pause();
        return 0;
    }

    // Renomeação: copia Jogos/, recomp/, Backups/ e Dados/ da pasta antiga
    // (Documentos\LauncherRecomps) sem sobrescrever e sem apagar a antiga.
    static void MigrateLegacy(string dir)
    {
        try
        {
            // Biblioteca já existe = migração já feita: não ressuscita
            // arquivo apagado de propósito a cada atualização.
            if (File.Exists(Path.Combine(dir, "Dados", "biblioteca.json"))) return;
            foreach (var legacyName in new[] { "Dockhub", "LauncherRecomps" })
            {
                var legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), legacyName);
                if (!Directory.Exists(legacy)) continue;
                if (string.Equals(Path.GetFullPath(legacy).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var sub in ProtectedFolders)
                {
                    var src = Path.Combine(legacy, sub);
                    if (Directory.Exists(src)) CopyMissing(src, Path.Combine(dir, sub));
                }
                Console.WriteLine($"Dados da versão anterior ({legacyName}) copiados sem sobrescrever.");
            }
        }
        catch (Exception ex) { Console.WriteLine("Aviso: migração da pasta antiga falhou (" + ex.Message + ")."); }
    }
    static void CopyMissing(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            try { var target = Path.Combine(dst, Path.GetFileName(f));
                  if (!File.Exists(target)) File.Copy(f, target); } catch { }
        }
        foreach (var d in Directory.GetDirectories(src))
        {
            try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
            CopyMissing(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }


    // Azahar OFICIAL do GitHub, limpo, dentro da pasta do DockHub:
    // <DockHub>\Emuladores\Azahar\azahar.exe (+ user\ portátil).
    // Azahar aberto NUNCA é fechado/morto pelo instalador (jogo
    // aberto perderia progresso/save): rodando, esta etapa inteira
    // é pulada com aviso e o pacote/user\ atuais ficam intactos;
    // fechar o jogo e rodar o instalador de novo atualiza.
    // Extração vai pra staging e só troca arquivo a arquivo com
    // backup/rollback — falha no meio não deixa pacote parcial.
    // Migra SÓ saves (sdmc/nand/cheats) e jogos da pasta 3DS
    // antiga — config/cache herdados fora, são eles que impediam
    // abrir — e apaga a pasta 3DS antiga depois de conferir a
    // cópia. Se a conferência falhar, não apaga nada.
    static int CompareVersion(string? a, string? b)
    {
        static int[] Parts(string? v) => System.Text.RegularExpressions.Regex
            .Match(v ?? "", @"\d+(?:\.\d+)+|\d+") is { Success: true } m
            ? m.Value.Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray()
            : Array.Empty<int>();
        var pa = Parts(a); var pb = Parts(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }
    static void Extract3dsEmulator(string dir)
    {
        try
        {
            var dest = Path.Combine(dir, "Emuladores");
            Directory.CreateDirectory(dest);
            // Azahar atualizado pela aba Download não rebaixa ao
            // reinstalar o DockHub: versão registrada maior que a
            // embutida (2127.1.1) pula a extração do pacote.
            var versionFile = Path.Combine(dest, "azahar-versao.txt");
            string recorded = "";
            try { recorded = File.ReadAllText(versionFile).Trim(); } catch { }
            bool newerInstalled = File.Exists(Path.Combine(dest, "Azahar", "azahar.exe")) &&
                CompareVersion(recorded, "2127.1.1") > 0;
            // Jogo aberto no Azahar: não fecha, não mata, não mexe
            // em pacote/config/cache/user\ por baixo dele (ele grava
            // config e save ao sair). DockHub atualiza normal; o
            // Azahar atualiza na próxima instalação com ele fechado.
            if (AzaharRunningFrom(dir))
            {
                Console.WriteLine("Aviso: Azahar aberto (jogo rodando?) — ele não foi fechado e nada dele foi alterado. " +
                    "Feche o jogo/Azahar e rode o instalador de novo pra atualizar o Azahar.");
                return;
            }
            long expectedExe = 0;
            using var stream = newerInstalled ? null : Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("3ds-pacote.zip");
            if (stream != null)
            {
                // Staging: extrai e confere o pacote inteiro numa
                // pasta temporária ao lado; o Azahar instalado só é
                // tocado na troca com rollback (SwapStagedAzahar).
                var staging = Path.Combine(dest, ".azahar-novo-" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    Directory.CreateDirectory(staging);
                    using var zip = new System.IO.Compression.ZipArchive(
                        stream, System.IO.Compression.ZipArchiveMode.Read);
                    foreach (var entry in zip.Entries)
                    {
                        var rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (rel.Length == 0 || rel.EndsWith(Path.DirectorySeparatorChar)) continue;
                        if (!rel.Replace('\\', '/').StartsWith("Azahar/", StringComparison.OrdinalIgnoreCase)) continue;
                        var target = Path.GetFullPath(Path.Combine(staging, rel));
                        if (!IsUnderDirectory(target, staging)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target, overwrite: true);
                        if (new FileInfo(target).Length != entry.Length)
                            throw new InvalidOperationException("arquivo do pacote do Azahar extraído incompleto: " + rel);
                        if (rel.Replace('\\','/').Equals("Azahar/azahar.exe", StringComparison.OrdinalIgnoreCase))
                            expectedExe = entry.Length;
                    }
                    var stagedExe = Path.Combine(staging, "Azahar", "azahar.exe");
                    if (expectedExe == 0 || !File.Exists(stagedExe) ||
                        new FileInfo(stagedExe).Length != expectedExe || !HasMzHeader(stagedExe))
                        throw new InvalidOperationException("pacote do Azahar embutido incompleto — Azahar atual mantido, nada foi alterado");
                    if (!SwapStagedAzahar(staging, dest, expectedExe))
                    {
                        Console.WriteLine("Aviso: troca do Azahar falhou no meio e foi desfeita — o Azahar anterior continua íntegro. " +
                            "Feche o Azahar e rode o instalador de novo.");
                        return;
                    }
                }
                finally { TryDeleteDirectory(staging); }
            }
            var azaharExe = Path.Combine(dest, "Azahar", "azahar.exe");
            if (!File.Exists(azaharExe) || (expectedExe > 0 && new FileInfo(azaharExe).Length != expectedExe))
                throw new InvalidOperationException("azahar.exe extraído incompleto — feche o Azahar e rode o instalador de novo");
            var azaharUser = Path.Combine(dest, "Azahar", "user");
            Directory.CreateDirectory(azaharUser);
            foreach (var c in new[] { "NDS", "3DS", "Switch", "GBA", "PSP", "PS2", "N64" })
                try { Directory.CreateDirectory(Path.Combine(dest, "ROMs", c)); } catch { }
            if (!newerInstalled && recorded.Length == 0)
            { try { File.WriteAllText(versionFile, "2127.1.1"); } catch { } }
            // Config/cache herdados das levas anteriores (preset
            // nosso, shader cache) impediam o Azahar de abrir:
            // saem uma vez pra backup fora do user\, saves ficam.
            foreach (var sub in new[] { "config", "cache", "log" })
            {
                var srcDir = Path.Combine(azaharUser, sub);
                var bakDir = Path.Combine(dest, "backup-antes-1.9.30", sub);
                try
                {
                    if (Directory.Exists(srcDir) && !Directory.Exists(bakDir))
                    { Directory.CreateDirectory(Path.GetDirectoryName(bakDir)!); Directory.Move(srcDir, bakDir); }
                } catch { }
            }
            // Migra saves da pasta 3DS antiga e do 3DS-PC: só
            // sdmc/nand/cheats, sem sobrescrever, sem config/cache.
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            foreach (var oldUser in new[]
                     {
                         Path.Combine(dir, "3DS", "Azahar", "user"),
                         Path.Combine(dir, "3DS", "core", "user"),
                         Path.Combine(docs, "3DS-PC", "core", "user"),
                     })
                foreach (var sub in new[] { "sdmc", "nand", "cheats" })
                {
                    var srcDir = Path.Combine(oldUser, sub);
                    if (Directory.Exists(srcDir)) CopyMissing(srcDir, Path.Combine(azaharUser, sub));
                }
            // Jogos que estavam na pasta 3DS antiga vão pra
            // Emuladores\Jogos (não apagar jogo do usuário junto).
            var old3ds = Path.Combine(dir, "3DS");
            bool migratedOk = true;
            if (Directory.Exists(old3ds))
            {
                var jogosDest = Path.Combine(dest, "Jogos");
                foreach (var f in Directory.GetFiles(old3ds, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext is not (".cci" or ".3ds" or ".cia" or ".cxi" or ".app")) continue;
                    // .app dentro de sdmc/nand é dado do sistema, já migrado.
                    var relF = Path.GetRelativePath(old3ds, f).Replace('\\','/');
                    if (relF.Contains("/user/")) continue;
                    try
                    {
                        Directory.CreateDirectory(jogosDest);
                        var target = Path.Combine(jogosDest, Path.GetFileName(f));
                        if (!File.Exists(target)) File.Copy(f, target);
                        if (new FileInfo(target).Length != new FileInfo(f).Length) migratedOk = false;
                    } catch { migratedOk = false; }
                }
                // Conferência dos saves migrados antes de apagar.
                foreach (var sub in new[] { "sdmc", "nand" })
                    foreach (var oldUser in new[] { Path.Combine(old3ds,"Azahar","user"), Path.Combine(old3ds,"core","user") })
                    {
                        var srcDir = Path.Combine(oldUser, sub);
                        if (!Directory.Exists(srcDir)) continue;
                        foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                        {
                            var target = Path.Combine(azaharUser, sub, Path.GetRelativePath(srcDir, f));
                            if (!File.Exists(target) || new FileInfo(target).Length < new FileInfo(f).Length)
                                migratedOk = false;
                        }
                    }
                if (migratedOk)
                {
                    try { Directory.Delete(old3ds, recursive: true); Console.WriteLine("Pasta 3DS antiga removida (saves e jogos migrados)."); }
                    catch (Exception ex) { Console.WriteLine("Aviso: pasta 3DS antiga não apagou (" + ex.Message + ") — feche o Azahar e apague na mão."); }
                }
                else Console.WriteLine("Aviso: migração da pasta 3DS não conferiu — pasta antiga mantida, nada apagado.");
            }
            RemoveOmegaRubyStableProfile(dest, azaharUser);
            DeepCleanAzaharOnce(dest, azaharUser);
            Console.WriteLine("Azahar oficial instalado dentro do DockHub (Emuladores\\Azahar).");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Aviso: Azahar não extraiu (" + ex.Message + ").");
        }
    }

    // 1.9.35/1.9.36: revertido o perfil por jogo do Omega Ruby
    // que a 1.9.33 aplicava — no PC dele o jogo parou de abrir
    // com o perfil e continuou sem abrir depois da 1.9.35, que
    // só removia com o marcador presente. Agora sai qualquer
    // config por jogo do Omega (com cópia guardada ao lado),
    // tenha marcador ou não: ele pediu o Azahar limpo/nativo e
    // config por jogo é o único resíduo nosso possível. Se
    // tinha backup de antes da 1.9.33, ele volta. Saves e
    // config global nunca são tocados aqui.
    static void RemoveOmegaRubyStableProfile(string emuDir, string azaharUser)
    {
        try
        {
            var marker = Path.Combine(emuDir, "omega-ruby-estavel-1.9.33.txt");
            var iniPath = Path.Combine(azaharUser, "config", "custom", "000400000011C400.ini");
            var bak = iniPath + ".bak-antes-1.9.33";
            if (File.Exists(bak))
            {
                // Backup de antes do perfil: guarda o ini atual e
                // restaura o dele.
                if (File.Exists(iniPath))
                    File.Copy(iniPath, iniPath + ".bak-antes-1.9.36", overwrite: true);
                File.Copy(bak, iniPath, overwrite: true);
                File.Delete(bak);
            }
            else if (File.Exists(iniPath))
            {
                File.Copy(iniPath, iniPath + ".bak-antes-1.9.36", overwrite: true);
                File.Delete(iniPath);
            }
            if (File.Exists(marker)) File.Delete(marker);
            Console.WriteLine("Omega Ruby: config por jogo removida (cópia guardada), volta a config global do Azahar.");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Aviso: perfil do Omega Ruby não removeu (" + ex.Message + ").");
        }
    }

    // 1.9.37: o Omega continuou fechando ao abrir mesmo sem a
    // config por jogo. Diagnóstico: a ROM está íntegra e o jogo
    // abria antes da 1.9.33; o resíduo que sobra é o cache de
    // shader (user\shaders + user\cache) gerado/parcial sob o
    // perfil da 1.9.33 (MSAA experimental + async/cache em
    // disco desligados) — cache de shader faulty derruba o
    // Azahar na abertura do jogo, é o crash clássico do
    // Citra/Azahar. Limpeza profunda UMA vez (marcador):
    // shaders/cache saem pra backup fora do user\ (regeneram
    // sozinhos, saves/configs ficam) e as chaves antialiasing
    // saem do qt-config.ini global — MSAA no 2127 é
    // experimental e nem aparece na interface, só nós
    // escrevemos essa chave; o resto do config dele fica,
    // com cópia guardada ao lado.
    static void DeepCleanAzaharOnce(string emuDir, string azaharUser)
    {
        try
        {
            var marker = Path.Combine(emuDir, "limpeza-azahar-1.9.37.txt");
            if (File.Exists(marker)) return;
            var bakRoot = Path.Combine(emuDir, "backup-antes-1.9.37");
            foreach (var sub in new[] { "shaders", "cache" })
            {
                var srcDir = Path.Combine(azaharUser, sub);
                if (!Directory.Exists(srcDir)) continue;
                var bakDir = Path.Combine(bakRoot, sub);
                if (Directory.Exists(bakDir))
                    bakDir += "-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                Directory.CreateDirectory(Path.GetDirectoryName(bakDir)!);
                Directory.Move(srcDir, bakDir);
            }
            var qtConfig = Path.Combine(azaharUser, "config", "qt-config.ini");
            if (File.Exists(qtConfig))
            {
                var lines = File.ReadAllLines(qtConfig);
                var kept = lines.Where(l =>
                {
                    var t = l.TrimStart();
                    return !t.StartsWith("antialiasing=", StringComparison.OrdinalIgnoreCase)
                        && !t.StartsWith("antialiasing\\", StringComparison.OrdinalIgnoreCase);
                }).ToArray();
                if (kept.Length != lines.Length)
                {
                    File.Copy(qtConfig, qtConfig + ".bak-antes-1.9.37", overwrite: true);
                    File.WriteAllLines(qtConfig, kept);
                }
            }
            File.WriteAllText(marker,
                "Limpeza 1.9.37 feita: shaders/cache em backup-antes-1.9.37, " +
                "antialiasing fora do qt-config.ini. Saves intactos.");
            Console.WriteLine("Azahar: cache de shader limpo uma vez (backup guardado), MSAA experimental fora do config.");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Aviso: limpeza do Azahar não completou (" + ex.Message + ").");
        }
    }

    // Caminho dentro de uma pasta, com separador: prefixo puro
    // aceitava pasta irmã ("DockHubEvil" dentro de "DockHub",
    // "EmuladoresEvil" dentro de "Emuladores" no zip).
    public static bool IsUnderDirectory(string path, string dir)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool HasMzHeader(string path)
    {
        try
        {
            using var head = File.OpenRead(path);
            return head.ReadByte() == 'M' && head.ReadByte() == 'Z';
        }
        catch { return false; }
    }

    static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    // Azahar aberto a partir da pasta do DockHub (inclusive da
    // pasta 3DS antiga, que a migração apagaria por baixo dele).
    // Só DETECTA: quem chama pula a etapa do Azahar com aviso.
    // Nunca fecha nem mata — jogo aberto não se fecha à força.
    static bool AzaharRunningFrom(string dir)
    {
        foreach (var name in new[] { "azahar", "azahar-room" })
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var path = proc.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && IsUnderDirectory(path, dir))
                        return true;
                }
                catch { /* processo de outro usuário/sessão: não é o nosso */ }
                finally { try { proc.Dispose(); } catch { } }
            }
        return false;
    }

    // Troca o pacote do Azahar já extraído/conferido no staging
    // pelo instalado, arquivo a arquivo com backup: cada arquivo
    // antigo sai pra pasta de backup (rename, mesmo volume) antes
    // do novo entrar; qualquer falha desfaz tudo na ordem inversa
    // e o pacote anterior volta íntegro. user\ existente nunca é
    // sobrescrito (saves/config do usuário) e arquivo desconhecido
    // na pasta fica onde está. azahar.exe entra por último.
    // Retorna false com rollback feito; true só com a troca inteira
    // conferida (tamanho do exe) e backups descartados.
    public static bool SwapStagedAzahar(string staging, string dest, long expectedExe)
    {
        var backupRoot = Path.Combine(dest, ".azahar-antigo-" + Guid.NewGuid().ToString("N")[..8]);
        var swapped = new List<(string Target, string? Backup)>();
        try
        {
            var files = Directory.GetFiles(staging, "*", SearchOption.AllDirectories)
                .OrderBy(f => Path.GetRelativePath(staging, f)
                    .Replace('\\', '/').Equals("Azahar/azahar.exe", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ToList();
            foreach (var staged in files)
            {
                var rel = Path.GetRelativePath(staging, staged);
                var target = Path.GetFullPath(Path.Combine(dest, rel));
                if (!IsUnderDirectory(target, dest)) continue;
                bool userData = rel.Replace('\\', '/').ToLowerInvariant().StartsWith("azahar/user/");
                if (userData && File.Exists(target)) continue; // save/config dele: intocado
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = Path.Combine(backupRoot, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Move(target, backup);
                }
                try { File.Move(staged, target); }
                catch
                {
                    // Novo não entrou: devolve o antigo já, antes do rollback geral.
                    if (backup != null && !File.Exists(target))
                        try { File.Move(backup, target); backup = null; } catch { }
                    if (backup != null) swapped.Add((target, backup));
                    throw;
                }
                swapped.Add((target, backup));
            }
            var azaharExe = Path.Combine(dest, "Azahar", "azahar.exe");
            if (!File.Exists(azaharExe) || new FileInfo(azaharExe).Length != expectedExe)
                throw new InvalidOperationException("azahar.exe trocado incompleto");
            TryDeleteDirectory(backupRoot);
            if (Directory.Exists(backupRoot))
                Console.WriteLine("Aviso: backup temporário do Azahar anterior ficou em " + backupRoot + " (pode apagar).");
            return true;
        }
        catch
        {
            bool rollbackComplete = true;
            for (int i = swapped.Count - 1; i >= 0; i--)
            {
                var (target, backup) = swapped[i];
                try { if (File.Exists(target)) File.Delete(target); } catch { rollbackComplete = false; }
                if (backup != null)
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (File.Exists(backup) && !File.Exists(target)) File.Move(backup, target);
                        if (File.Exists(backup)) rollbackComplete = false;
                    }
                    catch { rollbackComplete = false; }
            }
            // Backup que não voltou NÃO é apagado: é a única cópia
            // do arquivo anterior, fica pra recuperar na mão.
            if (rollbackComplete) TryDeleteDirectory(backupRoot);
            else Console.WriteLine("Aviso: rollback do Azahar incompleto — arquivos anteriores guardados em " + backupRoot + ".");
            return false;
        }
    }

    // Assinatura do bundle single-file do .NET: fica no apphost,
    // precedida do offset (int64) do cabeçalho do bundle. Publicação
    // quebrada (1.9.41, sem ReadyToRun) zerava esse ponteiro e o exe
    // nem abria janela — MZ/tamanho/versão não pegavam isso.
    static readonly byte[] BundleSignature =
    {
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    };

    // Conferência estrutural do bundle: assinatura presente,
    // ponteiro do cabeçalho dentro do arquivo (zero = quebrado),
    // cabeçalho plausível e, no formato atual (major 6, net8),
    // todas as entradas com offset/tamanho dentro do arquivo e a
    // dll principal presente. Formato futuro (major > 6) só passa
    // pelas conferências básicas, sem rejeitar por não conhecer.
    public static bool ValidateSingleFileBundle(string path, string? expectedEntry, bool requireSignature, out string reason)
    {
        reason = "";
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) { reason = "não deu pra ler o arquivo (" + ex.Message + ")"; return false; }
        int sig = bytes.AsSpan().IndexOf(BundleSignature);
        if (sig < 0)
        {
            if (requireSignature) { reason = "assinatura do bundle single-file ausente"; return false; }
            reason = "sem bundle (execução fora do single-file)";
            return true;
        }
        if (sig < 8) { reason = "assinatura do bundle sem ponteiro"; return false; }
        long headerOffset = BitConverter.ToInt64(bytes, sig - 8);
        if (headerOffset <= 0 || headerOffset >= bytes.Length)
        {
            reason = $"ponteiro do bundle zerado/fora do arquivo ({headerOffset})";
            return false;
        }
        try
        {
            int pos = checked((int)headerOffset);
            uint major = BitConverter.ToUInt32(bytes, pos);
            uint minor = BitConverter.ToUInt32(bytes, pos + 4);
            int numFiles = BitConverter.ToInt32(bytes, pos + 8);
            pos += 12;
            if (major == 0 || major > 20 || minor > 20 || numFiles <= 0 || numFiles > 100_000)
            {
                reason = $"cabeçalho do bundle implausível (versão {major}.{minor}, {numFiles} arquivos)";
                return false;
            }
            if (major != 6)
            {
                reason = $"bundle versão {major}.{minor}: conferência básica ok";
                return true;
            }
            // bundleId (string com tamanho em 7 bits), offsets de
            // deps/runtimeconfig e flags.
            int bundleIdLength = ReadBundle7BitInt(bytes, ref pos);
            if (bundleIdLength < 0 || bundleIdLength > 1024)
            {
                reason = "bundleId do bundle implausível";
                return false;
            }
            pos = checked(pos + bundleIdLength);
            long depsOffset = BitConverter.ToInt64(bytes, pos);
            long depsSize = BitConverter.ToInt64(bytes, pos + 8);
            long runtimeOffset = BitConverter.ToInt64(bytes, pos + 16);
            long runtimeSize = BitConverter.ToInt64(bytes, pos + 24);
            pos += 40; // 4 int64 + flags uint64
            foreach (var (offset, size, label) in new[]
                     { (depsOffset, depsSize, "deps.json"), (runtimeOffset, runtimeSize, "runtimeconfig.json") })
                if (offset < 0 || size < 0 || offset > bytes.Length || size > bytes.Length - offset)
                {
                    reason = $"{label} do bundle fora do arquivo";
                    return false;
                }
            bool foundExpected = expectedEntry == null;
            for (int i = 0; i < numFiles; i++)
            {
                long offset = BitConverter.ToInt64(bytes, pos);
                long size = BitConverter.ToInt64(bytes, pos + 8);
                long compressedSize = BitConverter.ToInt64(bytes, pos + 16);
                pos += 24;
                pos++; // tipo da entrada
                int nameLength = ReadBundle7BitInt(bytes, ref pos);
                if (nameLength < 0 || pos + nameLength > bytes.Length)
                {
                    reason = "entrada do bundle com nome fora do arquivo";
                    return false;
                }
                var name = Encoding.UTF8.GetString(bytes, pos, nameLength);
                pos += nameLength;
                long storedSize = compressedSize > 0 ? compressedSize : size;
                if (offset < 0 || size < 0 || compressedSize < 0 ||
                    offset > bytes.Length || storedSize > bytes.Length - offset)
                {
                    reason = $"entrada {name} do bundle fora do arquivo (truncado?)";
                    return false;
                }
                if (expectedEntry != null &&
                    name.Equals(expectedEntry, StringComparison.OrdinalIgnoreCase))
                    foundExpected = true;
            }
            if (!foundExpected)
            {
                reason = $"{expectedEntry} não está dentro do bundle";
                return false;
            }
            reason = $"bundle ok ({numFiles} arquivos)";
            return true;
        }
        catch (Exception ex)
        {
            reason = "cabeçalho do bundle ilegível (" + ex.Message + ")";
            return false;
        }
    }

    static int ReadBundle7BitInt(byte[] bytes, ref int pos)
    {
        int result = 0, shift = 0;
        while (true)
        {
            byte b = bytes[pos++];
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
            if (shift > 28) throw new InvalidOperationException("inteiro do bundle inválido");
        }
    }

    // PE de verdade (não só MZ): assinatura PE e máquina x64, que é
    // o único alvo publicado (win-x64, ReadyToRun).
    static bool HasValidPeHeader(string path)
    {
        try
        {
            var head = new byte[4096];
            using var fs = File.OpenRead(path);
            int read = fs.Read(head, 0, head.Length);
            if (read < 0x40 || head[0] != 'M' || head[1] != 'Z') return false;
            int peOffset = BitConverter.ToInt32(head, 0x3C);
            if (peOffset <= 0 || peOffset + 6 > read) return false;
            return head[peOffset] == 'P' && head[peOffset + 1] == 'E' &&
                   head[peOffset + 2] == 0 && head[peOffset + 3] == 0 &&
                   BitConverter.ToUInt16(head, peOffset + 4) == 0x8664; // AMD64
        }
        catch { return false; }
    }

    // Extrai o DockHub.exe embutido pra staging ao lado do alvo e
    // confere TUDO antes de qualquer troca: tamanho, PE x64,
    // bundle single-file íntegro e versão igual à do instalador.
    // Falha aqui = instalação cancelada com o atual intacto.
    static string StageEmbeddedExe(string target)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DockHub.exe")
            ?? throw new InvalidOperationException("executável embutido não encontrado");
        var tmp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var fs = File.Create(tmp)) stream.CopyTo(fs);
            if (new FileInfo(tmp).Length < 10_000_000 || !HasValidPeHeader(tmp))
                throw new InvalidOperationException("executável embutido inválido — instalação cancelada sem alterar o atual");
            if (!ValidateSingleFileBundle(tmp, "DockHub.dll", requireSignature: true, out var bundleReason))
                throw new InvalidOperationException(
                    "executável embutido com bundle quebrado (" + bundleReason + ") — instalação cancelada sem alterar o atual");
            var embeddedVersion = FileVersionInfo.GetVersionInfo(tmp).FileVersion;
            if (CompareVersions(embeddedVersion, Version) != 0)
                throw new InvalidOperationException(
                    $"executável embutido é a versão {embeddedVersion}, não {Version} — instalação cancelada sem alterar o atual");
            return tmp;
        }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
    }

    // Cópia do próprio instalador (vira Desinstalar.exe) também em
    // staging conferido: mesmo tamanho da origem e, se for o
    // single-file publicado, bundle íntegro. Cópia truncada aborta
    // antes de fechar/trocar qualquer coisa.
    static string StageSelfCopy(string self, string target)
    {
        var tmp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.Copy(self, tmp, true);
            if (new FileInfo(tmp).Length != new FileInfo(self).Length || !HasMzHeader(tmp))
                throw new InvalidOperationException("cópia do desinstalador incompleta — instalação cancelada sem alterar o atual");
            if (!ValidateSingleFileBundle(tmp, null, requireSignature: false, out var bundleReason))
                throw new InvalidOperationException(
                    "cópia do desinstalador com bundle quebrado (" + bundleReason + ") — instalação cancelada sem alterar o atual");
            return tmp;
        }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
    }

    // Troca staging -> alvo (rename no mesmo volume), retentando se
    // o arquivo antigo ainda estiver fechando/antivírus segurando.
    static void MoveWithRetry(string staged, string target)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(staged, target, true); return; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 20)
            { System.Threading.Thread.Sleep(500); }
        }
    }

    // Atalho .lnk: WScript.Shell via PowerShell (processo separado,
    // .lnk completo com IDList) é o caminho principal; o formato
    // binário Shell Link ([MS-SHLLINK]) escrito na mão fica de
    // fallback — sem IDList, o Explorer às vezes não resolvia o
    // clique depois da atualização (atalho presente, travado).
    // Atalhos antigos da Área de Trabalho (nome atual, nome antigo e
    // cópias "DockHub (1).lnk" que o Windows cria): todos apagados
    // antes de recriar, pra não ficar ícone velho/cache na tela.
    public static bool IsOldDesktopShortcutName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (name.Equals("DockHub.lnk", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Launcher de Recomps.lnk", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("LauncherRecomps.lnk", StringComparison.OrdinalIgnoreCase))
            return true;
        // "DockHub (1).lnk", "DockHub (2).lnk", …
        if (name.StartsWith("DockHub (", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(").lnk", StringComparison.OrdinalIgnoreCase))
        {
            var middle = name[9..^5];
            return middle.Length > 0 && middle.All(char.IsDigit);
        }
        return false;
    }
    // Restos de recriações anteriores travadas na Área de Trabalho
    // ("DockHub.lnk.novo-…"/".antigo-…"): limpos na próxima instalação,
    // senão ficam ícones mortos na tela.
    public static bool IsLeftoverShortcutTempName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.StartsWith("DockHub.lnk.novo-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("DockHub.lnk.antigo-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Launcher de Recomps.lnk.novo-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Launcher de Recomps.lnk.antigo-", StringComparison.OrdinalIgnoreCase);
    }
    // Pasta da Área de Trabalho de verdade: a do sistema se vier
    // preenchida; senão a primeira existente (OneDrive redireciona e o
    // DesktopDirectory pode vir vazio — atalho ia parar na pasta errada
    // e o da tela ficava o velho, travado).
    public static string? PickDesktopFolder(IEnumerable<string?> candidates, Func<string, bool> exists)
    {
        string? first = null;
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            first ??= c;
            if (exists(c)) return c;
        }
        return first;
    }
    // Pastas de desktop DO USUÁRIO (criação/limpeza de atalho). A Área
    // de Trabalho pública fica fora: atalho lá aparece pra todo mundo
    // e costuma falhar sem administrador.
    static IEnumerable<string> DesktopFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Desktop"),
        })
            if (!string.IsNullOrWhiteSpace(folder) && seen.Add(Path.GetFullPath(folder)))
                yield return folder;
    }
    static bool DeleteShortcutFile(string lnkPath)
    {
        // Explorer/OneDrive/antivírus seguram o .lnk por instantes após
        // a atualização: tenta com espera crescente (total ~2s), sem
        // travar a instalação se estiver preso de verdade.
        foreach (var wait in new[] { 0, 100, 200, 400, 800 })
        {
            if (!File.Exists(lnkPath)) return true;
            if (wait > 0) System.Threading.Thread.Sleep(wait);
            try
            {
                File.SetAttributes(lnkPath, FileAttributes.Normal);
                File.Delete(lnkPath);
            }
            catch { }
        }
        if (File.Exists(lnkPath))
        {
            // Travado: tira do caminho pra pasta temporária (nunca deixa
            // ".antigo-…" na Área de Trabalho) e apaga de lá se der.
            try
            {
                var moved = Path.Combine(Path.GetTempPath(),
                    "DockHub-atalho-antigo-" + Guid.NewGuid().ToString("N") + ".lnk");
                File.Move(lnkPath, moved);
                try { File.Delete(moved); } catch { }
            }
            catch { }
        }
        return !File.Exists(lnkPath);
    }
    // Recria o atalho da Área de Trabalho apagando o antigo (e cópias)
    // em todas as pastas de desktop (usuário, público, OneDrive).
    static bool RecreateDesktopShortcut(string dir)
    {
        var desktop = PickDesktopFolder(
            new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) }
                .Concat(DesktopFolders()), Directory.Exists);
        if (string.IsNullOrWhiteSpace(desktop)) return false;
        var lnk = Path.Combine(desktop, "DockHub.lnk");
        // Criar-validar-trocar: o novo nasce e é validado antes de
        // qualquer antigo sair; se falhar, o atalho velho continua.
        bool ok = CreateShortcut(lnk, dir) && IsValidShortcutFile(lnk, Path.Combine(dir, "DockHub.exe"));
        if (!ok)
        {
            System.Threading.Thread.Sleep(500);
            ok = CreateShortcut(lnk, dir) && IsValidShortcutFile(lnk, Path.Combine(dir, "DockHub.exe"));
        }
        if (!ok) return false;
        // Novo no lugar: limpa cópias/nomes antigos nas outras pastas.
        foreach (var folder in DesktopFolders())
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var f in Directory.GetFiles(folder))
                    if ((IsOldDesktopShortcutName(f) || IsLeftoverShortcutTempName(f)) &&
                        !string.Equals(Path.GetFullPath(f), Path.GetFullPath(lnk), StringComparison.OrdinalIgnoreCase))
                        DeleteShortcutFile(f);
            }
            catch { }
        }
        return true;
    }
    static bool IsValidShortcutFile(string lnkPath, string? target = null)
    {
        try
        {
            var info = new FileInfo(lnkPath);
            if (!info.Exists || info.Length < 76) return false;
            var bytes = File.ReadAllBytes(lnkPath);
            if (BitConverter.ToUInt32(bytes, 0) != 0x4C) return false;
            // Atalho antigo travado também é "válido" pelo cabeçalho:
            // confere se o alvo certo está dentro do .lnk (Unicode ou
            // ANSI — o WScript grava das duas formas conforme o caminho).
            if (target != null &&
                bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(target)) < 0 &&
                bytes.AsSpan().IndexOf(Encoding.Latin1.GetBytes(SanitizeAnsiPath(target))) < 0)
                return false;
            return true;
        }
        catch { return false; }
    }

    static bool CreateShortcut(string lnkPath, string dir)
    {
        var target = Path.Combine(dir, "DockHub.exe");
        if (!File.Exists(target)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
        // Nasce em temporário fora da Área de Trabalho, valida o alvo
        // dentro do .lnk e só então troca pelo antigo.
        var tmp = Path.Combine(Path.GetTempPath(),
            "DockHub-atalho-novo-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            bool made = false;
            try
            {
                made = CreateShortcutViaPowerShell(tmp, target, dir) && IsValidShortcutFile(tmp, target);
            }
            catch (Exception ex) { Console.WriteLine("Aviso: atalho via PowerShell falhou (" + ex.Message + "), tentando escrita direta…"); }
            if (!made)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                File.WriteAllBytes(tmp, BuildShortcutBytes(target, dir, "DockHub"));
                made = IsValidShortcutFile(tmp, target);
            }
            if (!made) return false;
            foreach (var wait in new[] { 0, 150, 350, 700 })
            {
                if (wait > 0) System.Threading.Thread.Sleep(wait);
                try
                {
                    if (File.Exists(lnkPath)) DeleteShortcutFile(lnkPath);
                    File.Move(tmp, lnkPath);
                    break;
                }
                catch (IOException) { }
            }
            if (!File.Exists(lnkPath) && File.Exists(tmp))
                File.Copy(tmp, lnkPath, true); // último recurso
            if (!IsValidShortcutFile(lnkPath, target)) return false;
            try { File.SetLastWriteTimeUtc(lnkPath, DateTime.UtcNow); } catch { }
            NotifyShellShortcutCreated(lnkPath);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Aviso: não deu pra criar atalho " + lnkPath + " (" + ex.Message + ").");
            return false;
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string? item1, string? item2);

    // Aviso ao Explorer sempre SEM esperar (FLUSHNOWAIT) e só do item/
    // pasta afetados. Antes era SHCNE_ASSOCCHANGED síncrono a cada
    // atalho: o Explorer recarregava todos os ícones e a Área de
    // Trabalho/atalho ficavam travados depois da atualização.
    const uint ShcnfPathWFlushNoWait = 0x0005 /* SHCNF_PATHW */ | 0x2000 /* SHCNF_FLUSHNOWAIT */;
    static void NotifyShellIconChanged(string path)
    {
        try { SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, ShcnfPathWFlushNoWait, path, null); } catch { }
    }
    static void NotifyShellShortcutCreated(string path)
    {
        try { SHChangeNotify(0x00000002 /* SHCNE_CREATE */, ShcnfPathWFlushNoWait, path, null); } catch { }
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder))
                SHChangeNotify(0x00001000 /* SHCNE_UPDATEDIR */, ShcnfPathWFlushNoWait, folder, null);
        }
        catch { }
    }
    static bool CreateShortcutViaPowerShell(string lnkPath, string target, string dir)
    {
        static string Q(string v) => "'" + v.Replace("'", "''") + "'";
        var script = "$s=(New-Object -ComObject WScript.Shell).CreateShortcut(" + Q(lnkPath) + ");" +
                     "$s.TargetPath=" + Q(target) + ";$s.WorkingDirectory=" + Q(dir) + ";" +
                     "$s.IconLocation=" + Q(target + ",0") + ";$s.Description='DockHub';$s.Save()";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            "-NoProfile -NonInteractive -Command \"" + script.Replace("\"", "\\\"") + "\"")
        { UseShellExecute = false, CreateNoWindow = true };
        using var proc = Process.Start(psi);
        if (proc == null) return false;
        if (!proc.WaitForExit(15_000))
        {
            // Travou: mata pra não ficar segurando o .lnk nem a instalação.
            try { proc.Kill(entireProcessTree: true); } catch { }
            return false;
        }
        return proc.ExitCode == 0;
    }

    // Shell Link binário mínimo e válido: cabeçalho + LinkInfo (caminho
    // local absoluto) + StringData Unicode (descrição, pasta de trabalho,
    // ícone) + bloco terminal. Sem LinkTargetIDList: o Explorer resolve
    // pelo LocalBasePath do LinkInfo.
    // LocalBasePath ANSI: caractere fora do Latin1 vira "?" (o caminho
    // certo vai no campo Unicode logo depois; byte UTF-8 aqui fazia o
    // Explorer resolver o alvo errado/lento).
    public static string SanitizeAnsiPath(string path) =>
        new string(path.Select(c => c <= 0xFF ? c : '?').ToArray());
    public static byte[] BuildShortcutBytes(string target, string workingDir, string description)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        // ShellLinkHeader (76 bytes)
        w.Write(0x0000004Cu); // HeaderSize
        w.Write(new byte[] { 0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00,
                             0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 }); // LinkCLSID
        const uint HasLinkInfo = 0x2, HasName = 0x4, HasWorkingDir = 0x10,
                   HasIconLocation = 0x40, IsUnicode = 0x80;
        w.Write(HasLinkInfo | HasName | HasWorkingDir | HasIconLocation | IsUnicode); // LinkFlags
        w.Write(0x20u);        // FileAttributes: arquivo
        var nowFt = DateTime.UtcNow.ToFileTimeUtc();
        w.Write(nowFt); w.Write(nowFt); w.Write(nowFt); // Creation/Access/Write time
        uint targetSize = 0;
        try { targetSize = (uint)Math.Min(uint.MaxValue, new FileInfo(target).Length); } catch { }
        w.Write(targetSize);   // FileSize do alvo (0 fazia o Explorer desconfiar do atalho)
        w.Write(0);            // IconIndex
        w.Write(1u);           // ShowCommand: SW_SHOWNORMAL
        w.Write((ushort)0);    // HotKey
        w.Write((ushort)0);    // Reserved1
        w.Write(0u);           // Reserved2
        w.Write(0u);           // Reserved3

        // LinkInfo estendido (cabeçalho 0x24): VolumeID + LocalBasePath
        // ANSI + sufixo vazio + LocalBasePath Unicode (caminho com acento
        // resolve pelo Unicode) + sufixo Unicode vazio.
        var localBasePath = Encoding.Latin1.GetBytes(SanitizeAnsiPath(target) + "\0");
        var localBasePathUnicode = Encoding.Unicode.GetBytes(target + "\0");
        const int linkInfoHeader = 0x24, volumeIdSize = 0x11; // VolumeID com rótulo vazio
        int volumeIdOffset = linkInfoHeader;
        int localBasePathOffset = volumeIdOffset + volumeIdSize;
        int commonPathSuffixOffset = localBasePathOffset + localBasePath.Length;
        int localBasePathUnicodeOffset = commonPathSuffixOffset + 1;
        int commonPathSuffixUnicodeOffset = localBasePathUnicodeOffset + localBasePathUnicode.Length;
        int linkInfoSize = commonPathSuffixUnicodeOffset + 2;
        w.Write((uint)linkInfoSize);
        w.Write((uint)linkInfoHeader);
        w.Write(1u); // LinkInfoFlags: VolumeIDAndLocalBasePath
        w.Write((uint)volumeIdOffset);
        w.Write((uint)localBasePathOffset);
        w.Write(0u); // CommonNetworkRelativeLinkOffset
        w.Write((uint)commonPathSuffixOffset);
        w.Write((uint)localBasePathUnicodeOffset);
        w.Write((uint)commonPathSuffixUnicodeOffset);
        // VolumeID
        w.Write((uint)volumeIdSize);
        w.Write(3u); // DriveType: disco fixo
        w.Write(0u); // DriveSerialNumber
        w.Write(0x10u); // VolumeLabelOffset
        w.Write((byte)0); // rótulo vazio
        w.Write(localBasePath);
        w.Write((byte)0); // CommonPathSuffix vazio
        w.Write(localBasePathUnicode);
        w.Write((ushort)0); // CommonPathSuffixUnicode vazio

        // StringData (Unicode, contagem de caracteres + UTF-16LE, sem nulo),
        // na ordem das flags: Name, WorkingDir, IconLocation
        void WriteStringData(string value)
        {
            w.Write((ushort)value.Length);
            w.Write(Encoding.Unicode.GetBytes(value));
        }
        WriteStringData(description);
        WriteStringData(workingDir);
        WriteStringData(target);

        w.Write(0u); // ExtraData: bloco terminal
        w.Flush();
        return ms.ToArray();
    }

    static void RegisterUninstall(string dir)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DockHub");
            key.SetValue("DisplayName", "DockHub");
            key.SetValue("DisplayIcon", Path.Combine(dir, "DockHub.exe") + ",0");
            key.SetValue("InstallLocation", dir);
            key.SetValue("Publisher", "Kawan");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("UninstallString", $"\"{Path.Combine(dir, "Desinstalar.exe")}\" /desinstalar");
            key.SetValue("QuietUninstallString", $"\"{Path.Combine(dir, "Desinstalar.exe")}\" /desinstalar /S");
            key.SetValue("NoModify", 1); key.SetValue("NoRepair", 1);
            try { key.SetValue("EstimatedSize", (int)(new FileInfo(Path.Combine(dir, "DockHub.exe")).Length / 1024)); } catch { }
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }
        catch { }
    }

    static void Pause() { Console.WriteLine("Pressione Enter para fechar."); Console.ReadLine(); }

    // Instalação silenciosa: /S (padrão NSIS), /silencioso ou --silencioso.
    public static bool IsSilent(string[] args) => args.Any(a =>
        a.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("/silencioso", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--silencioso", StringComparison.OrdinalIgnoreCase));

    // Auto-atualização: /reabrir abre o DockHub novo no fim (mesmo em /S) e
    // /esperar-pid=<pid> espera o DockHub antigo fechar antes de instalar.
    public static bool IsReopen(string[] args) => args.Any(a =>
        a.Equals("/reabrir", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--reabrir", StringComparison.OrdinalIgnoreCase));
    public static int ParseWaitPid(string[] args)
    {
        var raw = args.FirstOrDefault(a => a.StartsWith("/esperar-pid=", StringComparison.OrdinalIgnoreCase));
        return raw != null && int.TryParse(raw["/esperar-pid=".Length..].Trim('"'), out var pid) && pid > 0 ? pid : 0;
    }
    // Mesmo evento que o DockHub escuta (Program.ExitEventName).
    public const string ExitEventName = "DockHub-Kawan-Sair";
    // Pede pro DockHub da pasta de destino sair DE VERDADE e espera.
    // Nunca mata: matar após 3s perdia tempo jogado e o backup ao
    // fechar quando tinha jogo aberto. Com jogo aberto, o DockHub
    // avisa na tela e sai sozinho depois que o jogo fecha e o
    // backup termina — por isso a espera manual é longa (2 min).
    // Não saiu = false e quem chama aborta sem alterar nada.
    // Versão antiga sem o evento: CloseMainWindow só esconde pra
    // bandeja, então também não sai — aborta avisando (Sair na bandeja).
    static bool CloseRunningDockHub(string dir, bool silent)
    {
        var target = Path.GetFullPath(Path.Combine(dir, "DockHub.exe"));
        foreach (var proc in Process.GetProcessesByName("DockHub"))
        {
            try
            {
                if (proc.Id == Environment.ProcessId) continue;
                string? path = null;
                try { path = proc.MainModule?.FileName; } catch { }
                if (path != null && !string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase)) continue;
                Console.WriteLine("DockHub aberto: pedindo pra ele fechar de verdade (sem matar o processo)…");
                bool signaled = false;
                try
                {
                    using var exitEvent = System.Threading.EventWaitHandle.OpenExisting(ExitEventName);
                    signaled = exitEvent.Set();
                }
                catch { /* versão antiga sem o evento */ }
                if (!signaled)
                {
                    try { proc.CloseMainWindow(); } catch { }
                    Console.WriteLine("Versão antiga do DockHub na bandeja: saia pelo menu da bandeja (botão direito → Sair).");
                }
                int waitMs = silent ? 30_000 : 120_000;
                if (!proc.WaitForExit(waitMs))
                {
                    Console.WriteLine("O DockHub continua aberto (jogo rodando?). Nada foi alterado.");
                    return false;
                }
                Console.WriteLine("DockHub fechou. Instalando…");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Não deu pra conferir o DockHub aberto: " + ex.Message);
                return false;
            }
            finally { try { proc.Dispose(); } catch { } }
        }
        return true;
    }
    static bool WaitForProcess(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return true;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (!proc.ProcessName.Contains("DockHub", StringComparison.OrdinalIgnoreCase)) return true;
            return proc.WaitForExit(30_000);
        }
        catch { return true; } // já fechou ou pid inválido: segue a instalação
    }
    // /D= válido: caminho absoluto, não é raiz de disco e não fica
    // dentro de Jogos/Recomp/Backups/Dados (pastas protegidas).
    public static bool IsValidInstallDir(string? dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathRooted(dir)) return false;
            if (dir.TrimStart().StartsWith("\\\\")) return false; // UNC fora
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            if (full.Length <= 3) return false; // raiz tipo C:\
            var parts = full.Split('\\', '/');
            // Só o último segmento protegido bloqueia: morar sob uma
            // pasta chamada Dados/Jogos/Recomp/Backups não quebra o update.
            if (ProtectedFolders.Contains(parts[^1], StringComparer.OrdinalIgnoreCase)) return false;
            // Nunca dentro do Windows/Program Files reais.
            foreach (var sys in new[] { Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var sysPath = Environment.GetFolderPath(sys);
                if (!string.IsNullOrWhiteSpace(sysPath))
                {
                    var sysFull = Path.GetFullPath(sysPath).TrimEnd('\\');
                    if (string.Equals(full, sysFull, StringComparison.OrdinalIgnoreCase) ||
                        full.StartsWith(sysFull + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                }
            }
            foreach (var special in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            })
                if (!string.IsNullOrWhiteSpace(special) &&
                    string.Equals(full, Path.GetFullPath(special).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }
        catch { return false; }
    }
    // Sem iniciar com o Windows (removido na 1.9.40): limpa a
    // entrada de autostart de versões antigas (Run, StartupApproved
    // e atalho na pasta Inicializar) pra não abrir sozinho.
    static void RemoveAutostart()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (run?.GetValue("DockHub") is string current &&
                current.Contains("DockHub.exe", StringComparison.OrdinalIgnoreCase))
                run.DeleteValue("DockHub", false);
        }
        catch { }
        try
        {
            using var approved = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true);
            approved?.DeleteValue("DockHub", false);
        }
        catch { }
        try
        {
            var startupLnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DockHub.lnk");
            if (File.Exists(startupLnk)) File.Delete(startupLnk);
        }
        catch { }
    }

    static int SelfTest()
    {
        int fails = 0;
        void Check(bool ok, string name) { Console.WriteLine((ok ? "ok   " : "FALHA") + " " + name); if (!ok) fails++; }
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DockHub.exe");
        Check(stream != null && stream.Length > 10_000_000, $"exe embutido presente ({(stream?.Length ?? 0) / 1048576} MB)");
        Check(GameFolders.Length == 7, "7 pastas de jogos");
        Check(ProtectedFolders.SequenceEqual(new[]{"Jogos","Recomp","Backups","Dados","Emuladores"}), "atualização protege Jogos/Recomp/Backups/Dados/Emuladores (sem recriar a pasta 3DS antiga)");
        {
            // Reversão do perfil Omega (1.9.36) em pasta temporária:
            // sem marcador o ini sai com cópia guardada; com
            // marcador e sem backup o ini sai; com backup ele volta.
            var tmpRoot = Path.Combine(Path.GetTempPath(), "dockhub-omega-" + Guid.NewGuid().ToString("N"));
            try
            {
                var emu = Path.Combine(tmpRoot, "Emuladores");
                var user = Path.Combine(emu, "Azahar", "user");
                var custom = Path.Combine(user, "config", "custom");
                Directory.CreateDirectory(custom);
                var ini = Path.Combine(custom, "000400000011C400.ini");
                var marker = Path.Combine(emu, "omega-ruby-estavel-1.9.33.txt");
                File.WriteAllText(ini, "perfil nosso");
                RemoveOmegaRubyStableProfile(emu, user);
                bool semMarcadorRemoveu = !File.Exists(ini)
                    && File.Exists(ini + ".bak-antes-1.9.36");
                File.WriteAllText(ini, "perfil nosso");
                File.WriteAllText(marker, "x");
                RemoveOmegaRubyStableProfile(emu, user);
                bool semBackupRemoveu = !File.Exists(ini) && !File.Exists(marker);
                File.WriteAllText(ini, "perfil nosso");
                File.WriteAllText(ini + ".bak-antes-1.9.33", "config dele");
                File.WriteAllText(marker, "x");
                RemoveOmegaRubyStableProfile(emu, user);
                bool backupVoltou = File.Exists(ini) && File.ReadAllText(ini) == "config dele"
                    && !File.Exists(ini + ".bak-antes-1.9.33") && !File.Exists(marker);
                Check(semMarcadorRemoveu && semBackupRemoveu && backupVoltou,
                    "reversão do perfil Omega: sem marcador remove com cópia, sem backup remove, com backup restaura");
                // Limpeza profunda 1.9.37: shaders/cache pra backup,
                // antialiasing fora do qt-config, resto fica, e a
                // segunda vez não mexe (marcador).
                Directory.CreateDirectory(Path.Combine(user, "shaders", "vulkan"));
                File.WriteAllText(Path.Combine(user, "shaders", "vulkan", "cache.bin"), "x");
                Directory.CreateDirectory(Path.Combine(user, "cache"));
                File.WriteAllText(Path.Combine(user, "cache", "c.bin"), "x");
                var qt = Path.Combine(user, "config", "qt-config.ini");
                File.WriteAllText(qt, "[Renderer]\nantialiasing=2\nantialiasing\\default=false\nresolution_factor=6\n");
                DeepCleanAzaharOnce(emu, user);
                bool limpou = !Directory.Exists(Path.Combine(user, "shaders"))
                    && !Directory.Exists(Path.Combine(user, "cache"))
                    && File.Exists(Path.Combine(emu, "backup-antes-1.9.37", "shaders", "vulkan", "cache.bin"))
                    && !File.ReadAllText(qt).Contains("antialiasing")
                    && File.ReadAllText(qt).Contains("resolution_factor=6")
                    && File.Exists(qt + ".bak-antes-1.9.37");
                Directory.CreateDirectory(Path.Combine(user, "shaders"));
                DeepCleanAzaharOnce(emu, user);
                bool umaVezSo = Directory.Exists(Path.Combine(user, "shaders"));
                Check(limpou && umaVezSo,
                    "limpeza Azahar 1.9.37: cache pra backup, MSAA fora do config, uma vez só");
            }
            finally { try { Directory.Delete(tmpRoot, recursive: true); } catch { } }
        }
        Check(InstallDir.EndsWith(Path.Combine("DockHub")), "pasta própria Documentos\\DockHub");
        Check(IsSilent(new[]{"/S"}) && IsSilent(new[]{"/silencioso"}) && !IsSilent(Array.Empty<string>()), "instalação silenciosa /S");
        Check(IsReopen(new[]{"/S","/reabrir"}) && !IsReopen(new[]{"/S"}), "auto-atualização /reabrir");
        Check(ParseWaitPid(new[]{"/esperar-pid=4242"}) == 4242 && ParseWaitPid(new[]{"/S"}) == 0 && ParseWaitPid(new[]{"/esperar-pid=abc"}) == 0, "esperar-pid da auto-atualização");
        Check(System.Text.RegularExpressions.Regex.IsMatch(Version, @"^\d+\.\d+\.\d+$") && Version != "0.0.0", $"versão do instalador lida da build ({Version})");
        Check(ExitEventName == "DockHub-Kawan-Sair", "instalador pede saída pelo evento, nunca mata o DockHub");
        Check(CompareVersions(Version + ".0", Version) == 0 && CompareVersions("1.10.0", Version) > 0 &&
              CompareVersions("1.8.1", Version) < 0, "anti-downgrade compara versões");
        // O defeito do 1.9.14/1.9.15: instalador e exe embutido com
        // versões diferentes = atualização cancelada. Trava aqui.
        {
            string? embeddedVersion = null;
            bool embeddedBundleOk = false;
            string embeddedBundleReason = "não conferido";
            try
            {
                using var s2 = Assembly.GetExecutingAssembly().GetManifestResourceStream("DockHub.exe");
                var tmpExe = Path.Combine(Path.GetTempPath(), "dockhub-selftest-" + Guid.NewGuid().ToString("N") + ".exe");
                try
                {
                    using (var fs = File.Create(tmpExe)) s2!.CopyTo(fs);
                    // Bundle quebrado (ponteiro zerado, 1.9.41) não
                    // pode passar: exe assim nem abre janela.
                    embeddedBundleOk = ValidateSingleFileBundle(tmpExe, "DockHub.dll",
                        requireSignature: true, out embeddedBundleReason);
                    embeddedVersion = FileVersionInfo.GetVersionInfo(tmpExe).FileVersion;
                    // Fora do Windows o FileVersionInfo vem vazio:
                    // confere a string de versão no recurso do PE.
                    if (string.IsNullOrWhiteSpace(embeddedVersion) &&
                        File.ReadAllBytes(tmpExe).AsSpan().IndexOf(
                            Encoding.Unicode.GetBytes(Version + ".0")) >= 0)
                        embeddedVersion = Version + ".0";
                }
                finally { try { File.Delete(tmpExe); } catch { } }
            }
            catch { }
            Check(embeddedVersion != null && CompareVersions(embeddedVersion, Version) == 0,
                  $"exe embutido ({embeddedVersion}) na mesma versão do instalador ({Version})");
            Check(embeddedBundleOk,
                  $"bundle single-file do exe embutido íntegro ({embeddedBundleReason})");
        }
        // Ponteiro do bundle zerado (o defeito da 1.9.41) tem que
        // ser rejeitado; e o próprio instalador publicado
        // (single-file grande) tem que ter o bundle íntegro — em
        // execução de desenvolvimento (apphost pequeno) pula.
        {
            var broken = Path.Combine(Path.GetTempPath(), "dockhub-bundle-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                using (var fs = File.Create(broken))
                {
                    fs.Write(new byte[64], 0, 64);           // ponteiro zerado nos 8 bytes antes da assinatura
                    fs.Write(BundleSignature, 0, BundleSignature.Length);
                }
                bool brokenRejected = !ValidateSingleFileBundle(broken, "DockHub.dll",
                    requireSignature: true, out var brokenReason);
                Check(brokenRejected, $"bundle com ponteiro zerado rejeitado ({brokenReason})");
            }
            finally { try { File.Delete(broken); } catch { } }
            var ownPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(ownPath) && File.Exists(ownPath) &&
                new FileInfo(ownPath).Length > 50_000_000)
            {
                bool ownBundleOk = ValidateSingleFileBundle(ownPath, null,
                    requireSignature: true, out var ownReason);
                Check(ownBundleOk, $"bundle single-file do próprio instalador íntegro ({ownReason})");
            }
        }
        Check(IsUnderDirectory(Path.Combine(Path.GetTempPath(), "DockHub", "Emuladores", "Azahar", "azahar.exe"),
                               Path.Combine(Path.GetTempPath(), "DockHub")) &&
              !IsUnderDirectory(Path.Combine(Path.GetTempPath(), "DockHubEvil", "azahar.exe"),
                                Path.Combine(Path.GetTempPath(), "DockHub")),
              "Azahar/zip só dentro da pasta certa (pasta irmã com mesmo prefixo fora)");
        // Troca do Azahar: sucesso preserva user\ e arquivo
        // desconhecido; falha no meio desfaz e o antigo volta.
        {
            var tmpRoot = Path.Combine(Path.GetTempPath(), "dockhub-azahar-" + Guid.NewGuid().ToString("N"));
            try
            {
                var dest = Path.Combine(tmpRoot, "Emuladores");
                var staging = Path.Combine(dest, ".azahar-novo-teste");
                Directory.CreateDirectory(Path.Combine(dest, "Azahar", "user"));
                Directory.CreateDirectory(Path.Combine(staging, "Azahar", "user"));
                File.WriteAllText(Path.Combine(dest, "Azahar", "azahar.exe"), "velho");
                File.WriteAllText(Path.Combine(dest, "Azahar", "user", "save.dat"), "save dele");
                File.WriteAllText(Path.Combine(dest, "Azahar", "meu-arquivo.txt"), "fica");
                File.WriteAllText(Path.Combine(staging, "Azahar", "azahar.exe"), "novo-novo");
                File.WriteAllText(Path.Combine(staging, "Azahar", "user", "save.dat"), "do pacote");
                bool swappedOk = SwapStagedAzahar(staging, dest, "novo-novo".Length)
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "azahar.exe")) == "novo-novo"
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "user", "save.dat")) == "save dele"
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "meu-arquivo.txt")) == "fica";
                Check(swappedOk, "troca do Azahar: pacote novo entra, user\\ e arquivo desconhecido preservados");
                // Falha forçada: alvo de um arquivo é uma pasta.
                var staging2 = Path.Combine(dest, ".azahar-novo-teste2");
                Directory.CreateDirectory(Path.Combine(staging2, "Azahar"));
                Directory.CreateDirectory(Path.Combine(dest, "Azahar", "blocked.dll"));
                File.WriteAllText(Path.Combine(dest, "Azahar", "a.dll"), "a velho");
                File.WriteAllText(Path.Combine(staging2, "Azahar", "a.dll"), "a novo");
                File.WriteAllText(Path.Combine(staging2, "Azahar", "blocked.dll"), "x");
                File.WriteAllText(Path.Combine(staging2, "Azahar", "azahar.exe"), "quebrado-quebrado");
                bool rolledBack = !SwapStagedAzahar(staging2, dest, "quebrado-quebrado".Length)
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "azahar.exe")) == "novo-novo"
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "a.dll")) == "a velho"
                    && File.ReadAllText(Path.Combine(dest, "Azahar", "user", "save.dat")) == "save dele";
                Check(rolledBack, "troca do Azahar com falha no meio: rollback restaura o pacote anterior");
            }
            finally { try { Directory.Delete(tmpRoot, recursive: true); } catch { } }
        }
        // Mutex abandonado (instalador anterior morto sem soltar) não
        // pode derrubar a auto-atualização: posse passa pra cá.
        {
            var testName = @"Local\DockHub-Instalador-SelfTest-" + Guid.NewGuid().ToString("N");
            using var holder = new System.Threading.Mutex(false, testName);
            var abandoner = new System.Threading.Thread(() =>
            {
                var m = new System.Threading.Mutex(false, testName);
                m.WaitOne(); // thread termina sem ReleaseMutex: abandonado
            });
            abandoner.Start();
            abandoner.Join();
            bool recovered = TryAcquireInstallerMutex(testName, out var recoveredMutex);
            Check(recovered, "mutex abandonado recuperado sem exceção");
            if (recovered)
                try { recoveredMutex?.ReleaseMutex(); } catch { }
            recoveredMutex?.Dispose();
        }
        Check(!IsValidInstallDir(@"C:\Windows\DockHub") && !IsValidInstallDir(@"\\\\servidor\share\DockHub"),
              "destino /D= fora de Windows e UNC");
        var lnk = BuildShortcutBytes(@"C:\Users\Kawan\Documents\DockHub\DockHub.exe", @"C:\Users\Kawan\Documents\DockHub", "DockHub");
        Check(lnk.Length > 76 && BitConverter.ToUInt32(lnk, 0) == 0x4C, "atalho .lnk sem COM: cabeçalho Shell Link");
        Check(Encoding.Latin1.GetString(lnk).Contains("DockHub.exe") && lnk.AsSpan().IndexOf(Encoding.Unicode.GetBytes("DockHub")) >= 0, "atalho .lnk sem COM: alvo e descrição presentes");
        Check(IsOldDesktopShortcutName("DockHub.lnk") && IsOldDesktopShortcutName("DockHub (1).lnk") &&
              IsOldDesktopShortcutName("Launcher de Recomps.lnk") && !IsOldDesktopShortcutName("Steam.lnk") &&
              !IsOldDesktopShortcutName("DockHub backup.lnk"), "atalho antigo da Área de Trabalho apagado antes de recriar");
        Check(IsLeftoverShortcutTempName("DockHub.lnk.novo-abc") &&
              IsLeftoverShortcutTempName("DockHub.lnk.antigo-abc") &&
              !IsLeftoverShortcutTempName("DockHub.lnk") &&
              !IsLeftoverShortcutTempName("Steam.lnk"), "restos de atalho travado limpos da Área de Trabalho");
        Check(PickDesktopFolder(new string?[] { "", @"C:\Users\Kawan\OneDrive\Desktop" }, _ => true)
                  == @"C:\Users\Kawan\OneDrive\Desktop" &&
              PickDesktopFolder(new string?[] { null, "" }, _ => true) == null &&
              PickDesktopFolder(new string?[] { @"C:\A", @"C:\B" }, x => x == @"C:\B") == @"C:\B",
              "pasta da Área de Trabalho real mesmo com redirecionamento");
        Check(SanitizeAnsiPath(@"C:\Usuário\DockHub.exe") == @"C:\Usuário\DockHub.exe" &&
              SanitizeAnsiPath("C:\\\u65e5\\DockHub.exe").Contains("?"),
              "caminho ANSI do atalho sem byte inválido");
        Check(BitConverter.ToInt64(lnk, 28) > 0, "atalho com data real (sem zero travando cache do Explorer)");
        var sep = Path.DirectorySeparatorChar;
        Check(IsValidInstallDir(Path.Combine(Path.GetTempPath(), "DockHub")) &&
              !IsValidInstallDir(Path.GetPathRoot(Path.GetTempPath())) &&
              !IsValidInstallDir("relativo" + sep + "DockHub") &&
              !IsValidInstallDir(Path.Combine(Path.GetTempPath(), "DockHub", "Jogos")),
              "destino /D= validado, fora das pastas protegidas");
        Console.WriteLine(fails == 0 ? "SELFTEST OK" : $"SELFTEST {fails} FALHAS");
        return fails == 0 ? 0 : 1;
    }
}
