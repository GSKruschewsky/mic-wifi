package app.alo;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.SocketException;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.HashSet;
import java.util.Set;

/**
 * Lado do celular da conversa UDP. Só responde: quem procura e mantém a conexão é o PC.
 * O formato dos pacotes está em PROTOCOLO.md e é espelhado em windows/src/Link.cs.
 * Não depende do Android, para poder ser testado no computador (veja a pasta testes).
 */
final class Link {
    static final int PORT = 48710;
    static final int RATE = 48000;
    static final int FRAME = 480; // 10 ms

    private static final byte DISCOVER = 1, HERE = 2, HELLO = 3, STATE = 4, AUDIO = 5, BYE = 6, MUTE = 7;
    private static final int HEADER = 5;
    private static final byte ASKING = 0, ACCEPTED = 1, REFUSED = 2, BUSY = 3;
    private static final long LOST_AFTER_MS = 5000, ASK_EXPIRES_MS = 3000;

    enum State { SEARCHING, ASKING, CONNECTED }

    interface Host {
        boolean isTrusted(String computerId);
        void trust(String computerId);
        /** Algo mudou; chamado na thread da rede. */
        void onLinkChanged();
    }

    /** Só para testes: escuta apenas neste endereço. Nulo = todas as redes. */
    static InetAddress onlyOn;

    private final Host host;
    private final byte[] name;
    private final Set<String> refused = new HashSet<>();
    private final Object sending = new Object(); // dois STATE seguidos saem na ordem certa
    private final byte[] audio = new byte[HEADER + 4 + FRAME * 2];
    private volatile boolean running = true;
    private volatile DatagramSocket socket;
    private volatile boolean micOn;
    private volatile boolean muted;  // só vale com o microfone ligado
    private volatile byte muteOrder; // número do último pedido de mudo do PC, devolvido a ele como recibo
    private volatile byte pcStatus;  // o que o PC (conectado ou perguntando) contou de si no último HELLO; 0 = pronto para ouvir
    private volatile boolean reopen;

    // Protegidos por "this"
    private String peerId, peerName = "";
    private InetSocketAddress peer;
    private long peerSeen;
    private String askId, askName = "";
    private long askSeen;
    private InetSocketAddress askFrom;
    private long lostAt = now();
    private String localIp = findLocalIp();

    private int seq; // só a thread do microfone mexe

    Link(String phoneName, Host host) {
        this.host = host;
        this.name = utf8(phoneName, 64);
        header(audio, AUDIO);
    }

    void start() {
        Thread t = new Thread(this::run, "alo-rede");
        t.setDaemon(true);
        t.start();
    }

    /** Troca o socket por um novo, que passa a usar a rede escolhida para o app. Leva até meio segundo. */
    void reopen() { reopen = true; }

    /** Pode ser chamado na thread da tela: a despedida sai em outra thread. */
    void stop() {
        running = false;
        Thread t = new Thread(() -> {
            DatagramSocket s = socket;
            if (s == null) return;
            InetSocketAddress to;
            synchronized (this) { to = peer; }
            if (to != null) {
                byte[] bye = new byte[HEADER];
                header(bye, BYE);
                send(s, bye, bye.length, to);
            }
            s.close();
        }, "alo-tchau");
        t.start();
    }

    synchronized State state() {
        return peerId != null ? State.CONNECTED : askId != null ? State.ASKING : State.SEARCHING;
    }

    /** Nome do computador conectado ou do que está pedindo para conectar. */
    synchronized String computer() {
        return peerId != null ? peerName : askName;
    }

    /** Endereço deste celular na rede local, ou nulo sem Wi-Fi. */
    synchronized String localIp() { return localIp; }

    /** Há quanto tempo está sem computador, em ms; 0 se conectado. */
    synchronized long lostFor() { return peerId != null ? 0 : now() - lostAt; }

    /** Resposta da pessoa ao pedido de conexão. O PC fica sabendo no próximo HELLO, em até meio segundo. */
    void answer(boolean yes) {
        String id;
        synchronized (this) {
            id = askId;
            if (id == null) return;
            askId = null;
            if (yes) {
                peerId = id;
                peerName = askName;
                peer = askFrom;
                peerSeen = now();
            } else {
                refused.add(id);
            }
        }
        if (yes) host.trust(id);
        host.onLinkChanged();
    }

    /** Avisa o PC na hora quando o microfone liga ou desliga. Não chamar na thread da tela. */
    void setMic(boolean on) {
        micOn = on;
        InetSocketAddress to;
        synchronized (this) { to = peer; }
        DatagramSocket s = socket;
        if (to != null && s != null) sendState(s, ACCEPTED, to);
    }

