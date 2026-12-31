package app.alo;

import java.util.Arrays;
import java.util.Random;

/**
 * Confere o Voice.java do APK: o volume acima do normal não atrasa, não estoura, não dá estalo e quase não gasta
 * processador. Uso: voz.sh
 */
public final class VozTest {
    private static final int SECOND = Link.RATE, FULL = 32767;
    private static int failures;

    public static void main(String[] args) {
        normal();
        doubled();
        loud();
        recovery();
        ramp();
        speed();
        System.out.println(failures == 0 ? "TODOS OK" : failures + " FALHA(S)");
        System.exit(failures);
    }

    private static void check(boolean ok, String what) {
        if (!ok) failures++;
        System.out.println((ok ? "ok     " : "FALHOU ") + what);
    }

    /**
     * Passa o som pelo Voice em blocos de 10 ms, como o celular faz, e devolve o que saiu. Com mais de um volume, o som
     * é dividido em partes iguais, uma para cada.
     */
    private static short[] run(Voice voice, short[] in, int... volumes) {
        short[] out = in.clone(), frame = new short[Link.FRAME];
        int frames = out.length / frame.length;
        for (int f = 0; f < frames; f++) {
            System.arraycopy(out, f * frame.length, frame, 0, frame.length);
            voice.process(frame, volumes[(int) ((long) f * volumes.length / frames)]);
            System.arraycopy(frame, 0, out, f * frame.length, frame.length);
        }
        return out;
    }

    private static void tone(short[] to, int from, int until, double amplitude, double hz) {
        for (int i = from; i < until; i++) to[i] = (short) Math.round(amplitude * Math.sin(2 * Math.PI * hz * i / Link.RATE));
    }

    private static void noise(short[] to, int from, int until, Random random) {
        for (int i = from; i < until; i++) to[i] = (short) random.nextInt(65536);
    }

    private static void normal() {
        short[] in = new short[SECOND];
        noise(in, 0, in.length, new Random(1));
        in[0] = Short.MIN_VALUE;
        in[1] = Short.MAX_VALUE;
        check(Arrays.equals(in, run(new Voice(), in, 10)), "em 100% a voz sai igual ao que entrou, bit a bit");
    }

    private static void doubled() {
        short[] in = new short[SECOND];
        tone(in, 0, in.length, 3000, 440);
        short[] out = run(new Voice(), in, 20);
        int worst = 0;
        for (int i = Link.FRAME; i < in.length; i++) worst = Math.max(worst, Math.abs(out[i] - 2 * in[i]));
        // Uma amostra de atraso já daria um erro de 345 neste tom
        check(worst <= 1, "em 200% cada amostra sai dobrada, no mesmo lugar (maior erro: " + worst + ")");

        short[] click = new short[4 * Link.FRAME];
        click[2 * Link.FRAME + 123] = 1000;
        short[] heard = run(new Voice(), click, 20);
        boolean same = true;
        for (int i = 0; i < click.length; i++) same &= heard[i] == 2 * click[i];
        check(same, "um estalo no meio do silêncio sai na mesma amostra: atraso zero");
    }

