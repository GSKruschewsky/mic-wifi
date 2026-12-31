using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("Alô")]
[assembly: AssemblyProduct("Alô")]
[assembly: AssemblyDescription("Faz do celular o microfone do computador, pelo Wi-Fi")]
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyFileVersion("1.4.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Alo
{
    static class App
    {
        /// <summary>Avisos que outra cópia do Alô dá à que já está aberta: aparecer, e fechar de vez (na desinstalação).</summary>
        public const string ShowEvent = @"Local\AloMostrar", QuitEvent = @"Local\AloSair";

        [STAThread]
        static int Main(string[] args)
        {
            // Só criar, remover ou desinstalar o microfone do Windows, sem abrir a janela.
            string order = args.Length > 0 ? args[0] : "";
            if (order == MicSetup.CreateArgument) return (int)MicSetup.Create();
            if (order == MicSetup.RemoveArgument) return (int)MicSetup.Remove();
            // Desinstalado, o Alô deixa de abrir com o Windows, e o que estiver aberto (talvez só no ícone perto do relógio) fecha.
            MicSetup.Uninstalled = delegate { Startup.Set(false); Signal(QuitEvent); };
            if (order == MicSetup.UninstallArgument) return (int)MicSetup.Uninstall(args.Length > 1);
            bool withWindows = Array.IndexOf(args, Startup.Argument) >= 0;

            bool first;
            using (var only = new Mutex(true, @"Local\AloMicrofoneWifi", out first))
            {
                if (!first)
                {
                    // O Alô já está aberto, talvez guardado perto do relógio: quem aparece é ele.
                    // Aberta pelo Windows, a segunda cópia não põe janela nenhuma na frente da pessoa.
                    if (withWindows) return 0;
                    AllowSetForegroundWindow(-1);               // deixa a outra cópia vir para a frente
                    if (Signal(ShowEvent)) return 0;
                    // Ninguém ouviu: quem está aberto é um Alô de antes da 1.4, que não conhece o aviso.
                    if (!Replace(only)) return 0;
                }

                // Os avisos existem desde já, antes de a janela ficar pronta: o pedido de outra cópia que chegar nesse meio
                // tempo fica guardado e é atendido assim que a janela existir.
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent))
                using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent))
                {
                    Settings settings = Settings.Load();
                    bool? installed = MicSetup.Installed;
                    if (withWindows && installed == false && settings.Installed)
                    {
                        // O Alô foi desinstalado por uma versão que ainda não sabia tirá-lo da lista do Windows: ele sai agora.
                        Startup.Set(false);
                        settings.Installed = false;
                        settings.Save();
                        return 0;
                    }
                    // Aqui a anotação só sobe; quem a baixa é o caso de cima. Assim, depois de uma desinstalação, abrir o
                    // Alô à mão uma vez não faz a janela voltar a aparecer sozinha toda vez que o Windows liga. Fora isso,
                    // só a chave Abrir com o Windows mexe nela, quando a pessoa a liga à mão (ver MainWindow).
                    if (installed == true && !settings.Installed)
                    {
                        settings.Installed = true;
                        settings.Save();
                    }
                    Startup.Refresh();

                    var app = new Application();
                    var window = new MainWindow(settings);
                    app.DispatcherUnhandledException += (s, e) =>
                    {
                        MessageBox.Show("O Alô encontrou um problema e precisa fechar.\n\n" + e.Exception.Message, "Alô",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        e.Handled = true;
                        window.Leave();
                        app.Shutdown(1);
                    };
                    // A pessoa está saindo do Windows: o app fecha, em vez de se guardar perto do relógio.
                    app.SessionEnding += delegate { window.Leave(); };
                    Listen(show, window, window.ShowUp);
                    Listen(quit, window, window.Quit);
                    window.Start(withWindows);
                    return app.Run();
                }
            }
        }

        /// <summary>Espera o aviso de outra cópia do Alô; quando ele chega, a janela faz o que foi pedido.</summary>
        internal static void Listen(EventWaitHandle signal, Window window, Action action)
        {
            ThreadPool.RegisterWaitForSingleObject(signal, delegate { window.Dispatcher.BeginInvoke(action); }, null, -1, false);
        }

        /// <summary>Dá o aviso ao Alô que estiver aberto nesta sessão do Windows. Devolve false se ninguém estava esperando.</summary>
        public static bool Signal(string name)
        {
            try
            {
                EventWaitHandle signal;
                if (!EventWaitHandle.TryOpenExisting(name, EventWaitHandleRights.Modify, out signal)) return false;
                using (signal) return signal.Set();
            }
            catch (UnauthorizedAccessException) { return false; }      // o Alô aberto é de outro usuário
            catch (IOException) { return false; }
        }

        /// <summary>
        /// Quem baixou a versão nova e a abriu com a antiga ainda aberta quer a nova: esta pede à antiga para fechar e fica
        /// no lugar dela. Se a janela encontrada não for de um Alô antigo, ou se ele não fechar, ela só vem para a frente,
        /// como sempre foi.
        /// </summary>
        static bool Replace(Mutex only)
        {
            // Outra janela pode ter o mesmo título (uma pasta chamada Alô, por exemplo): vale a que for de um Alô antigo.
            IntPtr first = FindWindow(null, "Alô"), old = IntPtr.Zero, next = first;
            for (int i = 0; next != IntPtr.Zero && old == IntPtr.Zero && i < 100; i++)
            {
                if (IsOlder(next)) old = next;
                else next = FindWindowEx(IntPtr.Zero, next, null, "Alô");
            }
            bool older = old != IntPtr.Zero;
            if (older) PostMessage(old, 0x0010, IntPtr.Zero, IntPtr.Zero);     // WM_CLOSE: o mesmo que clicar no X
            else old = first;
            // Sem janela à vista, o outro está acabando de fechar: é só esperar ele sair.
            if (older || old == IntPtr.Zero)
            {
                try { if (only.WaitOne(5000)) return true; }
                catch (AbandonedMutexException) { return true; }        // saiu sem soltar a trava: ela já é desta cópia
            }
            if (old != IntPtr.Zero)
            {
                ShowWindow(old, 9);
                SetForegroundWindow(old);
            }
            return false;
        }

        /// <summary>
        /// A janela é de um Alô de antes da 1.4. Na dúvida (outro usuário, já fechou), não é: ninguém fecha o que não conhece.
        /// O arquivo é o que o Windows diz que está rodando agora, e não o do começo: ele pode ter mudado de nome ou de
        /// pasta com o Alô aberto.
        /// </summary>
        static bool IsOlder(IntPtr window)
        {
            int id;
            GetWindowThreadProcessId(window, out id);
            IntPtr owner = id != 0 ? OpenProcess(0x1000, false, id) : IntPtr.Zero;      // só o bastante para perguntar pelo arquivo
            if (owner == IntPtr.Zero) return false;
            try
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                if (!QueryFullProcessImageName(owner, 0, path, ref size)) return false;
                FileVersionInfo file = FileVersionInfo.GetVersionInfo(path.ToString());
                return file.ProductName == "Alô" && file.FileMajorPart == 1 && file.FileMinorPart < 4;
            }
            catch (IOException) { return false; }           // o arquivo sumiu nesse instante
            catch (ArgumentException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally { CloseHandle(owner); }
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr OpenProcess(int access, bool inherit, int process);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int process);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

        [DllImport("user32.dll")]
        static extern int GetWindowThreadProcessId(IntPtr window, out int process);

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int how);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);
    }

    /// <summary>O pouco que o app lembra entre usos, em %APPDATA%\Alo\alo.ini.</summary>
    sealed class Settings
    {
        public byte[] Id;               // identifica este PC para o celular não perguntar toda vez
        public IPAddress LastPhone;
        public Shortcut Mute;           // atalho de teclado do mudo; nulo = sem atalho
        public bool Tray = true;        // fechar a janela deixa o app aberto, no ícone perto do relógio
        public bool TrayHint;           // o aviso de que ele continua aberto já foi mostrado uma vez
        public bool Installed;          // este usuário do Windows já teve o Alô instalado (ver App.Main)

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Alo", "alo.ini"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq), value = line.Substring(eq + 1);
                    if (key == "id") s.Id = new Guid(value).ToByteArray();
                    else if (key == "celular") IPAddress.TryParse(value, out s.LastPhone);
                    else if (key == "atalho-mudo") s.Mute = Shortcut.Parse(value);
                    else if (key == "bandeja") s.Tray = Flag(value, s.Tray);
                    else if (key == "aviso-bandeja") s.TrayHint = Flag(value, s.TrayHint);
                    else if (key == "ja-instalado") s.Installed = Flag(value, s.Installed);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (FormatException) { }

            if (s.Id == null)
            {
                s.Id = new byte[16];
                using (var random = new RNGCryptoServiceProvider()) random.GetBytes(s.Id);
                s.Save();
            }
            return s;
        }

        /// <summary>Liga e desliga ficam como 1 e 0; qualquer outra coisa não muda o que valia.</summary>
        static bool Flag(string value, bool current) { return value == "1" || (value != "0" && current); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "id=" + new Guid(Id),
                    "celular=" + LastPhone,
                    "atalho-mudo=" + Mute,
                    "bandeja=" + (Tray ? 1 : 0),
                    "aviso-bandeja=" + (TrayHint ? 1 : 0),
                    "ja-instalado=" + (Installed ? 1 : 0)
                });
            }
            catch (IOException) { }             // sem salvar, o app funciona igual; só pergunta de novo
            catch (UnauthorizedAccessException) { }
        }
    }
}