    /** Com o microfone ligado, a pessoa calou a voz aqui ou no PC. */
    boolean isMuted() { return muted; }

    /**
     * O PC conectado consegue ouvir? 0 sim; 1 falta criar o microfone lá; outro valor, ele não está ouvindo por outro
     * motivo (microfone ocupado, PC esperando reiniciar). Fora do 0 a tela não diz "No ar" e a voz não sai do celular.
     */
    synchronized int pcStatus() { return peerId == null ? 0 : pcStatus & 0xFF; }

    /** Pode ser chamado na thread da tela: vale na hora, e o aviso ao PC sai em outra thread. */
    void setMuted(boolean on) {
        muted = on;
        new Thread(() -> {
            for (int i = 0; i < 3; i++) { // repete: se um se perder no Wi-Fi, o PC não fica com a tela errada
                InetSocketAddress to;
                synchronized (this) { to = peer; }
                DatagramSocket s = socket;
                if (to != null && s != null) sendState(s, ACCEPTED, to);
                pause(60);
            }
        }, "alo-mudo").start();
    }

    /** Envia 10 ms de voz. No mudo, ou enquanto o PC não consegue ouvir, nada sai do celular. */
    void sendAudio(short[] pcm) {
        if (muted || pcStatus != 0) return;
        int n = seq++;
        InetSocketAddress to;
        synchronized (this) { to = peer; }
        DatagramSocket s = socket;
        if (to == null || s == null) return;
        audio[5] = (byte) (n >> 24);
        audio[6] = (byte) (n >> 16);
        audio[7] = (byte) (n >> 8);
        audio[8] = (byte) n;
        for (int i = 0, at = HEADER + 4; i < FRAME; i++) {
            audio[at++] = (byte) pcm[i];
            audio[at++] = (byte) (pcm[i] >> 8);
        }
        send(s, audio, audio.length, to);
    }

    private void run() {
        byte[] buffer = new byte[512];
        long nextCheck = 0;
        while (running) {
            reopen = false;
            try (DatagramSocket s = new DatagramSocket(null)) {
                s.setReuseAddress(true);
                s.bind(new InetSocketAddress(onlyOn, PORT));
                s.setBroadcast(true);
                s.setSoTimeout(500);
                try { s.setTrafficClass(0xB8); } catch (SocketException ignored) { } // prioridade de voz no Wi-Fi
                socket = s;
                while (running && !reopen) {
                    if (now() >= nextCheck) {
                        nextCheck = now() + 500;
                        check();
                    }
                    DatagramPacket p = new DatagramPacket(buffer, buffer.length);
                    try { s.receive(p); } catch (SocketTimeoutException e) { continue; }
                    handle(s, buffer, p.getLength(), (InetSocketAddress) p.getSocketAddress());
                }
            } catch (IOException e) {
                check();
                pause(500); // rede trocando ou porta ocupada: tenta abrir de novo
            }
        }
    }

    private void check() {
        String ip = findLocalIp();
        boolean changed = false;
        synchronized (this) {
            long now = now();
            if (peerId != null && now - peerSeen > LOST_AFTER_MS) { lose(); changed = true; }
            if (askId != null && now - askSeen > ASK_EXPIRES_MS) { askId = null; changed = true; }
            if (ip == null ? localIp != null : !ip.equals(localIp)) { localIp = ip; changed = true; }
        }
        if (changed) host.onLinkChanged();
    }

    private void lose() {
        peerId = null;
        peer = null;
        pcStatus = 0;
        lostAt = now();
    }

    private void handle(DatagramSocket s, byte[] p, int size, InetSocketAddress from) {
        if (size < HEADER || p[0] != 'A' || p[1] != 'L' || p[2] != 'O' || p[3] != '1') return;
        if (p[4] == DISCOVER) {
            byte[] here = new byte[HEADER + 2 + name.length];
            header(here, HERE);
            synchronized (this) { here[5] = (byte) (peerId != null ? 1 : 0); }
            putName(here, 6);
            send(s, here, here.length, from);
        } else if (p[4] == HELLO && size >= HEADER + 18) {
            hello(s, p, size, from);
        } else if (p[4] == MUTE && size >= HEADER + 18) {
            boolean changed = false;
            synchronized (this) {
                if (!hex(p, HEADER + 2).equals(peerId)) return;
                if ((byte) (p[5] - muteOrder) > 0) { // repetido ou atrasado só recebe o recibo
                    muteOrder = p[5];
                    boolean wanted = p[6] != 0;
                    changed = micOn && muted != wanted;
                    if (changed) muted = wanted;
                }
            }
            sendState(s, ACCEPTED, from);
            if (changed) host.onLinkChanged();
        } else if (p[4] == BYE && size >= HEADER + 16) {
            boolean changed = false;
            synchronized (this) {
                String id = hex(p, HEADER);
                if (id.equals(peerId)) { lose(); changed = true; }
                if (id.equals(askId)) { askId = null; changed = true; }
            }
            if (changed) host.onLinkChanged();
        }
    }

