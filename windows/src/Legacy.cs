using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace Alo
{
    /// <summary>
    /// O microfone das versões 1.0 a 1.2.1: a entrada Line In da placa-mãe ficava sempre ativa e nela entrava um
    /// componente de áudio do Alô (AloMic.dll). Esta versão não cria mais nada disso; só sabe desfazer,
    /// seguindo o que a versão antiga anotou em HKLM\SOFTWARE\Alo\Microfone.
    /// </summary>
    static class Legacy
    {
        const string Clsid = "{B4AFAD2A-6E3B-4225-9C1C-975A4AA91E62}";
        const string ComKey = @"SOFTWARE\Classes\CLSID\" + Clsid;
        const string EffectKey = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + Clsid;
        const string NotesKey = @"SOFTWARE\Alo\Microfone", PinNotes = NotesKey + @"\Pinos", InputNotes = NotesKey + @"\Entrada";
        const string LineIcon = @"%windir%\system32\mmres.dll,-3012";

        const string EffectSet = "d04e05a6-594b-4fb6-a80d-01af5eed7d1d", ModeSet = "d3993a3f-99c2-4402-b5ec-a92a0367664b";
        static readonly PropertyKey EffectFor = new PropertyKey(EffectSet, 0), Effect = new PropertyKey(EffectSet, 7);
        static readonly PropertyKey EffectModes = new PropertyKey(ModeSet, 7);
        static readonly PropertyKey EffectsOff = new PropertyKey("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 5);
        static readonly PropertyKey AllowExclusive = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 3);
        static readonly PropertyKey ExclusivePriority = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 4);
        static readonly PropertyKey[] ChangedEffects = { EffectFor, Effect, EffectModes, EffectsOff };
        static readonly PropertyKey[] ChangedProperties = { AllowExclusive, ExclusivePriority, Endpoint.DeviceName, Endpoint.DeviceIcon };

        static string Component { get { return Path.Combine(MicSetup.Folder, "AloMic.dll"); } }

        /// <summary>Este PC ainda tem o microfone antigo (ou restos dele).</summary>
        public static bool Present
        {
            get
            {
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(NotesKey))
                using (RegistryKey com = Registry.LocalMachine.OpenSubKey(ComKey))
                    return notes != null || com != null;
            }
        }

        /// <summary>A entrada que a versão antiga transformou em microfone, ou nulo.</summary>
        public static string Input
        {
            get { using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(InputNotes)) return notes == null ? null : notes.GetValue("Id") as string; }
        }

        /// <summary>Devolve a entrada Line In ao que era. Precisa de administrador; o som do PC para por alguns segundos.</summary>
        public static SetupResult Remove()
        {
            MicSetup.Log("--- remover o microfone antigo (Line In)");
            bool clean = true;
            string noted = Input;
            foreach (Endpoint e in Endpoint.List(true))
            {
                bool mentions = Mentions(e, 5) || Mentions(e, 6) || Mentions(e, 7);
                if (mentions || e.Id == noted) clean &= Detach(e, e.Id == noted) || e.Id != noted;
            }

            bool restarted = true;
            string device = Codec.Restore(PinNotes);
            using (new AudioPause())
            {
                Registry.LocalMachine.DeleteSubKeyTree(ComKey, false);
                Registry.LocalMachine.DeleteSubKeyTree(EffectKey, false);
                if (device != null) restarted = RestartDevice(device);
                if (File.Exists(Component)) MicSetup.Retry(() => File.Delete(Component));
            }
            if (!clean) return SetupResult.Failed;              // as anotações ficam, para dar para tentar de novo
            Registry.LocalMachine.DeleteSubKeyTree(NotesKey, false);
            return restarted ? SetupResult.Ok : SetupResult.Restart;
        }

        /// <summary>O componente do Alô está num dos encaixes de efeito desta entrada (5 = programa, 6 = modo, 7 = entrada inteira).</summary>
        static bool Mentions(Endpoint e, int slot)
        {
            using (RegistryKey fx = Registry.LocalMachine.OpenSubKey(e.Key + @"\FxProperties"))
                return fx != null && Clsid.Equals(fx.GetValue(new PropertyKey(EffectSet, slot).Name) as string, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Tira o componente da entrada e devolve o que estava anotado (o que não existia é apagado).</summary>
        static bool Detach(Endpoint e, bool noted)
        {
            foreach (int slot in new[] { 5, 6, 7 })
            {
                if (!Mentions(e, slot)) continue;
                Property.Set(e.Id, true, new PropertyKey(EffectSet, slot), null);
                Property.Set(e.Id, true, new PropertyKey(ModeSet, slot), null);
            }
            if (!noted) return true;
            bool ok = true;
            using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(InputNotes))
            {
                foreach (PropertyKey key in ChangedEffects) ok &= Property.Set(e.Id, true, key, notes.GetValue(key.Name)) >= 0;
                foreach (PropertyKey key in ChangedProperties)
                {
                    // Nome e ícone não podem ficar vazios (e até a versão 1.2 o ícone não era anotado).
                    string usual = key.Equals(Endpoint.DeviceName) ? "Line In" : key.Equals(Endpoint.DeviceIcon) ? LineIcon : null;
                    ok &= Property.Set(e.Id, false, key, notes.GetValue(key.Name) ?? usual) >= 0;
                }
            }
            MicSetup.Log("formato original " + ((IPolicyConfig)new PolicyConfig()).ResetDeviceFormat(e.Id));
            MicSetup.Log("entrada " + e.Id + " devolvida: " + ok);
            return ok;
        }

        /// <summary>Falso quando o Windows só aceita a mudança depois de reiniciar o PC.</summary>
        static bool RestartDevice(string device)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), "/restart-device \"" + device + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (Process p = Process.Start(info))
            {
                bool done = p.WaitForExit(30000);
                MicSetup.Log("reinício da placa: " + (done ? p.ExitCode.ToString() : "demorou demais"));
                return done && p.ExitCode == 0;
            }
        }

        /// <summary>
        /// A tabela de conectores que o driver de som da Microsoft (hdaudio) guarda no registro,
        /// onde a versão antiga deixava a Line In sempre ativa.
        /// </summary>
        static class Codec
        {
            /// <summary>Volta os conectores ao que eram. Devolve a placa que precisa reiniciar, ou nulo se nada mudou.</summary>
            public static string Restore(string notes)
            {
                using (RegistryKey n = Registry.LocalMachine.OpenSubKey(notes))
                {
                    var device = n == null ? null : n.GetValue("Placa") as string;
                    if (device == null) return null;
                    using (RegistryKey d = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + device))
                    {
                        var driver = d == null ? null : d.GetValue("Driver") as string;
                        if (driver == null) return null;
                        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver + @"\PinConfigOverrideVerbs", true))
                        {
                            if (k == null) return null;
                            bool changed = false;
                            foreach (string name in n.GetValueNames())
                            {
                                var before = n.GetValue(name) as byte[];
                                var now = k.GetValue(name) as byte[];
                                // Só mexe no que ainda é o mesmo conector.
                                if (before == null || now == null || now.SequenceEqual(before) || !now.Skip(1).SequenceEqual(before.Skip(1))) continue;
                                k.SetValue(name, before, RegistryValueKind.Binary);
                                changed = true;
                            }
                            if (!changed) return null;
                        }
                    }
                    return device;
                }
            }
        }

        /// <summary>Para o serviço de som e religa no fim, aconteça o que acontecer.</summary>
        sealed class AudioPause : IDisposable
        {
            readonly List<string> others = new List<string>();

            public AudioPause()
            {
                try
                {
                    using (var audio = new ServiceController("Audiosrv"))
                    {
                        foreach (ServiceController s in audio.DependentServices)
                            if (s.Status == ServiceControllerStatus.Running) others.Add(s.ServiceName);
                        if (audio.Status == ServiceControllerStatus.Running) audio.Stop();
                        // Parar leva alguns segundos; mandar ligar antes disso falha e deixa o PC mudo.
                        audio.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
                        // Enquanto este processo do serviço não some, a placa não reinicia e o AloMic.dll fica preso.
                        for (int i = 0; i < 50 && Process.GetProcessesByName("audiodg").Length > 0; i++) Thread.Sleep(100);
                    }
                }
                catch { Dispose(); throw; }                     // sem isto, um erro aqui deixaria o PC mudo
            }

            public void Dispose()
            {
                Start("Audiosrv");
                foreach (string name in others) Start(name);
            }

            static void Start(string name)
            {
                using (var s = new ServiceController(name))
                    for (int i = 0; i < 120; i++)
                    {
                        try
                        {
                            s.Refresh();
                            if (s.Status == ServiceControllerStatus.Running) return;
                            if (s.Status == ServiceControllerStatus.Stopped) s.Start();
                        }
                        catch (InvalidOperationException e) { MicSetup.Log("ligar " + name + ": " + (e.InnerException ?? e).Message); }
                        Thread.Sleep(500);
                    }
            }
        }
    }
}
