using System;
using System.IO;
using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace Alo
{
    /// <summary>
    /// "Abrir com o Windows": uma linha na lista de inicialização do próprio Windows, só deste usuário (a mesma que o
    /// Gerenciador de Tarefas mostra em Aplicativos de inicialização). Não precisa de administrador.
    /// </summary>
    static class Startup
    {
        /// <summary>Vai na linha de comando de quem o Windows abriu sozinho: esse Alô não põe a janela na frente da pessoa.</summary>
        public const string Argument = "--com-o-windows";
        const string Name = "Alo";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        // Onde o Gerenciador de Tarefas anota o que a pessoa desativou por lá: primeiro byte ímpar = desativado.
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\" " + Argument; } }

        /// <summary>O Windows vai abrir o Alô: a linha existe e não foi desativada no Gerenciador de Tarefas.</summary>
        public static bool On
        {
            get
            {
                try
                {
                    using (RegistryKey run = Registry.CurrentUser.OpenSubKey(Run))
                    using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(Approved))
                    {
                        if (run == null || !(run.GetValue(Name) is string)) return false;
                        var state = approved == null ? null : approved.GetValue(Name) as byte[];
                        return state == null || state.Length == 0 || (state[0] & 1) == 0;
                    }
                }
                catch (SecurityException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (IOException) { return false; }
            }
        }

        /// <summary>Se o Windows não deixar gravar, nada muda, e quem chamou mostra o que ficou valendo (On).</summary>
        public static void Set(bool on)
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.CreateSubKey(Run))
                {
                    if (on) run.SetValue(Name, Command);
                    else run.DeleteValue(Name, false);
                }
                // Ligar por aqui também desfaz o "desativado" do Gerenciador de Tarefas.
                using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(Approved, true))
                    if (approved != null) approved.DeleteValue(Name, false);
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        /// <summary>A pessoa mudou o Alo.exe de pasta, ou baixou de novo em outro lugar: a linha passa a apontar para este.</summary>
        public static void Refresh()
        {
            try
            {
                if (!On) return;
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(Run, true))
                    if (run != null && !Command.Equals(run.GetValue(Name) as string, StringComparison.OrdinalIgnoreCase)) run.SetValue(Name, Command);
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
    }
}
