using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Alo
{
    /// <summary>Broken = este PC já tinha um VB-CABLE, e ele não está funcionando.</summary>
    enum SetupResult { Ok, Failed, Unsupported, Restart, Cancelled, Broken }

    /// <summary>
    /// Cria (e desfaz) o microfone do Alô no Windows. O microfone é o VB-CABLE, da VB-Audio (ver Cable.cs):
    ///  1. se o PC ainda não tem o cabo, o Alô roda o instalador da VB-Audio, uma vez só;
    ///  2. confere que o som do PC continua saindo onde saía;
    ///  3. dá à ponta de gravação do cabo o nome "Microfone Alô" e o ícone de microfone;
    ///  4. testa: toca um tom numa ponta e escuta na outra.
    /// Um cabo que já estava no PC é usado como está, sem instalar, renomear nem remover nada.
    /// O que o Alô fez fica anotado em HKLM\SOFTWARE\Alo\Cabo, para desfazer na desinstalação.
    /// </summary>
    static class MicSetup
    {
        public const string CreateArgument = "--criar-microfone", RemoveArgument = "--remover-microfone", UninstallArgument = "--desinstalar";
        const string MicName = "Microfone Alô";
        const string MicIcon = @"%windir%\system32\mmres.dll,-3014";           // o ícone de microfone do próprio Windows
        const string NotesKey = @"SOFTWARE\Alo", CableNotes = NotesKey + @"\Cabo";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Alo";
        // Anotações: foi o Alô que instalou o cabo; passou no teste; qual entrada foi renomeada e como ela era.
        const string Ours = "Instalado", Ready = "Pronto", Input = "Entrada", OldName = "Nome", OldIcon = "Icone";
        const string Repaired = "Reparo";                       // o Alô já tirou uma vez um cabo que não ligava

        /// <summary>Só para os testes da janela: faz de conta que o microfone é este.</summary>
        internal static Mic Forced = null;

        internal static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Alo"); } }
        static string Uninstaller { get { return Path.Combine(Folder, "Alo.exe"); } }
        static string Self { get { return Assembly.GetExecutingAssembly().Location; } }

        // ---------------------------------------------------------------- lado do app (sem privilégio)

        /// <summary>O microfone pronto para usar, ou nulo se falta criar, terminar de criar ou atualizar o da versão antiga.</summary>
        public static Mic Find()
        {
            if (Forced != null) return Forced;
            try
            {
                if (Legacy.Present) return null;
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes))
                    if (notes != null && 1.Equals(notes.GetValue(Ours)) && !1.Equals(notes.GetValue(Ready))) return null;
                return Cable.Find();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        /// <summary>Este PC tem o microfone de uma versão antiga do Alô, que precisa ser trocado pelo novo.</summary>
        public static bool Outdated
        {
            get
            {
                try { return Forced == null && Legacy.Present; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (System.Security.SecurityException) { return false; }
            }
        }

        /// <summary>Este PC já tem um VB-CABLE que não foi o Alô que instalou: ele é usado como está, com o nome que tem.</summary>
        public static bool Borrowed
        {
            get
            {
                try { return Forced == null && !Noted(Ours) && Cable.Present().Count > 0; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (System.Security.SecurityException) { return false; }
            }
        }

        /// <summary>
        /// O Alô consta nos aplicativos instalados do Windows: o microfone foi criado por ele e não foi desinstalado.
        /// Nulo se o Windows não deixou conferir: aí ninguém conclui nada.
        /// </summary>
        public static bool? Installed
        {
            get
            {
                try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(UninstallKey)) return k != null; }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
                catch (System.Security.SecurityException) { return null; }
            }
        }

        /// <summary>O que o app faz quando a desinstalação dá certo (ver App.Main). Aqui dentro ninguém sabe de janela nem de lista do Windows.</summary>
        internal static Action Uninstalled;

        /// <summary>
        /// Quando a criação ficou para depois de reiniciar o PC, o cabo aparece com o Alô fechado, e o Windows pode passar
        /// a mandar o som do PC para ele. Ao abrir, o Alô devolve o som para onde estava anotado. Não precisa de administrador.
        /// </summary>
        public static void KeepDefaults()
        {
            try
            {
                Defaults saved;
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes))
                {
                    if (notes == null || !1.Equals(notes.GetValue(Ours)) || 1.Equals(notes.GetValue(Ready))) return;
                    saved = Defaults.Load(notes);
                }
                if (saved != null) Restore(saved);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (COMException) { }
            catch (InvalidCastException) { }
        }

        /// <summary>O driver do cabo é para Windows 10 (versão 1809) ou mais novo, de 64 bits.</summary>
        public static bool Supported
        {
            get
            {
                // Environment.OSVersion responde "Windows 8" a programas sem a declaração de compatibilidade; esta função não.
                var v = new OsVersion { Size = Marshal.SizeOf(typeof(OsVersion)) };
                Version windows = RtlGetVersion(ref v) == 0 ? new Version(v.Major, v.Minor, v.Build) : Environment.OSVersion.Version;
                return Environment.Is64BitOperatingSystem && windows >= new Version(10, 0, 17763);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OsVersion
        {
            public int Size, Major, Minor, Build, Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        }

        [DllImport("ntdll.dll")]
        static extern int RtlGetVersion(ref OsVersion version);

        public static bool IsAdmin { get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } }

        /// <summary>Abre o próprio Alô como administrador para criar o microfone e espera terminar.</summary>
        public static SetupResult RunElevated(string argument)
        {
            try
            {
                var info = new ProcessStartInfo(Self, argument) { Verb = "runas", UseShellExecute = true };
                using (Process p = Process.Start(info))
                {
                    p.WaitForExit();
                    return Enum.IsDefined(typeof(SetupResult), p.ExitCode) ? (SetupResult)p.ExitCode : SetupResult.Failed;
                }
            }
            catch (Win32Exception e) { return e.NativeErrorCode == 1223 ? SetupResult.Cancelled : SetupResult.Failed; }
        }

        // ---------------------------------------------------------------- lado do administrador

        public static SetupResult Create()
        {
            if (!IsAdmin) return RunElevated(CreateArgument);
            using (new OneAtATime()) return CreateNow();
        }

        static SetupResult CreateNow()
        {
            try
            {
                if (!Supported) return SetupResult.Unsupported;
                Directory.CreateDirectory(Folder);
                Log("--- criar (Alô " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + ")");
                Announce();
                SetupResult result = CreateSteps();
                Log("resultado " + result);

                // Os padrões de som anotados só servem enquanto há algo por terminar.
                bool pending = result != SetupResult.Ok && (Noted(Ours) && !Noted(Ready) || Legacy.Present);
                if (!pending)
                    using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes, true))
                        if (notes != null) Defaults.Forget(notes);
                return result;
            }
            catch (Exception e)
            {
                Log(e.ToString());
                return SetupResult.Failed;
            }
        }

        static SetupResult CreateSteps()
        {
            // Como o som do PC estava antes de tudo. Se uma tentativa anterior ficou pela metade (faltou reiniciar, ou o
            // microfone antigo não saiu), vale o que ela anotou: agora o cabo já pode ter virado o padrão do Windows.
            Defaults defaults = null;
            using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes))
            {
                if (Noted(Ours) && !Noted(Ready) || Legacy.Present) defaults = Defaults.Load(notes);
                if (defaults == null)
                {
                    defaults = new Defaults();
                    defaults.Save(notes);
                }
            }

            List<Cable.Device> cables = Describe();
            bool ours = Noted(Ours), installed = false;

            if (cables.Count == 0)
            {
                using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes))
                {
                    notes.DeleteValue(Ready, false);
                    notes.SetValue(Ours, 1);                    // antes de instalar: se algo parar no meio, a desinstalação sabe o que tirar
                }
                ours = installed = true;
                try
                {
                    Cable.RunSetup("-i -h", () =>
                    {
                        bool there = Cable.Find() != null;
                        if (there) Restore(defaults);           // enquanto o instalador termina, o som do PC já volta para o lugar
                        return there;
                    }, Log);
                }
                catch (Exception)
                {
                    // O instalador nem começou. Sem isto, um VB-CABLE que a pessoa instalasse depois passaria por "do Alô".
                    if (Cable.Present().Count == 0) Disown();
                    throw;
                }
            }

            Mic mic = Wait(defaults);
            if (mic == null)
            {
                cables = Describe();
                if (cables.Count == 0)
                {
                    Log("o cabo não foi instalado");
                    if (installed) Disown();
                    return SetupResult.Failed;
                }
                // Um cabo que o Alô instalou, que esperou 30 s, não liga e nem pede para reiniciar, não vai ligar sozinho.
                // O Alô tira, uma vez só, e a pessoa reinicia e cria de novo (a remoção só se completa ao reiniciar).
                if (ours && !installed && !Noted(Repaired) && cables.All(c => !c.Started && !c.NeedsRestart && !c.Leaving && c.Problem != 22))
                {
                    Log("o cabo instalado não liga: tirar, para instalar de novo depois de reiniciar");
                    int? code = Cable.RunSetup("-u -h", () => Cable.Present().Count == 0, Log);
                    List<Cable.Device> rest = Describe();
                    bool gone = rest.Count == 0;
                    // Como na desinstalação: sobrou cabo que o Windows não marcou para sair, e o instalador da VB-Audio
                    // não avisou (com 1) que a remoção termina ao reiniciar. Nada saiu, nada muda, dá para tentar de novo.
                    if (rest.Any(c => !c.Leaving) && code != 1 || code == 1 && cables.Count > 1) return SetupResult.Failed;
                    using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes))
                    {
                        notes.SetValue(Repaired, 1);
                        notes.DeleteValue(Ready, false);        // volta a ser "por terminar": os padrões de som anotados continuam valendo
                    }
                    if (gone) Disown();                         // só deixa de constar como do Alô se saiu de verdade
                    return SetupResult.Restart;
                }
                // O cabo existe mas não liga: recém-instalado, é falta de reiniciar (a não ser que já tenha sido tirado e posto
                // de novo, e aí reiniciar não resolve); se já estava no PC, está com defeito.
                return cables.Any(c => c.NeedsRestart || c.Leaving) || installed && !Noted(Repaired) ? SetupResult.Restart
                    : ours ? SetupResult.Failed : SetupResult.Broken;
            }
            Log("microfone " + mic.Capture + " (" + mic.Name + "), o Alô fala em " + mic.Render);
            if (ours) Dress(mic);

            int delay = -1;
            for (int i = 0; i < 4 && delay == -1; i++)
            {
                try { delay = Cable.Test(mic); }
                catch (COMException e) { Log(e.Message); }                  // o serviço de som acabou de ver o cabo
                catch (InvalidCastException e) { Log(e.Message); }
                if (delay == -1) Thread.Sleep(700);
            }
            if (delay == -1 && (Cable.Muted(mic.Capture) || Cable.Muted(mic.Render) || Cable.Level(mic.Capture) + Cable.Level(mic.Render) < -24))
            {
                // O mudo é escolha da pessoa e fica como está; a janela do Alô avisa que é ele que está calando a voz.
                // O volume lá embaixo também é escolha dela, e o tom do teste, que é baixo, não passa por ele.
                Log("teste: o cabo está mudo ou com o volume muito baixo no Windows, não dá para testar");
                delay = 0;
            }
            else Log(delay == -2 ? "teste: o Windows não deixa programas gravarem (Privacidade); o microfone foi criado mesmo assim"
                : delay < 0 ? "teste: o som não chegou" : "teste: o som chegou em " + delay + " ms");
            Restore(defaults);
            if (delay == -1) return installed ? SetupResult.Restart : ours ? SetupResult.Failed : SetupResult.Broken;

            if (ours)
                using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes))
                {
                    notes.SetValue(Ready, 1);
                    notes.DeleteValue(Repaired, false);
                }
            // Só depois que o microfone novo funciona é que o da versão antiga sai.
            if (Legacy.Present)
            {
                string input = Legacy.Input;
                SetupResult old;
                try { old = Legacy.Remove(); }
                catch (Exception e)
                {
                    Log(e.ToString());
                    old = SetupResult.Failed;
                }
                Log("microfone antigo: " + old);
                // Quem usava o microfone antigo como padrão passa a usar o novo, mesmo se a remoção ficou pela metade.
                if (input != null)
                {
                    defaults.Move(input, mic.Capture, Log);
                    // Anotado, para uma nova tentativa não devolver o padrão ao microfone antigo.
                    using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes)) defaults.Save(notes);
                }
                Restore(defaults);
                if (old == SetupResult.Failed) return SetupResult.Failed;
            }
            return SetupResult.Ok;
        }

        /// <summary>O cabo deixa de constar como instalado pelo Alô. O nome original da entrada, se anotado, fica.</summary>
        static void Disown()
        {
            using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes, true))
            {
                if (notes == null) return;
                notes.DeleteValue(Ours, false);
                notes.DeleteValue(Ready, false);
            }
        }

        static bool Noted(string name)
        {
            using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes)) return notes != null && 1.Equals(notes.GetValue(name));
        }

        static List<Cable.Device> Describe()
        {
            List<Cable.Device> cables = Cable.Present();
            foreach (Cable.Device c in cables)
                Log("cabo " + c.Id + ", driver " + c.Version + (c.Inf.Length > 0 ? " (" + c.Inf + ")" : "")
                    + (c.Started ? ", funcionando" : ", parado (problema " + c.Problem + ")")
                    + (c.NeedsRestart ? ", pede reinício" : "") + (c.Leaving ? ", marcado para sair" : ""));
            if (cables.Count == 0) Log("este PC não tem o VB-CABLE");
            return cables;
        }

        /// <summary>
        /// Espera as duas pontas do cabo aparecerem ativas, cuidando para o som do PC não mudar de lugar.
        /// Se a pessoa tinha desativado uma ponta no painel de Som, ativa.
        /// </summary>
        static Mic Wait(Defaults defaults)
        {
            for (int i = 0; i < 150; i++)
            {
                foreach (Cable.Device d in Cable.Present().Where(x => x.Started))
                {
                    Mic mic = Cable.MicOf(d);
                    if (mic != null)
                    {
                        Restore(defaults);
                        return mic;
                    }
                    if (i % 10 != 5) continue;
                    foreach (bool capture in new[] { true, false })
                    {
                        List<Endpoint> ends = Cable.Ends(d, capture);
                        Endpoint off = ends.Any(e => e.Active) ? null : ends.FirstOrDefault(e => e.Disabled);
                        if (off != null) Log("ativar " + off.Name + ": " + ((IPolicyConfig)new PolicyConfig()).SetEndpointVisibility(off.Id, 1));
                    }
                }
                if (i % 10 == 9) Restore(defaults);
                Thread.Sleep(200);
            }
            return null;
        }

        /// <summary>Se o Windows passou a usar o cabo como saída ou entrada padrão, devolve a que a pessoa usava.</summary>
        static void Restore(Defaults defaults)
        {
            var ends = new List<string>();
            foreach (Cable.Device d in Cable.Present())
                foreach (bool capture in new[] { true, false }) ends.AddRange(Cable.Ends(d, capture).Select(e => e.Id));
            if (ends.Count > 0) defaults.Restore(ends, Log);
        }

        /// <summary>
        /// Dá à ponta de gravação o nome e o ícone de microfone, anotando como ela era, uma vez só.
        /// O manual da VB-Audio prevê essa troca; o "(VB-Audio Virtual Cable)" depois do nome continua aparecendo.
        /// </summary>
        static void Dress(Mic mic)
        {
            Endpoint end = Endpoint.List(true).First(e => e.Id == mic.Capture);
            using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(CableNotes))
                if (!mic.Capture.Equals(notes.GetValue(Input)) || notes.GetValue(OldName) == null)
                {
                    string name, icon;
                    using (RegistryKey p = Registry.LocalMachine.OpenSubKey(end.Key + @"\Properties"))
                    {
                        name = Raw(p, Endpoint.DeviceName);
                        icon = Raw(p, Endpoint.DeviceIcon);
                    }
                    // Um cabo reinstalado pode voltar com o nome que o Alô tinha dado: esse não é o original.
                    if (string.IsNullOrEmpty(name) || name == MicName) name = notes.GetValue(OldName) as string;
                    if (string.IsNullOrEmpty(name) || name == MicName) name = "CABLE Output";
                    if (string.IsNullOrEmpty(icon) || icon.Equals(MicIcon, StringComparison.OrdinalIgnoreCase)) icon = notes.GetValue(OldIcon) as string ?? "";
                    notes.SetValue(OldName, name);
                    notes.SetValue(OldIcon, icon);
                    notes.SetValue(Input, mic.Capture);
                }
            Log("nome " + Write(end, Endpoint.DeviceName, MicName) + ", ícone " + Write(end, Endpoint.DeviceIcon, MicIcon));
            mic.Name = MicName;
        }

        static string Raw(RegistryKey properties, PropertyKey key)
        {
            return properties == null ? null : properties.GetValue(key.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }

        /// <summary>Escreve pelo caminho documentado do Windows; se não pegar, pelo que o painel de Som usa.</summary>
        static string Write(Endpoint end, PropertyKey key, string value)
        {
            string how = "";
            try { how = "0x" + Property.Store(end.Id, key, value).ToString("X8"); }
            catch (COMException e) { how = e.Message; }
            catch (InvalidCastException e) { how = e.Message; }
            using (RegistryKey p = Registry.LocalMachine.OpenSubKey(end.Key + @"\Properties"))
                if (value.Equals(Raw(p, key), StringComparison.OrdinalIgnoreCase)) return how;
            return how + " e depois 0x" + Property.Set(end.Id, false, key, value).ToString("X8");
        }

        public static SetupResult Remove()
        {
            if (!IsAdmin) return RunElevated(RemoveArgument);
            using (new OneAtATime())
            {
                SetupResult result = RemoveNow();
                if (result != SetupResult.Failed) { KeepLog(); DeleteFolder(); }
                return result;
            }
        }

        static SetupResult RemoveNow()
        {
            try
            {
                Log("--- remover");
                bool restart = false;
                if (Legacy.Present)
                {
                    SetupResult old = Legacy.Remove();
                    if (old == SetupResult.Failed) return old;
                    restart = old == SetupResult.Restart;
                }

                string input = null, name = null, icon = null;
                bool ours = false;
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(CableNotes))
                    if (notes != null)
                    {
                        ours = 1.Equals(notes.GetValue(Ours));
                        input = notes.GetValue(Input) as string;
                        name = notes.GetValue(OldName) as string;
                        icon = notes.GetValue(OldIcon) as string;
                    }
                Endpoint end = input == null ? null : Endpoint.List(true).FirstOrDefault(e => e.Id == input);
                if (end != null && !string.IsNullOrEmpty(name))
                    Log("nome devolvido " + Write(end, Endpoint.DeviceName, name) + (string.IsNullOrEmpty(icon) ? "" : ", ícone " + Write(end, Endpoint.DeviceIcon, icon)));

                // Só tira o cabo quem o pôs. A VB-Audio avisa que a remoção só se completa quando o PC reinicia.
                List<Cable.Device> cables = ours ? Describe() : new List<Cable.Device>();
                if (cables.Count > 0)
                {
                    int? code;
                    try { code = Cable.RunSetup("-u -h", () => Cable.Present().Count == 0, Log); }
                    catch (Exception)
                    {
                        // O instalador da VB-Audio nem começou: o cabo continua sendo o microfone do Alô, com o nome que o Alô deu.
                        if (end != null && !string.IsNullOrEmpty(name))
                            Log("nome posto de volta " + Write(end, Endpoint.DeviceName, MicName) + ", ícone " + Write(end, Endpoint.DeviceIcon, MicIcon));
                        throw;
                    }
                    // Um cabo que o Windows já marcou para sair no reinício não conta como sobra.
                    bool left = Describe().Any(c => !c.Leaving);
                    // O instalador disse que tirou (0): o Windows pode levar um instante para o cabo sumir da lista.
                    for (int i = 0; left && code == 0 && i < 10; i++)
                    {
                        Thread.Sleep(300);
                        left = Cable.Present().Any(c => !c.Leaving);
                    }
                    // Sobrou cabo e o instalador da VB-Audio não terminou com 1, que é o aviso dele de que a remoção
                    // se completa ao reiniciar: nada saiu. As anotações ficam, para dar para tentar de novo.
                    // Ele tira um cabo por vez: se havia mais de um, o aviso de reiniciar vale só para um deles.
                    if (left && code != 1 || code == 1 && cables.Count > 1)
                    {
                        Log("o VB-CABLE não foi removido");
                        // O cabo continua sendo o microfone do Alô: o nome que o Alô deu volta.
                        if (end != null && !string.IsNullOrEmpty(name))
                            Log("nome posto de volta " + Write(end, Endpoint.DeviceName, MicName) + ", ícone " + Write(end, Endpoint.DeviceIcon, MicIcon));
                        return SetupResult.Failed;
                    }
                    Tidy(cables);
                    restart = true;
                }
                Registry.LocalMachine.DeleteSubKeyTree(NotesKey, false);
                Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
                return restart ? SetupResult.Restart : SetupResult.Ok;
            }
            catch (Exception e) { Log(e.ToString()); return SetupResult.Failed; }
        }

        /// <summary>
        /// O que o desinstalador da VB-Audio deixa para trás: a cópia do driver guardada no Windows e a pasta dele, vazia.
        /// Nada aqui faz a desinstalação falhar; o que não sair fica anotado no registro do que foi feito (ver DeleteFolder).
        /// </summary>
        static void Tidy(List<Cable.Device> cables)
        {
            foreach (string inf in cables.Select(c => c.Inf).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                try { Log("cópia guardada do driver (" + inf + "): " + Cable.DeletePackage(inf)); }
                catch (Exception e) { Log("cópia guardada do driver (" + inf + "): " + e.Message); }
            // Só apaga pasta vazia: se sobrou arquivo da VB-Audio, o Windows recusa e ela fica.
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VB");
            foreach (string path in new[] { Path.Combine(folder, "CABLE"), folder })
                try { if (Directory.Exists(path)) Directory.Delete(path); }
                catch (IOException) { Log("ficou a pasta " + path); }
                catch (UnauthorizedAccessException) { Log("ficou a pasta " + path); }
        }

        /// <summary>O que o "Desinstalar" do Windows chama: pergunta, remove e diz como ficou.</summary>
        public static SetupResult Uninstall(bool sure)
        {
            if (!sure)
            {
                bool cable = false;
                try { cable = Noted(Ours); }
                catch (Exception) { }                           // é só para o texto da pergunta
                if (MessageBox.Show("Remover o Microfone Alô deste computador?"
                        + (cable ? "\n\nO VB-CABLE, que o Alô instalou para fazer o microfone, sai junto." : ""),
                        "Alô", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return SetupResult.Cancelled;
            }
            if (!IsAdmin)
            {
                SetupResult done = RunElevated(UninstallArgument + " --sim");
                if (done == SetupResult.Ok || done == SetupResult.Restart) Forget();
                return done;
            }
            SetupResult result;
            using (new OneAtATime()) result = RemoveNow();
            if (result == SetupResult.Failed)
            {
                bool cable = false;
                try { cable = Noted(Ours) && Cable.Present().Count > 0; }     // o cabo que já era da pessoa o Alô não manda tirar
                catch (Exception) { }                           // é só para o texto do aviso
                MessageBox.Show("Não deu para remover tudo. Feche jogos e chamadas e tente de novo.\n\nSe continuar, reinicie o computador e tente outra vez."
                    + (cable ? "\n\nSe ainda assim não sair, remova o \"VB-Audio Virtual Cable\" no Gerenciador de Dispositivos (em Controladores de som, vídeo e jogos) e desinstale o Alô de novo." : ""),
                    "Alô", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                Forget();
                KeepLog();                                      // antes do aviso: quem reinicia sem fechá-lo também fica com a cópia
                MessageBox.Show(result == SetupResult.Ok ? "O Microfone Alô foi removido."
                    : "O Microfone Alô foi removido.\n\nO Windows termina a remoção quando o computador reiniciar. Reinicie antes de instalar o Alô de novo.",
                    "Alô", MessageBoxButton.OK, MessageBoxImage.Information);
                DeleteFolder();
            }
            return result;
        }

        /// <summary>
        /// Desinstalado, o Alô deixa de abrir com o Windows, e o que estiver aberto (talvez só no ícone perto do relógio) fecha.
        /// As duas coisas são de quem usa o PC, que pode não ser o administrador que o Windows pediu: por isso quem chamou a
        /// desinstalação também faz isto, depois que a parte de administrador termina. Se não der, a desinstalação vale igual.
        /// </summary>
        static void Forget()
        {
            try { if (Uninstalled != null) Uninstalled(); }
            catch (Exception) { }
        }

        /// <summary>O registro do que foi feito sai junto com a pasta: fica uma cópia na pasta temporária, para dar para conferir depois.</summary>
        static void KeepLog()
        {
            try { File.Copy(Path.Combine(Folder, "instalacao.txt"), Path.Combine(Path.GetTempPath(), "Alo-desinstalacao.txt"), true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void DeleteFolder()
        {
            if (!Directory.Exists(Folder)) return;
            if (!Self.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(Folder, true); }
                catch (IOException) { }                         // algo ainda segura um arquivo: fica só a pasta, sem efeito
                catch (UnauthorizedAccessException) { }
                return;
            }
            // Um programa não consegue apagar a si mesmo: o Windows apaga a pasta logo depois que ele fecha.
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/c ping -n 4 127.0.0.1 >nul & rd /s /q \"" + Folder + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
            }).Dispose();
        }

        /// <summary>Põe o Alô em Configurações > Aplicativos instalados, para dar para desfazer mesmo sem o Alo.exe baixado.</summary>
        static void Announce()
        {
            byte[] self = File.ReadAllBytes(Self);
            if (!File.Exists(Uninstaller) || !Same(File.ReadAllBytes(Uninstaller), self)) Retry(() => File.WriteAllBytes(Uninstaller, self));
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Alô (microfone do celular)");
                k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
                k.SetValue("Publisher", "Alô");
                k.SetValue("DisplayIcon", Uninstaller);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" " + UninstallArgument);
                k.SetValue("EstimatedSize", self.Length / 1024);
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
            }
        }

        /// <summary>O serviço de som e o antivírus soltam os arquivos com algum atraso.</summary>
        internal static void Retry(Action action)
        {
            for (int i = 0; ; i++)
                try { action(); return; }
                catch (Exception e)
                {
                    if (i >= 20 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(300);
                }
        }

        internal static void Log(string text)
        {
            try { File.AppendAllText(Path.Combine(Folder, "instalacao.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + text + "\r\n", Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static bool Same(byte[] a, byte[] b) { return a.Length == b.Length && a.SequenceEqual(b); }

        /// <summary>Dois Alôs instalando ao mesmo tempo se atrapalhariam: o segundo espera.</summary>
        sealed class OneAtATime : IDisposable
        {
            readonly Mutex mutex = new Mutex(false, @"Global\AloInstalando");
            public OneAtATime()
            {
                try { mutex.WaitOne(TimeSpan.FromMinutes(5)); }
                catch (AbandonedMutexException) { }
            }
            public void Dispose()
            {
                try { mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                mutex.Dispose();
            }
        }
    }
}