    private void hello(DatagramSocket s, byte[] p, int size, InetSocketAddress from) {
        boolean again = p[5] != 0;
        String id = hex(p, 6);
        String computer = readName(p, 22, size);
        boolean trusted = host.isTrusted(id);
        boolean changed = false;
        // Depois do nome vem a situação do PC. Um Alô de PC até a 1.3.0 não manda: vale como pronto.
        int at = 23 + (p[22] & 0xFF);
        byte status = at < size ? p[at] : 0;
        byte answer;
        synchronized (this) {
            if (peerId != null && !peerId.equals(id)) {
                answer = BUSY;
            } else if (trusted || id.equals(peerId)) {
                answer = ACCEPTED;
                changed = peerId == null || !computer.equals(peerName) || status != pcStatus;
                pcStatus = status;
                peerId = id;
                peerName = computer;
                peer = from;
                peerSeen = now();
                askId = null;
            } else {
                if (again) refused.remove(id);
                if (refused.contains(id)) {
                    answer = REFUSED;
                } else if (askId != null && !askId.equals(id)) {
                    answer = BUSY;
                } else {
                    answer = ASKING;
                    changed = askId == null || !computer.equals(askName);
                    askId = id;
                    pcStatus = status;      // já vale no toque em Conectar, antes do próximo HELLO
                    askName = computer;
                    askSeen = now();
                    askFrom = from;
                }
            }
        }
        sendState(s, answer, from);
        if (changed) host.onLinkChanged();
    }

    private void sendState(DatagramSocket s, byte status, InetSocketAddress to) {
        byte[] p = new byte[HEADER + 3 + name.length + 2];
        header(p, STATE);
        p[5] = status;
        putName(p, 7);
        synchronized (sending) {
            p[6] = (byte) (micOn ? 1 : 0);
            p[p.length - 2] = (byte) (muted ? 1 : 0);
            p[p.length - 1] = muteOrder;
            send(s, p, p.length, to);
        }
    }

    private static void send(DatagramSocket s, byte[] data, int size, InetSocketAddress to) {
        // Sem rede por um instante: o áudio é ao vivo, então não adianta guardar para depois.
        try { s.send(new DatagramPacket(data, size, to)); } catch (IOException ignored) { }
    }

    private static void header(byte[] p, byte type) {
        p[0] = 'A'; p[1] = 'L'; p[2] = 'O'; p[3] = '1'; p[4] = type;
    }

    private void putName(byte[] p, int at) {
        p[at] = (byte) name.length;
        System.arraycopy(name, 0, p, at + 1, name.length);
    }

    private static String readName(byte[] p, int at, int size) {
        if (at >= size) return "";
        int n = Math.min(p[at] & 0xFF, size - at - 1);
        String s = new String(p, at + 1, n, StandardCharsets.UTF_8).replaceAll("\\p{Cntrl}", "").trim();
        return s.isEmpty() ? "computador" : s.length() > 40 ? s.substring(0, 40) : s;
    }

    private static byte[] utf8(String s, int max) {
        byte[] b = s.getBytes(StandardCharsets.UTF_8);
        while (b.length > max) {
            s = s.substring(0, s.length() - 1);
            b = s.getBytes(StandardCharsets.UTF_8);
        }
        return b;
    }

    private static String hex(byte[] p, int at) {
        StringBuilder b = new StringBuilder(32);
        for (int i = 0; i < 16; i++) b.append(String.format("%02x", p[at + i]));
        return b.toString();
    }

    private static String findLocalIp() {
        String other = null;
        try {
            for (NetworkInterface nic : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!nic.isUp() || nic.isLoopback() || nic.isPointToPoint()) continue;
                String n = nic.getName();
                if (n.matches("(rmnet|ccmni|v4-|pdp|dummy).*")) continue; // rede móvel
                for (InetAddress a : Collections.list(nic.getInetAddresses())) {
                    if (!(a instanceof Inet4Address) || a.isLinkLocalAddress()) continue;
                    if (n.startsWith("wlan")) return a.getHostAddress();
                    other = a.getHostAddress();
                }
            }
        } catch (SocketException | NullPointerException ignored) { } // sem nenhuma rede
        return other;
    }

    private static long now() { return System.nanoTime() / 1_000_000; }

    private static void pause(long ms) {
        try { Thread.sleep(ms); } catch (InterruptedException ignored) { }
    }
}
