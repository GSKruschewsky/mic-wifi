package app.alo;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.InetAddress;

/** O celular do MudoTest.cs: usa o Link.java do APK e obedece ao que chega pela entrada (ligar, desligar, mudo, falar). */
public final class CelularMudo {
    private static volatile boolean on;

    public static void main(String[] args) throws Exception {
        Link.onlyOn = InetAddress.getByName("127.0.0.2"); // o teste fica no meio, em 127.0.0.1
        Link[] box = new Link[1];
        Link link = box[0] = new Link("Celular de teste", new Link.Host() {
            public boolean isTrusted(String id) { return true; }
            public void trust(String id) { }
            public void onLinkChanged() { print(box[0]); }
        });
        link.start();
        Thread voice = new Thread(() -> {
            short[] frame = new short[Link.FRAME];
            while (true) {
                if (on) link.sendAudio(frame);
                try { Thread.sleep(10); } catch (InterruptedException e) { return; }
            }
        });
        voice.setDaemon(true);
        voice.start();
        System.out.println("pronto");
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in));
        for (String order; (order = in.readLine()) != null; print(link)) {
            // Os mesmos passos do MicService
            if (order.equals("ligar")) { if (link.isMuted()) link.setMuted(false); on = true; link.setMic(true); }
            else if (order.equals("desligar")) { on = false; link.setMic(false); }
            else link.setMuted(order.equals("mudo"));
        }
        link.stop();
        Thread.sleep(200);
    }

    /** Com o PC sem conseguir ouvir, a linha ganha " pc1" (falta o microfone) ou " pc2" (microfone ocupado). */
    private static void print(Link link) {
        System.out.println((link.isMuted() ? "mudo" : "falando") + (link.pcStatus() != 0 ? " pc" + link.pcStatus() : ""));
    }
}
