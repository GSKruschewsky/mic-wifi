package app.alo;

/**
 * O volume da voz acima do normal, feito no celular antes de a voz sair. Não atrasa nada: cada amostra sai no mesmo
 * lugar em que entrou. Um limitador segura o que passaria do máximo, para o som nunca estourar.
 * Não depende do Android, para poder ser testado no computador (veja a pasta testes).
 */
final class Voice {
    /** O mais alto que a voz aumentada chega: 90% do que cabe em 16 bits. */
    static final float LIMIT = 0.9f * 32767;
    // Depois de um som alto, o limitador solta em uns 200 ms: mais rápido que isso, o volume fica "bombeando" com a fala
    private static final float RELEASE = (float) Math.exp(-1 / (0.2 * Link.RATE));

    private float gain = 1; // quanto aumentava no fim do último bloco
    private float peak;     // o pico recente do que veio do microfone: sobe na hora e cai devagar

    /**
     * Aumenta o bloco no próprio lugar. O volume vem em décimos, como no Link: no 10 (normal) as amostras nem são tocadas.
     * Quando o volume muda, o aumento vai de um valor ao outro ao longo do bloco, para a mudança não dar estalo.
     */
    void process(short[] pcm, int volume) {
        float goal = volume / (float) Link.VOLUME_MIN, from = gain, env = peak;
        if (goal == 1 && from == 1 && env == 0) return;
        int n = pcm.length;
        float step = (goal - from) / n;
        // Saindo do normal no meio de um som no talo, que no normal passa inteiro: o teto desce de onde o som está até o
        // limite ao longo do bloco, em vez de cortar de uma vez, que daria estalo. Nunca fica acima do próprio som.
        float over = from == 1 && env == 0 && n > 0 ? Math.max(0, Math.abs(pcm[0]) - LIMIT) / n : 0;
        for (int i = 0; i < n; i++) {
            int in = pcm[i];
            float g = from + step * (i + 1);
            env = Math.max(Math.abs(in), env * RELEASE);
            float top = Math.max(LIMIT, Math.min(LIMIT + over * (n - 1 - i), env));
            // O pico é medido antes do aumento, e não depois: assim, baixar o volume no meio de uma fala alta não deixa
            // o limitador segurando por causa de um aumento que já passou.
            pcm[i] = (short) Math.round(env * g > top ? in * (top / env) : in * g);
        }
        gain = goal;
        // De volta ao normal não sobra nada guardado, a não ser no meio de um som no talo: aí o limitador continua
        // segurando enquanto o som não couber, e solta uns 20 ms depois, para a volta não dar estalo. No silêncio total
        // também não sobra: o pico cairia até um número tão pequeno que o processador faz as contas com ele dez vezes
        // mais devagar (medido em testes/VozTest.java).
        peak = env < 1 || (goal == 1 && env <= LIMIT) ? 0 : env;
    }
}
