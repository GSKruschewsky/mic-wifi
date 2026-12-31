using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Alo
{
    /// <summary>
    /// Leva a voz do JitterBuffer para o microfone do Windows: fala numa ponta do cabo (uma saída de som comum),
    /// e o Discord, o jogo ou a chamada escutam na outra. Quem marca o ritmo é o Windows.
    /// </summary>
    sealed class MicOut : IDisposable
    {
        const int Rate = JitterBuffer.Rate;

        /// <summary>Quanto som fica na fila do Windows, em ms. Menos que dois ciclos dele (20 ms) não adianta pedir.</summary>
        internal static int LeadMs = 20;

        readonly JitterBuffer source;
        readonly Thread thread;
        readonly Timer watcher;
        readonly object watching = new object();
        readonly float[] block = new float[Rate / 10];
        volatile bool closed, active, inUse, muted, feedMuted, taken, silent, blocked;
        volatile Mic target;
        MuteSwitch mute, feedMute;

        public MicOut(JitterBuffer source)
        {
            this.source = source;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "alo-microfone";
            thread.Priority = ThreadPriority.Highest;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            watcher = new Timer(delegate { Look(); }, null, 0, 300);
        }

        /// <summary>O microfone do Windows (nulo se ainda não existe).</summary>
        public Mic Target { get { return target; } set { target = value; } }

        /// <summary>Há celular conectado e com o microfone ligado. Sem isso o app não ocupa o cabo, que fica em silêncio.</summary>
        public bool Active { set { active = value; } }

        /// <summary>Mudo pelo botão do Alô: cala na hora, sem esperar o celular.</summary>
        public bool Silent { set { silent = value; } }

        /// <summary>Outro usuário deste PC está com o Alô aberto e falando.</summary>
        public bool Taken { get { return taken; } }

        /// <summary>É a vez deste Alô, mas a ponta do cabo não abre há alguns segundos (outro programa a tomou só para ele, por exemplo).</summary>
        public bool Blocked { get { return blocked; } }

        /// <summary>Discord, jogo ou outro programa está com o microfone aberto.</summary>
        public bool InUse { get { return inUse; } }

        /// <summary>A pessoa silenciou o microfone no Windows.</summary>
        public bool Muted { get { return muted; } }

        /// <summary>A saída em que o Alô fala está muda no Windows: nada chega ao microfone.</summary>
        public bool FeedMuted { get { return feedMuted; } }

        /// <summary>
        /// Confere o mudo do Windows e se alguém está escutando. São perguntas ao serviço de som, que às vezes demora:
        /// por isso ficam fora da linha de execução que entrega a voz.
        /// </summary>
        void Look()
        {
            if (!Monitor.TryEnter(watching)) return;            // a conferência anterior ainda não voltou
            try
            {
                Mic mic = closed ? null : target;
                string capture = mic == null ? null : mic.Capture;
                muted = Watch(ref mute, capture, muted);
                feedMuted = Watch(ref feedMute, mic == null ? null : mic.Render, feedMuted);
                inUse = capture != null && Listeners.Any(capture);
            }
            finally { Monitor.Exit(watching); }
        }

        /// <summary>Lê o mudo de uma ponta. Se o som do Windows reiniciou, abre de novo e, até lá, vale o último estado.</summary>
        static bool Watch(ref MuteSwitch mute, string id, bool last)
        {
            if (mute != null && mute.Id != id) { mute.Dispose(); mute = null; }
            if (mute == null) mute = MuteSwitch.Open(id);
            if (mute == null) return id != null && last;
            bool on;
            if (mute.Read(out on)) return on;
            mute.Dispose();
            mute = null;
            return last;
        }

        void Run()
        {
            uint index = 0;
            IntPtr task = AvSetMmThreadCharacteristics("Pro Audio", ref index);
            CableStream stream = null;
            var turn = new Turn();
            long discarded = Clock.Ms, nextOpen = 0, failing = 0;
            try
            {
                while (!closed)
                {
                    long now = Clock.Ms;
                    Mic mic = target;

                    bool wanted = active && mic != null, mine = wanted && turn.Hold();
                    if (!mine) turn.Release();
                    taken = wanted && !mine;

                    if (stream != null && (!mine || stream.Id != mic.Render)) { stream.Dispose(); stream = null; }
                    if (mine && stream == null && now >= nextOpen)
                    {
                        stream = CableStream.Open(mic.Render);
                        nextOpen = stream == null ? now + 1000 : 0;       // só quem falhou espera para tentar de novo
                    }
                    if (!mine || stream != null) failing = 0;
                    else if (failing == 0) failing = now;
                    blocked = failing != 0 && now - failing > 3000;       // as tentativas são a cada 0,5 a 1 s
                    if (stream != null)
                    {
                        int room = Math.Min(stream.Wait(), block.Length);
                        if (room > 0)
                        {
                            source.Read(block, room);
                            if (muted || silent) Array.Clear(block, 0, room);
                            if (!stream.Write(block, room)) room = -1;
                        }
                        if (room < 0)
                        {
                            // A saída sumiu ou o som do Windows reiniciou: fecha e tenta de novo daqui a pouco.
                            stream.Dispose();
                            stream = null;
                            nextOpen = Clock.Ms + 500;
                        }
                        discarded = Clock.Ms;
                    }
                    else
                    {
                        // Fora do ar: a voz segue sendo descartada no ritmo certo, para começar sempre do presente.
                        discarded = Math.Max(discarded, now - 1500);      // o PC pode ter dormido horas; o buffer guarda no máximo 1,28 s
                        for (; discarded + 5 <= now; discarded += 5) source.Read(block, Rate / 200);
                        Thread.Sleep(15);
                    }
                }
            }
            finally
            {
                if (stream != null) stream.Dispose();
                turn.Dispose();
                if (task != IntPtr.Zero) AvRevertMmThreadCharacteristics(task);
            }
        }

        public void Dispose()
        {
            closed = true;
            watcher.Dispose();
            thread.Join(1000);
            // O serviço de som pode estar sem responder, com a conferência parada no meio: fechar o Alô não espera por ele.
            if (!Monitor.TryEnter(watching, 1000)) return;
            try
            {
                if (mute != null) { mute.Dispose(); mute = null; }
                if (feedMute != null) { feedMute.Dispose(); feedMute = null; }
            }
            finally { Monitor.Exit(watching); }
        }

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
        [DllImport("avrt.dll")]
        static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    }

    /// <summary>Uma conversa aberta com a ponta do cabo em que o Alô fala (API comum de som do Windows, modo compartilhado).</summary>
    sealed unsafe class CableStream : IDisposable
    {
        public readonly string Id;
        readonly IAudioClient client;
        readonly IAudioRenderClient render;
        readonly EventWaitHandle wake = new AutoResetEvent(false);
        readonly int lead;
        bool started;
        int quiet;

        /// <summary>
        /// Quantas vezes o Alô acordou com a fila do Windows vazia. Não é a conta dos buracos: acordar 10 a 20 ms atrasado
        /// zera a fila sem faltar som, e uma parada entre ler a fila e escrever falta som sem contar aqui. Só para os testes.
        /// </summary>
        internal static int Dry;

        CableStream(string id, IAudioClient client, IAudioRenderClient render, int lead)
        {
            Id = id;
            this.client = client;
            this.render = render;
            this.lead = lead;
        }

        /// <summary>Nulo se a saída não abre agora (o Windows ainda está ligando o som, por exemplo).</summary>
        public static CableStream Open(string id)
        {
            IAudioClient client = null;
            object render = null, session = null;
            CableStream stream = null;
            IntPtr format = Devices.Format();
            try
            {
                client = (IAudioClient)Devices.Activate(id, typeof(IAudioClient).GUID);
                long period, minimum;
                Devices.Check(client.GetDevicePeriod(out period, out minimum));
                int cycle = (int)(period * JitterBuffer.Rate / 10000000);
                int lead = Math.Max(MicOut.LeadMs * JitterBuffer.Rate / 1000, 2 * cycle);
                Devices.Check(client.Initialize(0, Cable.Convert | Cable.EventDriven | Cable.NoPersist,
                    2L * lead * 10000000 / JitterBuffer.Rate, 0, format, IntPtr.Zero));
                uint size;
                Devices.Check(client.GetBufferSize(out size));
                Guid iid = typeof(IAudioRenderClient).GUID;
                Devices.Check(client.GetService(ref iid, out render));

                // Quando uma chamada começa, o Windows abaixa o volume dos outros sons ("atenuação"). A voz não pode abaixar junto.
                iid = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD");
                if (client.GetService(ref iid, out session) >= 0)
                {
                    var control = session as IAudioSessionControl2;
                    if (control != null) control.SetDuckingPreference(true);
                }

                stream = new CableStream(id, client, (IAudioRenderClient)render, Math.Min(lead, (int)size));
                Devices.Check(client.SetEventHandle(stream.wake.SafeWaitHandle.DangerousGetHandle()));
                return stream;
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally
            {
                Marshal.FreeHGlobal(format);
                if (session != null) Marshal.ReleaseComObject(session);
                if (stream == null)
                {
                    if (render != null) Marshal.ReleaseComObject(render);
                    if (client != null) Marshal.ReleaseComObject(client);
                }
            }
            if (stream != null) stream.Dispose();           // abriu, mas não aceitou o aviso de ritmo
            return null;
        }

        /// <summary>
        /// Espera o Windows pedir mais som e diz quantas amostras faltam para a fila voltar ao tamanho certo.
        /// Negativo quando a saída não responde mais.
        /// </summary>
        public int Wait()
        {
            if (started)
            {
                if (wake.WaitOne(200)) quiet = 0;
                else if (++quiet >= 5) return -1;               // um segundo sem o Windows pedir som
            }
            uint queued;
            if (client.GetCurrentPadding(out queued) < 0) return -1;
            if (started && queued == 0) Dry++;
            return Math.Max(0, lead - (int)queued);
        }

        /// <summary>Falso quando a saída não aceita mais som.</summary>
        public bool Write(float[] samples, int count)
        {
            IntPtr data;
            if (render.GetBuffer((uint)count, out data) < 0) return false;
            float* to = (float*)data;
            for (int i = 0; i < count; i++) to[2 * i] = to[2 * i + 1] = samples[i];        // a voz é mono; vai igual nos dois lados
            if (render.ReleaseBuffer((uint)count, 0) < 0) return false;
            if (!started) started = client.Start() >= 0;
            return started;
        }

        public void Dispose()
        {
            client.Stop();
            Marshal.ReleaseComObject(render);
            Marshal.ReleaseComObject(client);
            wake.Dispose();
        }
    }

    /// <summary>
    /// O cabo é um só para o PC inteiro, e pode haver um Alô aberto em cada usuário do Windows: só um fala por vez.
    /// Tudo acontece na mesma linha de execução, como o Windows exige para este tipo de trava.
    /// </summary>
    sealed class Turn : IDisposable
    {
        Mutex mutex;
        bool held;

        public bool Hold()
        {
            if (held) return true;
            try
            {
                if (mutex == null) mutex = new Mutex(false, @"Global\AloNoAr");
                held = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException) { held = true; }        // o outro Alô fechou sem avisar: a vez é deste
            catch (UnauthorizedAccessException) { }                 // a trava é de outro usuário
            catch (WaitHandleCannotBeOpenedException) { }
            catch (IOException) { }
            return held;
        }

        /// <summary>Solta a vez e fecha a trava: enquanto um usuário a mantém aberta, o Alô de outro usuário não consegue pegá-la.</summary>
        public void Release()
        {
            if (held) mutex.ReleaseMutex();
            held = false;
            if (mutex != null) mutex.Dispose();
            mutex = null;
        }

        public void Dispose() { Release(); }
    }

    /// <summary>Diz se algum programa está gravando de uma entrada de som agora.</summary>
    static class Listeners
    {
        public static bool Any(string capture)
        {
            object manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                // Uma lista nova a cada vez: a antiga não mostra quem abriu o microfone depois.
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
                    found = session.GetState(out state) >= 0 && state == 1;      // 1 = gravando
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
    }

    /// <summary>O botão de mudo do microfone no Windows, para o Alô avisar quando é ele que está calando a voz.</summary>
    sealed class MuteSwitch : IDisposable
    {
        public readonly string Id;
        readonly IAudioEndpointVolume volume;

        MuteSwitch(string id, IAudioEndpointVolume volume) { Id = id; this.volume = volume; }

        public static MuteSwitch Open(string id)
        {
            if (id == null) return null;
            try { return new MuteSwitch(id, (IAudioEndpointVolume)Devices.Activate(id, typeof(IAudioEndpointVolume).GUID)); }
            catch (COMException) { return null; }
            catch (InvalidCastException) { return null; }
        }

        /// <summary>Falso se o Windows não responde mais por aqui.</summary>
        public bool Read(out bool muted) { return volume.GetMute(out muted) >= 0; }

        public void Dispose() { Marshal.ReleaseComObject(volume); }
    }
}