    private static void loud() {
        // O pior que um microfone pode entregar, um depois do outro: tom, chiado e onda quadrada, tudo no máximo
        Random random = new Random(2);
        short[] in = new short[4 * SECOND];
        tone(in, SECOND / 2, SECOND, FULL, 440); // começa de repente, depois de meio segundo de silêncio
        noise(in, SECOND, 2 * SECOND, random);
        for (int i = 2 * SECOND; i < 3 * SECOND; i++) in[i] = i / 50 % 2 == 0 ? Short.MAX_VALUE : Short.MIN_VALUE;
        tone(in, 3 * SECOND, 4 * SECOND, FULL, 90);
        short[] out = run(new Voice(), in, 50);
        int top = 0, bent = 0;
        boolean flipped = false;
        for (int i = 0; i < in.length; i++) {
            top = Math.max(top, Math.abs(out[i]));
            flipped |= out[i] * in[i] < 0;
        }
        check(top <= Voice.LIMIT, "em 500% o som mais alto possível não passa do limite (chegou a " + top + " de " + (int) Voice.LIMIT + ")");
        check(!flipped, "e nenhuma amostra dá a volta para o outro lado");
        // Um corte seco deixaria o tom quadrado; o limitador só abaixa o volume, e o tom sai com a mesma forma
        for (int i = SECOND * 6 / 10; i < SECOND; i++)
            bent = Math.max(bent, Math.abs(out[i] - Math.round(in[i] * Voice.LIMIT / FULL)));
        check(bent <= Voice.LIMIT / 100, "o limitador abaixa o volume em vez de cortar as pontas (desvio de " + bent + ", menos de 1%)");

        // Mexendo no volume sem parar, com chiado no máximo
        Voice voice = new Voice();
        short[] frame = new short[Link.FRAME], before = new short[Link.FRAME];
        boolean safe = true;
        for (int f = 0; f < 3000; f++) {
            noise(frame, 0, frame.length, random);
            System.arraycopy(frame, 0, before, 0, frame.length);
            voice.process(frame, Link.VOLUME_MIN + random.nextInt(Link.VOLUME_MAX - Link.VOLUME_MIN + 1));
            for (int i = 0; i < frame.length; i++)
                safe &= frame[i] * before[i] >= 0 && Math.abs(frame[i]) <= Math.max(Voice.LIMIT, Math.abs(before[i]));
        }
        check(safe, "mudar o volume a cada 10 ms, com o som no máximo, também não estoura");
    }

    private static void recovery() {
        short[] in = new short[2 * SECOND];
        tone(in, 0, SECOND / 2, FULL, 440);
        tone(in, SECOND / 2, in.length, 1000, 440);
        short[] out = run(new Voice(), in, 50);
        int last = SECOND / 2; // a última amostra da voz baixa que ainda saiu mais fraca do que 5 vezes
        for (int i = SECOND / 2; i < in.length; i++) if (Math.abs(out[i] - 5 * in[i]) > 1) last = i;
        int ms = (last - SECOND / 2) * 1000 / SECOND;
        // Nem na hora (o volume ficaria "bombeando" com a fala), nem demorado
        check(ms > 100 && ms < 1000, "depois de um som alto, a voz baixa volta aos 500% em " + ms + " ms");
    }

