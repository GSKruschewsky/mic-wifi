using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Alo
{
    enum SetupResult { Ok, Failed, Unsupported, Restart, Privacy, Cancelled }

    /// <summary>
    /// Cria (e desfaz) o microfone "Alô" no Windows, sem driver de kernel nem programa de terceiros:
    ///  1. a entrada Line In da placa-mãe, que ninguém usa, passa a ficar sempre ativa;
    ///  2. nela entra o nosso componente de áudio (AloMic.dll), que o serviço de som do Windows carrega.
    /// Tudo o que muda fica anotado em HKLM\SOFTWARE\Alo\Microfone para voltar ao que era.
    /// </summary>
    static class MicSetup
    {
        public const string CreateArgument = "--criar-microfone", RemoveArgument = "--remover-microfone", UninstallArgument = "--desinstalar";
        const string MicName = "Microfone Alô";
        // Ícones do próprio Windows: o de microfone e o de cabos, que é o de toda entrada Line In.
        const string MicIcon = @"%windir%\system32\mmres.dll,-3014", LineIcon = @"%windir%\system32\mmres.dll,-3012";
        const string Clsid = "{B4AFAD2A-6E3B-4225-9C1C-975A4AA91E62}";
        const string ComKey = @"SOFTWARE\Classes\CLSID\" + Clsid;
        const string EffectKey = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + Clsid;
        const string NotesKey = @"SOFTWARE\Alo\Microfone", PinNotes = NotesKey + @"\Pinos", InputNotes = NotesKey + @"\Entrada";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Alo";
        const string CaptureKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
        const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
        const string Ready = "Pronto";                            // só existe depois que o microfone passou no teste
        const string LineConnector = "{DFF21FE3-F70F-11D0-B917-00A0C9223196}";
        const string DefaultMode = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";

        const string EffectSet = "d04e05a6-594b-4fb6-a80d-01af5eed7d1d", ModeSet = "d3993a3f-99c2-4402-b5ec-a92a0367664b";
        // 7 = efeito da entrada inteira: vale para todos os programas, até os que gravam em modo "bruto" (Discord).
        static readonly PropertyKey EffectFor = new PropertyKey(EffectSet, 0), Effect = new PropertyKey(EffectSet, 7);
        static readonly PropertyKey EffectModes = new PropertyKey(ModeSet, 7);
        static readonly PropertyKey EffectsOff = new PropertyKey("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 5);
        static readonly PropertyKey Category = new PropertyKey("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 8);
        static readonly PropertyKey DeviceName = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        static readonly PropertyKey DeviceIcon = new PropertyKey("259abffc-50a7-47ce-af08-68c9a7d73366", 12);
        static readonly PropertyKey Interface = new PropertyKey("233164c8-1b2c-4c7d-bc68-b671687a2567", 1);
        static readonly PropertyKey DeviceInstance = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 2);
        static readonly PropertyKey AllowExclusive = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 3);
        static readonly PropertyKey ExclusivePriority = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 4);
        /// <summary>Tudo o que muda na entrada: propriedades de efeito e da própria entrada.</summary>
        static readonly PropertyKey[] ChangedEffects = { EffectFor, Effect, EffectModes, EffectsOff };
        static readonly PropertyKey[] ChangedProperties = { AllowExclusive, ExclusivePriority, DeviceName, DeviceIcon };

        static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Alo"); } }
        static string Component { get { return Path.Combine(Folder, "AloMic.dll"); } }
        static string Uninstaller { get { return Path.Combine(Folder, "Alo.exe"); } }
        static string Self { get { return Assembly.GetExecutingAssembly().Location; } }

        // ---------------------------------------------------------------- lado do app (sem privilégio)

        /// <summary>A entrada do Windows que já é o microfone do Alô, ou nulo se falta criar (ou consertar).</summary>
        public static string Find()
        {
            try
            {
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(NotesKey))
                using (RegistryKey com = Registry.LocalMachine.OpenSubKey(ComKey + @"\InprocServer32"))
                    if (notes == null || !1.Equals(notes.GetValue(Ready)) || com == null || !ComponentIsOurs()) return null;
                return Endpoints(CaptureKey).Where(e => e.Active && e.HasOurs).Select(e => e.Id).FirstOrDefault();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        /// <summary>
        /// Troca o ícone de cabos pelo de microfone em quem criou o microfone até a versão 1.2. Não precisa de administrador.
        /// Se a pessoa escolheu outro ícone, fica o dela.
        /// </summary>
        public static void FixIcon(string id)
        {
            try
            {
                using (RegistryKey p = Registry.LocalMachine.OpenSubKey(CaptureKey + "\\" + id.Substring(id.LastIndexOf('{')) + @"\Properties"))
                    if (p == null || !LineIcon.Equals(p.GetValue(DeviceIcon.Name) as string, StringComparison.OrdinalIgnoreCase)) return;
                Set((IPolicyConfig)new PolicyConfig(), id, false, DeviceIcon, MicIcon);
            }
            catch (Exception) { }                               // é só aparência: o microfone funciona igual
        }

        static string checkedFile;

        /// <summary>O AloMic.dll instalado é o desta versão. Só lê o arquivo de novo se ele mudou.</summary>
        static bool ComponentIsOurs()
        {
            var file = new FileInfo(Component);
            if (!file.Exists) return false;
            string seen = file.Length + " " + file.LastWriteTimeUtc.Ticks;
            if (seen == checkedFile) return true;
            if (!Same(File.ReadAllBytes(Component), Embedded())) return false;
            checkedFile = seen;
            return true;
        }

        public static bool Supported
        {
            get
            {
                Codec codec = Environment.Is64BitProcess ? Codec.Find() : null;
                return codec != null && codec.CanFree;
            }
        }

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
            bool touched = false;
            try
            {
                Directory.CreateDirectory(Folder);
                Log("--- criar");
                Codec codec = Environment.Is64BitProcess ? Codec.Find() : null;
                if (codec == null || !codec.CanFree)
                {
                    Log("sem entrada Line In compatível");
                    if (!File.Exists(Component)) Directory.Delete(Folder, true);
                    return SetupResult.Unsupported;
                }
                Log("placa " + codec.Device);

                int outputs = Endpoints(RenderKey).Count(e => e.Active && e.On(codec.Device));
                bool restarted = true;
                touched = true;
                using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(NotesKey)) notes.DeleteValue(Ready, false);
                using (new AudioPause())
                {
                    Save(Component, Embedded());
                    Register();
                    Announce();
                    if (codec.Free(PinNotes)) restarted = RestartDevice(codec.Device);      // por último: é o que mais mexe no PC
                }

                Endpoint mic = Wait(codec.Device, outputs);
                if (mic == null)
                {
                    Log("a entrada não apareceu");
                    if (!restarted || Codec.NeedsReboot(codec.Device)) return SetupResult.Restart;
                    throw new InvalidOperationException("A placa de som não aceitou a mudança.");
                }
                Log("entrada " + mic.Id + " (" + mic.Name + ")");
                Attach(mic);
                using (new AudioPause()) { }                    // o serviço de som só lê a mudança quando começa

                SetupResult result = SetupResult.Failed;
                for (int i = 0; i < 4 && result == SetupResult.Failed; i++)
                {
                    mic = Wait(codec.Device, outputs);
                    if (mic == null) break;
                    try { result = Test(mic.Id); }
                    catch (COMException e) { Log(e.Message); Thread.Sleep(700); }           // o serviço acabou de ligar
                }
                if (result == SetupResult.Failed) throw new InvalidOperationException("O Windows não carregou o microfone.");
                if (result == SetupResult.Ok)
                    using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(NotesKey)) notes.SetValue(Ready, 1);
                Log("resultado " + result);
                return result;
            }
            catch (Exception e)
            {
                // Nada pela metade: se não deu certo, o PC volta a ser como era.
                Log(e.ToString());
                if (touched) Log("desfeito: " + RemoveNow());
                return SetupResult.Failed;
            }
        }

        public static SetupResult Remove()
        {
            if (!IsAdmin) return RunElevated(RemoveArgument);
            using (new OneAtATime())
            {
                SetupResult result = RemoveNow();
                if (result != SetupResult.Failed) DeleteFolder();
                return result;
            }
        }

        static SetupResult RemoveNow()
        {
            try
            {
                Log("--- remover");
                bool clean = true;
                string noted;
                using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(InputNotes)) noted = notes == null ? null : notes.GetValue("Id") as string;
                foreach (Endpoint e in Endpoints(CaptureKey).Where(e => e.Mentions || e.Id == noted)) clean &= Detach(e, e.Id == noted) || e.Id != noted;

                bool restarted = true;
                string device = Codec.Restore(PinNotes);
                using (new AudioPause())
                {
                    Registry.LocalMachine.DeleteSubKeyTree(ComKey, false);
                    Registry.LocalMachine.DeleteSubKeyTree(EffectKey, false);
                    if (device != null) restarted = RestartDevice(device);
                    if (File.Exists(Component)) Retry(() => File.Delete(Component));
                }
                if (!clean) return SetupResult.Failed;          // as anotações ficam, para dar para tentar de novo
                Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Alo", false);
                Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
                return restarted ? SetupResult.Ok : SetupResult.Restart;
            }
            catch (Exception e) { Log(e.ToString()); return SetupResult.Failed; }
        }

        /// <summary>O que o "Desinstalar" do Windows chama: pergunta, remove e diz como ficou.</summary>
        public static SetupResult Uninstall(bool sure)
        {
            if (!sure && MessageBox.Show("Remover o Microfone Alô deste computador?\n\nO som do PC para por alguns segundos e volta sozinho.",
                    "Alô", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return SetupResult.Cancelled;
            if (!IsAdmin) return RunElevated(UninstallArgument + " --sim");
            SetupResult result;
            using (new OneAtATime()) result = RemoveNow();
            if (result == SetupResult.Failed)
                MessageBox.Show("Não deu para remover tudo. Feche jogos e chamadas e tente de novo.", "Alô", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
            {
                MessageBox.Show(result == SetupResult.Ok ? "O Microfone Alô foi removido."
                    : "O Microfone Alô foi removido.\n\nReinicie o computador para a entrada azul (Line In) voltar ao normal.",
                    "Alô", MessageBoxButton.OK, MessageBoxImage.Information);
                DeleteFolder();
            }
            return result;
        }

        static void DeleteFolder()
        {
            if (!Directory.Exists(Folder)) return;
            if (!Self.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase)) { Directory.Delete(Folder, true); return; }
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
            if (!File.Exists(Uninstaller) || !Same(File.ReadAllBytes(Uninstaller), self)) Save(Uninstaller, self);
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Alô (microfone do celular)");
                k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
                k.SetValue("Publisher", "Alô");
                k.SetValue("DisplayIcon", Uninstaller);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" " + UninstallArgument);
                k.SetValue("EstimatedSize", (self.Length + Embedded().Length) / 1024);
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
            }
        }

        static void Save(string path, byte[] data) { Retry(() => File.WriteAllBytes(path, data)); }

        /// <summary>O serviço de som e o antivírus soltam os arquivos com algum atraso.</summary>
        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
                try { action(); return; }
                catch (Exception e)
                {
                    if (i >= 20 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(300);
                }
        }

        static void Register()
        {
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(ComKey)) k.SetValue(null, "Alô (microfone do celular)");
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(ComKey + @"\InprocServer32"))
            {
                k.SetValue(null, Component);
                k.SetValue("ThreadingModel", "Both");
            }
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(EffectKey))
            {
                k.SetValue("FriendlyName", "Alô (microfone do celular)");
                k.SetValue("Copyright", "");
                k.SetValue("MajorVersion", 1);
                k.SetValue("MinorVersion", 0);
                k.SetValue("Flags", 14);
                foreach (string side in new[] { "Input", "Output" })
                {
                    k.SetValue("Min" + side + "Connections", 1);
                    k.SetValue("Max" + side + "Connections", 1);
                }
                k.SetValue("MaxInstances", -1);
                k.SetValue("NumAPOInterfaces", 1);
                k.SetValue("APOInterface0", "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}");
            }
        }

        static void Attach(Endpoint mic)
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            Remember(mic);
            Forget(policy, mic, 5, 6);
            Devices.Check(Set(policy, mic.Id, true, EffectFor, Guid.Empty.ToString("B")));
            Devices.Check(Set(policy, mic.Id, true, Effect, Clsid));
            Devices.Check(Set(policy, mic.Id, true, EffectModes, new[] { DefaultMode }));
            Devices.Check(Set(policy, mic.Id, true, EffectsOff, 0));
            // Em modo exclusivo o programa falaria direto com o conector vazio: só o modo normal vale.
            Log("exclusivo " + Set(policy, mic.Id, false, AllowExclusive, 0) + " " + Set(policy, mic.Id, false, ExclusivePriority, 0));
            Log("nome " + Set(policy, mic.Id, false, DeviceName, MicName) + " ícone " + Set(policy, mic.Id, false, DeviceIcon, MicIcon));
            Log("formato " + SetFormat(policy, mic.Id));
        }

        /// <summary>Anota como a entrada era, uma vez só: criar de novo não pode trocar o original pelo que o Alô escreveu.</summary>
        static void Remember(Endpoint mic)
        {
            using (RegistryKey old = Registry.LocalMachine.OpenSubKey(InputNotes))
                if (old != null && mic.Id.Equals(old.GetValue("Id"))) return;
            Registry.LocalMachine.DeleteSubKeyTree(InputNotes, false);
            using (RegistryKey notes = Registry.LocalMachine.CreateSubKey(InputNotes))
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(CaptureKey + "\\" + mic.Guid))
            {
                Copy(k, "FxProperties", ChangedEffects, notes);
                Copy(k, "Properties", ChangedProperties, notes);
                notes.SetValue("Id", mic.Id);
            }
        }

        static void Copy(RegistryKey endpoint, string store, PropertyKey[] keys, RegistryKey notes)
        {
            using (RegistryKey from = endpoint.OpenSubKey(store))
            {
                if (from == null || Clsid.Equals(from.GetValue(Effect.Name) as string, StringComparison.OrdinalIgnoreCase)) return;
                foreach (PropertyKey key in keys)
                {
                    object value = from.GetValue(key.Name);
                    if (value is string || value is int || value is string[]) notes.SetValue(key.Name, value);
                }
            }
        }

        /// <summary>Tira o componente da entrada e devolve o que estava anotado (o que não existia é apagado).</summary>
        static bool Detach(Endpoint e, bool noted)
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            Forget(policy, e, 5, 6, 7);
            if (!noted) return true;
            bool ok = true;
            using (RegistryKey notes = Registry.LocalMachine.OpenSubKey(InputNotes))
            {
                foreach (PropertyKey key in ChangedEffects) ok &= Set(policy, e.Id, true, key, notes.GetValue(key.Name)) >= 0;
                foreach (PropertyKey key in ChangedProperties)
                {
                    // Nome e ícone não podem ficar vazios (e até a versão 1.2 o ícone não era anotado).
                    string usual = key.Equals(DeviceName) ? "Line In" : key.Equals(DeviceIcon) ? LineIcon : null;
                    ok &= Set(policy, e.Id, false, key, notes.GetValue(key.Name) ?? usual) >= 0;
                }
            }
            Log("formato original " + policy.ResetDeviceFormat(e.Id));
            Log("entrada " + e.Id + " devolvida: " + ok);
            return ok;
        }

        /// <summary>Apaga o nosso componente dos encaixes dados (5 = programa, 6 = modo, 7 = entrada inteira), se for ele que está lá.</summary>
        static void Forget(IPolicyConfig policy, Endpoint e, params int[] slots)
        {
            using (RegistryKey fx = Registry.LocalMachine.OpenSubKey(CaptureKey + "\\" + e.Guid + @"\FxProperties"))
                foreach (int slot in slots)
                {
                    var effect = new PropertyKey(EffectSet, slot);
                    if (fx == null || !Clsid.Equals(fx.GetValue(effect.Name) as string, StringComparison.OrdinalIgnoreCase)) continue;
                    Set(policy, e.Id, true, effect, null);
                    Set(policy, e.Id, true, new PropertyKey(ModeSet, slot), null);
                }
        }

        /// <summary>48 kHz, o mesmo da voz: sem conversão no caminho. Se não der, o componente converte.</summary>
        static int SetFormat(IPolicyConfig policy, string id)
        {
            IntPtr device = WaveFormat(16, 1), mix = WaveFormat(32, 3);
            try { return policy.SetDeviceFormat(id, device, mix); }
            finally { Marshal.FreeHGlobal(device); Marshal.FreeHGlobal(mix); }
        }

        /// <summary>WAVEFORMATEXTENSIBLE estéreo de 48 kHz. Tipo 1 = inteiro, 3 = float.</summary>
        internal static IntPtr WaveFormat(short bits, int type)
        {
            const int rate = 48000, channels = 2;
            int frame = channels * bits / 8;
            IntPtr p = Marshal.AllocHGlobal(40);
            Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));
            Marshal.WriteInt16(p, 2, channels);
            Marshal.WriteInt32(p, 4, rate);
            Marshal.WriteInt32(p, 8, rate * frame);
            Marshal.WriteInt16(p, 12, (short)frame);
            Marshal.WriteInt16(p, 14, bits);
            Marshal.WriteInt16(p, 16, 22);
            Marshal.WriteInt16(p, 18, bits);
            Marshal.WriteInt32(p, 20, 3);
            Marshal.Copy(new Guid(type, 0, 0x10, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71).ToByteArray(), 0, p + 24, 16);
            return p;
        }

        /// <summary>Escreve uma propriedade: texto, lista de textos, número, ou nulo para apagar.</summary>
        static int Set(IPolicyConfig policy, string id, bool effects, PropertyKey key, object value)
        {
            IntPtr v = Marshal.AllocHGlobal(24), text = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(v, i, 0);
                var many = value as string[];
                var one = many != null ? many[0] : value as string;
                if (one != null) text = Marshal.StringToHGlobalUni(one);
                if (many != null)
                {
                    list = Marshal.AllocHGlobal(IntPtr.Size);
                    Marshal.WriteIntPtr(list, text);
                    Marshal.WriteInt16(v, 0, 0x1000 | 31);
                    Marshal.WriteInt32(v, 8, 1);
                    Marshal.WriteIntPtr(v, 16, list);
                }
                else if (one != null) { Marshal.WriteInt16(v, 0, 31); Marshal.WriteIntPtr(v, 8, text); }
                else if (value is int) { Marshal.WriteInt16(v, 0, 19); Marshal.WriteInt32(v, 8, (int)value); }
                return policy.SetPropertyValue(id, effects ? 1 : 0, ref key, v);
            }
            finally
            {
                Marshal.FreeHGlobal(v);
                if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
            }
        }

        /// <summary>Abre o microfone por um instante, como o Discord faria, e confere se é o nosso componente que responde.</summary>
        static SetupResult Test(string id)
        {
            IntPtr format = IntPtr.Zero;
            var client = (IAudioClient)Devices.Activate(id, typeof(IAudioClient).GUID);
            try
            {
                int hr = client.GetMixFormat(out format);
                if (hr >= 0) hr = client.Initialize(0, 0, 2000000, 0, format, IntPtr.Zero);
                if (hr >= 0) hr = client.Start();
                Log("teste 0x" + hr.ToString("X8"));
                if (hr == unchecked((int)0x80070005)) return SetupResult.Privacy;
                if (hr < 0) return SetupResult.Failed;
                for (int i = 0; i < 60; i++)
                {
                    using (SharedMic mic = SharedMic.Open()) if (mic != null && mic.InUse) return SetupResult.Ok;
                    Thread.Sleep(50);
                }
                return SetupResult.Failed;
            }
            finally
            {
                client.Stop();
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                Marshal.ReleaseComObject(client);
            }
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
                Log("reinício da placa: " + (done ? p.ExitCode.ToString() : "demorou demais"));
                return done && p.ExitCode == 0;
            }
        }

        /// <summary>
        /// Espera a Line In aparecer ativa, num canal só dela, e as saídas de som da placa voltarem.
        /// Se a pessoa tinha desativado a entrada no painel de Som, ativa.
        /// </summary>
        static Endpoint Wait(string device, int outputs)
        {
            for (int i = 0; i < 60; i++)
            {
                List<Endpoint> lines = Endpoints(CaptureKey).Where(x => x.IsLine && x.On(device)).ToList();
                Endpoint e = lines.FirstOrDefault(x => x.Active);
                if (e != null && Endpoints(RenderKey).Count(x => x.Active && x.On(device)) >= outputs) return e;
                Endpoint off = lines.FirstOrDefault(x => x.Disabled);
                if (e == null && off != null && i % 10 == 0) Log("ativar entrada " + ((IPolicyConfig)new PolicyConfig()).SetEndpointVisibility(off.Id, 1));
                Thread.Sleep(200);
            }
            return null;
        }

        static void Log(string text)
        {
            try { File.AppendAllText(Path.Combine(Folder, "instalacao.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + text + "\r\n", Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static byte[] embedded;
        static byte[] Embedded()
        {
            if (embedded == null)
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AloMic.dll"))
                using (var m = new MemoryStream()) { s.CopyTo(m); embedded = m.ToArray(); }
            return embedded;
        }

        static bool Same(byte[] a, byte[] b) { return a.Length == b.Length && a.SequenceEqual(b); }

        // ---------------------------------------------------------------- peças

        /// <summary>Uma entrada ou saída de som que o Windows conhece, ligada ou não.</summary>
        sealed class Endpoint
        {
            public string Id, Guid, Name, Device;
            public int State;
            public bool IsLine, HasOurs, Mentions;

            public bool Active { get { return State == 1; } }
            public bool Disabled { get { return (State & 0x10000002) != 0 && (State & 4) == 0; } }
            public bool On(string device) { return Device.Equals(device, StringComparison.OrdinalIgnoreCase); }
        }

        static IEnumerable<Endpoint> Endpoints(string side)
        {
            var found = new List<Endpoint>();
            using (RegistryKey all = Registry.LocalMachine.OpenSubKey(side))
            {
                if (all == null) return found;
                foreach (string guid in all.GetSubKeyNames())
                {
                    using (RegistryKey k = all.OpenSubKey(guid))
                    using (RegistryKey p = k == null ? null : k.OpenSubKey("Properties"))
                    using (RegistryKey fx = k == null ? null : k.OpenSubKey("FxProperties"))
                    {
                        if (p == null || !(k.GetValue("DeviceState") is int)) continue;
                        string device = p.GetValue(DeviceInstance.Name) as string ?? "", route = p.GetValue(Interface.Name) as string ?? "";
                        int dot = device.IndexOf("}.", StringComparison.Ordinal);
                        Func<int, bool> ours = slot => fx != null && Clsid.Equals(fx.GetValue(new PropertyKey(EffectSet, slot).Name) as string, StringComparison.OrdinalIgnoreCase);
                        found.Add(new Endpoint
                        {
                            Id = (side == CaptureKey ? "{0.0.1.00000000}." : "{0.0.0.00000000}.") + guid,
                            Guid = guid,
                            Name = p.GetValue(DeviceName.Name) as string ?? "",
                            Device = dot < 0 ? device : device.Substring(dot + 2),
                            State = (int)k.GetValue("DeviceState"),
                            // Dividindo o canal com um microfone, o caminho seria outro (emixedcapturewave).
                            IsLine = LineConnector.Equals(p.GetValue(Category.Name) as string, StringComparison.OrdinalIgnoreCase)
                                && route.IndexOf("linein", StringComparison.OrdinalIgnoreCase) >= 0,
                            // O Windows desliga os efeitos da entrada (EffectsOff = 1) se o componente falhar muitas vezes.
                            HasOurs = ours(7) && !1.Equals(fx.GetValue(EffectsOff.Name)),
                            Mentions = ours(5) || ours(6) || ours(7)
                        });
                    }
                }
            }
            return found;
        }

        /// <summary>
        /// A placa de som da placa-mãe, vista pela tabela de conectores que o driver da Microsoft (hdaudio) guarda no registro.
        /// Cada conector ("pino") tem 32 bits: grupo e ordem, detecção de plugue, tipo e ligação física.
        /// </summary>
        sealed class Codec
        {
            public string Device;
            string table;                                       // chave PinConfigOverrideVerbs
            List<Pin> pins;

            sealed class Pin
            {
                public int Node;
                public readonly string[] Names = new string[4];
                public readonly byte[] Data = new byte[4];
                public int Group { get { return Data[0] >> 4; } }
                public bool AlwaysOn { get { return (Data[1] & 1) != 0; } }
                public int Kind { get { return Data[2] >> 4; } }                // 8 = Line In, 10 = microfone
                public bool IsJack { get { return Data[3] >> 6 == 0; } }
                public bool Exists { get { return Data[3] >> 6 != 1; } }
            }

            public static Codec Find()
            {
                using (RegistryKey bus = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\HDAUDIO"))
                {
                    if (bus == null) return null;
                    foreach (string model in bus.GetSubKeyNames())
                        using (RegistryKey m = bus.OpenSubKey(model))
                            foreach (string instance in m.GetSubKeyNames())
                                using (RegistryKey d = m.OpenSubKey(instance))
                                {
                                    var driver = d.GetValue("Driver") as string;
                                    if (driver == null || !"HdAudAddService".Equals(d.GetValue("Service") as string, StringComparison.OrdinalIgnoreCase)) continue;
                                    string id = @"HDAUDIO\" + model + @"\" + instance;
                                    uint node;
                                    if (CM_Locate_DevNode(out node, id, 0) != 0) continue;            // placa que não está mais no PC
                                    var codec = new Codec
                                    {
                                        Device = id,
                                        table = @"SYSTEM\CurrentControlSet\Control\Class\" + driver + @"\PinConfigOverrideVerbs"
                                    };
                                    codec.pins = Read(codec.table);
                                    if (codec.Line != null) return codec;
                                }
                }
                return null;
            }

            Pin Line { get { return pins.FirstOrDefault(p => p.Kind == 8 && p.IsJack); } }

            static List<Pin> Read(string table)
            {
                var pins = new Dictionary<int, Pin>();
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(table))
                {
                    var count = k == null ? null : k.GetValue("NumVerbs") as byte[];
                    if (count == null || count.Length != 4) return new List<Pin>();
                    foreach (string name in k.GetValueNames())
                    {
                        var raw = k.GetValue(name) as byte[];
                        int number;
                        if (raw == null || raw.Length != 4 || !int.TryParse(name, out number) || number >= BitConverter.ToInt32(count, 0)) continue;
                        uint verb = BitConverter.ToUInt32(raw, 0);
                        int part = (int)(verb >> 8 & 0xFFF) - 0x71C, node = (int)(verb >> 20 & 0xFF);
                        if (part < 0 || part > 3) continue;
                        Pin pin;
                        if (!pins.TryGetValue(node, out pin)) pins[node] = pin = new Pin { Node = node };
                        pin.Names[part] = name;
                        pin.Data[part] = raw[0];
                    }
                }
                return pins.Values.Where(p => p.Names.All(n => n != null)).ToList();
            }

            // Grupo 15 quer dizer "sozinho", mesmo que se repita; 0 é inválido.
            IEnumerable<Pin> Companions(Pin pin) { return pins.Where(p => p != pin && p.Exists && p.Group == pin.Group && p.Group != 15); }

            /// <summary>Um microfone com canal só dele, que pode trocar de lugar com a Line In.</summary>
            Pin LoneMic { get { return pins.FirstOrDefault(p => p.Kind == 10 && p.IsJack && p.Group != 0 && p.Group != 15 && !Companions(p).Any()); } }

            public bool CanFree { get { return Line.Group != 0 && (!Companions(Line).Any() || LoneMic != null); } }

            /// <summary>
            /// Deixa a Line In sempre ativa e num grupo só dela. Se ela divide o canal de gravação com um microfone,
            /// troca de lugar com o microfone que está sozinho: os de fio continuam funcionando, juntos no outro canal.
            /// Devolve se mudou alguma coisa.
            /// </summary>
            public bool Free(string notes)
            {
                Pin line = Line, alone = Companions(line).Any() ? LoneMic : null;
                if (line.AlwaysOn && alone == null) return false;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(table, true))
                using (RegistryKey n = Registry.LocalMachine.CreateSubKey(notes))
                {
                    n.SetValue("Placa", Device);
                    Change(k, n, line, 1, (byte)(line.Data[1] | 1));
                    if (alone != null)
                    {
                        byte mine = line.Data[0];
                        Change(k, n, line, 0, alone.Data[0]);
                        Change(k, n, alone, 0, mine);
                    }
                }
                return true;
            }

            static void Change(RegistryKey table, RegistryKey notes, Pin pin, int part, byte value)
            {
                string name = pin.Names[part];
                var before = (byte[])table.GetValue(name);
                if (before[0] == value) return;
                var after = (byte[])before.Clone();
                after[0] = value;
                if (notes.GetValue(name) == null) notes.SetValue(name, before, RegistryValueKind.Binary);
                table.SetValue(name, after, RegistryValueKind.Binary);
                pin.Data[part] = value;
                Log("conector " + pin.Node.ToString("X2") + " parte " + part + ": " + before[0].ToString("X2") + " -> " + value.ToString("X2"));
            }

            /// <summary>O Windows marca a placa quando uma mudança ficou para o próximo início do PC.</summary>
            public static bool NeedsReboot(string device)
            {
                uint node, status, problem;
                return CM_Locate_DevNode(out node, device, 0) == 0 && CM_Get_DevNode_Status(out status, out problem, node, 0) == 0
                    && (status & 0x100) != 0;
            }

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

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
            static extern int CM_Locate_DevNode(out uint node, string id, uint flags);
            [DllImport("cfgmgr32.dll")]
            static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
        }

        /// <summary>Dois Alôs mexendo no serviço de som ao mesmo tempo se atrapalhariam: o segundo espera.</summary>
        sealed class OneAtATime : IDisposable
        {
            readonly Mutex mutex = new Mutex(false, @"Global\AloInstalando");
            public OneAtATime()
            {
                try { mutex.WaitOne(TimeSpan.FromMinutes(3)); }
                catch (AbandonedMutexException) { }
            }
            public void Dispose()
            {
                try { mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                mutex.Dispose();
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
                        catch (InvalidOperationException e) { Log("ligar " + name + ": " + (e.InnerException ?? e).Message); }
                        Thread.Sleep(500);
                    }
            }
        }
    }
}
