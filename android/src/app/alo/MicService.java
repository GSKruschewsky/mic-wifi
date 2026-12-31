package app.alo;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.wifi.WifiManager;
import android.os.Binder;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.Process;
import android.provider.Settings;

import java.util.Objects;

/**
 * Dono da conexão e do microfone. Vive enquanto a tela do app está aberta e, com o microfone
 * ligado, continua com a tela apagada (por isso a notificação fixa).
 */
public final class MicService extends Service implements Link.Host {
    private static final String ON = "app.alo.ON", OFF = "app.alo.OFF", MUTE = "app.alo.MUTE", UNMUTE = "app.alo.UNMUTE",
        CHANNEL = "no-ar";
    private static final int NOTIFICATION = 1;
    private static final long GIVE_UP_MS = 120_000; // sem PC por 2 minutos, desliga o microfone

    final class Local extends Binder {
        MicService service() { return MicService.this; }
    }

    private final Handler main = new Handler(Looper.getMainLooper());
    private Link link;
    private volatile Capture capture; // nulo = microfone desligado; só a thread principal altera
    private Runnable listener;
    private boolean failed;
    private WifiManager.MulticastLock discovery;
    private WifiManager.WifiLock[] wifi;
    private PowerManager.WakeLock awake;
    private ConnectivityManager net;

    /**
     * Com o Wi-Fi sem internet, o Android manda tudo pelos dados móveis e o PC nunca receberia nada.
     * Só nesse caso o app é preso ao Wi-Fi; no resto do tempo vale a escolha do sistema.
     */
    private final ConnectivityManager.NetworkCallback wifiChanges = new ConnectivityManager.NetworkCallback() {
        @Override public void onCapabilitiesChanged(Network n, NetworkCapabilities c) {
            pin(c.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED) ? null : n);
        }

        @Override public void onLost(Network n) {
            if (n.equals(net.getBoundNetworkForProcess())) pin(null);
        }

