using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Alo
{
    /// <summary>
    /// O mudo e os ajustes (volume e redução de ruído) nos dois lados: o Link.cs do PC conversa com o Link.java do
    /// celular por uma rede ruim, que perde e atrasa pacotes. Nada sai deste computador e o microfone não é usado.
    /// Compilar e rodar: testes/mudo.sh
    /// </summary>
    static class MudoTest
    {
        static Random Chance = new Random(7);
        static volatile bool bad, old, cut;         // rede ruim; celular com o Alô 1.1; sem rede nenhuma
        static volatile bool older;                 // celular com o Alô 1.3.1: tem o mudo, não tem os ajustes
        static volatile string phone = "", adjust = "ajuste v10 r0";
        static int audio, failures;
        static Process java;
        static Link link;

        static int Main(string[] args)
        {
            if (args.Length > 1) Chance = new Random(int.Parse(args[1]));
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var info = new ProcessStartInfo(args[0], "-cp build/classes app.alo.CelularMudo");
            info.UseShellExecute = false;
            info.RedirectStandardInput = info.RedirectStandardOutput = true;
            java = Process.Start(info);
            java.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("ajuste ")) adjust = e.Data; else phone = e.Data;
            };
            java.BeginOutputReadLine();
            Until("celular de teste abriu", 8000, () => phone == "pronto");
            StartNetwork();

            var id = new byte[16];
            Chance.NextBytes(id);
            link = new Link(id, "PC de teste", IPAddress.Loopback, delegate { Interlocked.Increment(ref audio); });
            Until("conectou", 5000, () => link.Current == LinkState.Connected);
            Order("ligar");
            Until("microfone ligado", 3000, () => link.MicOn && link.Live && !link.Muted);

            foreach (bool worse in new[] { false, true })
            {
                bad = worse;
                Console.WriteLine(worse ? "-- rede ruim" : "-- rede boa");
                Pc(true); Agree("mudo pelo PC", true);
                Quiet("nenhuma voz sai do celular no mudo");
                Order("falar"); Agree("volta pelo celular", false);
                Order("mudo"); Agree("mudo pelo celular", true);
                Pc(false);
                if (!worse) Steady("a tela do PC não pisca ao voltar a falar");
                Agree("volta pelo PC", false);
                for (int i = 0; i < 9; i++) { Pc(i % 2 == 0); Thread.Sleep(Chance.Next(30)); }
                Agree("nove toques rápidos no atalho", true);
                Order("desligar");
                Until("desligou no mudo", 4000, () => !link.MicOn && !link.Muted);
                Order("ligar"); Until("religou", 4000, () => link.MicOn); Agree("religar começa falando", false);
            }
            int wrong = 0;
            bool on = false;
            for (int i = 0; i < 40; i++)
            {
                on = !on;
                bool here = Chance.Next(2) == 0;
                if (here) Pc(on); else Order(on ? "mudo" : "falar");
                if (!Wait(4000, () => link.Muted == on && phone == (on ? "mudo" : "falando")))
                {
                    wrong++;
                    Console.WriteLine("       troca " + i + (here ? " pelo PC" : " pelo celular") + ": era para " + (on ? "calar" : "falar") + ", PC=" + link.Muted + " celular=" + phone);
                }
                if (Chance.Next(2) == 0) Thread.Sleep(Chance.Next(120));    // às vezes com avisos antigos ainda no caminho
            }
            Check("quarenta trocas seguidas, sorteadas entre os dois lados", wrong == 0);

            bad = false;
            Console.WriteLine("-- a rede cai");
            Pc(false); Agree("falando antes da queda", false);
            cut = true;
            Pc(true); Pc(false);                    // este "voltar a falar" nunca chega ao celular...
            Order("mudo");                          // ...e depois dele a pessoa se cala no celular
            Until("o PC percebeu a queda", 6000, () => link.Current == LinkState.Searching);
            cut = false;
            Until("reconectou", 8000, () => link.MicOn);
            Agree("pedido antigo do PC não tira o mudo", true);
            Pc(false); Agree("e um pedido novo tira", false);

            cut = true;
            Pc(true);                               // este nem chega antes da queda, mas a pessoa pediu para calar
            Until("o PC percebeu outra queda", 6000, () => link.Current == LinkState.Searching);
            cut = false;
            Until("reconectou de novo", 8000, () => link.MicOn);
            Agree("pedido de calar sobrevive à queda", true);
            Pc(false); Agree("voltou a falar", false);

            Adjustments();

            old = true;
            Thread.Sleep(1300);
            Pc(true);
            Thread.Sleep(2500);
            Check("celular com Alô 1.1: o PC cala sozinho e continua mudo", link.Muted && phone == "falando");
            Pc(false);
            Check("celular com Alô 1.1: volta", !link.Muted && link.Live);
            Check("celular com Alô 1.1: o PC não oferece os ajustes", !link.CanAdjust);

            link.Dispose();
            java.StandardInput.Close();
            if (!java.WaitForExit(3000)) java.Kill();
            Console.WriteLine(failures == 0 ? "TODOS OK" : failures + " FALHA(S)");
            return failures;
        }

        /// <summary>Volume e redução de ruído: valem no celular, e as duas telas mostram o mesmo, mexendo de qualquer lado.</summary>
        static void Adjustments()
        {
            bad = false;
            Console.WriteLine("-- ajustes");
            Check("o celular conta os ajustes dele ao conectar", link.CanAdjust && link.Volume == 10 && !link.Noise);
            foreach (bool worse in new[] { false, true })
            {
                bad = worse;
                Console.WriteLine(worse ? "-- ajustes, rede ruim" : "-- ajustes, rede boa");
                link.Volume = 25;
                Check("o PC mostra o volume novo na hora", link.Volume == 25);
                Same("volume pelo PC", 25, false);
                link.Noise = true; Same("redução de ruído pelo PC", 25, true);
                Order("volume 40"); Same("volume pelo celular", 40, true);
                Order("ruido 0"); Same("redução de ruído pelo celular", 40, false);
                for (int v = 10; v <= 50; v++) { link.Volume = v; Thread.Sleep(Chance.Next(8)); }
                Same("arrastar o volume no PC termina no último valor", 50, false);
                for (int v = 50; v >= 12; v--) { Order("volume " + v); Thread.Sleep(Chance.Next(8)); }
                Same("arrastar o volume no celular termina no último valor", 12, false);
                link.Volume = 30; link.Noise = true;        // os dois quase juntos, em pedidos diferentes
                Same("volume e ruído pedidos em seguida", 30, true);
                link.Volume = 200; Same("volume além do máximo fica no máximo", 50, true);
                link.Volume = 0; Same("e abaixo do normal fica no normal", 10, true);
                link.Noise = false; Same("tudo de volta ao normal", 10, false);
            }
            int wrong = 0, volume = 10;
            bool noise = false;
            for (int i = 0; i < 40; i++)
            {
                bool here = Chance.Next(2) == 0, which = Chance.Next(2) == 0;
                if (which) volume = 10 + Chance.Next(41); else noise = !noise;
                if (here) { if (which) link.Volume = volume; else link.Noise = noise; }
                else Order(which ? "volume " + volume : "ruido " + (noise ? 1 : 0));
                int v = volume; bool n = noise;
                if (!Wait(4000, () => link.Volume == v && link.Noise == n && adjust == Line(v, n)))
                {
                    wrong++;
                    Console.WriteLine("       troca " + i + (here ? " pelo PC" : " pelo celular") + ": era para " + Line(v, n) + ", PC=v" + link.Volume + " r" + link.Noise + " celular=" + adjust);
                }
                if (Chance.Next(2) == 0) Thread.Sleep(Chance.Next(120));
            }
            Check("quarenta ajustes seguidos, sorteados entre os dois lados", wrong == 0);

            // Os dois lados mexem ao mesmo tempo em coisas diferentes: nenhum desfaz o do outro. Muitas vezes, porque
            // o desencontro só acontece quando os dois caem no mesmo instante.
            bad = false;
            int undone = 0;
            for (int i = 0; i < 150; i++)
            {
                bool pcVolume = i % 2 == 0, pcFirst = i / 2 % 2 == 0;
                volume = 10 + (volume - 10 + 1 + Chance.Next(40)) % 41;         // sempre diferente do de antes
                noise = !noise;
                string order = pcVolume ? "ruido " + (noise ? 1 : 0) : "volume " + volume;
                if (!pcFirst) Order(order);
                if (pcVolume) link.Volume = volume; else link.Noise = noise;
                if (pcFirst) Order(order);
                int v = volume; bool n = noise;
                if (Wait(2000, () => link.Volume == v && link.Noise == n && adjust == Line(v, n))) continue;
                undone++;
                Console.WriteLine("       vez " + i + ": era para " + Line(v, n) + ", PC=v" + link.Volume + " r" + link.Noise + " celular=" + adjust);
                volume = link.Volume; noise = link.Noise;
            }
            Check("PC mexe numa coisa e o celular na outra, juntos, 150 vezes: ninguém desfaz o do outro", undone == 0);
            link.Volume = 20; Order("ruido " + (noise ? 0 : 1));
            Same("e os dois terminam iguais", 20, !noise);
            noise = !noise;

            Console.WriteLine("-- a rede cai no meio de um ajuste");
            Check("o mudo não mexe nos ajustes", link.Volume == 20 && link.Noise == noise);
            cut = true;
            link.Volume = 45;                       // este nunca chega ao celular
            Until("o PC percebeu a queda", 6000, () => link.Current == LinkState.Searching);
            Check("sem celular não dá para ajustar", !link.CanAdjust);
            link.Volume = 33;
            cut = false;
            Until("reconectou", 8000, () => link.MicOn && link.CanAdjust);
            Same("o pedido que se perdeu na queda não vale: fica o que o celular tem", 20, noise);
            link.Volume = 10; link.Noise = false; Same("ajustes de volta ao normal", 10, false);

            older = true;
            Thread.Sleep(1300);
            Check("celular com Alô 1.3.1: o PC não oferece os ajustes", !link.CanAdjust);
            link.Volume = 40;
            Thread.Sleep(600);
            Check("celular com Alô 1.3.1: pedir um ajuste não muda nada", link.Volume == 10 && adjust == Line(10, false));
            Pc(true); Agree("celular com Alô 1.3.1: o mudo continua igual nos dois", true);
            Pc(false); Agree("celular com Alô 1.3.1: e a volta também", false);
            older = false;
            Until("celular atualizado: os ajustes voltam", 4000, () => link.CanAdjust);
        }

        static string Line(int volume, bool noise) { return "ajuste v" + volume + (noise ? " r1" : " r0"); }

        /// <summary>Os dois lados mostram este volume e esta redução de ruído, e continuam assim depois dos pacotes atrasados.</summary>
        static void Same(string what, int volume, bool noise)
        {
            Until(what, 4000, () => link.Volume == volume && link.Noise == noise && adjust == Line(volume, noise));
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 600; Thread.Sleep(5))
                if (link.Volume != volume || link.Noise != noise) { Check(what + " (o PC mudou sozinho em " + t.ElapsedMilliseconds + " ms)", false); break; }
            if (!Wait(3000, () => adjust == Line(volume, noise))) Check(what + " (o celular ficou " + adjust + ")", false);
        }

        static void Pc(bool on)
        {
            link.Muted = on;
            if (link.Muted != on) Check("o PC muda na hora", false);
        }

        static void Order(string what) { java.StandardInput.WriteLine(what); }

        static void Agree(string what, bool muted)
        {
            Until(what, 4000, () => link.Muted == muted && phone == (muted ? "mudo" : "falando"));
            // E continua assim depois dos pacotes atrasados. O PC não pode nem piscar; o celular pode passar por um
            // pedido anterior enquanto o último, perdido na rede, não é repetido, mas tem que terminar certo.
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 600; Thread.Sleep(5))
                if (link.Muted != muted) { Check(what + " (o PC mudou sozinho em " + t.ElapsedMilliseconds + " ms)", false); break; }
            var late = Stopwatch.StartNew();
            if (!Wait(3000, () => phone == (muted ? "mudo" : "falando"))) Check(what + " (o celular ficou " + phone + ")", false);
            else if (late.ElapsedMilliseconds > 20) Console.WriteLine("       o celular só acertou depois de mais " + late.ElapsedMilliseconds + " ms");
        }

        static void Quiet(string what)
        {
            int before = audio;
            Thread.Sleep(500);
            Check(what, audio == before);
        }

        static void Steady(string what)
        {
            bool ok = true;
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 1000; Thread.Sleep(5)) ok &= link.Live;
            Check(what, ok);
        }

        static bool Wait(int ms, Func<bool> done)
        {
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < ms; Thread.Sleep(5)) if (done()) return true;
            return false;
        }

        static void Until(string what, int ms, Func<bool> done)
        {
            var t = Stopwatch.StartNew();
            bool ok = Wait(ms, done);
            Check(what + " (" + t.ElapsedMilliseconds + " ms)", ok);
        }

        static void Check(string what, bool ok)
        {
            Console.WriteLine((ok ? "ok     " : "FALHOU ") + what);
            if (!ok) failures++;
        }

        /// <summary>Fica entre os dois, em 127.0.0.1: perde 25% dos pacotes e atrasa os outros, às vezes trocando a ordem.</summary>
        static void StartNetwork()
        {
            var pcSide = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            pcSide.Bind(new IPEndPoint(IPAddress.Loopback, Link.PhonePort));
            var phoneSide = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            phoneSide.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            EndPoint pc = null;
            Pump(pcSide, delegate(byte[] p, EndPoint from)
            {
                pc = from;
                // Um Alô de celular antigo não conhece estes pedidos: é como se nem chegassem.
                if (old && p[4] == 7 || (old || older) && p[4] == 8) return;
                Pass(phoneSide, p, new IPEndPoint(IPAddress.Parse("127.0.0.2"), Link.PhonePort));
            });
            Pump(phoneSide, delegate(byte[] p, EndPoint from)
            {
                // E o STATE dele é mais curto: sem os ajustes (até a 1.3.1), ou também sem o mudo (1.1).
                if ((old || older) && p[4] == 4) Array.Resize(ref p, p.Length - (old ? 5 : 3));
                Pass(pcSide, p, pc);
            });
        }

        static void Pump(Socket s, Action<byte[], EndPoint> handle)
        {
            s.IOControl(unchecked((int)0x9800000C), new byte[4], null);
            var t = new Thread(delegate()
            {
                var buffer = new byte[2048];
                while (true)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int n = s.ReceiveFrom(buffer, ref from);
                    var p = new byte[n];
                    Buffer.BlockCopy(buffer, 0, p, 0, n);
                    handle(p, from);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        static void Pass(Socket s, byte[] p, EndPoint to)
        {
            int late;
            if (cut) return;
            lock (Chance)
            {
                if (bad && Chance.Next(100) < 25) return;
                late = bad ? Chance.Next(40) : 0;
            }
            if (late == 0) { s.SendTo(p, to); return; }
            ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(late); s.SendTo(p, to); });
        }
    }
}
