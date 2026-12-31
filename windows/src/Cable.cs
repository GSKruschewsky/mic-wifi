using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace Alo
{
    /// <summary>O microfone como o Alô o usa: as duas pontas do cabo.</summary>
    sealed class Mic
    {
        /// <summary>A saída de som em que o Alô fala.</summary>
        public string Render;
        /// <summary>A entrada que o Discord, o jogo ou a chamada escutam. Nulo só em teste.</summary>
        public string Capture;
        /// <summary>Como essa entrada aparece no Windows.</summary>
        public string Name;
        /// <summary>Como aparece a saída em que o Alô fala (o normal é "CABLE Input").</summary>
        public string Feed;
    }

    /// <summary>Uma entrada ou saída de som que o Windows conhece, ligada ou não. Vem do registro: não precisa de privilégio.</summary>
    sealed class Endpoint
    {
        const string Root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\";
        public static readonly PropertyKey DeviceName = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        public static readonly PropertyKey DeviceIcon = new PropertyKey("259abffc-50a7-47ce-af08-68c9a7d73366", 12);
        static readonly PropertyKey DeviceInstance = new PropertyKey("b3f8fa53-0004-438e-9003-51a46e139bfc", 2);
        static readonly PropertyKey DeviceFormat = new PropertyKey("f19f064d-082c-4e27-bc73-6882a1bb8e4c", 0);

        public string Id, Guid, Name, Device;
        public int State, Channels;
        public bool Capture;

        public bool Active { get { return State == 1; } }
        public bool Disabled { get { return (State & 0x10000002) != 0 && (State & 4) == 0; } }
        public bool On(string device) { return Device.Equals(device, StringComparison.OrdinalIgnoreCase); }
        /// <summary>Onde o Windows guarda esta entrada ou saída no registro.</summary>
        public string Key { get { return Root + (Capture ? "Capture" : "Render") + "\\" + Guid; } }

        public static List<Endpoint> List(bool capture)
        {
            var found = new List<Endpoint>();
            using (RegistryKey all = Registry.LocalMachine.OpenSubKey(Root + (capture ? "Capture" : "Render")))
            {
                if (all == null) return found;
                foreach (string guid in all.GetSubKeyNames())
                    using (RegistryKey k = all.OpenSubKey(guid))
                    using (RegistryKey p = k == null ? null : k.OpenSubKey("Properties"))
                    {
                        if (p == null || !(k.GetValue("DeviceState") is int)) continue;
                        string device = p.GetValue(DeviceInstance.Name) as string ?? "";
                        int dot = device.IndexOf("}.", StringComparison.Ordinal);
                        // O formato vem como o Windows guarda: 8 bytes de cabeçalho e depois o WAVEFORMATEX.
                        var format = p.GetValue(DeviceFormat.Name) as byte[];
                        found.Add(new Endpoint
                        {
                            Id = (capture ? "{0.0.1.00000000}." : "{0.0.0.00000000}.") + guid,
                            Guid = guid,
                            Capture = capture,
                            Name = p.GetValue(DeviceName.Name) as string ?? "",
                            Device = dot < 0 ? device : device.Substring(dot + 2),
                            State = (int)k.GetValue("DeviceState"),
                            Channels = format != null && format.Length >= 12 ? BitConverter.ToUInt16(format, 10) : 0
                        });
                    }
            }
            return found;
        }
    }

    /// <summary>
    /// O VB-CABLE, da VB-Audio (www.vb-cable.com): o driver, assinado pela Microsoft, que faz existir um microfone
    /// a mais no Windows. O som que entra numa ponta (uma saída de som) sai na outra (o microfone).
    /// O Alô leva o pacote da VB-Audio inteiro e sem alteração (pasta windows\vb-cable) e só roda o instalador dela.
    /// </summary>
    static class Cable
    {
        /// <summary>Como o Windows identifica o cabo. Os testes trocam por outro aparelho, para conferir a busca sem instalar nada.</summary>
        internal static string HardwareId = "VBAudioVACWDM";

        public const string Pack = "VBCABLE_Driver_Pack46.zip";
        const string PackSha256 = "bc44e8974191a5a2427d6c979e2dab08dbb09925f3f435dfa2f0ba3e45b6eb90";
        const string SetupProgram = "VBCABLE_Setup_x64.exe";

        // AUTOCONVERTPCM + SRC_DEFAULT_QUALITY: o Alô sempre fala em 48 kHz, e o Windows converte se a pessoa escolheu outro formato.
        internal const uint Convert = 0x88000000, EventDriven = 0x00040000, NoPersist = 0x00080000;

        public sealed class Device
        {
            public string Id, Version = "";
            public string Inf = "";             // a cópia do driver que o Windows guarda (oemNN.inf), para apagar ao desinstalar
            public bool Started, NeedsRestart, Leaving;
            public uint Problem;
        }

        /// <summary>Os cabos que existem neste PC: o normal é nenhum ou um.</summary>
        public static List<Device> Present()
        {
            var found = new List<Device>();
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT"))
            {
                if (root == null) return found;
                foreach (string kind in root.GetSubKeyNames())
                    using (RegistryKey k = Open(root, kind))
                    {
                        if (k == null) continue;
                        foreach (string number in k.GetSubKeyNames())
                            using (RegistryKey d = Open(k, number))
                            {
                                var ids = d == null ? null : d.GetValue("HardwareID") as string[];
                                if (ids == null || !ids.Any(x => HardwareId.Equals(x, StringComparison.OrdinalIgnoreCase))) continue;
                                var device = new Device { Id = @"ROOT\" + kind + @"\" + number };
                                uint node, status;
                                if (CM_Locate_DevNode(out node, device.Id, 0) != 0) continue;       // já removido; só sobrou a anotação
                                if (CM_Get_DevNode_Status(out status, out device.Problem, node, 0) == 0)
                                {
                                    device.Started = (status & 8) != 0 && (status & 0x400) == 0;
                                    device.NeedsRestart = (status & 0x100) != 0 || device.Problem == 14;
                                    device.Leaving = (status & 0x40000) != 0 || device.Problem == 21;      // o Windows já marcou para sair
                                }
                                var driver = d.GetValue("Driver") as string;
                                if (driver != null)
                                    using (RegistryKey c = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver))
                                        if (c != null)
                                        {
                                            device.Version = c.GetValue("DriverVersion") as string ?? "";
                                            var inf = c.GetValue("InfPath") as string ?? "";
                                            if (IsStored(inf) && "VB-Audio Software".Equals(c.GetValue("ProviderName") as string, StringComparison.OrdinalIgnoreCase))
                                                device.Inf = inf;
                                        }
                                found.Add(device);
                            }
                    }
            }
            return found;
        }

        /// <summary>Nome de pacote de driver posto por um instalador ("oem" e um número): os que vêm com o Windows têm outro nome.</summary>
        static bool IsStored(string inf)
        {
            if (inf.Length < 8 || !inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase) || !inf.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 3; i < inf.Length - 4; i++) if (inf[i] < '0' || inf[i] > '9') return false;
            return true;
        }

        /// <summary>
        /// Pede ao Windows para apagar a cópia guardada do driver, que o desinstalador da VB-Audio deixa para trás.
        /// Sem forçar: se algum aparelho ainda usa a cópia (o cabo que só sai ao reiniciar), o Windows recusa e ela fica.
        /// </summary>
        public static string DeletePackage(string inf)
        {
            if (!IsStored(inf)) return "nome inesperado";
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), "/delete-driver " + inf)
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (Process p = Process.Start(info))
            {
                if (p.WaitForExit(30000)) return p.ExitCode.ToString();
                try { p.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                return "demorou demais";
            }
        }

        /// <summary>
        /// O som do PC está saindo numa ponta do cabo, então quem escuta o microfone ouve o PC.
        /// Acontece quando a caixa de som ou o fone some e o Windows escolhe o cabo no lugar.
        /// </summary>
        public static bool HearsPc()
        {
            var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int role = 0; role < 3; role++)
            {
                string id = Devices.Default(0, role);
                if (id != null) outputs.Add(id);
            }
            return outputs.Count > 0 && Present().Any(d => Ends(d, false).Any(e => outputs.Contains(e.Id)));
        }

        static RegistryKey Open(RegistryKey parent, string name)
        {
            try { return parent.OpenSubKey(name); }
            catch (System.Security.SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>O cabo pronto para usar, com as duas pontas ativas, ou nulo.</summary>
        public static Mic Find()
        {
            foreach (Device d in Present().Where(x => x.Started))
            {
                Mic mic = MicOf(d);
                if (mic != null) return mic;
            }
            return null;
        }

        public static List<Endpoint> Ends(Device d, bool capture) { return Endpoint.List(capture).Where(e => e.On(d.Id)).ToList(); }

        public static Mic MicOf(Device d)
        {
            Endpoint capture = Ends(d, true).FirstOrDefault(e => e.Active);
            // O cabo tem duas entradas de som (a comum e a de 16 canais); as duas levam ao mesmo microfone. O Alô usa a comum.
            Endpoint render = Ends(d, false).Where(e => e.Active)
                .OrderBy(e => e.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(e => e.Channels == 0 ? 99 : e.Channels).FirstOrDefault();
            return capture == null || render == null ? null : new Mic { Render = render.Id, Capture = capture.Id, Name = capture.Name, Feed = render.Name };
        }

        /// <summary>
        /// Roda o instalador da própria VB-Audio ("-i -h" instala, "-u -h" remove; -h é sem janela) e espera.
        /// O pacote é extraído inteiro numa pasta em que só administradores escrevem, e apagado no fim.
        /// Devolve o código com que o instalador terminou, ou nulo se ele não fechou sozinho e foi fechado.
        /// Só dá erro (exceção) antes de o instalador começar: depois disso, o que aconteceu vem na resposta.
        /// </summary>
        public static int? RunSetup(string arguments, Func<bool> done, Action<string> log)
        {
            byte[] pack = Embedded();
            string folder = Path.Combine(MicSetup.Folder, "vb-cable");
            // Se sobrou de outra vez uma pasta que não sai, usa outra.
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { folder += "-" + DateTime.Now.Ticks; }
            catch (UnauthorizedAccessException) { folder += "-" + DateTime.Now.Ticks; }
            Directory.CreateDirectory(folder);
            try
            {
                using (var zip = new ZipArchive(new MemoryStream(pack), ZipArchiveMode.Read))
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string name = Path.GetFileName(entry.FullName);
                        if (name.Length == 0) continue;
                        using (Stream from = entry.Open())
                        using (Stream to = File.Create(Path.Combine(folder, name))) from.CopyTo(to);
                    }
                var info = new ProcessStartInfo(Path.Combine(folder, SetupProgram), arguments) { UseShellExecute = false, WorkingDirectory = folder };
                using (Process p = Process.Start(info))
                {
                    // O normal é ele sair sozinho em poucos segundos.
                    long start = Clock.Ms, since = 0;
                    while (!p.WaitForExit(500))
                    {
                        long now = Clock.Ms;
                        bool ready = false;
                        try { ready = done(); }
                        catch (Exception e) { log("conferência durante a instalação: " + e.Message); }      // o registro muda enquanto o driver entra
                        if (!ready) since = 0;
                        else if (since == 0) since = now;
                        if (now - start > 180000 || since != 0 && now - since > 20000) break;
                    }
                    bool closed = p.HasExited;
                    if (!closed)
                    {
                        // Ficou aberto com o serviço feito há 20 s, ou parado há 3 minutos. Esquecido aberto, ele seguraria
                        // os arquivos, atrapalharia a próxima tentativa e poderia instalar o cabo depois de o Alô desistir.
                        try { p.Kill(); p.WaitForExit(5000); }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                    log("instalador da VB-Audio (" + arguments + "): " + (closed ? "terminou com " + p.ExitCode : "não fechou sozinho e foi fechado")
                        + " depois de " + (Clock.Ms - start) + " ms");
                    return closed ? (int?)p.ExitCode : null;
                }
            }
            finally
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { }                 // algo ainda segura os arquivos; saem junto com a pasta do Alô
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>O pacote da VB-Audio que vai dentro do Alo.exe, conferido byte a byte com o original.</summary>
        static byte[] Embedded()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Pack))
            using (var m = new MemoryStream())
            {
                if (s == null) throw new InvalidOperationException("O pacote do VB-CABLE não está dentro deste Alo.exe.");
                s.CopyTo(m);
                byte[] data = m.ToArray();
                using (SHA256 sha = SHA256.Create())
                    if (BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant() != PackSha256)
                        throw new InvalidOperationException("O pacote do VB-CABLE dentro deste Alo.exe não é o original da VB-Audio.");
                return data;
            }
        }

        /// <summary>O volume da entrada ou saída no Windows, em decibéis (0 é o máximo); 0 se não der para saber.</summary>
        public static float Level(string id)
        {
            object volume = null;
            try
            {
                volume = Devices.Activate(id, typeof(IAudioEndpointVolume).GUID);
                float db;
                return ((IAudioEndpointVolume)volume).GetMasterVolumeLevel(out db) >= 0 ? db : 0;
            }
            catch (COMException) { return 0; }
            catch (InvalidCastException) { return 0; }
            finally { if (volume != null) Marshal.ReleaseComObject(volume); }
        }

        /// <summary>A entrada ou saída está muda no Windows: um teste de som por ela não diria nada.</summary>
        public static bool Muted(string id)
        {
            object volume = null;
            try
            {
                volume = Devices.Activate(id, typeof(IAudioEndpointVolume).GUID);
                bool muted;
                return ((IAudioEndpointVolume)volume).GetMute(out muted) >= 0 && muted;
            }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }
            finally { if (volume != null) Marshal.ReleaseComObject(volume); }
        }

        /// <summary>
        /// Toca um tom curto e baixo numa ponta do cabo e escuta na outra, como o Discord faria.
        /// Devolve em quantos ms o som chegou; -1 se não chegou; -2 se o Windows não deixa programas gravarem (Privacidade).
        /// </summary>
        public static int Test(Mic mic)
        {
            IAudioClient play = null, hear = null;
            object render = null, capture = null;
            IntPtr format = Devices.Format();
            try
            {
                hear = (IAudioClient)Devices.Activate(mic.Capture, typeof(IAudioClient).GUID);
                int hr = hear.Initialize(0, Convert, 5000000, 0, format, IntPtr.Zero);
                if (hr == unchecked((int)0x80070005)) return -2;
                Devices.Check(hr);
                Guid iid = typeof(IAudioCaptureClient).GUID;
                Devices.Check(hear.GetService(ref iid, out capture));

                play = (IAudioClient)Devices.Activate(mic.Render, typeof(IAudioClient).GUID);
                Devices.Check(play.Initialize(0, Convert | NoPersist, 5000000, 0, format, IntPtr.Zero));
                iid = typeof(IAudioRenderClient).GUID;
                Devices.Check(play.GetService(ref iid, out render));
                uint size;
                Devices.Check(play.GetBufferSize(out size));
                int sounding = (int)Math.Min(size, 14400);              // 0,3 s de tom
                // Depois do tom, 0,2 s de silêncio: o cabo guarda o último som que recebeu e o entregaria, velho,
                // ao primeiro programa que abrisse o microfone.
                int frames = (int)Math.Min(size, sounding + 9600);
                var tone = new float[frames * 2];
                for (int i = 0; i < sounding; i++) tone[2 * i] = tone[2 * i + 1] = (float)(0.02 * Math.Sin(2 * Math.PI * 1000 * i / 48000));
                IntPtr data;
                Devices.Check(((IAudioRenderClient)render).GetBuffer((uint)frames, out data));
                Marshal.Copy(tone, 0, data, tone.Length);
                Devices.Check(((IAudioRenderClient)render).ReleaseBuffer((uint)frames, 0));

                Devices.Check(hear.Start());
                long start = Clock.Ms;
                Devices.Check(play.Start());
                var block = new float[0];
                int run = 0, at = 0, result = -1;
                while (result < 0 && Clock.Ms - start < 1500)
                {
                    Thread.Sleep(5);
                    uint count;
                    while (((IAudioCaptureClient)capture).GetNextPacketSize(out count) >= 0 && count > 0)
                    {
                        IntPtr heard;
                        uint flags;
                        Devices.Check(((IAudioCaptureClient)capture).GetBuffer(out heard, out count, out flags, IntPtr.Zero, IntPtr.Zero));
                        int loud = 0;
                        if ((flags & 2) == 0)                           // 2 = o Windows avisa que este trecho é silêncio
                        {
                            if (block.Length < count * 2) block = new float[count * 2];
                            Marshal.Copy(heard, block, 0, (int)count * 2);
                            // Conta por instante, e basta um dos dois lados: com o balanço todo para um lado o cabo funciona do mesmo jeito.
                            for (int i = 0; i < count; i++) if (Math.Abs(block[2 * i]) > 0.0005f || Math.Abs(block[2 * i + 1]) > 0.0005f) loud++;
                        }
                        Devices.Check(((IAudioCaptureClient)capture).ReleaseBuffer(count));
                        // O tom é som contínuo. Um resto do que passou antes pelo cabo é um estalo de até uns 15 ms e não conta:
                        // só vale som seguido por 25 ms ou mais (pedaços com pelo menos metade dos instantes acima do limite).
                        if (loud * 2 < count) run = 0;
                        else
                        {
                            if (run == 0) at = (int)(Clock.Ms - start);
                            run += (int)count;
                            if (run >= 1200) result = at;
                        }
                    }
                }
                // Deixa o resto do tom e o silêncio do fim passarem pelo cabo, com a escuta ainda aberta.
                uint queued;
                while (Clock.Ms - start < 900 && play.GetCurrentPadding(out queued) >= 0 && queued > 0) Thread.Sleep(10);
                Thread.Sleep(40);
                return result;
            }
            finally
            {
                if (play != null) play.Stop();
                if (hear != null) hear.Stop();
                foreach (object o in new[] { render, capture, play, hear }) if (o != null) Marshal.ReleaseComObject(o);
                Marshal.FreeHGlobal(format);
            }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
        static extern int CM_Locate_DevNode(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    }

    /// <summary>
    /// As saídas e entradas de som que a pessoa usa por padrão. Um aparelho de som novo costuma virar o padrão do Windows
    /// sozinho, e aí o som do PC iria para dentro do cabo: aqui se anota como estava e se devolve o que o cabo tomou.
    /// </summary>
    sealed class Defaults
    {
        const string Saved = "Padrao";
        readonly string[] before = new string[6];             // saída e entrada, nos três papéis (geral, multimídia, comunicação)

        public Defaults() { for (int i = 0; i < 6; i++) before[i] = Now(i); }

        Defaults(string[] saved) { before = saved; }

        /// <summary>
        /// Guarda nas anotações. Quando a criação só termina depois de reiniciar o PC, o que vale é como o som estava
        /// antes de o cabo existir, e isso não pode ficar só na memória de um programa que vai fechar.
        /// </summary>
        public void Save(RegistryKey notes) { for (int i = 0; i < 6; i++) notes.SetValue(Saved + i, before[i] ?? ""); }

        /// <summary>O que foi guardado, ou nulo.</summary>
        public static Defaults Load(RegistryKey notes)
        {
            if (notes == null || notes.GetValue(Saved + 0) == null) return null;
            var saved = new string[6];
            for (int i = 0; i < 6; i++)
            {
                var id = notes.GetValue(Saved + i) as string;
                saved[i] = string.IsNullOrEmpty(id) ? null : id;
            }
            return new Defaults(saved);
        }

        public static void Forget(RegistryKey notes) { for (int i = 0; i < 6; i++) notes.DeleteValue(Saved + i, false); }

        static string Now(int i)
        {
            try { return Devices.Default(i / 3, i % 3); }
            catch (COMException) { return null; }
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>
        /// Onde antes não havia nenhum (um PC sem microfone), o cabo fica como padrão: é o que a pessoa quer.
        /// Não existe função documentada para escolher o padrão; esta é a que o painel de Som do Windows usa.
        /// </summary>
        public void Restore(ICollection<string> cable, Action<string> log)
        {
            for (int i = 0; i < 6; i++)
            {
                string now = Now(i);
                if (before[i] == null || now == null || Same(now, before[i]) || !cable.Any(c => Same(c, now))) continue;
                log("padrão " + i + " devolvido a " + before[i] + ": " + Set(before[i], i % 3));
            }
        }

        /// <summary>
        /// Na atualização: quem tinha o microfone antigo do Alô como padrão passa a ter o novo.
        /// O serviço de som acabou de religar, por isso insiste um pouco.
        /// </summary>
        public void Move(string from, string to, Action<string> log)
        {
            for (int i = 3; i < 6; i++)
            {
                if (!Same(before[i], from)) continue;
                before[i] = to;
                string how = "";
                for (int tries = 0; tries < 10 && !Same(Now(i), to); tries++)
                {
                    if (tries > 0) Thread.Sleep(500);
                    how = Set(to, i % 3);
                }
                log("padrão " + i + " passa a ser o microfone novo: " + (how.Length == 0 ? "o Windows já tinha trocado" : how));
            }
        }

        static string Set(string id, int role)
        {
            try { return "0x" + ((IPolicyConfig)new PolicyConfig()).SetDefaultEndpoint(id, role).ToString("X8"); }
            catch (COMException e) { return e.Message; }
            catch (InvalidCastException e) { return e.Message; }
        }
    }
}