        private void pin(Network n) {
            if (!Objects.equals(n, net.getBoundNetworkForProcess()) && net.bindProcessToNetwork(n)) link.reopen();
        }
    };

    static void turnOn(Context c) {
        // startService basta: só é chamado com a tela aberta, e begin() vira "primeiro plano" em seguida.
        c.startService(new Intent(c, MicService.class).setAction(ON));
    }

    @Override public void onCreate() {
        super.onCreate();
        WifiManager w = getApplicationContext().getSystemService(WifiManager.class);
        discovery = w.createMulticastLock("alo:procura");
        discovery.acquire();
        wifi = new WifiManager.WifiLock[] {
            w.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "alo:wifi"),
            Build.VERSION.SDK_INT >= 29 ? w.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "alo:rapido") : null
        };
        awake = getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "alo:mic");

        String name = Settings.Global.getString(getContentResolver(), Settings.Global.DEVICE_NAME);
        link = new Link(name == null || name.trim().isEmpty() ? Build.MODEL : name.trim(), this);
        link.start();

        net = getSystemService(ConnectivityManager.class);
        net.registerNetworkCallback(new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(),
            wifiChanges, main);
    }

    @Override public IBinder onBind(Intent intent) { return new Local(); }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        String order = intent == null ? null : intent.getAction();
        if (ON.equals(order)) begin();
        else if (isOn() && (MUTE.equals(order) || UNMUTE.equals(order))) setMuted(MUTE.equals(order));
        else end();
        return START_NOT_STICKY;
    }

    @Override public void onTaskRemoved(Intent root) { end(); } // fechou o app = microfone desligado

    @Override public void onDestroy() {
        end();
        net.unregisterNetworkCallback(wifiChanges);
        link.stop();
        net.bindProcessToNetwork(null);
        discovery.release();
        super.onDestroy();
    }

    private void begin() {
        failed = false;
        if (capture == null && link.isMuted()) link.setMuted(false); // ligar sempre começa falando
        try {
            if (Build.VERSION.SDK_INT >= 30)
                startForeground(NOTIFICATION, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
            else
                startForeground(NOTIFICATION, notification());
        } catch (RuntimeException e) { // o sistema não deixou (por exemplo, permissão retirada agora)
            failed = true;
            stopSelf();
            changed();
            return;
        }
        if (capture == null) {
            awake.acquire();
            for (WifiManager.WifiLock l : wifi) if (l != null) l.acquire();
            capture = new Capture();
            capture.start();
        }
        changed();
    }

    /** Desliga o microfone. A conexão continua enquanto a tela do app estiver aberta. */
    void end() {
        if (capture != null) {
            capture.running = false;
            capture = null;
            for (WifiManager.WifiLock l : wifi) if (l != null && l.isHeld()) l.release();
            if (awake.isHeld()) awake.release();
        }
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
        changed();
    }

    boolean isOn() { return capture != null; }

    boolean isMuted() { return isOn() && link.isMuted(); }

    void setMuted(boolean on) {
        link.setMuted(on);
        onLinkChanged();
    }

    /** A última tentativa de ligar o microfone não deu certo. */
    boolean hasFailed() { return failed; }

    float level() {
        Capture c = capture;
        return c == null ? 0 : c.level;
    }

    Link link() { return link; }

    void setListener(Runnable r) { listener = r; }

    private void changed() { if (listener != null) listener.run(); }

    @Override public void onLinkChanged() {
        main.post(() -> {
            if (capture != null) getSystemService(NotificationManager.class).notify(NOTIFICATION, notification());
            changed();
        });
    }

    private SharedPreferences prefs() { return getSharedPreferences("alo", MODE_PRIVATE); }

    @Override public boolean isTrusted(String id) { return prefs().getBoolean("pc:" + id, false); }

    @Override public void trust(String id) { prefs().edit().putBoolean("pc:" + id, true).apply(); }

    private Notification notification() {
        getSystemService(NotificationManager.class).createNotificationChannel(
            new NotificationChannel(CHANNEL, getString(R.string.channel), NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0,
            new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent off = PendingIntent.getService(this, 1,
            new Intent(this, MicService.class).setAction(OFF), PendingIntent.FLAG_IMMUTABLE);
        boolean connected = link.state() == Link.State.CONNECTED, muted = link.isMuted();
        int pc = connected ? link.pcStatus() : 0;   // fora do 0, o PC não consegue ouvir
        // O botão pede o que está escrito nele, não "o contrário": um toque atrasado nunca abre o microfone.
        PendingIntent mute = PendingIntent.getService(this, 2,
            new Intent(this, MicService.class).setAction(muted ? UNMUTE : MUTE), PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b = new Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_mic)
            .setColor(getColor(R.color.coral))
            .setContentTitle(getString(pc == 1 ? R.string.pc_missing : pc != 0 ? R.string.pc_busy
                : !connected ? R.string.reconnecting : muted ? R.string.muted : R.string.live))
            .setContentText(pc != 0 ? getString(muted || pc > 2 ? R.string.pc_detail : R.string.pc_detail_on, link.computer())
                : connected ? getString(muted ? R.string.muted_detail : R.string.live_detail, link.computer())
                : getString(muted ? R.string.muted_reconnecting : R.string.reconnecting_detail))
            .setContentIntent(open)
            .setOngoing(true)
            .setCategory(Notification.CATEGORY_CALL)
            .addAction(new Notification.Action.Builder(null, getString(muted ? R.string.unmute : R.string.mute), mute).build())
            .addAction(new Notification.Action.Builder(null, getString(R.string.turn_off), off).build());
        if (Build.VERSION.SDK_INT >= 31) b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        return b.build();
    }

    /** Lê o microfone em blocos de 10 ms e manda cada um assim que fica pronto. */
    private final class Capture extends Thread {
        volatile boolean running = true;
        volatile float level;

        Capture() { super("alo-microfone"); }

        @Override public void run() {
            Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO);
            boolean ok = false;
            AudioRecord mic = null;
            try {
                int min = AudioRecord.getMinBufferSize(Link.RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
                mic = new AudioRecord(MediaRecorder.AudioSource.MIC, Link.RATE, AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT, Math.max(min, Link.FRAME * 2 * 4));
                if (mic.getState() == AudioRecord.STATE_INITIALIZED) {
                    mic.startRecording();
                    if (mic.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                        announce(true);
                        ok = pump(mic);
                    }
                }
            } catch (IllegalArgumentException | IllegalStateException | SecurityException ignored) {
                // cai no aviso de falha abaixo
            } finally {
                if (mic != null) mic.release();
            }
            boolean broken = !ok;
            main.post(() -> {
                if (capture == this) { // parou sozinho, não foi a pessoa que desligou
                    failed = broken;
                    end();
                }
            });
            announce(false);
        }

        /** Desligar e religar rápido deixa duas capturas vivas por um instante: só a atual fala com o PC. */
        private void announce(boolean on) {
            synchronized (link) {
                if (capture == this || (!on && capture == null)) link.setMic(on);
            }
        }

        /** Devolve false se o microfone falhou; true se terminou normalmente. */
        private boolean pump(AudioRecord mic) {
            short[] frame = new short[Link.FRAME];
            while (running) {
                for (int got = 0; got < frame.length; ) {
                    int n = mic.read(frame, got, frame.length - got);
                    if (n <= 0) return !running;
                    got += n;
                }
                link.sendAudio(frame);
                double sum = 0;
                for (short v : frame) sum += (double) v * v;
                double db = 10 * Math.log10(sum / frame.length / (32768.0 * 32768.0) + 1e-10);
                float now = link.isMuted() ? 0 : (float) Math.max(0, Math.min(1, (db + 52) / 40));
                level = now > level ? now : level + (now - level) * 0.2f;
                if (link.lostFor() > GIVE_UP_MS) return true;
            }
            return true;
        }
    }
}
