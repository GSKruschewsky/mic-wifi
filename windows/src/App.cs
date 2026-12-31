using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("Alô")]
[assembly: AssemblyProduct("Alô")]
[assembly: AssemblyDescription("Faz do celular o microfone do computador, pelo Wi-Fi")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Alo
{
    static class App
    {
        [STAThread]
        static int Main(string[] args)
        {
            // Só criar, remover ou desinstalar o microfone do Windows, sem abrir a janela.
            string order = args.Length > 0 ? args[0] : "";
            if (order == MicSetup.CreateArgument) return (int)MicSetup.Create();
            if (order == MicSetup.RemoveArgument) return (int)MicSetup.Remove();
            if (order == MicSetup.UninstallArgument) return (int)MicSetup.Uninstall(args.Length > 1);

            bool first;
            using (new Mutex(true, @"Local\AloMicrofoneWifi", out first))
            {
                if (!first)
                {
                    IntPtr window = FindWindow(null, "Alô");
                    if (window != IntPtr.Zero) { ShowWindow(window, 9); SetForegroundWindow(window); }
                    return 0;
                }
                var app = new Application();
                app.DispatcherUnhandledException += (s, e) =>
                {
                    MessageBox.Show("O Alô encontrou um problema e precisa fechar.\n\n" + e.Exception.Message, "Alô",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    e.Handled = true;
                    app.Shutdown(1);
                };
                return app.Run(new MainWindow());
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string type, string title);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);
    }

    /// <summary>O pouco que o app lembra entre usos, em %APPDATA%\Alo\alo.ini.</summary>
    sealed class Settings
    {
        public byte[] Id;               // identifica este PC para o celular não perguntar toda vez
        public IPAddress LastPhone;
        public Shortcut Mute;           // atalho de teclado do mudo; nulo = sem atalho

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

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "id=" + new Guid(Id),
                    "celular=" + LastPhone,
                    "atalho-mudo=" + Mute
                });
            }
            catch (IOException) { }             // sem salvar, o app funciona igual; só pergunta de novo
            catch (UnauthorizedAccessException) { }
        }
    }
}
