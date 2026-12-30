using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;

namespace Alo
{
    /// <summary>
    /// A memória que o Alô divide com o componente do microfone (microfone/AloMic.cpp).
    /// É um anel de amostras de 48 kHz: daqui só se escreve a voz; quem marca o ritmo é a placa de som.
    /// </summary>
    sealed unsafe class SharedMic : IDisposable
    {
        const uint Magic = 0x4D4F4C41, Version = 1;
        const int Capacity = 16384;
        static readonly long Me = System.Diagnostics.Process.GetCurrentProcess().Id;

        readonly MemoryMappedFile file;
        readonly MemoryMappedViewAccessor view;
        readonly EventWaitHandle tick;
        readonly byte* at;

        SharedMic(MemoryMappedFile file, EventWaitHandle tick)
        {
            this.file = file;
            this.tick = tick;
            view = file.CreateViewAccessor(0, 64 + Capacity * 4, MemoryMappedFileAccess.ReadWrite);
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref at);
        }

        /// <summary>Nulo enquanto nenhum programa usou o microfone desde que o PC ligou: é o Windows que cria a memória.</summary>
        public static SharedMic Open()
        {
            MemoryMappedFile file = null;
            EventWaitHandle tick = null;
            SharedMic mic = null;
            try
            {
                file = MemoryMappedFile.OpenExisting(@"Global\AloMicrofone", MemoryMappedFileRights.ReadWrite);
                tick = EventWaitHandle.OpenExisting(@"Global\AloMicrofoneRitmo", EventWaitHandleRights.Synchronize);
                mic = new SharedMic(file, tick);
                if (*(uint*)mic.at == Magic && *(uint*)(mic.at + 4) == Version && *(uint*)(mic.at + 8) == Capacity) return mic;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (WaitHandleCannotBeOpenedException) { }
            if (mic != null) mic.Dispose();
            else
            {
                if (tick != null) tick.Dispose();
                if (file != null) file.Dispose();
            }
            return null;
        }

        /// <summary>Quanto ainda há para ouvir, em amostras.</summary>
        public long Waiting { get { return Volatile.Read(ref *(long*)(at + 16)) - Volatile.Read(ref *(long*)(at + 24)); } }

        /// <summary>Algum programa está ouvindo o microfone agora.</summary>
        public bool InUse { get { return GetTickCount64() - Volatile.Read(ref *(long*)(at + 40)) < 200; } }

        /// <summary>As contas batem. Se algo estragar a memória, o componente acerta no bloco seguinte.</summary>
        public bool Sane { get { long n = Waiting; return n >= 0 && n <= Capacity; } }

        /// <summary>
        /// A memória é do PC inteiro, e pode haver um Alô aberto em cada usuário do Windows: só um escreve por vez.
        /// Verdadeiro se é a vez deste; precisa ser chamado sempre, porque também é o sinal de vida do app.
        /// </summary>
        public bool Hold()
        {
            long now = GetTickCount64(), seen = Volatile.Read(ref *(long*)(at + 48));
            if (seen != Me)
            {
                if (seen != 0 && now - Volatile.Read(ref *(long*)(at + 32)) < 500) return false;
                if (Interlocked.CompareExchange(ref *(long*)(at + 48), Me, seen) != seen) return false;
            }
            Volatile.Write(ref *(long*)(at + 32), now);
            return true;
        }

        public void Release()
        {
            if (Volatile.Read(ref *(long*)(at + 48)) != Me) return;
            Volatile.Write(ref *(long*)(at + 32), 0);
            Interlocked.CompareExchange(ref *(long*)(at + 48), 0, Me);
        }

        public void Write(float[] samples, int count)
        {
            float* ring = (float*)(at + 64);
            long from = *(long*)(at + 16);
            for (int i = 0; i < count; i++) ring[(from + i) & (Capacity - 1)] = samples[i];
            Volatile.Write(ref *(long*)(at + 16), from + count);        // só agora as amostras passam a valer
        }

        public void WaitTick(int ms) { tick.WaitOne(ms); }

        public void Dispose()
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            tick.Dispose();
            file.Dispose();
        }

