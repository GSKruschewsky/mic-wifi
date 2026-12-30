using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Alo
{
    /// <summary>
    /// Fala um tom de 1 kHz pelo caminho do app (JitterBuffer, MicOut, componente do Windows) e grava do outro lado,
    /// como o Discord faria. Nada toca na caixa de som e nada é salvo.
    /// Uso: MicTest folga-ms segundos modo [lixo]     modo: 0 normal, 1 comunicação, 2 bruto, 3 comunicação + bruto
    /// Ou: MicTest troca     um programa entra e sai enquanto outro escuta.
    /// Ou: MicTest mudo      o botão de mudo do Windows.
    /// Ou: MicTest ouvir segundos     só escuta quem estiver falando pelo Alô e lista os silêncios no meio.
    /// "lixo" força o coletor de memória, como uma tela animada faz.
    /// </summary>
    static class MicTest
    {
        const double Tone = 2 * Math.PI * 1000 / 48000;

        [MTAThread]
        static int Main(string[] a)
        {
            if (a[0] == "ouvir") return Listen(int.Parse(a[1]));
            string id = MicSetup.Find();
            if (id == null) { Console.WriteLine("o microfone do Alô não existe neste PC"); return 1; }

            bool done = false;
            var buffer = new JitterBuffer();
            var feeder = new Thread(delegate()
            {
                var data = new byte[960];
                long t0 = Clock.Ms;
                for (uint f = 0; !done; f++)
                {
                    while (Clock.Ms - t0 < f * 10) Thread.Sleep(1);
                    for (int i = 0; i < 480; i++)
                    {
                        short v = (short)(8192 * Math.Sin(Tone * ((f * 480L + i) % 48000)));
                        data[2 * i] = (byte)v; data[2 * i + 1] = (byte)(v >> 8);
                    }
                    buffer.Push(f, data, 0);
                }
            });
            feeder.IsBackground = true;
            feeder.Priority = ThreadPriority.AboveNormal;
            if (a[0] != "troca" && a[0] != "mudo") MicOut.LeadMs = int.Parse(a[0]);
            using (var mic = new MicOut(buffer))
            {
                mic.Endpoint = id;
                mic.Active = true;
                feeder.Start();
                Thread.Sleep(700);                      // a voz já vinha quando o programa abre o microfone
                int bad = a[0] == "troca" ? Swap(id) : a[0] == "mudo" ? Mute(id)
                    : Check("modo " + a[2] + (a.Length > 3 ? " + lixo" : ""), Record(id, int.Parse(a[1]), int.Parse(a[2]), a.Length > 3));
                done = true;
                feeder.Join();
                Console.WriteLine("   folga da rede: " + buffer.TargetMs + " ms (30 a 50 = nada atrasou na origem)");
                return bad;
            }
        }

        /// <summary>Confere se o tom chegou inteiro, sem emenda nem buraco.</summary>
        static int Check(string what, List<float> heard)
        {
            int first = heard.FindIndex(x => Math.Abs(x) > 0.2f);
            if (first < 0) { Console.WriteLine(what + ": SILÊNCIO"); return 1; }
            int from = first + 9600, runs = 0, lastWrong = -10000;      // 200 ms para assentar
            double c = 2 * Math.Cos(Tone);
            for (int i = from; i + 2 < heard.Count; i++)
                if (Math.Abs(heard[i + 2] - (c * heard[i + 1] - heard[i])) > 0.01)
                {
                    if (i - lastWrong > 480) runs++;
                    lastWrong = i;
                }
            Console.WriteLine("{0}: voz depois de {1:0} ms, pico {2:0.000} (enviado 0,250), falhas {3} em {4:0.0} s",
                what, first / 48.0, heard.Skip(from).Max(x => Math.Abs(x)), runs, (heard.Count - from) / 48000.0);
            return runs == 0 ? 0 : 1;
        }

        /// <summary>Um programa abre e fecha o microfone várias vezes enquanto outro escuta; depois sai quem abriu primeiro.</summary>
        static int Swap(string id)
        {
            List<float> second = null;
            var first = new Thread(() => { for (int i = 0; i < 5; i++) { Record(id, 0.5, i % 4, false); Thread.Sleep(40); } });
            var stays = new Thread(() => second = Record(id, 5, 3, false));
            first.Start();
            Thread.Sleep(300);
            stays.Start();
            first.Join();
            stays.Join();
            return Check("um entra e sai, outro fica", second) + Check("logo depois de todos saírem", Record(id, 1.5, 0, false));
        }

        /// <summary>O botão de mudo do microfone no Windows tem que calar a voz. No fim ele volta a ser como estava.</summary>
        static int Mute(string id)
        {
            var volume = (IAudioEndpointVolume)Devices.Activate(id, typeof(IAudioEndpointVolume).GUID);
            bool before;
            Devices.Check(volume.GetMute(out before));
            try
            {
                Devices.Check(volume.SetMute(true, IntPtr.Zero));
                Thread.Sleep(600);
                float peak = Record(id, 1.5, 3, false).Max(x => Math.Abs(x));
                Console.WriteLine("mudo no Windows: pico " + peak + (peak == 0 ? " (certo)" : " VAZOU"));
                Devices.Check(volume.SetMute(false, IntPtr.Zero));
                Thread.Sleep(600);
                return (peak == 0 ? 0 : 1) + Check("mudo desligado", Record(id, 1.5, 3, false));
            }
            finally { volume.SetMute(before, IntPtr.Zero); }
        }

        static int Listen(int seconds)
        {
            string id = MicSetup.Find();
            if (id == null) { Console.WriteLine("o microfone do Alô não existe neste PC"); return 1; }
            List<float> heard = Record(id, seconds, 3, false);
            int first = -1, last = 0;
            float peak = 0;
            var gaps = new List<string>();
            for (int i = 0; i < heard.Count; i++)
            {
                float v = Math.Abs(heard[i]);
                if (v < 0.0002f) continue;
                if (first < 0) first = i;
                else if (i - last > 45 * 48) gaps.Add(string.Format("{0:0.00} s: {1:0} ms", last / 48000.0, (i - last) / 48.0));
                last = i;
                peak = Math.Max(peak, v);
            }
            if (first < 0) { Console.WriteLine("SILÊNCIO em " + seconds + " s"); return 1; }
            Console.WriteLine("som de {0:0.00} s até {1:0.00} s, pico {2:0.00000}", first / 48000.0, last / 48000.0, peak);
            Console.WriteLine("silêncios no meio: " + (gaps.Count == 0 ? "nenhum" : string.Join("; ", gaps)));
            return 0;
        }

        static List<float> Record(string id, double seconds, int mode, bool garbage)
        {
            var client = (IAudioClient2)Devices.Activate(id, typeof(IAudioClient2).GUID);
            IntPtr p = Marshal.AllocHGlobal(16), format = Marshal.AllocHGlobal(18);
            Marshal.WriteInt32(p, 0, 16);
            Marshal.WriteInt32(p, 4, 0);
            Marshal.WriteInt32(p, 8, (mode & 1) != 0 ? 3 : 0);       // comunicação
            Marshal.WriteInt32(p, 12, (mode & 2) != 0 ? 1 : 0);      // bruto
            Devices.Check(client.SetClientProperties(p));
            Marshal.WriteInt16(format, 0, 3); Marshal.WriteInt16(format, 2, 1);
            Marshal.WriteInt32(format, 4, 48000); Marshal.WriteInt32(format, 8, 192000);
            Marshal.WriteInt16(format, 12, 4); Marshal.WriteInt16(format, 14, 32); Marshal.WriteInt16(format, 16, 0);
            Devices.Check(client.Initialize(0, 0x88000000, 5000000, 0, format, IntPtr.Zero));
            Guid iid = typeof(IAudioCaptureClient).GUID;
            object service;
            Devices.Check(client.GetService(ref iid, out service));
            var capture = (IAudioCaptureClient)service;
            Devices.Check(client.Start());

            var heard = new List<float>((int)(48000 * (seconds + 1)));
            object keep = null;
            for (long end = Clock.Ms + (long)(seconds * 1000); Clock.Ms < end; )
            {
                if (garbage) for (int i = 0; i < 3000; i++) keep = new object[] { i % 50 != 0 ? keep : null, new byte[200] };
                Thread.Sleep(10);
                uint frames;
                while (capture.GetNextPacketSize(out frames) >= 0 && frames > 0)
                {
                    IntPtr data; uint flags;
                    Devices.Check(capture.GetBuffer(out data, out frames, out flags, IntPtr.Zero, IntPtr.Zero));
                    var block = new float[frames];
                    if ((flags & 2) == 0) Marshal.Copy(data, block, 0, (int)frames);
                    heard.AddRange(block);
                    Devices.Check(capture.ReleaseBuffer(frames));
                }
            }
            client.Stop();
            return heard;
        }
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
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
