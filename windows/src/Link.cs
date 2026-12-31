using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Alo
{
    enum LinkState { Searching, Asking, Refused, Busy, Connected }

    /// <summary>
    /// Conversa UDP com o celular. O PC sempre fala primeiro (procura e mantém a conexão viva),
    /// então o Firewall do Windows trata o áudio que chega como resposta e nada precisa ser liberado.
    /// O formato dos pacotes está em PROTOCOLO.md e é espelhado em android/src/app/alo/Link.java.
    /// </summary>
    sealed class Link : IDisposable
    {
        public const int PhonePort = 48710;
        const byte Discover = 1, Here = 2, Hello = 3, State = 4, Audio = 5, Bye = 6, Mute = 7, Adjust = 8;
        /// <summary>Volume da voz, em décimos: 10 é o normal (100%) e 50 o máximo (500%).</summary>
        public const int VolumeMin = 10, VolumeMax = 50;
        const int HeaderSize = 5, AudioHeader = HeaderSize + 4;
        static readonly byte[] Magic = { (byte)'A', (byte)'L', (byte)'O', (byte)'1' };

        const long LostAfterMs = 4000;

        readonly object gate = new object();
        readonly Socket socket;
        readonly byte[] id;
        readonly byte[] name;
        readonly Action<uint, byte[], int> onAudio;
        readonly Timer timer;
        readonly Thread receiver;
        volatile bool closed;

        LinkState state = LinkState.Searching;
        IPEndPoint phone;          // celular escolhido; nulo enquanto procura
        string phoneName = "";
        IPAddress lastPhone;       // último que funcionou: é tentado direto, sem esperar a busca
        bool micOn, retry;
        byte status;               // o que o PC conta de si no HELLO: 0 pronto para ouvir; a lista está em PROTOCOLO.md
        bool phoneMuted, phoneKnowsMute;   // o que o celular disse por último; um Alô antigo não conhece o mudo
        bool? wantMute;                    // pedido daqui que o celular ainda não confirmou
        byte muteOrder;                    // número do último pedido: sempre cresce, e o celular ignora os que chegam atrasados
        long muteAsked, muteDone;
        // Volume e redução de ruído: quem faz e quem guarda é o celular. Aqui, só o que ele disse e o que foi pedido daqui.
        byte phoneVolume = VolumeMin;
        bool phoneNoise, phoneKnowsAdjust;  // um Alô de celular até a 1.3.1 não tem os ajustes
        byte? wantVolume;                   // pedidos daqui que o celular ainda não confirmou
        bool? wantNoise;
        byte adjustOrder;                   // numerados como os do mudo, em outra contagem
        long adjustAsked, adjustDone;
        long lastHeard, lastAudio, lastBusy, lastHello, lastDiscover, lastSweep, searchingSince;

        /// <summary>Chamado (em outra thread) sempre que uma conexão nova começa.</summary>
        public Action Connected;

        public Link(byte[] id, string computerName, IPAddress lastPhone, Action<uint, byte[], int> onAudio, byte status = 0)
        {
            this.id = id;
            this.status = status;
            this.onAudio = onAudio;
            this.lastPhone = lastPhone;
            name = Utf8(computerName, 64);

            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.EnableBroadcast = true;
            socket.ReceiveBufferSize = 256 * 1024;
            // Sem isto, um "porta fechada" vindo de qualquer aparelho derruba o próximo Receive.
            const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);
            socket.IOControl(SIO_UDP_CONNRESET, new byte[4], null);

            searchingSince = Clock.Ms;
            lastSweep = Clock.Ms - 3000;    // primeira varredura só depois de alguns segundos de busca
            lastDiscover = Clock.Ms - 10000;
            lastBusy = -100000;
            Tick(null);                     // o primeiro envio também define a porta local

            receiver = new Thread(Receive);
            receiver.IsBackground = true;
            receiver.Name = "alo-rede";
            receiver.Priority = ThreadPriority.AboveNormal;
            receiver.Start();
            timer = new Timer(Tick, null, 250, 250);
        }

        public LinkState Current
        {
            get
            {
                lock (gate)
                {
                    if (state == LinkState.Searching && Clock.Ms - lastBusy < 3000) return LinkState.Busy;
                    return state;
                }
            }
        }

        public string PhoneName { get { lock (gate) return phoneName; } }

        public IPAddress LastPhone { get { lock (gate) return lastPhone; } }

        /// <summary>Chegando voz agora. Tolera engasgos curtos do Wi-Fi sem piscar a tela.</summary>
        public bool Live
        {
            get
            {
                lock (gate)
                {
                    if (state != LinkState.Connected) return false;
                    long quiet = Clock.Ms - lastAudio;
                    return quiet < 400 || (micOn && quiet < 2500);
                }
            }
        }

        /// <summary>O microfone do celular está ligado, com ou sem mudo.</summary>
        public bool MicOn { get { lock (gate) return state == LinkState.Connected && micOn; } }

        /// <summary>
        /// O que o PC conta de si ao celular, no fim do HELLO: 0 pronto para ouvir, 1 falta criar o microfone do Windows,
        /// 2 outro programa segura o microfone, 3 não vai ouvir por outro motivo. Fora do 0 o celular não diz "No ar"
        /// nem manda a voz: as duas telas mostram a mesma coisa. Mudou, o celular fica sabendo na hora.
        /// </summary>
        public byte Status
        {
            get { lock (gate) return status; }
            set
            {
                IPEndPoint to;
                byte[] hello;
                lock (gate)
                {
                    if (status == value) return;
                    status = value;
                    // a voz já vem: a janela não pisca "falta ligar" até lá
                    if (value == 0 && state == LinkState.Connected && micOn) lastAudio = Clock.Ms;
                    if (phone == null || closed) return;
                    lastHello = 0;                          // o relógio repete em até 0,25 s, caso este se perca
                    to = phone;
                    hello = HelloPacket(retry);
                }
                Send(to, hello);                            // sai já, sem esperar a vez do próximo HELLO
            }
        }

        /// <summary>
        /// A voz está calada, a pedido daqui ou do celular. Quem guarda o estado é o celular, mas um pedido daqui
        /// já vale antes da confirmação (e fica valendo só aqui se o celular tiver um Alô antigo).
        /// </summary>
        public bool Muted
        {
            get { lock (gate) return state == LinkState.Connected && micOn && (wantMute ?? phoneMuted); }
            set
            {
                lock (gate)
                {
                    if (state != LinkState.Connected || !micOn) return;
                    wantMute = value;
                    muteOrder++;
                    muteAsked = Clock.Ms;
                    if (!value) lastAudio = Clock.Ms;       // a voz já vem: não pisca "desligado" enquanto isso
                }
                AskMute();
            }
        }

        /// <summary>O celular conectado tem volume e redução de ruído (Alô 1.4 ou mais novo): dá para mexer daqui.</summary>
        public bool CanAdjust { get { lock (gate) return state == LinkState.Connected && phoneKnowsAdjust; } }

        /// <summary>
        /// Volume da voz, em décimos (de VolumeMin, o normal, a VolumeMax). Sem celular, continua mostrando o último que
        /// ele disse. Como no mudo, um pedido daqui já vale antes da confirmação.
        /// </summary>
        public int Volume
        {
            get { lock (gate) return wantVolume ?? phoneVolume; }
            set { AskAdjust((byte)Math.Max(VolumeMin, Math.Min(VolumeMax, value)), null); }
        }

        /// <summary>Redução de ruído, feita pelo celular.</summary>
        public bool Noise
        {
            get { lock (gate) return wantNoise ?? phoneNoise; }
            set { AskAdjust(null, value); }
        }

        void AskAdjust(byte? volume, bool? noise)
        {
            lock (gate)
            {
                if (state != LinkState.Connected || !phoneKnowsAdjust) return;
                // Pedir o que já vale não manda nada: a tela pode repetir o valor à vontade.
                if (volume != null && volume == (wantVolume ?? phoneVolume)) volume = null;
                if (noise != null && noise == (wantNoise ?? phoneNoise)) noise = null;
                if (volume == null && noise == null) return;
                if (volume != null) wantVolume = volume;
                if (noise != null) wantNoise = noise;
                adjustOrder++;
                adjustAsked = Clock.Ms;
            }
            AskAdjust();
        }

        /// <summary>Manda o pedido de ajuste; o relógio repete até o celular confirmar.</summary>
        void AskAdjust()
        {
            IPEndPoint to;
            byte[] ask;
            lock (gate)
            {
                if ((wantVolume == null && wantNoise == null) || phone == null || !phoneKnowsAdjust) return;
                to = phone;
                ask = Packet(Adjust, 4 + 16);
                ask[5] = adjustOrder;
                ask[6] = (byte)((wantVolume != null ? 1 : 0) | (wantNoise != null ? 2 : 0));   // só o que foi mexido aqui
                ask[7] = wantVolume ?? phoneVolume;
                ask[8] = (byte)((wantNoise ?? phoneNoise) ? 1 : 0);
                Buffer.BlockCopy(id, 0, ask, 9, 16);
            }
            Send(to, ask);
        }

        /// <summary>Depois do mudo, no STATE: volume, redução de ruído e o número do último pedido de ajuste atendido.</summary>
        void ReadAdjust(byte[] p, int size)
        {
            int at = 10 + p[7];
            phoneKnowsAdjust = size >= at + 3;
            // Celular com um Alô antigo não tem ajuste nenhum: a tela não fica mostrando os do celular de antes.
            if (!phoneKnowsAdjust) { wantVolume = null; wantNoise = null; phoneVolume = VolumeMin; phoneNoise = false; return; }

            long now = Clock.Ms;
            byte answered = p[at + 2];
            bool waiting = wantVolume != null || wantNoise != null;
            if (waiting && answered != adjustOrder)
            {
                // Ainda não atendeu. Se demora demais, o app do celular foi reaberto e recomeçou a contagem.
                if (now - adjustAsked > 1000) { adjustOrder = (byte)(answered + 1); adjustAsked = now; }
                return;
            }
            if (waiting) { wantVolume = null; wantNoise = null; adjustDone = now; }
            else if (answered != adjustOrder)
            {
                if ((sbyte)(answered - adjustOrder) < 0 && now - adjustDone < 1000) return;     // resposta velha, que chegou atrasada
                adjustOrder = answered;                     // conexão nova: continua a contagem do celular
            }
            phoneVolume = (byte)Math.Max(VolumeMin, Math.Min(VolumeMax, (int)p[at]));
            phoneNoise = p[at + 1] != 0;
        }

        /// <summary>Manda o pedido de mudo; o relógio repete até o celular confirmar.</summary>
        void AskMute()
        {
            IPEndPoint to;
            byte[] ask;
            lock (gate)
            {
                if (wantMute == null || phone == null || !phoneKnowsMute) return;
                to = phone;
                ask = Packet(Mute, 2 + 16);
                ask[5] = muteOrder;
                ask[6] = (byte)(wantMute.Value ? 1 : 0);
                Buffer.BlockCopy(id, 0, ask, 7, 16);
            }
            Send(to, ask);
        }

        /// <summary>O fim do STATE: mudo e o número do último pedido que o celular atendeu.</summary>
        void ReadMute(byte[] p, int size)
        {
            if (!micOn) { wantMute = null; muteDone = 0; }  // desligou o microfone: o próximo começa falando
            int at = 8 + p[7];
            phoneKnowsMute = size >= at + 2;
            if (!phoneKnowsMute) { phoneMuted = false; return; }

            long now = Clock.Ms;
            byte answered = p[at + 1];
            if (wantMute != null && answered != muteOrder)
            {
                // Ainda não atendeu. Se demora demais, o app do celular foi reaberto e recomeçou a contagem.
                if (now - muteAsked > 1000) { muteOrder = (byte)(answered + 1); muteAsked = now; }
                return;
            }
            if (wantMute != null) { wantMute = null; muteDone = now; }
            else if (answered != muteOrder)
            {
                if ((sbyte)(answered - muteOrder) < 0 && now - muteDone < 1000) return;     // resposta velha, que chegou atrasada
                muteOrder = answered;                       // conexão nova: continua a contagem do celular
            }
            if (phoneMuted && p[at] == 0) lastAudio = now;
            phoneMuted = p[at] != 0;
        }

        /// <summary>Depois de uma recusa, pergunta de novo no celular.</summary>
        public void Retry()
        {
            lock (gate)
            {
                if (state != LinkState.Refused) return;
                retry = true;
                state = LinkState.Asking;
                lastHeard = Clock.Ms;
                lastHello = 0;
            }
            Tick(null);
        }

        /// <summary>Tenta um IP digitado pela pessoa.</summary>
        public void TryAddress(IPAddress address)
        {
            lock (gate) lastPhone = address;
            Send(new IPEndPoint(address, PhonePort), Packet(Discover, 0));
        }

        void Tick(object _)
        {
            if (closed) return;
            IPEndPoint helloTo = null;
            byte[] hello = null;
            bool discover = false, sweep = false;
            IPAddress direct;
            lock (gate)
            {
                long now = Clock.Ms;
                if (phone != null && now - lastHeard > LostAfterMs) Lose();

                if (phone != null)
                {
                    // Recusado também continua consultando: se o app do celular for reaberto, ele volta a perguntar.
                    long every = state == LinkState.Connected || state == LinkState.Refused ? 1000 : 500;
                    if (now - lastHello >= every - 50)
                    {
                        lastHello = now;
                        helloTo = phone;
                        hello = HelloPacket(retry);
                    }
                }
                else if (now - lastDiscover >= 950)
                {
                    lastDiscover = now;
                    discover = true;
                    long pause = now - searchingSince < 60000 ? 6000 : 30000;
                    if (now - lastSweep >= pause) { lastSweep = now; sweep = true; }
                }
                direct = lastPhone;
            }

            if (hello != null) Send(helloTo, hello);
            AskMute();
            AskAdjust();
            if (discover) Search(direct, sweep);
        }

        void Lose()
        {
            phone = null;
            micOn = false;
            retry = false;
            if (wantMute == false) wantMute = null;     // só o pedido de calar sobrevive à queda: nada tira o mudo sozinho depois
            wantVolume = null;                          // ajuste que não chegou fica sem efeito: a tela volta a mostrar o do celular
            wantNoise = null;
            state = LinkState.Searching;
            lastDiscover = 0;
            searchingSince = Clock.Ms;
            lastSweep = Clock.Ms - 3000;
        }

        /// <summary>
        /// Pergunta "tem alguém aí?" na rede. Alguns roteadores não repassam broadcast entre cabo e Wi-Fi,
        /// por isso de tempos em tempos a pergunta também vai para cada endereço da rede.
        /// </summary>
        void Search(IPAddress direct, bool sweep)
        {
            byte[] ask = Packet(Discover, 0);
            if (direct != null) Send(new IPEndPoint(direct, PhonePort), ask);

            foreach (KeyValuePair<uint, uint> net in Networks())
            {
                uint ip = net.Key, mask = net.Value;
                Send(new IPEndPoint(ToAddress(ip | ~mask), PhonePort), ask);
                if (!sweep) continue;
                uint start = ip & 0xFFFFFF00u;
                for (uint i = 1; i < 255 && !closed; i++)
                    if (start + i != ip) Send(new IPEndPoint(ToAddress(start + i), PhonePort), ask);
            }
        }

        static List<KeyValuePair<uint, uint>> Networks()
        {
            var list = new List<KeyValuePair<uint, uint>>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (a.Address.AddressFamily != AddressFamily.InterNetwork || a.IPv4Mask == null) continue;
                        uint mask = ToUInt(a.IPv4Mask);
                        if (mask == 0 || mask == 0xFFFFFFFFu) continue;
                        list.Add(new KeyValuePair<uint, uint>(ToUInt(a.Address), mask));
                    }
                }
            }
            catch (NetworkInformationException) { }
            return list;
        }

        void Receive()
        {
            var buffer = new byte[2048];
            while (!closed)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int size;
                try { size = socket.ReceiveFrom(buffer, ref from); }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { Thread.Sleep(100); continue; }   // PC ainda sem rede: nada foi enviado
                catch (SocketException) { if (!closed) Thread.Sleep(20); continue; }
                Handle(buffer, size, (IPEndPoint)from);
            }
        }

        void Handle(byte[] p, int size, IPEndPoint from)
        {
            if (size < HeaderSize) return;
            for (int i = 0; i < 4; i++) if (p[i] != Magic[i]) return;

            bool connectedNow = false;
            IPEndPoint helloTo = null;
            byte[] hello = null;
            lock (gate)
            {
                long now = Clock.Ms;
                switch (p[4])
                {
                    case Here:
                        if (phone != null || size < HeaderSize + 1) return;
                        if (p[5] != 0) { lastBusy = now; phoneName = ReadName(p, 6, size); return; }
                        phone = from;
                        phoneName = ReadName(p, 6, size);
                        lastHeard = lastHello = now;
                        helloTo = from;
                        hello = HelloPacket(false);
                        break;

                    case State:
                        if (!from.Equals(phone) || size < HeaderSize + 2) return;
                        lastHeard = now;
                        micOn = p[6] != 0;
                        phoneName = ReadName(p, 7, size);
                        ReadMute(p, size);
                        ReadAdjust(p, size);
                        switch (p[5])
                        {
                            case 0: state = LinkState.Asking; retry = false; break;
                            case 1:
                                connectedNow = state != LinkState.Connected;
                                state = LinkState.Connected;
                                retry = false;
                                lastPhone = from.Address;
                                break;
                            case 2: if (!retry) state = LinkState.Refused; break;
                            default: Lose(); lastBusy = now; break;
                        }
                        break;

                    case Audio:
                        if (!from.Equals(phone) || state != LinkState.Connected) return;
                        if (size != AudioHeader + JitterBuffer.Frame * 2) return;
                        lastHeard = lastAudio = now;
                        break;

                    case Bye:
                        if (from.Equals(phone)) { Lose(); lastAudio = 0; }
                        return;

                    default: return;
                }
            }

            if (hello != null) Send(helloTo, hello);
            if (connectedNow && Connected != null) Connected();
            if (p[4] == Audio)
            {
                uint seq = (uint)(p[5] << 24 | p[6] << 16 | p[7] << 8 | p[8]);
                onAudio(seq, p, AudioHeader);
            }
        }

        byte[] HelloPacket(bool again)
        {
            byte[] p = Packet(Hello, 1 + 16 + 1 + name.Length + 1);
            p[5] = (byte)(again ? 1 : 0);
            Buffer.BlockCopy(id, 0, p, 6, 16);
            p[22] = (byte)name.Length;
            Buffer.BlockCopy(name, 0, p, 23, name.Length);
            p[23 + name.Length] = status;                   // o Alô do celular até a 1.2 não lê nada depois do nome
            return p;
        }

        static byte[] Packet(byte type, int body)
        {
            var p = new byte[HeaderSize + body];
            Buffer.BlockCopy(Magic, 0, p, 0, 4);
            p[4] = type;
            return p;
        }

        void Send(IPEndPoint to, byte[] packet)
        {
            try { socket.SendTo(packet, to); }
            catch (SocketException) { }          // rede caiu ou endereço sem rota: a próxima rodada tenta de novo
            catch (ObjectDisposedException) { }
        }

        static string ReadName(byte[] p, int at, int size)
        {
            if (at >= size) return "";
            int n = Math.Min(p[at], size - at - 1);
            string s = Encoding.UTF8.GetString(p, at + 1, n);
            var clean = new StringBuilder();
            foreach (char c in s) if (!char.IsControl(c)) clean.Append(c);
            return clean.ToString().Trim();
        }

        static byte[] Utf8(string s, int max)
        {
            while (Encoding.UTF8.GetByteCount(s) > max) s = s.Substring(0, s.Length - 1);
            return Encoding.UTF8.GetBytes(s);
        }

        static uint ToUInt(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        }

        static IPAddress ToAddress(uint v)
        {
            return new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        }

        public void Dispose()
        {
            if (closed) return;
            IPEndPoint to;
            lock (gate) to = phone;
            if (to != null)
            {
                byte[] bye = Packet(Bye, 16);
                Buffer.BlockCopy(id, 0, bye, HeaderSize, 16);
                Send(to, bye);
            }
            closed = true;
            timer.Dispose();
            socket.Close();
        }
    }

    static class Clock
    {
        static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
        // Começa em 100 s para que "nunca aconteceu" (0) fique sempre no passado distante.
        public static long Ms { get { return Watch.ElapsedMilliseconds + 100000; } }
    }
}
