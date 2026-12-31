using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Alo
{
    /// <summary>
    /// Fala um tom de 1270 Hz pelo caminho do app (JitterBuffer, MicOut, cabo) e grava do outro lado, como o Discord faria.
    /// Nada toca na caixa de som e nada é salvo.
    /// Uso: MicTest falar segundos modo [lixo]    modo: 0 normal, 1 comunicação, 2 bruto, 3 comunicação + bruto
    /// Ou: MicTest falar segundos saida "nome"     sem o cabo: fala numa saída de som qualquer e escuta o que saiu nela.
    /// Ou: MicTest troca [segundos] [sem]    um programa escuta enquanto outro abre e fecha o microfone; "sem" é a comparação, sem o outro.
    /// Ou: MicTest aberturas segundos    com o Alô falando, abre e fecha o microfone várias vezes e olha o começo de cada gravação.
    /// Ou: MicTest resto       o som velho que o cabo guarda e entrega a quem abre o microfone depois.
    /// Ou: MicTest mudo        o botão de mudo do Windows.
    /// Ou: MicTest ouvir segundos     só escuta quem estiver falando pelo Alô e lista os silêncios no meio.
    /// Ou: MicTest teste       o mesmo teste que o Alô faz ao criar o microfone.
    /// Ou: MicTest achar [id de hardware]    mostra o cabo que o Alô encontra neste PC (ou outro aparelho, para conferir a busca).
    /// Ou: MicTest escutas     diz se algum programa está com o microfone aberto agora (para não tocar o tom numa chamada).
    /// "lixo" força o coletor de memória, como uma tela animada faz.
    /// </summary>
    static class MicTest
    {
        // 1270 Hz de propósito: não fecha com os pedaços em que o som anda no Windows e no cabo (48, 480, 512, 1024, 7168 amostras),
        // então um pedaço perdido ou repetido quebra a onda. O desvio de uma onda limpa medido no cabo é 0,00008; o limite é 25 vezes isso.
        const double Tone = 2 * Math.PI * 1270 / 48000;
        const double Limit = 0.002;
        const uint Loopback = 0x00020000;
        const int Ms = 48;                      // amostras por milissegundo
        static long spoke;                      // quando o tom começou a ser falado

        /// <summary>Milissegundos num relógio que é o mesmo em todos os processos.</summary>
        static long Wall { get { return Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000); } }

        [MTAThread]
        static int Main(string[] a)
        {
            if (a[0] == "achar") return Show(a.Length > 1 ? a[1] : null);
            Mic mic = MicSetup.Find();
            // Para conferir o código sem o cabo instalado: outro aparelho de duas pontas no lugar dele (só neste teste).
            string other = Environment.GetEnvironmentVariable("ALO_TESTE_APARELHO");
            if (other != null) { Cable.HardwareId = other; mic = Cable.Find(); }
            bool standIn = a.Length > 3 && a[2] == "saida";
            if (standIn)
            {
                Endpoint output = Endpoint.List(false).FirstOrDefault(e => e.Active && e.Name.IndexOf(a[3], StringComparison.OrdinalIgnoreCase) >= 0
                    || e.Active && Describe(e).IndexOf(a[3], StringComparison.OrdinalIgnoreCase) >= 0);
                if (output == null) { Console.WriteLine("não achei essa saída"); return 1; }
                Console.WriteLine("falando em " + Describe(output));
                mic = new Mic { Render = output.Id, Name = output.Name };
            }
            if (mic == null) { Console.WriteLine("o microfone do Alô não existe neste PC"); return 1; }
            if (a[0] == "escutas")
            {
                bool any = Listeners.Any(mic.Capture);
                Console.WriteLine(any ? "há programa escutando o " + mic.Name : "ninguém escutando o " + mic.Name);
                return any ? 1 : 0;
            }
            if (a[0] == "ouvir") return Listen(mic, int.Parse(a[1]));
            if (a[0] == "abrefecha") return OpenClose(mic, int.Parse(a[1]));
            if (a[0] == "resto") return Leftover(mic);
            if (a[0] == "teste")
            {
                int ms = Cable.Test(mic);
                Console.WriteLine(ms == -2 ? "o Windows não deixa gravar" : ms < 0 ? "o som NÃO chegou" : "o som chegou em " + ms + " ms");
                return ms >= 0 ? 0 : 1;
            }

            bool done = false;
            var buffer = new JitterBuffer();
            long quietUntil = Clock.Ms + 1500;
            var feeder = new Thread(delegate()
            {
                var data = new byte[960];
                long t0 = Clock.Ms;
                for (uint f = 0; !done; f++)
                {
                    while (Clock.Ms - t0 < f * 10) Thread.Sleep(1);
                    bool tone = Clock.Ms >= quietUntil;
                    if (tone && spoke == 0) spoke = Clock.Ms;
                    for (int i = 0; i < 480; i++)
                    {
                        short v = tone ? (short)(8192 * Math.Sin(Tone * ((f * 480L + i) % 48000))) : (short)0;
                        data[2 * i] = (byte)v; data[2 * i + 1] = (byte)(v >> 8);
                    }
                    buffer.Push(f, data, 0);
                }
            });
            feeder.IsBackground = true;
            feeder.Priority = ThreadPriority.AboveNormal;
            using (var output = new MicOut(buffer))
            {
                output.Target = mic;
                output.Active = true;
                long began = Clock.Ms;
                feeder.Start();
                // Num teste comprido, se outro programa abrir o microfone (uma chamada começando), o tom para na hora.
                uint me = (uint)Process.GetCurrentProcess().Id;
                bool stopped = false;
                var guard = a[0] != "falar" || standIn ? null : new Timer(delegate
                {
                    if (stopped || !Others(mic.Capture, me)) return;
                    stopped = true;
                    quietUntil = long.MaxValue;
                    Console.WriteLine("O TOM PAROU: outro programa abriu o microfone; o resultado abaixo não vale");
                }, null, 500, 250);
                Thread.Sleep(700);                      // o app já estava no ar quando o programa abre o microfone
                bool during = false;
                var look = new Timer(delegate { during = output.InUse; }, null, 2500, Timeout.Infinite);
                int bad = a[0] == "aberturas" ? Openings(mic, int.Parse(a[1])) : a[0] == "troca" ? Swap(mic, a.Length > 1 ? int.Parse(a[1]) : 5, !(a.Length > 2 && a[2] == "sem")) : a[0] == "mudo" ? Mute(mic)
                    : Check(standIn ? "saída emprestada" : "modo " + a[2] + (a.Length > 3 ? " + lixo" : ""),
                        Record(mic, int.Parse(a[1]), standIn ? 0 : int.Parse(a[2]), !standIn && a.Length > 3));
                Thread.Sleep(700);
                look.Dispose();
                if (guard != null) guard.Dispose();
                if (!standIn) Console.WriteLine("   alguém escutando: durante " + during + ", depois " + output.InUse + " (o certo é True e False)");
                Console.WriteLine("   o Alô acordou com a fila do Windows vazia " + CableStream.Dry + " vez(es) (só é buraco se houver falha acima)");
                done = true;
                feeder.Join();
                int expected = Math.Max(30, 50 - 5 * (int)((Clock.Ms - began) / 15000));
                Console.WriteLine("   folga da rede: " + buffer.TargetMs + " ms (sem atraso na origem seria " + expected + "; cada atraso soma 15)");
                return bad;
            }
        }

        /// <summary>O Alô fica no ar por um tempo, falando o tom ou em silêncio, e sai do ar.</summary>
        static void Speak(Mic mic, int ms, bool tone)
        {
            var buffer = new JitterBuffer();
            var data = new byte[960];
            using (var output = new MicOut(buffer))
            {
                output.Target = mic;
                output.Active = true;
                long t0 = Clock.Ms;
                for (uint f = 0; f * 10 < ms; f++)
                {
                    while (Clock.Ms - t0 < f * 10) Thread.Sleep(1);
                    for (int i = 0; i < 480; i++)
                    {
                        short v = tone ? (short)(8192 * Math.Sin(Tone * ((f * 480L + i) % 48000))) : (short)0;
                        data[2 * i] = (byte)v; data[2 * i + 1] = (byte)(v >> 8);
                    }
                    buffer.Push(f, data, 0);
                }
            }
        }

        static string Old(Recording r)
        {
            int n = 0, from = -1, to = -1;
            float peak = 0;
            for (int i = 0; i < r.Samples.Count; i++)
            {
                float v = Math.Abs(r.Samples[i]);
                if (v <= 0.0005f) continue;
                n++;
                if (from < 0) from = i;
                to = i;
                peak = Math.Max(peak, v);
            }
            return n == 0 ? "nada" : string.Format("{0} amostra(s) ({1:0.0} ms de som), de {2:0.0} a {3:0.0} ms, pico {4:0.000}", n, n / 48.0, from / 48.0, to / 48.0, peak);
        }

        /// <summary>
        /// O Alô fala o tom sem ninguém escutando e sai do ar. Depois, tudo o que chegar a quem abrir o microfone é som velho,
        /// guardado dentro do cabo: primeiro com o Alô fora do ar, depois na hora em que ele volta ao ar em silêncio.
        /// </summary>
        static int Leftover(Mic mic)
        {
            int bad = 0;
            for (int round = 0; round < 4; round++)
            {
                Speak(mic, 1000, true);
                Thread.Sleep(300);
                Recording alone = Record(mic, 0.4, round, false), joined = null;
                var listener = new Thread(() => joined = Record(mic, 0.9, round, false));
                listener.Start();
                Thread.Sleep(300);
                Speak(mic, 300, false);
                listener.Join();
                string first = Old(alone), second = Old(joined);
                Console.WriteLine("   modo " + round + ": ao abrir o microfone: " + first + "; quando o Alô volta ao ar: " + second);
                if (first != "nada" || second != "nada") bad++;
            }
            return bad;
        }

        /// <summary>Algum programa que não este está gravando do microfone agora.</summary>
        static bool Others(string capture, uint me)
        {
            object manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                manager = Devices.Activate(capture, typeof(IAudioSessionManager2).GUID);
                if (((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) < 0) return false;
                int count;
                if (sessions.GetCount(out count) < 0) return false;
                bool found = false;
                for (int i = 0; i < count && !found; i++)
                {
                    IAudioSessionControl2 session;
                    if (sessions.GetSession(i, out session) < 0 || session == null) continue;
                    int state;
                    uint process;
                    found = session.GetState(out state) >= 0 && state == 1 && session.GetProcessId(out process) >= 0 && process != me;
                    Marshal.ReleaseComObject(session);
                }
                return found;
            }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }
            finally
            {
                if (sessions != null) Marshal.ReleaseComObject(sessions);
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        }

        static string Describe(Endpoint e) { return e.Name + " [" + e.Device + "] " + e.Channels + " canais"; }

        static int Show(string hardware)
        {
            if (hardware != null) Cable.HardwareId = hardware;
            foreach (Cable.Device d in Cable.Present())
            {
                Console.WriteLine("aparelho " + d.Id + ", driver " + d.Version + (d.Started ? ", funcionando" : ", parado (problema " + d.Problem + ")") + (d.NeedsRestart ? ", pede reinício" : "")
                    + (d.Inf.Length > 0 ? ", cópia do driver no Windows: " + d.Inf : ""));
                foreach (bool capture in new[] { true, false })
                    foreach (Endpoint e in Cable.Ends(d, capture))
                        Console.WriteLine("   " + (capture ? "entrada " : "saída   ") + e.Id + "  " + Describe(e) + (e.Active ? "" : "  (estado " + e.State + ")")
                            + "  nos programas: " + Friendly(e.Id));
            }
            Mic mic = Cable.Find();
            Console.WriteLine(mic == null ? "nenhum pronto para usar" : "o Alô usaria: fala em " + mic.Render + ", escutam em " + mic.Capture + " (" + mic.Name + ")");
            Console.WriteLine("este Windows serve: " + MicSetup.Supported);
            Console.WriteLine("o Alô, do jeito que este PC está: " + (MicSetup.Find() == null ? "pede para criar" + (MicSetup.Outdated ? " (atualizar o da versão antiga)" : "") : "pronto"));
            for (int i = 0; i < 6; i++) Console.WriteLine("   padrão " + (i < 3 ? "saída" : "entrada") + " papel " + i % 3 + ": " + Devices.Default(i / 3, i % 3));
            return 0;
        }

        /// <summary>O nome que os programas mostram: o Windows junta o nome da ponta com o do aparelho.</summary>
        static string Friendly(string id)
        {
            IMMDevice device = null;
            IPropertyStore store = null;
            IntPtr v = Marshal.AllocHGlobal(24);
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(v, i, 0);
            try
            {
                device = Devices.Open(id);
                Devices.Check(device.OpenPropertyStore(0, out store));
                var key = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
                Devices.Check(store.GetValue(ref key, v));
                if (Marshal.ReadInt16(v, 0) != 31) return "?";
                IntPtr text = Marshal.ReadIntPtr(v, 8);
                string name = Marshal.PtrToStringUni(text);
                Marshal.FreeCoTaskMem(text);
                return name;
            }
            catch (COMException e) { return e.Message; }
            finally
            {
                Marshal.FreeHGlobal(v);
                if (store != null) Marshal.ReleaseComObject(store);
                if (device != null) Marshal.ReleaseComObject(device);
            }
        }

        /// <summary>
        /// Confere se o tom chegou inteiro e quanto demorou. Procura três coisas:
        ///  - quebras na onda: um corte seco, uma emenda, um pedaço perdido ou repetido;
        ///  - trechos em que o tom ficou baixo ou sumiu, mesmo aos poucos, e quanto duraram;
        ///  - som que chegou antes do tom, quando o Alô ainda mandava silêncio: só pode ser do próprio cabo.
        /// </summary>
        static int Check(string what, Recording r)
        {
            List<float> heard = r.Samples;
            int windows = heard.Count / Ms, first = -1, lasting = 0;
            for (int w = 0; w < windows && first < 0; w++)
            {
                bool loud = false;
                for (int i = w * Ms; i < (w + 1) * Ms && !loud; i++) loud = Math.Abs(heard[i]) > 0.1f;
                lasting = loud ? lasting + 1 : 0;
                if (lasting >= 300) first = (w - lasting + 1) * Ms;             // 300 ms seguidos: é o tom
            }
            int early = 0, earlyFrom = -1, earlyTo = -1;
            float earlyPeak = 0;
            for (int i = 0; i < (first < 0 ? heard.Count : first - Ms); i++)
            {
                float v = Math.Abs(heard[i]);
                if (v <= 0.0005f) continue;
                early++;
                if (earlyFrom < 0) earlyFrom = i;
                earlyTo = i;
                earlyPeak = Math.Max(earlyPeak, v);
            }
            if (early > 0)
                Console.WriteLine("   antes do tom: {0} amostra(s) com som, de {1:0.0} a {2:0.0} ms da gravação, pico {3:0.0000}", early, earlyFrom / 48.0, earlyTo / 48.0, earlyPeak);
            if (first < 0)
            {
                Console.WriteLine(what + ": o tom NÃO chegou (pico " + (heard.Count == 0 ? 0 : heard.Max(x => Math.Abs(x))) + ")");
                return 1;
            }

            int from = first + 9600, runs = 0, lastWrong = -10000;      // 200 ms para assentar
            double c = 2 * Math.Cos(Tone), off = 0;
            var where = new List<string>();
            for (int i = from; i + 2 < heard.Count; i++)
            {
                double residual = Math.Abs(heard[i + 2] - (c * heard[i + 1] - heard[i]));
                if (residual <= Limit) { off = Math.Max(off, residual); continue; }
                if (i - lastWrong > 480)
                {
                    runs++;
                    r.Breaks.Add(r.Wall + i / Ms);
                    if (where.Count < 8) where.Add(string.Format("{0:0.000} s", (i - first) / 48000.0));
                }
                lastWrong = i;
            }

            int low = 0, row = 0, rowAt = 0;
            var holes = new List<string>();
            for (int w = from / Ms + 1; w < windows; w++)
            {
                float top = 0;
                for (int i = w * Ms; i < (w + 1) * Ms; i++) top = Math.Max(top, Math.Abs(heard[i]));
                if (top >= 0.225f)
                {
                    if (row > 0 && holes.Count < 8) holes.Add(string.Format("{0:0.000} s: {1} ms", (rowAt * Ms - first) / 48000.0, row));
                    row = 0;
                    continue;
                }
                if (row++ == 0) rowAt = w;
                low++;
            }
            if (row > 0 && holes.Count < 8) holes.Add(string.Format("{0:0.000} s: {1} ms, até o fim", (rowAt * Ms - first) / 48000.0, row));

            Console.WriteLine("{0}: pico {1:0.000} (enviado 0,250), quebras na onda {2}, tom baixo ou mudo {3} ms, em {4:0.0} s", what,
                heard.Skip(from).DefaultIfEmpty().Max(x => Math.Abs(x)), runs, low, Math.Max(0, heard.Count - from) / 48000.0);
            Console.WriteLine("   maior desvio da onda fora das quebras: {0:0.00000} (o limite é 0,002)", off);
            if (where.Count > 0) Console.WriteLine("   quebras, contando do começo do tom: " + string.Join(", ", where));
            if (holes.Count > 0) Console.WriteLine("   tom baixo ou mudo, contando do começo do tom: " + string.Join(", ", holes));
            if (r.Jumps > 0) Console.WriteLine("   o Windows avisou de " + r.Jumps + " salto(s) na gravação");
            long arrived = r.Started + first / Ms;
            // só faz sentido quando a gravação começou antes do tom
            if (spoke != 0 && r.Started != 0 && r.Started < spoke && arrived >= spoke)
                Console.WriteLine("   da chegada ao PC até o programa: {0} ms, com a folga da rede no valor do começo (50 ms); o celular e o Wi-Fi não entram", arrived - spoke);
            return runs == 0 && low == 0 ? 0 : 1;
        }

        /// <summary>
        /// O outro programa do teste de troca: abre e fecha o microfone sem parar, cada vez de um jeito, e diz quando.
        /// De cada abertura olha também o começo: quando o som chegou e se teve estalo ou buraco logo depois.
        /// </summary>
        static int OpenClose(Mic mic, int seconds)
        {
            long until = Wall + seconds * 1000L;
            int opened = 0, rough = 0, shown = 0, holes = 0;
            double worst = 0, latest = 0, least = double.MaxValue;
            for (int i = 0; Wall < until; i++)
            {
                Console.WriteLine(Wall + " abre no modo " + i % 4);
                Recording r = Record(mic, 0.5, i % 4, false);
                Console.WriteLine(Wall + " fechou");
                double silent, at;
                string start = Opening(r.Samples, out silent, out at);
                opened++;
                if (start != null)
                {
                    rough++;
                    if (silent >= 0.3) { holes++; least = Math.Min(least, silent); }
                    worst = Math.Max(worst, silent);
                    latest = Math.Max(latest, at);
                    if (shown++ < 6) Console.WriteLine("# abertura " + (i + 1) + ", modo " + i % 4 + ": " + start + (r.Jumps > 0 ? "; o Windows avisou do salto" : ""));
                }
                Thread.Sleep(40);
            }
            Console.WriteLine("# de " + opened + " aberturas, " + rough + " começaram com estalo ou buraco"
                + (rough == 0 ? "" : string.Format("; {0} com silêncio (de {1:0.0} a {2:0.0} ms); o mais tardio aos {3:0.0} ms da gravação", holes, holes == 0 ? 0 : least, worst, latest)));
            return 0;
        }

        /// <summary>
        /// O começo de uma gravação feita com o tom já tocando: nulo se o som entrou limpo, senão o que houve.
        /// "silent" é o maior silêncio no meio do som e "at" é quando foi o último problema, em ms da gravação.
        /// </summary>
        static string Opening(List<float> heard, out double silent, out double at)
        {
            silent = 0; at = 0;
            int first = 0;
            while (first < heard.Count && Math.Abs(heard[first]) <= 0.0005f) first++;
            if (first >= heard.Count) return "não chegou som";
            double c = 2 * Math.Cos(Tone);
            var what = new List<string>();
            int lastWrong = -10000;
            for (int i = first + 2; i + 2 < heard.Count; i++)
            {
                if (Math.Abs(heard[i + 2] - (c * heard[i + 1] - heard[i])) <= Limit) continue;
                if (i - lastWrong > 24)
                {
                    int back = i + 3;
                    while (back < heard.Count && Math.Abs(heard[back]) <= 0.02f) back++;
                    double gap = (back - i - 3) / 48.0;
                    silent = Math.Max(silent, gap);
                    at = (i + 2) / 48.0;
                    if (what.Count < 4) what.Add(string.Format("aos {0:0.0} ms {1}", at, gap < 0.3 ? "emenda" : string.Format("silêncio de {0:0.0} ms", gap)));
                }
                lastWrong = i;
            }
            return what.Count == 0 ? null : string.Format("som aos {0:0.0} ms; {1}", first / 48.0, string.Join(", ", what));
        }

        /// <summary>Com o tom tocando e mais ninguém escutando, abre e fecha o microfone várias vezes e olha o começo de cada gravação.</summary>
        static int Openings(Mic mic, int seconds)
        {
            Thread.Sleep(1500);                         // o tom só começa depois do silêncio inicial
            return OpenClose(mic, seconds);
        }

        /// <summary>
        /// Um programa fica escutando enquanto outro (outro processo, como na vida real) abre e fecha o microfone várias vezes.
        /// Com "sem", ninguém abre nem fecha: é a comparação.
        /// </summary>
        static int Swap(Mic mic, int seconds, bool opener)
        {
            Recording second = null, tap = null;
            var stays = new Thread(() => second = Record(mic, seconds, 3, false));
            // O mesmo som antes de entrar no cabo (o que o Alô entregou ao Windows). É só mais uma gravação e também falha
            // sozinha: já mostrou um buraco que não chegou ao microfone. Um buraco aqui não prova que foi o Alô.
            var before = new Thread(() => tap = Record(new Mic { Render = mic.Render }, seconds + 0.3, 0, false));
            before.Start();
            stays.Start();
            var events = new List<KeyValuePair<long, string>>();
            var notes = new List<string>();
            Process other = null;
            if (opener)
            {
                // Só depois que tudo assentou.
                int wait = seconds > 12 ? 5 : 0;
                Thread.Sleep(wait * 1000);
                other = new Process();
                other.StartInfo = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "abrefecha " + Math.Max(3, seconds - wait - 2))
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                other.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    int space = e.Data == null ? -1 : e.Data.IndexOf(' ');
                    long at;
                    if (space > 0 && long.TryParse(e.Data.Substring(0, space), out at))
                        lock (events) events.Add(new KeyValuePair<long, string>(at, e.Data.Substring(space + 1)));
                    else if (space > 0 && e.Data[0] == '#')
                        lock (notes) notes.Add("   o outro programa:" + e.Data.Substring(1));
                };
                other.Start();
                other.BeginOutputReadLine();
            }
            stays.Join();
            before.Join();
            int cycles = 0;
            if (other != null)
            {
                other.WaitForExit();
                other.Dispose();
                lock (events) cycles = events.Count / 2;
            }
            int bad = Check(opener ? "um escuta, outro programa abriu e fechou " + cycles + " vezes" : "um escuta, ninguém abre nem fecha", second);
            foreach (string note in notes) Console.WriteLine(note);
            int early = Check("o mesmo som antes do cabo", tap);
            if (bad + early != 0 && opener)
            {
                foreach (long at in second.Breaks) events.Add(new KeyValuePair<long, string>(at, "QUEBRA"));
                foreach (long at in tap.Breaks) events.Add(new KeyValuePair<long, string>(at, "QUEBRA ANTES DO CABO"));
                var near = events.OrderBy(e => e.Key).ToList();
                var shown = near.Where(e => near.Any(f => f.Value.StartsWith("QUEBRA") && Math.Abs(f.Key - e.Key) < 700));
                Console.WriteLine("   em ms: " + string.Join(", ", shown.Select(e => (e.Key - second.Wall) + " " + e.Value)));
            }
            // O Check não olha o começo da gravação; aqui o tom já estava tocando, então dá para olhar.
            Recording after = Record(mic, 1.5, 0, false);
            double silent, when;
            string start = Opening(after.Samples, out silent, out when);
            if (start != null) Console.WriteLine("   logo depois, o começo da gravação: " + start);
            return bad + Check("logo depois", after);
        }

        /// <summary>
        /// O botão de mudo do microfone no Windows tem que calar a voz. A gravação começa antes do clique, para medir em
        /// quanto tempo o som para: se é na hora, é o próprio Windows calando; o Alô sozinho levaria uns 300 ms para notar.
        /// No fim o mudo volta a ser como estava.
        /// </summary>
        static int Mute(Mic mic)
        {
            Thread.Sleep(1500);                         // o tom só começa depois do silêncio inicial
            var volume = (IAudioEndpointVolume)Devices.Activate(mic.Capture, typeof(IAudioEndpointVolume).GUID);
            bool before;
            Devices.Check(volume.GetMute(out before));
            try
            {
                Recording r = null;
                var listener = new Thread(() => r = Record(mic, 3, 3, false));
                listener.Start();
                Thread.Sleep(1300);
                long clicked = Wall;
                Devices.Check(volume.SetMute(true, IntPtr.Zero));
                listener.Join();
                int at = (int)((clicked - r.Wall) * Ms), last = r.Samples.Count - 1;
                while (last >= 0 && r.Samples[last] == 0) last--;
                // Sem o tom na gravação logo antes do clique, a conta não diz nada.
                float prior = r.Samples.Skip(Math.Max(0, at - 100 * Ms)).Take(Math.Max(0, Math.Min(at, 100 * Ms))).DefaultIfEmpty().Max(x => Math.Abs(x));
                float tail = r.Samples.Skip(Math.Max(0, r.Samples.Count - 48000)).DefaultIfEmpty().Max(x => Math.Abs(x));
                Console.WriteLine("mudo no Windows: " + (prior > 0.2f ? "o som parou " + (last - at) / Ms + " ms depois do clique (negativo: antes, pela conta da gravação)" : "NÃO havia tom antes do clique")
                    + "; no último segundo, pico " + tail + (tail == 0 ? " (certo)" : " VAZOU"));
                Devices.Check(volume.SetMute(false, IntPtr.Zero));
                Thread.Sleep(600);
                return (tail == 0 && prior > 0.2f ? 0 : 1) + Check("mudo desligado", Record(mic, 1.5, 3, false));
            }
            finally { volume.SetMute(before, IntPtr.Zero); }
        }

        static int Listen(Mic mic, int seconds)
        {
            List<float> heard = Record(mic, seconds, 3, false).Samples;
            int first = -1, last = 0, peakAt = 0, shortGaps = 0;
            float peak = 0;
            var gaps = new List<string>();
            var brief = new List<string>();
            var sounding = new List<float>();
            for (int i = 0; i < heard.Count; i++)
            {
                float v = Math.Abs(heard[i]);
                if (v < 0.0002f) continue;
                if (first < 0) first = i;
                else if (i - last > 45 * 48) gaps.Add(string.Format("{0:0.00} s: {1:0} ms", last / 48000.0, (i - last) / 48.0));
                else if (i - last > 5 * 48)
                {
                    shortGaps++;
                    if (brief.Count < 6) brief.Add(string.Format("{0:0.000} s: {1:0.0} ms", last / 48000.0, (i - last) / 48.0));
                }
                last = i;
                sounding.Add(v);
                if (v > peak) { peak = v; peakAt = i; }
            }
            if (first < 0) { Console.WriteLine("SILÊNCIO em " + seconds + " s"); return 1; }
            Console.WriteLine("som de {0:0.00} s até {1:0.00} s, pico {2:0.00000} aos {3:0.000} s", first / 48000.0, last / 48000.0, peak, peakAt / 48000.0);
            Console.WriteLine("silêncios no meio: " + (gaps.Count == 0 ? "nenhum" : string.Join("; ", gaps)) + "; de 5 a 45 ms: " + shortGaps + (brief.Count == 0 ? "" : " (" + string.Join("; ", brief) + ")"));
            // O que passou muito do volume normal da conversa é um estalo, ou resto de outro som que estava no cabo.
            sounding.Sort();
            float level = sounding[sounding.Count * 9 / 10];
            int over = 0, overFrom = -1, overTo = -1;
            for (int i = 0; i < heard.Count; i++)
                if (Math.Abs(heard[i]) > 3 * level)
                {
                    over++;
                    if (overFrom < 0) overFrom = i;
                    overTo = i;
                }
            Console.WriteLine("volume normal {0:0.00000}; acima de 3 vezes isso: {1}", level,
                over == 0 ? "nada" : string.Format("{0} amostra(s), de {1:0.0000} s a {2:0.0000} s", over, overFrom / 48000.0, overTo / 48000.0));
            return 0;
        }

        sealed class Recording
        {
            public List<float> Samples;
            public long Started;                // quando o programa começou a gravar
            public long Wall;                   // o mesmo, no relógio que vale para todos os processos
            public int Jumps;                   // quantas vezes o Windows avisou que faltou um pedaço
            public readonly List<long> Breaks = new List<long>();      // quando o som falhou
        }

        /// <summary>Grava do microfone como um programa comum. Sem o cabo (saída emprestada), grava o que saiu na própria saída.</summary>
        static Recording Record(Mic mic, double seconds, int mode, bool garbage)
        {
            bool loop = mic.Capture == null;
            var client = (IAudioClient2)Devices.Activate(loop ? mic.Render : mic.Capture, typeof(IAudioClient2).GUID);
            IntPtr p = Marshal.AllocHGlobal(16), format = Marshal.AllocHGlobal(18);
            Marshal.WriteInt32(p, 0, 16);
            Marshal.WriteInt32(p, 4, 0);
            Marshal.WriteInt32(p, 8, (mode & 1) != 0 ? 3 : 0);       // comunicação
            Marshal.WriteInt32(p, 12, (mode & 2) != 0 ? 1 : 0);      // bruto
            if (!loop && client.SetClientProperties(p) == unchecked((int)0x88890027))
            {
                Marshal.WriteInt32(p, 12, 0);           // esta entrada não tem modo bruto: vai no comum
                Devices.Check(client.SetClientProperties(p));
            }
            // Um canal, como muitos programas de voz pedem; ALO_TESTE_CANAIS=2 grava nos dois, como o cabo entrega, sem o Windows juntar.
            int ch = Environment.GetEnvironmentVariable("ALO_TESTE_CANAIS") == "2" ? 2 : 1;
            Marshal.WriteInt16(format, 0, 3); Marshal.WriteInt16(format, 2, (short)ch);
            Marshal.WriteInt32(format, 4, 48000); Marshal.WriteInt32(format, 8, 192000 * ch);
            Marshal.WriteInt16(format, 12, (short)(4 * ch)); Marshal.WriteInt16(format, 14, 32); Marshal.WriteInt16(format, 16, 0);
            Devices.Check(client.Initialize(0, Cable.Convert | (loop ? Loopback : 0), 5000000, 0, format, IntPtr.Zero));
            Guid iid = typeof(IAudioCaptureClient).GUID;
            object service;
            Devices.Check(client.GetService(ref iid, out service));
            var capture = (IAudioCaptureClient)service;
            Devices.Check(client.Start());

            var r = new Recording { Samples = new List<float>((int)(48000 * (seconds + 1))), Started = Clock.Ms, Wall = Wall };
            object keep = null;
            int packets = 0;
            for (long end = Clock.Ms + (long)(seconds * 1000); Clock.Ms < end; )
            {
                if (garbage) for (int i = 0; i < 3000; i++) keep = new object[] { i % 50 != 0 ? keep : null, new byte[200] };
                Thread.Sleep(10);
                uint frames;
                while (capture.GetNextPacketSize(out frames) >= 0 && frames > 0)
                {
                    IntPtr data; uint flags;
                    Devices.Check(capture.GetBuffer(out data, out frames, out flags, IntPtr.Zero, IntPtr.Zero));
                    var block = new float[frames * ch];
                    if ((flags & 2) == 0) Marshal.Copy(data, block, 0, (int)frames * ch);
                    if ((flags & 1) != 0 && packets > 0) r.Jumps++;     // o primeiro pacote sempre vem com esse aviso
                    packets++;
                    if (ch == 1) r.Samples.AddRange(block);
                    else for (int i = 0; i < frames; i++) r.Samples.Add(block[i * ch]);
                    Devices.Check(capture.ReleaseBuffer(frames));
                }
            }
            client.Stop();
            Marshal.ReleaseComObject(capture);
            Marshal.ReleaseComObject(client);
            Marshal.FreeHGlobal(p);
            Marshal.FreeHGlobal(format);
            return r;
        }
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient2
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long buffer, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(IntPtr properties);
    }
}
