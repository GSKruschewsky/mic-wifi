using System;
using System.Collections.Generic;

namespace Alo
{
    /// <summary>Exercita o JitterBuffer em tempo simulado: perda, atraso, relógios diferentes e pausas.</summary>
    static class BufferTest
    {
        static bool ok = true;

        static int Main()
        {
            Run("rede perfeita", 0, 0, 0, 40, 0, 1.0, 45);
            Run("Wi-Fi comum", 0.005, 15, 0, 120, 1, 1.5, 70);
            Run("Wi-Fi ruim", 0.03, 45, 0, 120, 10, 3.0, 110);
            Run("celular 200 ppm rapido", 0, 5, 200e-6, 600, 0, 1.0, 60);
            Run("celular 200 ppm lento", 0, 5, -200e-6, 600, 0, 1.0, 60);
            Burst();
            Restart();
            Mutes();
            Console.WriteLine(ok ? "TODOS OK" : "HOUVE FALHA");
            return ok ? 0 : 1;
        }

        static void Expect(bool good, string what) { if (!good) { ok = false; Console.WriteLine("   FALHA: " + what); } }

        static byte[] Tone(long frame)
        {
            var b = new byte[960];
            for (int i = 0; i < 480; i++)
            {
                short v = (short)(10000 * Math.Sin(2 * Math.PI * 440 * (frame * 480 + i) / 48000.0));
                b[2 * i] = (byte)v; b[2 * i + 1] = (byte)(v >> 8);
            }
            return b;
        }

        /// <summary>Um salto maior que isto entre amostras vizinhas é um estalo audível (o tom sozinho dá 0,018).</summary>
        const double Click = 0.03;

        static void Run(string name, double loss, double jitterMs, double drift, int seconds, int maxDry, double maxSilencePercent, double maxDelay)
        {
            var random = new Random(7);
            var buffer = new JitterBuffer();
            var queue = new SortedList<double, long>();
            for (long f = 0; f < seconds * 100L; f++)
            {
                if (random.NextDouble() < loss) continue;
                double at = f * 10.0 / (1 + drift) + 10 + random.NextDouble() * jitterMs + f * 1e-9;
                if (jitterMs > 0 && random.NextDouble() < 0.002) at += jitterMs * 1.5;
                while (queue.ContainsKey(at)) at += 1e-7;
                queue.Add(at, f);
            }
            var o = new float[480];
            double previous = 0, delay = 0; int next = 0, clicks = 0, quiet = 0, samples = 0, dry = 0, blocks = 0; bool wasQuiet = false;
            for (double t = 0; t < seconds * 1000 - 100; t += 10)
            {
                while (next < queue.Count && queue.Keys[next] <= t) { buffer.Push((uint)queue.Values[next], Tone(queue.Values[next]), 0); next++; }
                buffer.Read(o, 480);
                double peak = 0;
                foreach (float s in o)
                {
                    if (Math.Abs(s - previous) > Click) clicks++;
                    previous = s;
                    peak = Math.Max(peak, Math.Abs(s));
                }
                if (t < 1000) continue;
                bool isQuiet = peak < 0.05;
                if (isQuiet) quiet++;
                if (isQuiet && !wasQuiet) dry++;
                wasQuiet = isQuiet;
                samples++; delay += buffer.BufferedMs; blocks++;
            }
            double silence = 100.0 * quiet / samples; delay /= blocks;
            Console.WriteLine("{0,-24} estalos={1} silencios={2} ({3:0.00}%) folga media={4:0} ms alvo={5} ms", name, clicks, dry, silence, delay, buffer.TargetMs);
            Expect(clicks == 0, "estalos");
            Expect(dry <= maxDry, "silêncios demais");
            Expect(silence <= maxSilencePercent, "tempo mudo demais");
            Expect(delay <= maxDelay, "atraso demais");
        }

        /// <summary>O Wi-Fi trava 400 ms e entrega tudo de uma vez: o atraso extra tem que sumir logo.</summary>
        static void Burst()
        {
            var buffer = new JitterBuffer();
            var o = new float[480];
            double previous = 0; int clicks = 0; long f = 0;
            for (int t = 0; t < 1000; t++)
            {
                bool stuck = t >= 300 && t < 340;
                while (!stuck && f <= t) { buffer.Push((uint)f, Tone(f), 0); f++; }
                buffer.Read(o, 480);
                foreach (float s in o) { if (Math.Abs(s - previous) > Click) clicks++; previous = s; }
                if (t == 400) Expect(buffer.BufferedMs < buffer.TargetMs + 125, "atraso não recuperou: " + buffer.BufferedMs);
            }
            Console.WriteLine("{0,-24} estalos={1} folga final={2:0} ms alvo={3} ms", "travada de 400 ms", clicks, buffer.BufferedMs, buffer.TargetMs);
            Expect(clicks == 0, "estalos");
            Expect(buffer.BufferedMs < 130, "atraso final alto");
        }

        /// <summary>Dez mudos de 0,7 s, um atrás do outro: a voz não pode ir ficando atrasada.</summary>
        static void Mutes()
        {
            var buffer = new JitterBuffer();
            var o = new float[480];
            int before = 0; long f = 0;
            for (int t = 0; t < 2000; t++)
            {
                bool muted = t >= 200 && t % 170 < 70;
                if (t == 199) before = buffer.TargetMs;
                if (!muted) buffer.Push((uint)f, Tone(f++), 0);
                else if (t % 10 == 0) buffer.Pause();       // como a janela faz, a cada 100 ms
                buffer.Read(o, 480);
            }
            Console.WriteLine("{0,-24} alvo antes={1} ms, depois={2} ms, folga final={3:0} ms", "dez mudos curtos", before, buffer.TargetMs, buffer.BufferedMs);
            Expect(buffer.TargetMs <= before, "o mudo aumentou o atraso");
            Expect(buffer.BufferedMs < before + 20, "voz atrasada depois do mudo");
        }

        /// <summary>App do celular reaberto: a numeração volta ao zero e o som tem que continuar.</summary>
        static void Restart()
        {
            var buffer = new JitterBuffer();
            var o = new float[480];
            float peak = 0;
            for (long f = 5000; f < 5100; f++) { buffer.Push((uint)f, Tone(f), 0); buffer.Read(o, 480); }
            for (long f = 0; f < 30; f++) { buffer.Push((uint)f, Tone(f), 0); buffer.Read(o, 480); }
            foreach (float s in o) peak = Math.Max(peak, Math.Abs(s));
            Console.WriteLine("{0,-24} pico={1:0.00}", "app reaberto", peak);
            Expect(peak > 0.25, "mudo depois de reabrir");
        }
    }
}
