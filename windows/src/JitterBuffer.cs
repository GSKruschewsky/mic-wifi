using System;

namespace Alo
{
    /// <summary>
    /// Transforma pacotes que chegam em ritmo irregular em som contínuo:
    /// guarda uma pequena folga, disfarça pacotes perdidos e acerta aos poucos a diferença
    /// entre o relógio do celular e o da placa de som.
    /// </summary>
    sealed class JitterBuffer
    {
        public const int Rate = 48000, Frame = 480;     // 10 ms, mono
        const int Slots = 128;                          // 1,28 s
        const int Ms = Rate / 1000;
        const int MinTarget = 30 * Ms, StartTarget = 50 * Ms, MaxTarget = 160 * Ms;
        const int Burst = 120 * Ms;                     // atraso extra tolerado antes de pular para o presente
        const float RampStep = 1f / 240;                // entrada e saída de som em 5 ms

        readonly object gate = new object();
        readonly float[] ring = new float[Slots * Frame];
        readonly long[] tag = new long[Slots];          // qual quadro está em cada espaço
        readonly bool[] faked = new bool[Slots];

        bool started, filling;
        long head;               // quadro seguinte ao mais novo
        long prepared;           // último quadro já conferido pela leitura
        double pos;              // posição de leitura, em amostras
        double average;          // folga média
        int target = StartTarget;
        int sinceUnderrun, waited;
        bool jump;
        float gain, last;
        float level;
        long lastPush;

        public JitterBuffer() { Clear(); }

        public long LastPush { get { lock (gate) return lastPush; } }

        public int TargetMs { get { lock (gate) return target / Ms; } }

        public double BufferedMs { get { lock (gate) return started ? (head * Frame - pos) / Ms : 0; } }

        /// <summary>Volume da voz de 0 a 1, para a animação.</summary>
        public float Level { get { lock (gate) return Clock.Ms - lastPush > 200 ? 0 : level; } }

        public void Reset() { lock (gate) Clear(); }

        /// <summary>A pessoa está no mudo: a falta de som agora não é culpa do Wi-Fi e não aumenta a folga.</summary>
        public void Pause() { lock (gate) waited = Rate; }

        void Clear()
        {
            started = false;
            filling = true;
            jump = false;
            gain = 0;
            for (int i = 0; i < Slots; i++) tag[i] = -1;
        }

        /// <summary>Guarda um quadro PCM de 16 bits (little-endian) que começa em <paramref name="at"/>.</summary>
        public void Push(uint seq, byte[] data, int at)
        {
            lock (gate)
            {
                long f = seq;
                if (started && (f >= head + 50 || f < head - 50)) Clear();
                if (!started)
                {
                    started = true;
                    head = f;
                    prepared = f - 1;
                    pos = f * (double)Frame;
                    waited = Rate;                      // começo não conta como falha da rede
                }
                lastPush = Clock.Ms;

                int slot = (int)(f % Slots), start = slot * Frame;
                if (f <= prepared) return;              // chegou tarde: esse trecho já tocou
                double sum = 0;
                for (int i = 0; i < Frame; i++)
                {
                    short v = (short)(data[at + 2 * i] | data[at + 2 * i + 1] << 8);
                    float s = v / 32768f;
                    ring[start + i] = s;
                    sum += s * s;
                }
                tag[slot] = f;
                faked[slot] = false;
                if (f + 1 > head) head = f + 1;

                double db = 10 * Math.Log10(sum / Frame + 1e-10);
                float now = (float)Math.Max(0, Math.Min(1, (db + 52) / 40));
                level = now > level ? now : level + (now - level) * 0.2f;

                // Ninguém está lendo (saída de som fechada): descarta o que ficou velho.
                if (head * Frame - pos > (Slots - 8) * Frame) MoveTo(head * Frame - target);
            }
        }

        public void Read(float[] output, int count)
        {
            lock (gate)
            {
                if (started && !filling)
                {
                    double have = head * Frame - pos;
                    average += (have - average) * 0.02;
                    if (have > target + Burst) jump = true;
                    sinceUnderrun += count;
                    if (sinceUnderrun > 15 * Rate && target > MinTarget)
                    {
                        sinceUnderrun = 0;
                        target -= 5 * Ms;
                    }
                }
                double speed = 1 + Math.Max(-0.005, Math.Min(0.005, (average - target) / Rate * 0.2));
                for (int i = 0; i < count; i++) output[i] = Next(speed);
            }
        }

        float Next(double speed)
        {
            if (filling)
            {
                waited++;
                if (!started || head * Frame - pos < target) return Fade();
                filling = false;
                gain = 0;
                average = head * Frame - pos;
                // Pausa curta = a folga era pequena para este Wi-Fi. Pausa longa = microfone desligado.
                if (waited < Rate) target = Math.Min(MaxTarget, target + 15 * Ms);
                sinceUnderrun = 0;
            }

            long p = (long)pos;
            if (!Prepare((p + 2) / Frame))
            {
                filling = true;
                waited = 0;
                return Fade();
            }

            // Interpolação cúbica: permite andar um tiquinho mais rápido ou devagar sem chiado.
            float a = At(p - 1), b = At(p), c = At(p + 1), d = At(p + 2);
            float t = (float)(pos - p);
            float s = b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
            pos += speed;

            if (jump)
            {
                gain -= 2 * RampStep;
                if (gain <= 0)
                {
                    gain = 0;
                    jump = false;
                    MoveTo(head * Frame - target);
                }
            }
            else if (gain < 1) gain = Math.Min(1, gain + RampStep);

            last = s * gain;
            return last;
        }

        /// <summary>Faltou som: some sem estalo, até o silêncio de verdade.</summary>
        float Fade()
        {
            last *= 0.985f;
            if (Math.Abs(last) < 1e-6f) last = 0;
            return last;
        }

        float At(long p)
        {
            long f = p / Frame;
            int slot = (int)(f % Slots);
            return p >= 0 && tag[slot] == f ? ring[slot * Frame + (int)(p % Frame)] : 0;
        }

        /// <summary>Garante que tudo até o quadro pedido existe, disfarçando os que se perderam.</summary>
        bool Prepare(long frame)
        {
            while (prepared < frame)
            {
                long f = prepared + 1;
                if (f >= head) return false;
                int slot = (int)(f % Slots), start = slot * Frame;
                int before = (int)((f + Slots - 1) % Slots);
                bool hasBefore = tag[before] == f - 1;

                if (tag[slot] != f)
                {
                    // Repete o trecho anterior de trás para frente, sumindo: emenda sem estalo.
                    bool repeat = hasBefore && !faked[before];
                    for (int i = 0; i < Frame; i++)
                        ring[start + i] = repeat ? ring[before * Frame + Frame - 1 - i] * (1 - (i + 1f) / Frame) : 0;
                    tag[slot] = f;
                    faked[slot] = true;
                }
                else if (hasBefore && faked[before])
                {
                    for (int i = 0; i < 120; i++) ring[start + i] *= i / 120f;
                }
                prepared = f;
            }
            return true;
        }

        void MoveTo(double position)
        {
            pos = Math.Max(position, 0);
            prepared = Math.Max(prepared, (long)pos / Frame - 1);
            average = target;
        }
    }
}