        [DllImport("kernel32.dll")]
        static extern long GetTickCount64();
    }

    /// <summary>Leva a voz do JitterBuffer para o microfone "Alô" do Windows.</summary>
    sealed class MicOut : IDisposable
    {
        const int Block = 240;                                          // 5 ms

        /// <summary>Folga entre o app e a placa de som, em ms. Medida com testes/MicTest.cs.</summary>
        internal static int LeadMs = 30;

        readonly JitterBuffer source;
        readonly Thread thread;
        readonly float[] block = new float[Block];
        volatile bool closed, active, inUse, muted, taken, silent;
        volatile string endpoint;

        public MicOut(JitterBuffer source)
        {
            this.source = source;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "alo-microfone";
            thread.Priority = ThreadPriority.Highest;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        /// <summary>Qual entrada do Windows é o microfone do Alô (nulo se ainda não existe).</summary>
        public string Endpoint { get { return endpoint; } set { endpoint = value; } }

        /// <summary>Há celular conectado. Sem ele o app não ocupa o microfone, que fica mudo.</summary>
        public bool Active { set { active = value; } }

        /// <summary>Mudo pelo botão do Alô: cala na hora, sem esperar o celular.</summary>
        public bool Silent { set { silent = value; } }

        /// <summary>Outro usuário deste PC está com o Alô aberto e conectado.</summary>
        public bool Taken { get { return taken; } }

        /// <summary>Discord, jogo ou outro programa está com o microfone aberto.</summary>
        public bool InUse { get { return inUse; } }

        /// <summary>A pessoa silenciou o microfone no Windows.</summary>
        public bool Muted { get { return muted; } }

        void Run()
        {
            uint index = 0;
            IntPtr task = AvSetMmThreadCharacteristics("Pro Audio", ref index);
            SharedMic mic = null;
            MuteSwitch mute = null;
            long discarded = Clock.Ms, nextOpen = 0, nextMute = 0;
            try
            {
                while (!closed)
                {
                    long now = Clock.Ms;
                    if (mic == null && now >= nextOpen)
                    {
                        mic = SharedMic.Open();
                        nextOpen = now + 100;
                    }
                    if (now >= nextMute)
                    {
                        nextMute = now + 250;
                        string id = endpoint;
                        if (mute == null || mute.Id != id)
                        {
                            if (mute != null) mute.Dispose();
                            mute = MuteSwitch.Open(id);
                        }
                        bool on;
                        if (mute == null) { if (id == null) muted = false; }
                        else if (mute.Read(out on)) muted = on;
                        else { mute.Dispose(); mute = null; }       // o som do Windows reiniciou: abre de novo e, até lá, vale o último estado
                    }

                    bool mine = false;
                    if (mic != null)
                    {
                        inUse = mic.InUse;
                        if (active) mine = mic.Hold(); else mic.Release();
                        taken = active && !mine;
                    }
                    if (mine && inUse)
                    {
                        int lead = LeadMs * JitterBuffer.Rate / 1000;
                        for (int i = lead / Block + 1; i > 0 && mic.Sane && mic.Waiting < lead; i--)
                        {
                            source.Read(block, Block);
                            if (muted || silent) Array.Clear(block, 0, Block);
                            mic.Write(block, Block);
                        }
                        discarded = now;
                        mic.WaitTick(20);
                    }
                    else
                    {
                        // Ninguém ouvindo: a voz segue sendo descartada no ritmo certo, para começar sempre do presente.
                        discarded = Math.Max(discarded, now - 1500);      // o PC pode ter dormido horas; o buffer guarda no máximo 1,28 s
                        for (; discarded + 5 <= now; discarded += 5) source.Read(block, Block);
                        if (mic != null) mic.WaitTick(15); else Thread.Sleep(15);
                    }
                }
            }
            finally
            {
                if (mic != null) { mic.Release(); mic.Dispose(); }
                if (mute != null) mute.Dispose();
                if (task != IntPtr.Zero) AvRevertMmThreadCharacteristics(task);
            }
        }

        public void Dispose()
        {
            closed = true;
            thread.Join(1000);
        }

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
        [DllImport("avrt.dll")]
        static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    }

    /// <summary>
    /// O botão de mudo do microfone no Windows. Na placa ele cala só o conector, que o Alô nem usa;
    /// então quem precisa obedecer é o app.
    /// </summary>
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