    private static void ramp() {
        boolean smooth = true, back = true;
        int worst = 0;
        for (int level : new int[] {4000, 20000, 29000}) {
            short[] in = new short[3 * SECOND];
            Arrays.fill(in, (short) level);
            short[] out = run(new Voice(), in, 10, 50, 10, 30, 11, 10);
            // O degrau mais alto que a rampa pode dar: de 100% a 500% (ou o contrário) em 10 ms, mais o arredondamento
            int allowed = level * 4 / Link.FRAME + 2;
            for (int i = 1; i < out.length; i++) {
                int jump = Math.abs(out[i] - out[i - 1]);
                worst = Math.max(worst, jump);
                smooth &= jump <= allowed;
            }
            for (int i = in.length - SECOND / 2 + Link.FRAME; i < in.length; i++) back &= out[i] == in[i];
        }
        check(smooth, "mudar o volume não dá estalo, nem com o limitador segurando (maior degrau entre amostras: " + worst + ")");
        check(back, "10 ms depois de voltar a 100% a voz sai outra vez igual ao que entrou");

        // Voltar a 100% no meio de um som no talo (acima do limite): o limitador segura até o som caber, em vez de soltar de uma vez
        short[] in = new short[2 * SECOND];
        Arrays.fill(in, 0, SECOND * 3 / 2, (short) 32000);
        Arrays.fill(in, SECOND * 3 / 2, in.length, (short) 20000);
        short[] out = run(new Voice(), in, 50, 10);
        int jump = 0;
        for (int i = SECOND / 2; i < SECOND * 3 / 2; i++) jump = Math.max(jump, Math.abs(out[i] - out[i - 1]));
        check(jump <= 1, "voltar a 100% no meio de um som no talo também não dá estalo (maior degrau: " + jump + ")");
        boolean same = true;
        for (int i = SECOND * 3 / 2 + SECOND / 10; i < in.length; i++) same &= out[i] == in[i];
        check(same, "e, passado o som no talo, a voz sai outra vez igual ao que entrou");

        // O contrário: sair de 100% no meio de um som no talo. O teto desce até o limite ao longo de 10 ms, em vez de cortar de uma vez
        boolean calm = true;
        int high = 0;
        jump = 0;
        for (int level : new int[] {32767, -32768, 32000, 29600}) {
            Arrays.fill(in, (short) level);
            for (int volume : new int[] {11, 20, 50}) {
                out = run(new Voice(), in, 10, volume);
                for (int i = 1; i < in.length; i++) jump = Math.max(jump, Math.abs(out[i] - out[i - 1]));
                for (int i = SECOND + Link.FRAME; i < in.length; i++) high = Math.max(high, Math.abs(out[i]));
                for (int i = SECOND; i < SECOND + Link.FRAME; i++) calm &= Math.abs(out[i]) <= Math.abs(in[i]) && out[i] * in[i] > 0;
            }
        }
        // E com o som mudando dentro do bloco: o teto que desce nunca fica acima do próprio som
        Arrays.fill(in, (short) 30000);
        in[SECOND] = 30500;
        out = run(new Voice(), in, 10, 11);
        for (int i = SECOND; i < SECOND + Link.FRAME; i++) calm &= Math.abs(out[i]) <= Math.abs(in[i]);
        check(jump <= 8, "sair de 100% no meio de um som no talo também não dá estalo (maior degrau: " + jump + ")");
        check(high <= Voice.LIMIT && calm, "e 10 ms depois o som já está dentro do limite, sem nunca passar do que entrou (chegou a " + high + ")");
    }

    private static void speed() {
        // Um minuto de "fala": tons que sobem e descem, com chiado, alto o bastante para o limitador trabalhar em 300%
        Random random = new Random(3);
        short[] in = new short[60 * SECOND];
        for (int i = 0; i < in.length; i++) {
            double t = (double) i / Link.RATE, loudness = 0.5 + 0.5 * Math.sin(2 * Math.PI * 3 * t);
            in[i] = (short) (loudness * (9000 * Math.sin(2 * Math.PI * 180 * t) + 5000 * Math.sin(2 * Math.PI * 1300 * t))
                + random.nextInt(601) - 300);
        }
        check(time(in, 30) < 0.25, "um minuto de voz em 300% gasta menos de 0,25% do tempo de um núcleo (" + spent + ")");
        short[] quiet = new short[60 * SECOND];
        tone(quiet, 0, SECOND, FULL, 440);
        check(time(quiet, 50) < 0.25, "um minuto em 500%, quase todo de silêncio total, também (" + spent + ")");
        check(time(in, 10) < 0.01, "e em 100% não gasta nada (" + spent + ")");
    }

    private static String spent;

    /** Quanto do tempo real o Voice leva para processar o som, em %. Só o tempo dele: copiar o bloco não entra na conta. */
    private static double time(short[] in, int volume) {
        Voice voice = new Voice();
        short[] frame = new short[Link.FRAME];
        long ns = 0;
        for (int at = 0; at + frame.length <= in.length; at += frame.length) {
            System.arraycopy(in, at, frame, 0, frame.length);
            long t0 = System.nanoTime();
            voice.process(frame, volume);
            ns += System.nanoTime() - t0;
        }
        double ms = ns / 1e6, percent = ms / (in.length * 1000.0 / Link.RATE) * 100;
        spent = String.format("%.1f ms, %.3f%%", ms, percent);
        return percent;
    }
}
