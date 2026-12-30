package app.alo;

import java.util.HashSet;
import java.util.Random;
import java.util.Set;

/**
 * Celular de mentira: roda o mesmo Link.java do APK e "fala" um tom de 440 Hz, baixo demais para ouvir (-60 dB).
 * Uso: CelularSimulado [segundos] [aceitar|recusar] [pausa-no-meio em ms]
 */
public final class CelularSimulado {
    public static void main(String[] args) throws Exception {
        double seconds = args.length > 0 ? Double.parseDouble(args[0]) : 10;
        boolean accept = args.length < 2 || !args[1].equals("recusar");
        int pause = args.length > 2 ? Integer.parseInt(args[2]) : 0;
        // Só dentro deste PC, para o Firewall do Windows não perguntar nada.
        Link.onlyOn = java.net.InetAddress.getLoopbackAddress();
        Set<String> trusted = new HashSet<>();
        long t0 = System.nanoTime();
        Link[] box = new Link[1];
        Link link = box[0] = new Link("Celular simulado", new Link.Host() {
            public boolean isTrusted(String id) { return trusted.contains(id); }
            public void trust(String id) { trusted.add(id); }
            public void onLinkChanged() {
                System.out.printf("%5.2fs %s pc=%s ip=%s%n", (System.nanoTime() - t0) / 1e9, box[0].state(), box[0].computer(), box[0].localIp());
            }
        });
        link.start();
        long limit = System.nanoTime() + 20_000_000_000L;
        while (link.state() == Link.State.SEARCHING && System.nanoTime() < limit) Thread.sleep(20);
        Thread.sleep(1200); // a pessoa lendo a pergunta
        if (link.state() == Link.State.ASKING) link.answer(accept);
        while (link.state() != Link.State.CONNECTED && System.nanoTime() < limit) {
            if (!accept) { Thread.sleep(3000); link.stop(); return; }
            Thread.sleep(20);
        }
        if (link.state() != Link.State.CONNECTED) { System.out.println("NÃO CONECTOU"); System.exit(1); }
        Thread.sleep(1500);

        link.setMic(true);
        System.out.printf("%5.2fs microfone ligado%n", (System.nanoTime() - t0) / 1e9);
        Random random = new Random(1);
        short[] frame = new short[Link.FRAME];
        long quiet = 0, next = System.nanoTime(), n = 0, frames = Math.round(seconds * 100);
        for (long f = 0; f < frames; f++) {
            if (f == frames / 4) link.reopen(); // o celular trocou de rede: a voz tem que continuar
            if (pause > 0 && f == frames / 2) { Thread.sleep(pause); next += pause * 1_000_000L; }
            for (int i = 0; i < frame.length; i++, n++)
                frame[i] = (short) (33 * Math.sin(2 * Math.PI * 440 * n / Link.RATE));
            next += 10_000_000;
            // o Android costuma entregar o som em soluços, não a cada 10 ms cravados
            long wake = next + (long) (random.nextDouble() * 8_000_000);
            while (System.nanoTime() < wake) Thread.sleep(1);
            link.sendAudio(frame);
            long late = (System.nanoTime() - wake) / 1_000_000;
            // Um silêncio no PC logo depois disto é culpa deste simulador, não do Alô.
            if (late > 60 && System.nanoTime() > quiet) {
                System.out.printf("%5.2fs simulador atrasou %d ms%n", (System.nanoTime() - t0) / 1e9, late);
                quiet = System.nanoTime() + 1_000_000_000L;
            }
        }
        link.setMic(false);
        System.out.printf("%5.2fs fim: %d quadros%n", (System.nanoTime() - t0) / 1e9, frames);
        Thread.sleep(1500);
        link.stop();
        Thread.sleep(300);
    }
}
